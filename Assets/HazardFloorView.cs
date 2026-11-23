using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// 위험 대상마다 바닥에 반투명 원과 이름·거리 라벨을 그린다 (C-9, C-2 와이어프레임 ③).
/// 원기둥 색 깜빡임만으로는 색각 이상이 있으면 구분이 어렵고 원기둥이 바닥 위치를 가려서(C-2 W6),
/// "어디에 무엇이 있는지"를 바닥 원 + "자동차 5m" 라벨로 보여준다. 색만으로 구분하지 않도록 글자를 같이 쓴다.
///   - 위험: 빨강 / 주의: 주황 / 입력 끊김(Stale): 회색
///   - 원 지름은 대상 크기에 맞춘다 (자동차 2m, 사람 0.8m 등)
/// 원기둥(HazardView에 등록된 모습)은 개발자 모드에서만 보이게 한다.
///
/// 머티리얼은 런타임에 셰이더를 찾지 않고 Inspector에 넣은 에셋(HallwayMat)을 복제해서 쓴다 -
/// Shader.Find 방식은 iOS 빌드에서 셰이더가 빠져 분홍색으로 나오는 문제가 있었다 (HallwayVisualizer 참고).
/// 성능: 대상마다 원 1개 + 글자 1개, 그림자 없음, 색·글자는 바뀔 때만 갱신한다.
/// 원은 바닥에 눕힌 사각형 1장(삼각형 2개)에 코드로 한 번 만든 원 텍스처를 입힌다 (C-32, 예전 원기둥은 옆면까지 그려 낭비였다).
/// 안쪽은 반투명, 테두리는 진한 링이라 바닥 위에서도 경계가 잘 보인다. 위험(Imminent)이면 링 하나가 1초마다 퍼지며 흐려진다
/// - 대상마다 사각형 1장 더, 매 프레임 크기·투명도만 바꾼다. 주의·Stale은 퍼지는 링이 없다.
/// 위험 정보는 띄엄띄엄 오므로, 그 사이에는 마지막 속도로 위치를 예측해서 움직이는 대상을 따라가게 한다.
///
/// 3D 모델 (C-34, 시연용): 원 위에 무엇인지 보이는 모델(자동차·사람·자전거 등)을 세운다. 원은 "어디·얼마나 위험", 모델은 "무엇".
///   - 라벨별 프리팹은 Inspector의 Models 목록에서 정한다. 크기는 실제 높이(m)에 맞춰 자동으로 맞춘다.
///   - 움직이면 가는 방향을, 멈춰 있으면 사용자 쪽을 본다.
///   - 볼라드는 프리팹이 없으면 코드로 만든 단순한 모양(기둥 + 둥근 머리 + 노란 띠)을 쓴다.
///   - 사람은 코드로 만든 마네킹(어른 비율, 얼굴 없음)을 쓴다. 받은 캐릭터 모델은 머리가 큰 비율이라 유치해 보였다.
///   - 모든 모델을 무광 회색 한 가지로 칠한다(테슬라 화면처럼). 위험 정도는 바닥 원 색·링이 보여 주므로 모델은 "무엇"만 보이면 된다.
///     머티리얼 하나를 같이 써서 조금 더 가볍다. Uniform Color를 끄면 모델 원래 색으로 (재생 전에 바꾼다).
///   - 성능: 그림자 끔, 콜라이더 뺌, 지운 모델은 숨겨 두었다가 다시 쓴다(풀), 동시에 최대 maxModels개.
///   - 폰에서 FPS가 떨어지면 Use Models를 끄면 예전(원 + 라벨)으로 바로 돌아간다.
/// </summary>
public class HazardFloorView : MonoBehaviour
{
    [SerializeField] private HazardPresenter presenter; // 비우면 씬에서 찾는다
    [SerializeField] private Material markerMaterial; // 반투명 머티리얼 (HallwayMat)
    [SerializeField] private TMP_FontAsset font; // 한글 폰트 (AppleGothic SDF 1)
    [SerializeField] private float eyeHeight = 1.5f; // GeoAnchorController가 없을 때만 쓴다. 있으면 실제 폰 높이(CurrentEyeHeight, #181)를 따른다
    [SerializeField] private float labelHeight = 2.0f; // 라벨을 바닥에서 얼마나 위에 띄울지 (m)
    [SerializeField] private float labelFontSize = 4f; // 3D 글자 크기 (대략 0.1m 단위)
    [SerializeField] private float discSizeMultiplier = 1.6f; // 실제 대상 크기보다 원을 이만큼 크게 (작으면 화면에서 잘 안 보임)

    [System.Serializable]
    public class LabelModel
    {
        public string label = "car"; // 탐지 라벨 (car, person, bicycle ... 소문자)
        public GameObject prefab; // 3D 모델 프리팹 (저폴리곤)
        public float height = 1.5f; // 실제 높이(m). 모델 크기를 여기에 맞춘다
        public float yawOffset = 0f; // 모델 앞쪽이 +Z가 아니면 이만큼 돌려 맞춘다 (도)
    }

    [Header("3D 모델 (C-34) - 폰에서 FPS가 떨어지면 Use Models를 끈다")]
    [SerializeField] private bool useModels = true;
    [SerializeField] private bool codeBuiltModels = true; // A-27: 사람·차·트럭·자전거·킥보드·볼라드를 코드로 만든 모델(HazardModelFactory)로. 끄면 아래 목록·마네킹을 쓴다
    [SerializeField] private List<LabelModel> models = new List<LabelModel>();
    [SerializeField, Min(0)] private int maxModels = 6; // 동시에 세우는 모델 수 상한 (넘으면 원과 라벨만)
    [SerializeField] private bool builtInBollard = true; // 볼라드 프리팹이 없으면 코드로 만든 단순한 모양을 쓴다
    [SerializeField] private bool mannequinForPerson = true; // 사람은 목록의 모델 대신 코드로 만든 마네킹을 쓴다
    [SerializeField] private bool uniformColor = true; // 모든 모델을 한 가지 무광 색으로 (재생 전에 바꾼다)
    [SerializeField] private Color modelColor = new Color(0.80f, 0.82f, 0.85f); // 밝은 회색
    [SerializeField] private Material modelMaterial; // 모델·마네킹·볼라드 머티리얼 원본 (URP Lit 에셋 HazardModelMat). 비우면 폰에서 분홍색 (C-35)

    // C-37: 차 3대가 8대로 보이던 문제(찬빈 11/21 필로티 주차장). 가까운 차는 상자가 잘려 바닥 지점이 튀고 옆 차 관측이
    // 엉뚱한 트랙에 붙어서, 같은 차가 새 트랙으로 계속 생기고 놓친 옛 트랙 모형도 남았다. 추적은 B가 시연 뒤에 고치고,
    // 화면에서는 아래 셋으로 줄인다. 판정·음성은 그대로다 (모형은 그리기만 한다).
    [Header("차 모형 겹침 줄이기 (C-37)")]
    [SerializeField] private bool hideModelWhenNotSeen = true; // 놓친(Lost·Predicted·Stale) 트랙은 모형만 숨긴다. 원·라벨은 남긴다
    [SerializeField] private float notSeenHideSeconds = 0.5f; // 이만큼 계속 못 보면 숨긴다 (한 번 놓친 것으로 깜빡이지 않게)
    // 모형의 가까운 면이 추적 지점(대상에서 나와 가장 가까운 바닥)에 오게 민다 (C-37 ②).
    // 11/22 기본 끔: 미는 방향·거리를 매 프레임 지금 내 위치로 다시 재서, 내가 걸을 때마다 서 있는 차 모형이
    // 차 폭(0.9m)~길이 절반(2.3m) 사이로 왔다 갔다 했다(성운 11/22 걷기). 끄면 모형 가운데가 추적 지점에 그대로 선다.
    [SerializeField] private bool modelFrontAtTrackPoint = false;
    // 11/22: 모형 전체 크기 배율. 실제 크기(차 4.6m, 사람 1.7m)로 그리면 1인칭 화면에서 너무 커서 화면을 덮었다(성운 11/22).
    [SerializeField] private float modelSizeScale = 0.75f;
    // 11/22 기본 끔: 4m 안에서 차 모형을 통째로 숨기니 "가까운 차가 아예 안 보인다"(성운 11/22 밤 걷기). 대신 아래 페이드로 점점 투명하게.
    [SerializeField] private bool hideNearVehicleModels = false; // 켜면 예전처럼 자동차·트럭·버스가 가까우면 모형을 숨기고 원·라벨만
    [SerializeField] private float nearVehicleHideDistance = 4f; // 이 안으로 들어오면 숨긴다 (m, 수평)
    [SerializeField] private float nearVehicleShowDistance = 4.3f; // 이 밖으로 나가야 다시 보인다 (경계에서 깜빡이지 않게)
    // 11/22: 가까운 차는 거리에 따라 점점 투명하게. 화면을 다 가리지 않으면서도 차가 있다는 것은 계속 보인다.
    [SerializeField] private bool fadeNearVehicleModels = true;
    [SerializeField] private float nearVehicleFadeStart = 6f;   // 이보다 멀면 그대로 (m, 수평)
    [SerializeField] private float nearVehicleFadeEnd = 2.5f;   // 이보다 가까우면 가장 투명 (m, 수평)
    [SerializeField, Range(0f, 1f)] private float nearVehicleMinAlpha = 0.35f; // 가장 투명할 때 불투명도

    // A-31 (11/21 성운): 원·모형·라벨이 처음 뜰 때 한 프레임에 "뾱" 나타나고, 사라질 때도 "휙" 없어져서 어색했다.
    // 나타날 때는 투명(0%)에서 점점 진해지고, 사라질 때는 거꾸로 점점 투명해진 뒤 지운다. 놓쳤다가 다시 보이거나 숨기는 모형(C-37)도 같다.
    // 원·라벨·횡단보도는 원래 반투명 재질이라 색의 알파만 바꾼다. 모형은 불투명 재질이라, 투명해지는 동안만
    // 투명 재질(Resources/Materials/HazardModelFadeMat)로 바꿔 끼우고 다 나타나면 원래 재질로 돌려놓는다(평소 그리기 비용 그대로).
    [Header("나타나고 사라질 때 (A-31)")]
    [SerializeField, Min(0f)] private float appearSeconds = 0.35f; // 0이면 예전처럼 바로 나타나고 바로 사라진다

    // 진하게(불투명도 85~90%) 칠한다. 연하면 바닥·복도 색에 묻혀 저시력 사용자가 알아보기 어렵다.
    // A-26: 검정·회색 화면에 맞춘 색 (UiTheme). 어두운 바닥 위라 조금 밝은 빨강·주황을 쓴다.
    private static readonly Color ImminentColor = UiTheme.WithAlpha(UiTheme.Danger, 0.9f); // #EF4444
    private static readonly Color CautionColor = UiTheme.WithAlpha(UiTheme.Caution, 0.85f); // #F59E0B
    private static readonly Color StaleColor = UiTheme.WithAlpha(UiTheme.Stale, 0.6f);

    private const int DiscRenderQueue = 3100; // 반투명 복도 판(3000)보다 나중에 그려서, 복도 색이 원 위에 덮이지 않게
    private const float MaxExtrapolationSeconds = 0.5f; // 다음 위험 정보가 올 때까지 이 시간까지만 앞으로 예측한다
    private const float FollowSharpness = 15f; // 클수록 목표 위치를 빨리 따라간다 (튀는 움직임만 살짝 부드럽게)
    private const float PulseSeconds = 1f; // 위험 링이 한 번 퍼지는 시간
    private const float PulseMaxScale = 1.7f; // 위험 링이 원 지름의 몇 배까지 퍼지는지
    private const int TextureSize = 128;
    private const string BuiltInBollardKey = "builtin_bollard";
    private const float BuiltInBollardHeight = 0.95f;
    private const string BuiltInPersonKey = "builtin_person";
    private const float MannequinHeight = 1.7f;

    // 코드로 한 번 만든 원 텍스처 (모든 원이 같이 쓴다)
    private static Texture2D discTexture, ringTexture;

    private class Marker
    {
        public GameObject disc;
        public Material discMaterial; // 복제한 머티리얼 (색을 바꿀 때·지울 때 직접 쓴다)
        public GameObject pulse; // 위험일 때만 켜지는 퍼지는 링
        public Material pulseMaterial;
        public float pulseStart;
        public GameObject model; // 3D 모델 (없으면 null)
        public object modelKey; // 풀에 돌려줄 때 쓰는 키 (프리팹, BuiltInBollardKey, BuiltInPersonKey)
        public float modelHeight;
        public bool modelTried; // 모델을 한 번 붙여 봤는지 (상한에 걸리면 다시 시도하지 않는다)
        public HazardPersonPose pose; // 코드로 만든 사람 모델이면 걷는 자세 (아니면 null)
        public Vector3 labelAnchor; // 라벨 아래 끝이 놓일 자리 (모델 머리 위)
        public HazardHeading heading; // 모델이 보는 방향 (모델을 붙일 때 만든다)
        public Vector4 footprint; // C-37: 모델 바닥 크기 (x·y = 바닥 가운데의 로컬 x·z, z·w = 반폭·반길이)
        public float notSeenSince = -1f; // C-37: Observed가 아니게 된 시각 (보이는 중이면 -1)
        public bool nearHidden; // C-37: 가까운 차라 모형을 숨긴 상태
        public float appearStart; // A-31: 원·라벨이 처음 뜬 시각
        public float modelAppearStart; // A-31: 모형이 붙거나 다시 보이기 시작한 시각
        public float leaveStart = -1f; // A-31: 대상이 사라져 투명해지기 시작한 시각 (아니면 -1)
        public float modelLeaveStart = -1f; // A-31: 모형만 숨기려고 투명해지기 시작한 시각 (아니면 -1)
        public float modelAlpha = 1f; // A-31: 지금 모형 불투명도
        public Color baseColor; // A-31: 원의 원래 색 (알파를 곱하기 전)
        public float baseDiameter;
        public TextMeshPro label;
        public string lastText;
        public Color lastColor;

        // 위험 정보는 띄엄띄엄(0.2~0.5초마다) 오므로, 그 사이에는 마지막 속도로 위치를 예측해 움직인다
        public double lastEmitted = -1;
        public Vector3 lastEventGround;
        public float lastEventTime;
        public Vector3 velocity;
        public Vector3 shownGround;
        public bool hasShown;
    }

    private readonly Dictionary<int, Marker> markers = new Dictionary<int, Marker>();
    private readonly HashSet<int> seen = new HashSet<int>();
    private readonly List<int> toRemove = new List<int>();
    private readonly Dictionary<object, Stack<GameObject>> modelPool = new Dictionary<object, Stack<GameObject>>();
    private readonly Dictionary<object, Vector4> modelFootprints = new Dictionary<object, Vector4>(); // C-37: 모델 종류별 바닥 크기 (한 번만 잰다)

    // A-31: 모형을 투명하게 할 때 잠깐 바꿔 끼우는 재질. 불투명 재질마다 같은 색의 투명 재질을 하나씩 만들어 둔다.
    private const string FadeTemplatePath = "Materials/HazardModelFadeMat";
    private Material fadeTemplate;
    private bool fadeTemplateTried;
    private readonly Dictionary<Material, Material> fadeVariants = new Dictionary<Material, Material>();
    private class ModelFade
    {
        public Renderer[] renderers;
        public Material[][] opaque; // 원래 재질 (렌더러마다)
        public bool faded;
    }
    private readonly Dictionary<GameObject, ModelFade> modelFades = new Dictionary<GameObject, ModelFade>();
    private MaterialPropertyBlock fadeBlock;
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private Material uniformMaterial; // 모든 모델이 같이 쓰는 단색 머티리얼 (처음 필요할 때 만든다)
    private readonly Dictionary<Color, Material> partMaterials = new Dictionary<Color, Material>(); // 기본 도형 부품 색별 머티리얼

    private DevModeToggle devModeToggle;
    private GeoAnchorController geoAnchor;
    private bool searched;
    private bool? lastShowCylinders;
    private int groundMask; // 지형만 맞도록, 원기둥 전용 레이어(SpawnedHazards)는 뺀다

    void Update()
    {
        if (!searched)
        {
            if (presenter == null) presenter = FindAnyObjectByType<HazardPresenter>();
            devModeToggle = FindAnyObjectByType<DevModeToggle>();
            geoAnchor = FindAnyObjectByType<GeoAnchorController>();
            groundMask = Physics.DefaultRaycastLayers;
            int hazardLayer = LayerMask.NameToLayer("SpawnedHazards");
            if (hazardLayer >= 0) groundMask &= ~(1 << hazardLayer);
            searched = true;
        }

        // 원기둥은 개발자 모드에서만 (씬에 DevModeToggle이 없으면 항상 보임).
        // 3D 모델을 쓰는 동안에는 원기둥이 모델과 겹쳐 보이므로 숨긴다 (C-34). Use Models를 끄면 다시 보인다.
        bool dev = devModeToggle == null || DevModeToggle.IsOn;
        bool showCylinders = dev && !ModelsOn;
        if (lastShowCylinders != showCylinders)
        {
            HazardView.SetVisualsVisible(showCylinders);
            lastShowCylinders = showCylinders;
        }

        if (presenter == null) return;

        Transform origin = ResolveOrigin();
        seen.Clear();
        foreach (var e in presenter.ActiveHazards)
        {
            Vector3? ground = GetGroundPosition(e, origin);
            if (!ground.HasValue) continue; // 위치를 모르면 그리지 않는다 (임의 위치를 만들지 않음)

            seen.Add(e.TrackId);
            if (!markers.TryGetValue(e.TrackId, out Marker marker))
            {
                marker = CreateMarker(e);
                markers[e.TrackId] = marker;
            }
            else if (marker.leaveStart >= 0f) CancelLeave(marker); // A-31: 줄어들던 중 다시 오면 지금 크기에서 다시 커진다
            UpdateMarker(marker, e, ground.Value, origin);
        }

        // 사라진 대상의 원 지우기. A-31: 바로 지우지 않고 appearSeconds 동안 줄어든 뒤 지운다
        toRemove.Clear();
        foreach (var kv in markers)
        {
            if (seen.Contains(kv.Key)) continue;
            if (kv.Value.leaveStart < 0f) kv.Value.leaveStart = Time.time;
            if (ShrinkLeaving(kv.Value)) toRemove.Add(kv.Key);
        }
        foreach (var id in toRemove) DestroyMarker(id);

        UpdateCrosswalks(origin);
    }

    void OnEnable()
    {
        UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    void OnDisable()
    {
        UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        toRemove.Clear();
        toRemove.AddRange(markers.Keys);
        foreach (var id in toRemove) DestroyMarker(id);
        toRemove.Clear();
        toRemove.AddRange(crosswalkMarks.Keys);
        foreach (var id in toRemove) DestroyCrosswalk(id);
    }

    // A-27: 라벨이 화면에서 늘 비슷한 크기로 보이게, 카메라마다 그리기 직전에 거리에 비례해 키우고 줄인다.
    // 1인칭(가까움)과 3인칭 지도(약 20m 위)가 같은 라벨을 그려서 카메라마다 따로 맞춘다. 라벨이 몇 개뿐이라 비용은 거의 없다.
    private const float LabelReferenceDistance = 10f; // 이 거리에서 크기 1 (세로 화각 60도 화면 높이의 약 4%)
    private const float LabelMinScale = 0.2f;
    private const float LabelMaxScale = 4f;

    private void OnBeginCamera(UnityEngine.Rendering.ScriptableRenderContext context, Camera cam)
    {
        if (cam == null || (markers.Count == 0 && crosswalkMarks.Count == 0)) return;
        Transform ct = cam.transform;
        Vector3 camPos = ct.position;
        Quaternion camRot = ct.rotation;
        foreach (var marker in markers.Values) FitLabel(marker.label, marker.labelAnchor, camPos, camRot);
        foreach (var mark in crosswalkMarks.Values) FitLabel(mark.label, mark.labelAnchor, camPos, camRot);
    }

    private void FitLabel(TextMeshPro label, Vector3 anchor, Vector3 camPos, Quaternion camRot)
    {
        if (label == null) return;
        Transform lt = label.transform;
        float s = LabelScaleFor(Vector3.Distance(camPos, anchor));
        lt.localScale = new Vector3(s, s, s);
        lt.rotation = camRot; // 카메라와 같은 방향을 보면 글자가 화면에 똑바로 보인다
        lt.position = anchor + Vector3.up * (labelFontSize * 0.05f * s); // 커진 만큼 올려 모델과 겹치지 않게 (글자 높이의 절반)
    }

    // ---------- 카메라로 찾은 횡단보도 (A-28) ----------
    // 횡단보도는 위험이 아니라 안내라서(HazardPresenter.IsGuide) 위험 원·모델 대신 바닥에 횡단보도 모양을 그린다.
    // 걷는 방향 기준 가로로 놓인 흰 줄 5개(실제 횡단보도처럼 사다리 칸을 밟고 건너는 모양, 폭 3.2m·깊이 3.2m)
    // + 가까운 쪽 주황 선 + 앞을 가리키는 주황 꺾쇠 2개(내비 화살표처럼).
    // 줄무늬 가까운 끝이 탐지된 자리에 오게 놓는다. 텍스처 하나를 모든 횡단보도가 같이 쓴다(사각형 1장).
    // 안내가 GuideTimeoutSeconds 동안 새로 안 오면 지운다(지우는 이벤트가 안 와도 남지 않게).
    private const float CrosswalkWidth = 3.2f;
    private const float CrosswalkStripeDepth = 3.2f;
    private const float CrosswalkArrowDepth = 1.4f; // 줄무늬 앞 꺾쇠 자리
    private const int CrosswalkStripes = 5; // 앞쪽으로 줄·틈·줄… (줄 5 + 틈 4 = 9칸, 한 칸 약 36cm)
    private const float GuideTimeoutSeconds = 2.5f;
    private static Texture2D crosswalkTexture;

    private class CrosswalkMark
    {
        public GameObject quad;
        public Material material;
        public TextMeshPro label;
        public string lastText;
        public Vector3 labelAnchor;
        public double lastEmitted = -1;
        public float lastUpdate;
        public Vector3 shownGround;
        public bool hasShown;
        public float appearStart; // A-31
        public float leaveStart = -1f; // A-31
    }

    private readonly Dictionary<int, CrosswalkMark> crosswalkMarks = new Dictionary<int, CrosswalkMark>();
    private readonly HashSet<int> seenGuides = new HashSet<int>();

    private void UpdateCrosswalks(Transform origin)
    {
        seenGuides.Clear();
        foreach (var e in presenter.ActiveGuides)
        {
            if (!string.Equals(e.Label, DetectionLabels.Crosswalk, System.StringComparison.OrdinalIgnoreCase)) continue;
            Vector3? ground = GetGroundPosition(e, origin);
            if (!ground.HasValue || origin == null) continue;

            if (!crosswalkMarks.TryGetValue(e.TrackId, out CrosswalkMark mark))
            {
                mark = CreateCrosswalk(e);
                crosswalkMarks[e.TrackId] = mark;
            }
            if (e.EmittedAtSeconds != mark.lastEmitted)
            {
                mark.lastEmitted = e.EmittedAtSeconds;
                mark.lastUpdate = Time.time;
            }
            if (Time.time - mark.lastUpdate > GuideTimeoutSeconds) continue; // seen에 안 넣으면 아래에서 지운다
            seenGuides.Add(e.TrackId);
            if (mark.leaveStart >= 0f) // A-31: 줄어들던 중 다시 오면 지금 크기에서 다시 커진다
            {
                float now = Mathf.Min(AppearProgress(Time.time - mark.appearStart, appearSeconds), LeaveProgress(Time.time - mark.leaveStart, appearSeconds));
                mark.appearStart = Time.time - AppearElapsedFor(now, appearSeconds);
                mark.leaveStart = -1f;
            }

            Vector3 g = SnapToTerrain(ground.Value);
            mark.shownGround = mark.hasShown ? Vector3.Lerp(mark.shownGround, g, 1f - Mathf.Exp(-FollowSharpness * Time.deltaTime)) : g;
            mark.hasShown = true;

            Vector3 dir = mark.shownGround - origin.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f) { dir = origin.forward; dir.y = 0f; }
            if (dir.sqrMagnitude < 0.0001f) dir = Vector3.forward;
            dir.Normalize();

            float length = CrosswalkArrowDepth + CrosswalkStripeDepth;
            float appear = AppearProgress(Time.time - mark.appearStart, appearSeconds); // A-31
            Transform t = mark.quad.transform;
            t.position = mark.shownGround + dir * (length * 0.5f - CrosswalkArrowDepth) + Vector3.up * 0.04f;
            t.rotation = Quaternion.LookRotation(Vector3.down, dir); // 앞면이 위, 텍스처 세로(v)가 앞쪽
            t.localScale = new Vector3(CrosswalkWidth, length, 1f);
            SetCrosswalkAlpha(mark, appear);

            mark.labelAnchor = mark.shownGround + dir * (CrosswalkStripeDepth * 0.5f) + Vector3.up * 0.6f;
            mark.label.transform.position = mark.labelAnchor;
            string text = BuildLabelText(e);
            if (text != mark.lastText)
            {
                mark.label.text = text;
                mark.lastText = text;
            }
        }

        // A-31: 안 보이게 된 횡단보도도 점점 투명해진 뒤 지운다
        toRemove.Clear();
        foreach (var kv in crosswalkMarks)
        {
            if (seenGuides.Contains(kv.Key)) continue;
            CrosswalkMark mark = kv.Value;
            if (mark.leaveStart < 0f) mark.leaveStart = Time.time;
            float f = Mathf.Min(AppearProgress(Time.time - mark.appearStart, appearSeconds), LeaveProgress(Time.time - mark.leaveStart, appearSeconds));
            if (f <= 0f) { toRemove.Add(kv.Key); continue; }
            SetCrosswalkAlpha(mark, f);
        }
        foreach (var id in toRemove) DestroyCrosswalk(id);
    }

    // A-31: 횡단보도 그림(흰 줄무늬 텍스처 x 흰색)과 글자의 불투명도
    private static void SetCrosswalkAlpha(CrosswalkMark mark, float alpha)
    {
        Color c = mark.material.color;
        if (c.a != alpha) mark.material.color = new Color(c.r, c.g, c.b, alpha);
        if (mark.label.alpha != alpha) mark.label.alpha = alpha;
    }

    private CrosswalkMark CreateCrosswalk(HazardEvent e)
    {
        if (crosswalkTexture == null) crosswalkTexture = MakeCrosswalkTexture();
        var mark = new CrosswalkMark();
        mark.quad = CreateFlatQuad($"Crosswalk_{e.TrackId}", crosswalkTexture, DiscRenderQueue, out mark.material);
        mark.material.color = Color.white; // 색은 텍스처가 정한다 (흰 줄무늬 + 주황 꺾쇠)
        mark.label = CreateLabel($"CrosswalkLabel_{e.TrackId}");
        mark.appearStart = Time.time;
        return mark;
    }

    private void DestroyCrosswalk(int id)
    {
        if (!crosswalkMarks.TryGetValue(id, out CrosswalkMark mark)) return;
        if (mark.quad != null)
        {
            Destroy(mark.material);
            Destroy(mark.quad);
        }
        if (mark.label != null) Destroy(mark.label.gameObject);
        crosswalkMarks.Remove(id);
    }

    /// <summary>
    /// 횡단보도 텍스처의 한 점 (x: 가운데 0 기준 좌우 m, y: 가까운 끝 0 기준 앞쪽 m). 색·투명도를 돌려준다.
    /// 줄무늬는 y가 꺾쇠 자리(1.4m) 뒤부터, 꺾쇠는 그 앞에 두 개.
    /// </summary>
    public static Color CrosswalkPixel(float x, float y)
    {
        float width = CrosswalkWidth, start = CrosswalkArrowDepth, length = CrosswalkArrowDepth + CrosswalkStripeDepth;
        Color amber = UiTheme.Caution;

        // 줄무늬: 걷는 방향 기준 가로 줄. 깊이를 (줄 5 + 틈 4) = 9칸으로 나눠 짝수 칸이 줄. 좌우 끝 10cm와 먼 끝은 흐리게
        float stripeStart = start + 0.06f;
        if (y >= stripeStart && y <= length && Mathf.Abs(x) <= width * 0.5f)
        {
            float cell = (y - stripeStart) / ((length - stripeStart) / (CrosswalkStripes * 2 - 1));
            int index = Mathf.Min(Mathf.FloorToInt(cell), CrosswalkStripes * 2 - 2);
            if (index % 2 == 0)
            {
                float side = Mathf.Clamp01((width * 0.5f - Mathf.Abs(x)) / 0.1f);
                float fade = Mathf.Clamp01((length - y) / 0.6f + 0.35f);
                return new Color(1f, 1f, 1f, 0.72f * side * Mathf.Min(1f, fade));
            }
            return Color.clear;
        }

        // 줄무늬 앞 주황 선
        if (Mathf.Abs(y - start) < 0.03f && Mathf.Abs(x) <= width * 0.5f) return new Color(amber.r, amber.g, amber.b, 0.95f);

        // 꺾쇠 2개: 꼭짓점이 앞(+y)을 가리킨다
        for (int k = 0; k < 2; k++)
        {
            float apex = start - 0.3f - k * 0.55f;
            float d = Mathf.Min(DistanceToSegment(new Vector2(x, y), new Vector2(0f, apex), new Vector2(-0.55f, apex - 0.42f)),
                                DistanceToSegment(new Vector2(x, y), new Vector2(0f, apex), new Vector2(0.55f, apex - 0.42f)));
            float a = Mathf.Clamp01((0.07f - d) / 0.02f);
            if (a > 0f) return new Color(amber.r, amber.g, amber.b, a * (k == 0 ? 0.95f : 0.6f));
        }
        return Color.clear;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
        return Vector2.Distance(p, a + ab * t);
    }

    private static Texture2D MakeCrosswalkTexture()
    {
        const int w = 128, h = 184; // 3.2m × 4.6m, 한 칸 약 2.5cm
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, true)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            name = "CrosswalkGenerated",
        };
        float length = CrosswalkArrowDepth + CrosswalkStripeDepth;
        var pixels = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float mx = ((x + 0.5f) / w - 0.5f) * CrosswalkWidth;
                float my = (y + 0.5f) / h * length;
                pixels[y * w + x] = CrosswalkPixel(mx, my);
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(true, true);
        return tex;
    }

    /// <summary>
    /// A-31: 처음 나타날 때 진행도(0~1). 처음엔 빠르게 커지고 끝에서 천천히 멈춘다(ease-out cubic).
    /// duration이 0 이하이면 바로 1(예전처럼 한 번에 나타남).
    /// </summary>
    public static float AppearProgress(float elapsed, float duration)
    {
        if (duration <= 0f || elapsed >= duration) return 1f;
        if (elapsed <= 0f) return 0f;
        float u = 1f - elapsed / duration;
        return 1f - u * u * u;
    }

    /// <summary>A-31: 사라질 때 남은 크기(1 → 0). 처음엔 천천히, 끝에서 빠르게 줄어든다(나타날 때를 거꾸로). duration이 0 이하이면 바로 0.</summary>
    public static float LeaveProgress(float elapsed, float duration)
    {
        if (duration <= 0f || elapsed >= duration) return 0f;
        if (elapsed <= 0f) return 1f;
        return AppearProgress(duration - elapsed, duration);
    }

    /// <summary>A-31: AppearProgress가 progress가 되는 경과 시간. 줄어들던 것을 그 크기에서 다시 키울 때 쓴다.</summary>
    public static float AppearElapsedFor(float progress, float duration)
    {
        if (duration <= 0f) return 0f;
        float u = Mathf.Pow(1f - Mathf.Clamp01(progress), 1f / 3f);
        return (1f - u) * duration;
    }

    // A-31: 지금 원·라벨 크기(나타나는 중·사라지는 중 모두 반영)
    private float MarkerFade(Marker marker)
    {
        float f = AppearProgress(Time.time - marker.appearStart, appearSeconds);
        if (marker.leaveStart >= 0f) f = Mathf.Min(f, LeaveProgress(Time.time - marker.leaveStart, appearSeconds));
        return f;
    }

    // A-31: 사라지던 대상이 다시 왔다. 지금 진하기에서 이어서 진해지게 시작 시각을 되돌린다(모형도 같이).
    private void CancelLeave(Marker marker)
    {
        float now = MarkerFade(marker);
        marker.appearStart = Time.time - AppearElapsedFor(now, appearSeconds);
        marker.leaveStart = -1f;
        if (marker.model != null && marker.model.activeSelf && marker.modelLeaveStart < 0f)
            marker.modelAppearStart = Time.time - AppearElapsedFor(marker.modelAlpha, appearSeconds);
    }

    // A-31: 사라지는 대상을 한 프레임 더 투명하게 한다. 다 투명해졌으면 true(지워도 됨). 위치는 마지막 자리 그대로.
    private bool ShrinkLeaving(Marker marker)
    {
        float f = MarkerFade(marker);
        if (f <= 0f) return true;
        SetDiscAlpha(marker, f);
        marker.label.alpha = f;
        if (marker.pulse.activeSelf) marker.pulse.SetActive(false);
        if (marker.model != null && marker.model.activeSelf) SetModelAlpha(marker, Mathf.Min(marker.modelAlpha, f));
        return false;
    }

    // A-31: 원 색에 불투명도를 곱한다 (원래 색의 알파 0.6~0.9 x 나타난 정도)
    private static void SetDiscAlpha(Marker marker, float alpha)
    {
        Color shown = marker.baseColor;
        shown.a *= alpha;
        if (shown != marker.lastColor)
        {
            marker.discMaterial.color = shown;
            marker.lastColor = shown;
        }
    }

    // A-31: 모형 불투명도. 1이면 원래(불투명) 재질, 1보다 작으면 같은 색의 투명 재질로 바꿔 끼우고 렌더러마다 알파를 준다.
    private void SetModelAlpha(Marker marker, float alpha)
    {
        marker.modelAlpha = alpha;
        GameObject model = marker.model;
        if (model == null) return;
        if (!modelFades.TryGetValue(model, out ModelFade fade))
        {
            var renderers = model.GetComponentsInChildren<Renderer>(true);
            fade = new ModelFade { renderers = renderers, opaque = new Material[renderers.Length][] };
            for (int i = 0; i < renderers.Length; i++) fade.opaque[i] = renderers[i].sharedMaterials;
            modelFades[model] = fade;
        }

        if (alpha >= 1f)
        {
            if (!fade.faded) return;
            for (int i = 0; i < fade.renderers.Length; i++)
            {
                if (fade.renderers[i] == null) continue;
                fade.renderers[i].sharedMaterials = fade.opaque[i];
                for (int k = 0; k < fade.opaque[i].Length; k++) fade.renderers[i].SetPropertyBlock(null, k);
            }
            fade.faded = false;
            return;
        }

        if (!fadeTemplateTried)
        {
            fadeTemplateTried = true;
            fadeTemplate = Resources.Load<Material>(FadeTemplatePath);
            if (fadeTemplate == null) Debug.LogWarning($"[HazardFloorView] {FadeTemplatePath} 없음 - 모형은 투명해지지 않고 바로 나타나고 사라진다");
        }
        if (fadeTemplate == null) return;

        if (fadeBlock == null) fadeBlock = new MaterialPropertyBlock();
        for (int i = 0; i < fade.renderers.Length; i++)
        {
            Renderer r = fade.renderers[i];
            if (r == null) continue;
            Material[] opaque = fade.opaque[i];
            if (!fade.faded)
            {
                var mats = new Material[opaque.Length];
                for (int k = 0; k < opaque.Length; k++) mats[k] = GetFadeVariant(opaque[k]);
                r.sharedMaterials = mats;
            }
            for (int k = 0; k < opaque.Length; k++)
            {
                Color c = opaque[k] != null ? opaque[k].color : Color.white;
                c.a = alpha;
                fadeBlock.Clear();
                fadeBlock.SetColor(BaseColorId, c);
                r.SetPropertyBlock(fadeBlock, k);
            }
        }
        fade.faded = true;
    }

    // A-31: 불투명 재질과 같은 색의 투명 재질 (재질마다 한 번만 만든다)
    private Material GetFadeVariant(Material opaque)
    {
        if (opaque == null) return fadeTemplate;
        if (!fadeVariants.TryGetValue(opaque, out Material variant))
        {
            variant = new Material(fadeTemplate) { name = opaque.name + "_Fade" };
            variant.color = opaque.color;
            fadeVariants[opaque] = variant;
        }
        return variant;
    }

    /// <summary>카메라에서 거리(m)에 따른 라벨 크기 배율. 거리에 비례하고 위아래 한계가 있다.</summary>
    public static float LabelScaleFor(float distance)
    {
        return Mathf.Clamp(distance / LabelReferenceDistance, LabelMinScale, LabelMaxScale);
    }

    private Marker CreateMarker(HazardEvent e)
    {
        var marker = new Marker();

        EnsureTextures();
        marker.baseDiameter = GetDiameter(e.Label);

        marker.disc = CreateFlatQuad($"HazardFloor_{e.TrackId}", discTexture, DiscRenderQueue, out marker.discMaterial);

        marker.pulse = CreateFlatQuad($"HazardFloorPulse_{e.TrackId}", ringTexture, DiscRenderQueue + 1, out marker.pulseMaterial);
        marker.pulse.SetActive(false);

        marker.label = CreateLabel($"HazardFloorLabel_{e.TrackId}");
        marker.appearStart = Time.time;
        return marker;
    }

    // 떠 있는 3D 글자. 방향·크기는 카메라마다 그리기 직전에 맞춘다(OnBeginCamera). 예전 BillboardLabel은 Camera.main만 보고 크기는 고정이라
    // 1인칭에서 가까이 오면 글자가 화면 밖까지 커졌다 (A-27)
    private TextMeshPro CreateLabel(string name)
    {
        var labelObj = new GameObject(name);
        var label = labelObj.AddComponent<TextMeshPro>();
        if (font != null) label.font = font;
        label.fontSize = labelFontSize;
        label.alignment = TextAlignmentOptions.Center;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.fontStyle = FontStyles.Bold;
        label.color = Color.white;
        label.outlineWidth = 0.25f; // 밝은 하늘·바닥 위에서도 읽히게 검정 테두리
        label.outlineColor = Color.black;
        return label;
    }

    private void UpdateMarker(Marker marker, HazardEvent e, Vector3 eventGround, Transform origin)
    {
        // C-37: 지금 보이는지. 놓친 트랙(Lost·Predicted·Stale)의 모형을 숨길 때 쓴다
        if (e.Evidence == HazardEvidence.Observed) marker.notSeenSince = -1f;
        else if (marker.notSeenSince < 0f) marker.notSeenSince = Time.time;

        Vector3 ground = SnapToTerrain(PredictGround(marker, e, eventGround));
        marker.shownGround = marker.hasShown
            ? Vector3.Lerp(marker.shownGround, ground, 1f - Mathf.Exp(-FollowSharpness * Time.deltaTime))
            : ground;
        marker.hasShown = true;

        float diameter = marker.baseDiameter * discSizeMultiplier; // 매 프레임 적용 - 재생 중에 Inspector에서 바꿔 보며 맞출 수 있게
        float appear = AppearProgress(Time.time - marker.appearStart, appearSeconds); // A-31: 원·글자는 투명에서 점점 진해진다
        marker.disc.transform.localScale = new Vector3(diameter, diameter, 1f); // 눕힌 사각형이라 x·y가 바닥의 가로·세로
        if (marker.label.alpha != appear) marker.label.alpha = appear;
        marker.disc.transform.position = marker.shownGround + Vector3.up * 0.05f; // 지면에 묻히거나 깜빡이지 않게 살짝 띄운다
        UpdateModel(marker, origin, e.Label, e.IsStatic);
        bool modelShown = marker.model != null && marker.model.activeSelf;
        float labelY = modelShown ? Mathf.Max(labelHeight, marker.modelHeight + 0.4f) : labelHeight; // 모델 머리 위로 (숨긴 모델은 빼고)
        marker.labelAnchor = marker.shownGround + Vector3.up * labelY; // 글자 아래 끝 자리. 카메라마다 크기에 맞춰 올린다(OnBeginCamera)
        marker.label.transform.position = marker.labelAnchor;

        Color color = e.Evidence == HazardEvidence.Stale ? StaleColor
                    : e.Level == HazardLevel.Imminent ? ImminentColor
                    : CautionColor;
        marker.baseColor = color;
        SetDiscAlpha(marker, appear); // A-31

        UpdatePulse(marker, e, diameter, color);

        string text = BuildLabelText(e);
        if (text != marker.lastText)
        {
            marker.label.text = text;
            marker.lastText = text;
        }
    }

    private void DestroyMarker(int id)
    {
        if (!markers.TryGetValue(id, out Marker marker)) return;
        if (marker.disc != null)
        {
            Destroy(marker.discMaterial); // 복제한 머티리얼도 같이 정리
            Destroy(marker.disc);
        }
        if (marker.pulse != null)
        {
            Destroy(marker.pulseMaterial);
            Destroy(marker.pulse);
        }
        if (marker.label != null) Destroy(marker.label.gameObject);
        ReleaseModel(marker);
        markers.Remove(id);
    }

    // ---------- 3D 모델 (C-34) ----------

    // 3D 모델을 쓰는지. Use Models가 켜져 있고 시각장애인 모드가 아닐 때만 (C-39).
    // 시각장애인 모드는 화면을 못 보는 사용자용이라 모형 없이 바닥 원·라벨만 둔다 (그리기도 가벼워진다).
    private bool ModelsOn => useModels && !UserModes.BlindMode;

    // 모델을 원 위에 세우고 방향을 맞춘다. Use Models를 끄거나 시각장애인 모드면 바로 치운다.
    private void UpdateModel(Marker marker, Transform origin, string label, bool reportedStatic)
    {
        if (!ModelsOn)
        {
            ReleaseModel(marker);
            marker.modelTried = false; // 다시 켜면 붙인다
            return;
        }
        if (marker.model == null && !marker.modelTried)
        {
            marker.modelTried = true;
            if (HasModelSlot(CountModels(), maxModels)) TakeModel(marker, label);
        }
        if (marker.model == null) return;

        Transform t = marker.model.transform;
        t.position = marker.shownGround;

        // 방향 (A-28): 처음 방향은 InitialYaw(#237, C-38) - 모두 사용자 쪽. 11/21부터 탈것도 고정물처럼 다시는 안 돈다(IsFixedLabel).
        // 서 있는 차가 사용자를 보고 달려오는 것처럼 보이지 않게 한다. 그 뒤로는 HazardHeading이 정한다
        // (고정 물체는 안 돈다, 움직이는 것은 확실히 움직일 때만 천천히, 처음 움직일 때는 가는 방향으로 바로).
        if (marker.heading == null)
        {
            float? toUser = origin != null ? HazardHeading.YawOf(origin.position - marker.shownGround) : null;
            float startYaw = toUser.HasValue ? HazardHeading.InitialYaw(label, toUser.Value) : t.eulerAngles.y;
            marker.heading = new HazardHeading(startYaw, HazardHeading.IsFixedLabel(label));
        }
        float yaw = marker.heading.Step(marker.velocity, Time.deltaTime, reportedStatic);
        t.rotation = Quaternion.Euler(0f, yaw, 0f);

        // C-37 ②: 추적 지점은 대상에서 나와 가장 가까운 바닥이다. 모형 원점(바닥 가운데)을 거기 두면 4.6m 차가 내 쪽으로
        // 2.3m 튀어나와 발밑까지 덮는다. 모형이 보는 방향에 맞춰 깊이를 재서, 가까운 면이 추적 지점에 오게 내 반대쪽으로 민다.
        if (modelFrontAtTrackPoint && origin != null)
            t.position = marker.shownGround + FrontOffset(marker.footprint, t.rotation, origin.position, marker.shownGround);

        // 코드로 만든 사람은 움직이는 빠르기에 맞춰 걷는다 (A-27). 평균 낸 빠르기라 흔들려도 걸었다 섰다 하지 않는다
        if (marker.pose != null) marker.pose.Step(marker.heading.DisplaySpeed, Time.deltaTime);

        // C-37 ①③: 놓친 트랙과 가까운 차는 모형만 숨긴다. 붙여 둔 채 숨겨서 다시 보일 때 방향·자세가 이어진다
        bool visible = !HiddenAsNotSeen(marker) && !HiddenAsNearVehicle(marker, label, origin);

        // A-31: 모형은 투명에서 점점 진해지고, 숨길 때는 점점 투명해진 뒤 끈다.
        float alpha;
        if (visible)
        {
            if (!marker.model.activeSelf)
            {
                marker.model.SetActive(true);
                marker.modelAppearStart = Time.time; // 다시 보일 때도 스르륵
            }
            else if (marker.modelLeaveStart >= 0f) // 투명해지던 중 다시 보이면 지금 진하기에서 이어서 진해진다
            {
                marker.modelAppearStart = Time.time - AppearElapsedFor(marker.modelAlpha, appearSeconds);
            }
            marker.modelLeaveStart = -1f;
            alpha = AppearProgress(Time.time - marker.modelAppearStart, appearSeconds);
            // 11/22: 가까운 차는 거리에 따라 점점 투명하게 (숨기지 않는다)
            if (fadeNearVehicleModels && origin != null && IsLargeVehicle(label))
            {
                Vector3 offset = marker.shownGround - origin.position;
                offset.y = 0f;
                alpha *= NearVehicleAlpha(offset.magnitude, nearVehicleFadeStart, nearVehicleFadeEnd, nearVehicleMinAlpha);
            }
        }
        else
        {
            if (!marker.model.activeSelf) return;
            if (marker.modelLeaveStart < 0f) marker.modelLeaveStart = Time.time;
            alpha = Mathf.Min(AppearProgress(Time.time - marker.modelAppearStart, appearSeconds),
                              LeaveProgress(Time.time - marker.modelLeaveStart, appearSeconds));
            if (alpha <= 0f)
            {
                SetModelAlpha(marker, 1f); // 원래 재질로 돌려놓고 끈다 (다시 보일 때 처음부터 진해진다)
                marker.modelAlpha = 0f;
                marker.model.SetActive(false);
                marker.modelLeaveStart = -1f;
                return;
            }
        }
        if (alpha != marker.modelAlpha || (alpha < 1f)) SetModelAlpha(marker, alpha);
    }

    // C-37 ①: 놓친(Lost·Predicted·Stale) 상태가 notSeenHideSeconds 넘게 이어지면 숨긴다.
    // 같은 차가 새 트랙으로 다시 생길 때 옛 트랙 모형이 남아 차가 두세 대로 보이던 것을 줄인다. 원·라벨은 남아 위치는 계속 보인다.
    private bool HiddenAsNotSeen(Marker marker)
    {
        return hideModelWhenNotSeen && marker.notSeenSince >= 0f && Time.time - marker.notSeenSince > notSeenHideSeconds;
    }

    // C-37 ③: 자동차·트럭·버스가 가까우면 모형이 화면을 다 가리고 정면으로 달려오는 것처럼 보여서 원·라벨만 둔다.
    // 숨기는 거리와 다시 보이는 거리를 달리 해서 경계에서 깜빡이지 않게 한다. 사람·자전거·볼라드는 작아서 그대로 둔다.
    private bool HiddenAsNearVehicle(Marker marker, string label, Transform origin)
    {
        if (!hideNearVehicleModels || origin == null || !IsLargeVehicle(label))
        {
            marker.nearHidden = false;
            return false;
        }
        Vector3 offset = marker.shownGround - origin.position;
        offset.y = 0f;
        float distance = offset.magnitude;
        if (marker.nearHidden) { if (distance > nearVehicleShowDistance) marker.nearHidden = false; }
        else if (distance < nearVehicleHideDistance) marker.nearHidden = true;
        return marker.nearHidden;
    }

    /// <summary>
    /// 11/22: 가까운 차 모형의 불투명도. fadeStart보다 멀면 1, fadeEnd보다 가까우면 minAlpha, 그 사이는 거리에 비례해 줄어든다.
    /// 다가가면 차가 화면을 다 가리지 않게 서서히 비치되, 4m 안에서 통째로 사라지지 않게 한다.
    /// </summary>
    public static float NearVehicleAlpha(float distance, float fadeStart, float fadeEnd, float minAlpha)
    {
        if (fadeStart <= fadeEnd) return distance <= fadeEnd ? minAlpha : 1f;
        float t = Mathf.InverseLerp(fadeEnd, fadeStart, distance);
        return Mathf.Lerp(minAlpha, 1f, t);
    }

    private static bool IsLargeVehicle(string label)
    {
        return string.Equals(label, DetectionLabels.Car, System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(label, DetectionLabels.Truck, System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(label, DetectionLabels.Bus, System.StringComparison.OrdinalIgnoreCase);
    }

    // C-37 ②: 모형 원점을 추적 지점에서 얼마나 밀지. 사용자 → 추적 지점 방향으로 모형 바닥 상자의 깊이(보는 방향에 따라 다름)만큼.
    // 원점 P에서 그 방향으로 본 모형의 가까운 면 = P + 가운데 - 반깊이 이므로, 그 면이 추적 지점에 오려면 P = 지점 + (반깊이 - 가운데).
    private static Vector3 FrontOffset(Vector4 footprint, Quaternion rotation, Vector3 userPosition, Vector3 trackPoint)
    {
        Vector3 dir = trackPoint - userPosition;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f || (footprint.z <= 0f && footprint.w <= 0f)) return Vector3.zero;
        dir.Normalize();
        float halfDepth = Mathf.Abs(Vector3.Dot(dir, rotation * Vector3.right)) * footprint.z
                        + Mathf.Abs(Vector3.Dot(dir, rotation * Vector3.forward)) * footprint.w;
        float centerAlong = Vector3.Dot(rotation * new Vector3(footprint.x, 0f, footprint.y), dir);
        return dir * (halfDepth - centerAlong);
    }

    // C-37 ②: 모델 바닥 상자를 pivot 기준으로 한 번 잰다 (모델 종류마다 캐시). 렌더러의 로컬 범위 8개 꼭짓점을 pivot 공간으로 옮겨 x·z 범위를 본다.
    private Vector4 GetFootprint(object key, GameObject model)
    {
        if (modelFootprints.TryGetValue(key, out Vector4 cached)) return cached;
        Matrix4x4 toPivot = model.transform.worldToLocalMatrix;
        bool any = false;
        float minX = 0f, maxX = 0f, minZ = 0f, maxZ = 0f;
        foreach (var r in model.GetComponentsInChildren<Renderer>(true))
        {
            Bounds lb = r.localBounds;
            Matrix4x4 m = toPivot * r.localToWorldMatrix;
            for (int i = 0; i < 8; i++)
            {
                var corner = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                Vector3 p = m.MultiplyPoint3x4(corner);
                if (!any) { minX = maxX = p.x; minZ = maxZ = p.z; any = true; }
                else
                {
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                    minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
                }
            }
        }
        var footprint = any ? new Vector4((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f, (maxX - minX) * 0.5f, (maxZ - minZ) * 0.5f) : Vector4.zero;
        modelFootprints[key] = footprint;
        return footprint;
    }

    // 라벨에 맞는 모델을 풀에서 꺼내거나 새로 만든다. 맞는 모델이 없으면 원과 라벨만 쓴다.
    private void TakeModel(Marker marker, string label)
    {
        object key = null;
        LabelModel entry = null;
        bool factory = codeBuiltModels && HazardModelFactory.Supports(label);
        if (factory)
        {
            key = "factory_" + label.ToLowerInvariant();
        }
        else if (mannequinForPerson && string.Equals(label, DetectionLabels.Person, System.StringComparison.OrdinalIgnoreCase))
        {
            key = BuiltInPersonKey;
        }
        else
        {
            foreach (var m in models)
            {
                if (m != null && m.prefab != null && string.Equals(m.label, label, System.StringComparison.OrdinalIgnoreCase)) { entry = m; break; }
            }
            if (entry != null) key = entry.prefab;
            else if (builtInBollard && string.Equals(label, DetectionLabels.Bollard, System.StringComparison.OrdinalIgnoreCase)) key = BuiltInBollardKey;
        }
        if (key == null) return;
        bool isPerson = ReferenceEquals(key, BuiltInPersonKey);

        GameObject model = null;
        if (modelPool.TryGetValue(key, out Stack<GameObject> pool))
        {
            while (pool.Count > 0 && model == null) model = pool.Pop(); // 지워진 것은 건너뛴다
        }
        if (model == null)
        {
            if (factory)
            {
                model = HazardModelFactory.Create(label, GetUniformMaterial(), GetDarkPartMaterial());
            }
            else
            {
                model = entry != null ? CreateModel(entry) : isPerson ? CreateMannequin() : CreateBuiltInBollard();
                if (uniformColor) ApplyUniformMaterial(model);
            }
        }

        // 처음 보일 때는 사용자 쪽을 보게 (이전 위치·방향이 남아 있지 않게)
        model.transform.position = marker.shownGround;
        model.transform.localScale = Vector3.one * modelSizeScale; // 11/22: 전체 크기 줄이기 (풀에서 꺼낸 것도 매번 맞춘다)
        model.SetActive(true);
        marker.model = model;
        marker.modelKey = key;
        marker.footprint = GetFootprint(key, model); // C-37 ②
        marker.nearHidden = false;
        marker.modelAppearStart = Time.time; // A-31
        marker.modelAlpha = 0f; // 첫 프레임에 불투명하게 번쩍 보이지 않게 (같은 프레임에 UpdateModel이 투명하게 시작한다)
        marker.pose = model.GetComponent<HazardPersonPose>();
        marker.modelHeight = (factory ? HazardModelFactory.HeightOf(label)
                           : entry != null ? entry.height : isPerson ? MannequinHeight : BuiltInBollardHeight) * modelSizeScale; // 라벨이 줄어든 머리 위에 오게
    }

    // 11/23: 지금 모형이 붙어 있는 마커 수. 예전에는 따로 센 수(activeModels)를 썼는데, 11/22 정리(07d5730)에서 빼는 줄이
    // 윗줄 주석 끝에 붙어 지워졌다. 그래서 모형을 6개 만든 뒤로는 새 위험에 모형 없이 원만 떴다(11/23 Buddy3 걷기 "중반부터 모형이 안 보임").
    // 따로 세지 않고 마커에서 바로 세면 어긋날 일이 없다. 마커는 많아야 수십 개다.
    private int CountModels()
    {
        int n = 0;
        foreach (var m in markers.Values) if (m.model != null) n++;
        return n;
    }

    /// <summary>모형을 하나 더 세울 수 있는지. 지금 세운 수가 상한보다 적을 때만.</summary>
    public static bool HasModelSlot(int modelsNow, int maxModels) => modelsNow < maxModels;

    private void ReleaseModel(Marker marker)
    {
        if (marker.model == null) return;
        marker.model.SetActive(false);
        SetModelAlpha(marker, 1f); // A-31: 투명하던 중에 돌려줘도 다음에는 원래(불투명) 재질로 시작하게
        marker.modelLeaveStart = -1f;
        if (!modelPool.TryGetValue(marker.modelKey, out Stack<GameObject> pool))
        {
            pool = new Stack<GameObject>();
            modelPool[marker.modelKey] = pool;
        }
        pool.Push(marker.model);
        marker.model = null;
        marker.modelKey = null;
        marker.pose = null;
        marker.heading = null; // 다시 붙일 때 사용자 쪽부터 새로 시작
    }

    // 프리팹을 바닥 기준점(pivot) 아래에 놓는다. 모델 바닥 가운데가 pivot에 오고, 높이가 entry.height가 되게 크기를 맞춘다.
    private GameObject CreateModel(LabelModel entry)
    {
        var pivot = new GameObject($"HazardModel_{entry.label}");
        GameObject body = Instantiate(entry.prefab, pivot.transform, false);
        body.transform.localPosition = Vector3.zero;
        body.transform.localRotation = Quaternion.identity;
        body.transform.localScale = Vector3.one;
        PrepareForDisplay(body);

        // 크기·바닥 위치를 렌더러 범위로 잰다 (pivot은 원점, 회전 없음)
        var renderers = body.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length > 0)
        {
            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
            float scale = b.size.y > 0.0001f ? entry.height / b.size.y : 1f;
            Quaternion yaw = Quaternion.Euler(0f, entry.yawOffset, 0f);
            body.transform.localScale = Vector3.one * scale;
            body.transform.localRotation = yaw;
            body.transform.localPosition = -(yaw * (new Vector3(b.center.x, b.min.y, b.center.z) * scale));
        }
        return pivot;
    }

    // 프리팹이 없을 때의 볼라드: 진회색 기둥 + 둥근 머리 + 노란 반사 띠 (기본 도형 3개)
    private GameObject CreateBuiltInBollard()
    {
        var pivot = new GameObject("HazardModel_bollard");
        Color body = new Color(0.22f, 0.22f, 0.24f);
        AddPart(pivot.transform, PrimitiveType.Cylinder, new Vector3(0f, 0.425f, 0f), new Vector3(0.2f, 0.425f, 0.2f), body);
        AddPart(pivot.transform, PrimitiveType.Sphere, new Vector3(0f, 0.85f, 0f), new Vector3(0.2f, 0.2f, 0.2f), body);
        AddPart(pivot.transform, PrimitiveType.Cylinder, new Vector3(0f, 0.7f, 0f), new Vector3(0.21f, 0.03f, 0.21f), new Color(1f, 0.8f, 0.1f));
        return pivot;
    }

    // 사람 마네킹: 다리 2 + 몸통 + 목 + 팔 2 + 머리 (기본 도형 7개, 키 1.7m, 얼굴 없음). 앞쪽은 +Z.
    private GameObject CreateMannequin()
    {
        var pivot = new GameObject("HazardModel_person");
        Transform t = pivot.transform;
        Color c = modelColor;
        // A-26: 비율을 다듬었다 (다리 가늘게, 어깨 폭 34cm, 목 추가, 팔은 몸에 가깝게 8도)
        AddPart(t, PrimitiveType.Capsule, new Vector3(-0.085f, 0.43f, 0f), new Vector3(0.12f, 0.43f, 0.12f), c); // 다리
        AddPart(t, PrimitiveType.Capsule, new Vector3(0.085f, 0.43f, 0f), new Vector3(0.12f, 0.43f, 0.12f), c);
        AddPart(t, PrimitiveType.Capsule, new Vector3(0f, 1.18f, 0f), new Vector3(0.34f, 0.3f, 0.2f), c); // 몸통
        AddPart(t, PrimitiveType.Capsule, new Vector3(0f, 1.5f, 0f), new Vector3(0.09f, 0.05f, 0.09f), c); // 목
        AddPart(t, PrimitiveType.Capsule, new Vector3(-0.215f, 1.17f, 0f), new Vector3(0.08f, 0.31f, 0.08f), c, -8f); // 팔
        AddPart(t, PrimitiveType.Capsule, new Vector3(0.215f, 1.17f, 0f), new Vector3(0.08f, 0.31f, 0.08f), c, 8f);
        AddPart(t, PrimitiveType.Sphere, new Vector3(0f, 1.6f, 0f), new Vector3(0.2f, 0.23f, 0.21f), c); // 머리
        return pivot;
    }

    // 코드로 만든 모델(A-27)이 같이 쓰는 두 머티리얼: 밝은 회색 몸체, 진회색 부분(유리·바퀴·띠)
    private Material darkPartMaterial;

    private Material GetUniformMaterial()
    {
        if (uniformMaterial == null) uniformMaterial = MakeColorMaterial(modelColor, "HazardModelUniform");
        return uniformMaterial;
    }

    private Material GetDarkPartMaterial()
    {
        if (darkPartMaterial == null) darkPartMaterial = MakeColorMaterial(UiTheme.Raised, "HazardModelDark");
        return darkPartMaterial;
    }

    // 모델의 모든 렌더러를 단색 머티리얼 하나로 바꾼다. 머티리얼을 같이 써서 그리는 비용도 조금 준다.
    private void ApplyUniformMaterial(GameObject model)
    {
        if (uniformMaterial == null) uniformMaterial = MakeColorMaterial(modelColor, "HazardModelUniform");
        foreach (var r in model.GetComponentsInChildren<Renderer>(true))
        {
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++) mats[i] = uniformMaterial;
            r.sharedMaterials = mats;
        }
    }

    // Model Material 에셋(URP Lit)을 복제해 색을 입힌다 (C-35).
    // 기본 도형(CreatePrimitive)의 머티리얼은 에디터에서만 URP Lit이고 폰 빌드에서는 내장 Standard라 분홍색으로 나왔다.
    // 씬이 참조하는 에셋을 복제해야 빌드에 셰이더가 들어간다 (HallwayVisualizer가 Shader.Find를 안 쓰는 것과 같은 이유).
    private Material MakeColorMaterial(Color color, string name)
    {
        Material source = modelMaterial;
        if (source == null)
        {
            Debug.LogWarning("[HazardFloorView] Model Material이 비어 있음 - 폰 빌드에서 모델이 분홍색으로 나올 수 있다 (HazardModelMat을 넣을 것)");
            var temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            source = temp.GetComponent<Renderer>().sharedMaterial;
            DestroyImmediate(temp);
        }
        var mat = new Material(source) { name = name };
        mat.color = color;
        return mat;
    }

    // 마네킹·볼라드 부품. CreatePrimitive를 쓰지 않고 코드로 만든 메시를 붙인다 (C-35):
    // CreatePrimitive(Sphere)는 SphereCollider를 같이 만드는데, 씬에 SphereCollider를 쓰는 곳이 없어서 폰 빌드에서
    // 엔진 코드 줄이기(Strip Engine Code)로 빠져 오류가 났다. 콜라이더가 필요 없으니 아예 만들지 않는다.
    // Sphere는 지름 1 구, Capsule·Cylinder는 기본 도형과 같은 크기(지름 1, 높이 2)의 캡슐이다.
    private void AddPart(Transform parent, PrimitiveType type, Vector3 localPos, Vector3 localScale, Color color, float zRotation = 0f)
    {
        var part = new GameObject(type.ToString());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPos;
        part.transform.localRotation = Quaternion.Euler(0f, 0f, zRotation);
        part.transform.localScale = localScale;
        part.AddComponent<MeshFilter>().sharedMesh = type == PrimitiveType.Sphere ? GetSphereMesh() : GetCapsuleMesh();
        part.AddComponent<MeshRenderer>().sharedMaterial = GetPartMaterial(color);
        PrepareForDisplay(part);
    }

    private static Mesh sphereMesh, capsuleMesh;

    private static Mesh GetSphereMesh()
    {
        if (sphereMesh == null) sphereMesh = MakeCapsuleMesh(0f, "HazardPartSphere");
        return sphereMesh;
    }

    private static Mesh GetCapsuleMesh()
    {
        if (capsuleMesh == null) capsuleMesh = MakeCapsuleMesh(1f, "HazardPartCapsule");
        return capsuleMesh;
    }

    // 반지름 0.5, Y축 캡슐 (가운데 원통 길이 cylinderLength, 0이면 구). 위 반구 → 아래 반구 순서로 고리를 쌓는다.
    private static Mesh MakeCapsuleMesh(float cylinderLength, string name)
    {
        const int segments = 24; // 둘레 나눔 (A-26: 16 → 24, 실루엣이 덜 각져 보인다. 부품당 삼각형 약 800개)
        const int rings = 8; // 반구 하나의 세로 나눔
        const float r = 0.5f;
        float half = cylinderLength * 0.5f;
        int rowCount = (rings + 1) * 2;
        var vertices = new Vector3[rowCount * (segments + 1)];
        var normals = new Vector3[vertices.Length];
        int v = 0;
        for (int row = 0; row < rowCount; row++)
        {
            bool upper = row <= rings;
            float lat = upper ? 90f - 90f * row / rings : -90f * (row - rings - 1) / rings; // 위 극 → 적도, 적도 → 아래 극
            float y0 = upper ? half : -half;
            float cosLat = Mathf.Cos(lat * Mathf.Deg2Rad), sinLat = Mathf.Sin(lat * Mathf.Deg2Rad);
            for (int s = 0; s <= segments; s++)
            {
                float lon = 2f * Mathf.PI * s / segments;
                var n = new Vector3(cosLat * Mathf.Cos(lon), sinLat, cosLat * Mathf.Sin(lon));
                normals[v] = n;
                vertices[v++] = new Vector3(n.x * r, y0 + n.y * r, n.z * r);
            }
        }

        var triangles = new int[(rowCount - 1) * segments * 6];
        int t = 0;
        for (int row = 0; row < rowCount - 1; row++)
        {
            for (int s = 0; s < segments; s++)
            {
                int a = row * (segments + 1) + s; // 위 고리
                int b = a + segments + 1; // 아래 고리
                triangles[t++] = a; triangles[t++] = a + 1; triangles[t++] = b; // 바깥에서 볼 때 시계 방향 (Unity 앞면)
                triangles[t++] = a + 1; triangles[t++] = b + 1; triangles[t++] = b;
            }
        }

        var mesh = new Mesh { name = name, vertices = vertices, normals = normals, triangles = triangles };
        mesh.RecalculateBounds();
        return mesh;
    }

    // 기본 도형 부품 머티리얼. 같은 색은 하나를 같이 쓴다.
    private Material GetPartMaterial(Color color)
    {
        if (!partMaterials.TryGetValue(color, out Material mat))
        {
            mat = MakeColorMaterial(color, "HazardModelPart");
            partMaterials[color] = mat;
        }
        return mat;
    }

    // 보이기만 하면 되는 모델: 콜라이더 빼고(지형 레이캐스트에 안 걸리게) 그림자 끈다 (성능)
    private static void PrepareForDisplay(GameObject obj)
    {
        foreach (var c in obj.GetComponentsInChildren<Collider>(true)) Destroy(c);
        foreach (var r in obj.GetComponentsInChildren<Renderer>(true))
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
    }

    // 위험(Imminent)이고 입력이 살아 있을 때만 링이 원 크기에서 1.7배까지 퍼지며 흐려진다. 위험이 시작될 때 처음부터 퍼진다.
    private void UpdatePulse(Marker marker, HazardEvent e, float diameter, Color color)
    {
        bool on = e.Level == HazardLevel.Imminent && e.Evidence != HazardEvidence.Stale;
        if (on != marker.pulse.activeSelf)
        {
            marker.pulse.SetActive(on);
            marker.pulseStart = Time.time;
        }
        if (!on) return;

        float t = Mathf.Repeat(Time.time - marker.pulseStart, PulseSeconds) / PulseSeconds;
        float size = diameter * Mathf.Lerp(1f, PulseMaxScale, t);
        marker.pulse.transform.localScale = new Vector3(size, size, 1f);
        marker.pulse.transform.position = marker.disc.transform.position + Vector3.up * 0.01f;
        color.a *= 1f - t; // 퍼질수록 흐려진다
        marker.pulseMaterial.color = color;
    }

    // 바닥에 눕힌(위를 보는) 사각형. 콜라이더는 지형 레이캐스트에 걸리지 않게 뺀다. 머티리얼은 Inspector 에셋(HallwayMat)을 복제한다.
    private GameObject CreateFlatQuad(string name, Texture2D texture, int renderQueue, out Material material)
    {
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = name;
        Destroy(quad.GetComponent<Collider>());
        quad.transform.rotation = Quaternion.Euler(90f, 0f, 0f); // 사각형 앞면(-Z)이 위(+Y)를 보게

        var renderer = quad.GetComponent<Renderer>();
        material = markerMaterial != null ? new Material(markerMaterial) : renderer.material;
        material.mainTexture = texture;
        material.renderQueue = renderQueue;
        if (material.HasProperty("_Cull")) material.SetFloat("_Cull", 0f); // 아래에서 봐도(경사·계단) 사라지지 않게 양면
        renderer.material = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return quad;
    }

    // 원(안쪽 반투명 + 진한 테두리 링)과 링만 있는 텍스처를 처음 한 번 만든다. 128px 흰색 + 밉맵이라 메모리는 무시할 만하다.
    private static void EnsureTextures()
    {
        if (discTexture != null) return;
        discTexture = MakeCircleTexture(fillAlpha: 0.45f);
        ringTexture = MakeCircleTexture(fillAlpha: 0f);
    }

    private static Texture2D MakeCircleTexture(float fillAlpha)
    {
        const float ringWidth = 0.12f; // 반지름 대비 테두리 두께
        var tex = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, true)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            name = "HazardFloorGenerated",
        };
        var pixels = new Color32[TextureSize * TextureSize];
        float half = TextureSize * 0.5f;
        float aa = 1.5f / half; // 가장자리 부드럽게 (반지름 비율)
        for (int y = 0; y < TextureSize; y++)
        {
            for (int x = 0; x < TextureSize; x++)
            {
                float r = new Vector2(x + 0.5f - half, y + 0.5f - half).magnitude / half; // 0(가운데) ~ 1(가장자리)
                float inside = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f - aa * 2f, 1f, r)); // 원 바깥은 0
                float ring = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f - ringWidth - aa, 1f - ringWidth + aa, r)); // 테두리 안쪽 경계
                float a = Mathf.Lerp(fillAlpha, 1f, ring) * inside;
                pixels[y * TextureSize + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(true, true); // 밉맵 만들고 CPU 사본은 버린다
        return tex;
    }

    // "자동차 5m", 1.5m 안이면 "바로 앞 자동차" (트랙 id는 사용자에게 의미가 없어서 넣지 않음)
    private string BuildLabelText(HazardEvent e)
    {
        string target = HazardPresenter.GetSpokenTarget(e); // 계단은 "위쪽 계단"·"아래쪽 계단" (C-44)
        if (!e.DistanceMeters.HasValue) return target;
        if (e.DistanceMeters.Value < presenter.NearDistance) return $"바로 앞 {target}";
        return $"{target} {HazardPresenter.GetDistanceWord(e.DistanceMeters.Value).Replace("미터", "m")}";
    }

    // 확인된 바닥 위치가 있으면 그곳, 없으면 거리·방향으로 사용자 기준 바닥 위치를 만든다
    private Vector3? GetGroundPosition(HazardEvent e, Transform origin)
    {
        if (e.GroundPositionWorld.HasValue) return e.GroundPositionWorld.Value;
        if (origin == null || !e.DistanceMeters.HasValue || !e.BearingDegrees.HasValue) return null;

        Vector3 forward = origin.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f) return null;
        forward.Normalize();

        Vector3 pos = origin.position + Quaternion.Euler(0f, e.BearingDegrees.Value, 0f) * forward * e.DistanceMeters.Value;
        pos.y = origin.position.y - CurrentEyeHeight; // 사용자 위치는 폰 높이라, 그만큼 아래가 바닥이다
        return pos;
    }

    // GeoPlayer와 같은 높이를 써야 바닥 원이 땅 아래로 들어가거나 뜨지 않는다 (C-27).
    private float CurrentEyeHeight => geoAnchor != null ? geoAnchor.CurrentEyeHeight : eyeHeight;

    // 새 위험 정보가 오면 직전 위치와 비교해 수평 속도를 구하고, 다음 정보가 올 때까지는 그 속도로 앞으로 옮긴다.
    // 안 그러면 다가오는 차의 원이 정보가 올 때마다 뚝뚝 끊기며 실제 위치보다 뒤처져 보인다.
    // 입력이 끊긴(Stale) 대상은 예측하지 않고 마지막 위치에 둔다.
    private Vector3 PredictGround(Marker marker, HazardEvent e, Vector3 eventGround)
    {
        if (e.EmittedAtSeconds != marker.lastEmitted)
        {
            if (marker.lastEmitted >= 0)
            {
                float dt = Time.time - marker.lastEventTime;
                if (dt > 0.01f)
                {
                    Vector3 v = (eventGround - marker.lastEventGround) / dt;
                    v.y = 0f;
                    marker.velocity = Vector3.Lerp(marker.velocity, v, 0.5f); // 한 번 튀는 값에 끌려가지 않게 반만 반영
                }
            }
            marker.lastEventGround = eventGround;
            marker.lastEventTime = Time.time;
            marker.lastEmitted = e.EmittedAtSeconds;
        }

        if (e.Evidence == HazardEvidence.Stale) return eventGround;
        float ahead = Mathf.Min(Time.time - marker.lastEventTime, MaxExtrapolationSeconds);
        return eventGround + marker.velocity * ahead;
    }

    // 받은 바닥 높이가 실제 지형과 조금 다르면 원이 땅속에 묻혀 안 보인다 (특히 "눈높이 - 1.5m"로 추정한 경우).
    // 위에서 아래로 짧게 레이캐스트해서 지형 표면에 붙인다. 지형을 못 찾으면 받은 위치를 그대로 쓴다.
    private Vector3 SnapToTerrain(Vector3 ground)
    {
        if (Physics.Raycast(ground + Vector3.up * 3f, Vector3.down, out RaycastHit hit, 6f, groundMask, QueryTriggerInteraction.Ignore))
            return hit.point;
        return ground;
    }

    // 원 지름 (m). 대상이 차지하는 바닥 크기에 대략 맞춘다.
    private static float GetDiameter(string label)
    {
        switch ((label ?? "").ToLowerInvariant())
        {
            case "car": return 2.0f;
            case "truck": return 2.5f;
            case "bus": return 4.5f; // 길이 10.5m 버스 둘레 (A-28)
            case "person": return 0.8f;
            case "bicycle": case "bike": case "motorcycle": case "kickboard": return 1.2f;
            case "bollard": case "pillar": return 0.6f;
            case "stairs": case "curb": case "hole": return 1.5f;
            default: return 1.0f;
        }
    }

    private Transform ResolveOrigin()
    {
        if (geoAnchor != null && geoAnchor.IsAnchored) return geoAnchor.PlayerTransform;
        return Camera.main != null ? Camera.main.transform : null;
    }
}
