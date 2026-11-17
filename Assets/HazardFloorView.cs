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
/// 위험 정보는 띄엄띄엄 오므로, 그 사이에는 마지막 속도로 위치를 예측해서 움직이는 대상을 따라가게 한다.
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

    // 진하게(불투명도 85~90%) 칠한다. 연하면 바닥·복도 색에 묻혀 저시력 사용자가 알아보기 어렵다.
    private static readonly Color ImminentColor = new Color(0.898f, 0.224f, 0.208f, 0.9f); // #E53935
    private static readonly Color CautionColor = new Color(1f, 0.596f, 0f, 0.85f); // #FF9800
    private static readonly Color StaleColor = new Color(0.6f, 0.6f, 0.6f, 0.6f);

    private const int DiscRenderQueue = 3100; // 반투명 복도 판(3000)보다 나중에 그려서, 복도 색이 원 위에 덮이지 않게
    private const float MaxExtrapolationSeconds = 0.5f; // 다음 위험 정보가 올 때까지 이 시간까지만 앞으로 예측한다
    private const float FollowSharpness = 15f; // 클수록 목표 위치를 빨리 따라간다 (튀는 움직임만 살짝 부드럽게)

    private class Marker
    {
        public GameObject disc;
        public Renderer discRenderer;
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

    private DevModeToggle devModeToggle;
    private GeoAnchorController geoAnchor;
    private bool searched;
    private bool? lastDevMode;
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

        // 원기둥은 개발자 모드에서만 (씬에 DevModeToggle이 없으면 항상 보임)
        bool dev = devModeToggle == null || DevModeToggle.IsOn;
        if (lastDevMode != dev)
        {
            HazardView.SetVisualsVisible(dev);
            lastDevMode = dev;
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
            UpdateMarker(marker, e, ground.Value);
        }

        // 사라진 대상의 원 지우기
        toRemove.Clear();
        foreach (var id in markers.Keys)
        {
            if (!seen.Contains(id)) toRemove.Add(id);
        }
        foreach (var id in toRemove) DestroyMarker(id);
    }

    void OnDisable()
    {
        toRemove.Clear();
        toRemove.AddRange(markers.Keys);
        foreach (var id in toRemove) DestroyMarker(id);
    }

    private Marker CreateMarker(HazardEvent e)
    {
        var marker = new Marker();

        marker.disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        marker.disc.name = $"HazardFloor_{e.TrackId}";
        Destroy(marker.disc.GetComponent<Collider>()); // 지형 레이캐스트에 걸리지 않게
        marker.baseDiameter = GetDiameter(e.Label);

        marker.discRenderer = marker.disc.GetComponent<Renderer>();
        if (markerMaterial != null) marker.discRenderer.material = new Material(markerMaterial);
        marker.discRenderer.material.renderQueue = DiscRenderQueue;
        marker.discRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        marker.discRenderer.receiveShadows = false;

        var labelObj = new GameObject($"HazardFloorLabel_{e.TrackId}");
        marker.label = labelObj.AddComponent<TextMeshPro>();
        if (font != null) marker.label.font = font;
        marker.label.fontSize = labelFontSize;
        marker.label.alignment = TextAlignmentOptions.Center;
        marker.label.textWrappingMode = TextWrappingModes.NoWrap;
        marker.label.fontStyle = FontStyles.Bold;
        marker.label.color = Color.white;
        marker.label.outlineWidth = 0.25f; // 밝은 하늘·바닥 위에서도 읽히게 검정 테두리
        marker.label.outlineColor = Color.black;
        labelObj.AddComponent<BillboardLabel>(); // 항상 카메라를 향하게

        return marker;
    }

    private void UpdateMarker(Marker marker, HazardEvent e, Vector3 eventGround)
    {
        Vector3 ground = SnapToTerrain(PredictGround(marker, e, eventGround));
        marker.shownGround = marker.hasShown
            ? Vector3.Lerp(marker.shownGround, ground, 1f - Mathf.Exp(-FollowSharpness * Time.deltaTime))
            : ground;
        marker.hasShown = true;

        float diameter = marker.baseDiameter * discSizeMultiplier; // 매 프레임 적용 - 재생 중에 Inspector에서 바꿔 보며 맞출 수 있게
        marker.disc.transform.localScale = new Vector3(diameter, 0.01f, diameter); // 기본 원기둥 높이 2 → 두께 2cm
        marker.disc.transform.position = marker.shownGround + Vector3.up * 0.05f; // 지면에 묻히거나 깜빡이지 않게 살짝 띄운다
        marker.label.transform.position = marker.shownGround + Vector3.up * labelHeight;

        Color color = e.Evidence == HazardEvidence.Stale ? StaleColor
                    : e.Level == HazardLevel.Imminent ? ImminentColor
                    : CautionColor;
        if (color != marker.lastColor)
        {
            marker.discRenderer.material.color = color;
            marker.lastColor = color;
        }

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
            Destroy(marker.discRenderer.material); // 복제한 머티리얼도 같이 정리
            Destroy(marker.disc);
        }
        if (marker.label != null) Destroy(marker.label.gameObject);
        markers.Remove(id);
    }

    // "자동차 5m", 1.5m 안이면 "바로 앞 자동차" (트랙 id는 사용자에게 의미가 없어서 넣지 않음)
    private string BuildLabelText(HazardEvent e)
    {
        string target = HazardPresenter.GetSpokenLabel(e.Label);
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
            case "truck": case "bus": return 2.5f;
            case "person": return 0.8f;
            case "bicycle": case "bike": case "motorcycle": case "kickboard": return 1.2f;
            case "bollard": case "pillar": case "potted plant": case "fire hydrant": return 0.6f;
            case "stairs": case "curb": case "hole": case "bench": return 1.5f;
            default: return 1.0f;
        }
    }

    private Transform ResolveOrigin()
    {
        if (geoAnchor != null && geoAnchor.IsAnchored) return geoAnchor.PlayerTransform;
        return Camera.main != null ? Camera.main.transform : null;
    }
}
