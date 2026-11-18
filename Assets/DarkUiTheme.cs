using System.Collections.Generic;
using Esri.ArcGISMapsSDK.Components;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A-26: 검정·회색 내비 스타일을 씬 전체에 입힌다. 씬 파일을 크게 고치지 않으려고 앱 시작 때 코드로 바꾼다.
///   - 카메라 바탕을 하늘(Skybox) 대신 거의 검정 단색으로 (Skybox보다 가볍다)
///   - 해(Directional Light)를 중립 흰색으로, 그림자는 끈다 (폰 GPU 비용이 큰 부분이다. 모델·원은 원래 그림자를 안 쓴다)
///   - 주변광을 진회색 단색으로
///   - ArcGIS 건물: SDK는 건물을 흰색 머티리얼로 그린다. 레이어 머티리얼은 지도를 불러오기 전에만 바꿀 수 있어서,
///     SDK가 렌더러마다 복제한 건물 머티리얼의 _BaseColor만 진회색으로 바꾼다. 0.5초마다 새로 생긴 렌더러만 칠한다.
///   - 개발자 모드의 녹화·GPS 버튼과 카메라·미니맵 창을 둥근 진회색으로
/// 안개·주변광 방식·베이스맵(dark-gray)은 셰이더 변형이 빌드에 들어가야 해서 씬(RenderSettings, ArcGISMap)에서 정한다.
/// </summary>
public class DarkUiTheme : MonoBehaviour
{
    private const float BuildingScanSeconds = 0.5f;
    private const float SunIntensity = 0.8f;
    private static readonly Color BuildingColor = UiTheme.Hex(0x3A3A3A);
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    private static DarkUiTheme instance;

    private Transform mapRoot;
    private readonly List<MeshRenderer> renderers = new List<MeshRenderer>(256);
    private float nextScan;
    private bool uiStyled;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateOnStartup()
    {
        if (instance != null) return;
        var host = new GameObject("DarkUiTheme");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<DarkUiTheme>();
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    void Start()
    {
        ApplyEnvironment();
    }

    void Update()
    {
        if (!uiStyled) uiStyled = StyleDevUi(); // 씬 UI가 준비될 때까지 매 프레임 한 번씩 시도한다(보통 첫 프레임에 끝난다)

        float now = Time.realtimeSinceStartup;
        if (now < nextScan) return;
        nextScan = now + BuildingScanSeconds;
        TintBuildings();
    }

    private void ApplyEnvironment()
    {
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = UiTheme.Ambient;
        RenderSettings.fogColor = UiTheme.Background;
        RenderSettings.reflectionIntensity = 0f; // 기본 하늘(파란색)이 매끈한 모델에 비치지 않게

        foreach (var light in FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (light.type != LightType.Directional) continue;
            light.color = Color.white;
            light.intensity = SunIntensity;
            light.shadows = LightShadows.None;
        }

        foreach (var cam in FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (cam.clearFlags != CameraClearFlags.Skybox) continue; // AR 카메라 등 단색을 쓰는 카메라는 그대로
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = UiTheme.Background;
        }

        // A-28: 1인칭 지도 카메라(GeoPlayer)는 안개 끝 너머를 안 그린다. 안개 때문에 어차피 안 보이는 먼 ArcGIS 건물을 그리는 비용이 빠진다
        var anchor = FindAnyObjectByType<GeoAnchorController>(FindObjectsInactive.Include);
        Camera firstPerson = anchor != null && anchor.PlayerTransform != null ? anchor.PlayerTransform.GetComponent<Camera>() : null;
        if (firstPerson != null)
        {
            float before = firstPerson.farClipPlane;
            firstPerson.farClipPlane = FarClipFor(before, RenderSettings.fog, RenderSettings.fogMode, RenderSettings.fogEndDistance);
            Debug.Log($"[A 화면] 1인칭 카메라 그리는 거리 {before:F0} → {firstPerson.farClipPlane:F0}m (안개 끝에 맞춤)");
        }
    }

    /// <summary>
    /// 카메라가 그릴 거리. 선형 안개가 켜져 있으면 안개 끝 + 여유 20m까지만 그린다(그 너머는 안개 색 한 가지라 안 보인다).
    /// 안개가 없거나 선형이 아니면 원래 값 그대로. 원래 값보다 늘리지는 않는다.
    /// </summary>
    public static float FarClipFor(float current, bool fog, FogMode mode, float fogEnd)
    {
        if (!fog || mode != FogMode.Linear || fogEnd <= 0f) return current;
        return Mathf.Min(current, fogEnd + 20f);
    }

    // 건물(SceneNodeSurface)만 진회색으로. 지형(TileSurface)은 베이스맵 색을 그대로 쓴다.
    private void TintBuildings()
    {
        if (mapRoot == null)
        {
            var map = FindAnyObjectByType<ArcGISMapComponent>();
            if (map == null) return;
            mapRoot = map.transform;
        }
        mapRoot.GetComponentsInChildren(false, renderers);
        foreach (var r in renderers)
        {
            // SDK는 렌더러마다 머티리얼을 따로 복제해 쓴다(GPUResourcesProvider.CreateMaterial). 그 복제본의 색만 바꾼다.
            // MaterialPropertyBlock을 쓰면 SRP Batcher가 꺼져 건물 그리는 CPU 비용이 늘어서 쓰지 않는다.
            Material m = r.sharedMaterial;
            if (m == null || !IsBuildingShader(m.shader) || !m.HasProperty(BaseColorId)) continue;
            if (m.GetColor(BaseColorId) != BuildingColor) m.SetColor(BaseColorId, BuildingColor);
        }
    }

    // shader.name은 부를 때마다 문자열을 새로 만든다. 셰이더 종류는 몇 개뿐이라 결과를 기억해 둔다(0.5초마다 수백 번 부르므로).
    private readonly Dictionary<Shader, bool> buildingShader = new Dictionary<Shader, bool>();

    private bool IsBuildingShader(Shader shader)
    {
        if (shader == null) return false;
        if (!buildingShader.TryGetValue(shader, out bool yes))
        {
            yes = shader.name.Contains("SceneNodeSurface");
            buildingShader[shader] = yes;
        }
        return yes;
    }

    // 개발자 모드 버튼·창. 이름으로 찾는다(씬 오브젝트 이름: RecordButton, GpsButton, RawImageFrame, SmallDisplayFrame).
    private bool StyleDevUi()
    {
        var canvas = FindCanvasNamed("Canvas");
        if (canvas == null) return false;
        TMP_FontAsset font = FindKoreanFont();

        StyleButton(canvas.transform, "RecordButton", "녹화", font);
        StyleButton(canvas.transform, "GpsButton", "GPS", font);
        StyleFrame(canvas.transform, "RawImageFrame");
        StyleFrame(canvas.transform, "SmallDisplayFrame");
        return true;
    }

    private static void StyleButton(Transform root, string name, string label, TMP_FontAsset font)
    {
        Transform t = FindDeep(root, name);
        if (t == null) return;
        var image = t.GetComponent<Image>();
        if (image != null)
        {
            image.sprite = UiSprites.RoundedRect(64, 18f);
            image.type = Image.Type.Sliced;
            // 상태가 바뀌면 RecordingManager·ManualHeadingButton이 다시 칠한다(씬의 idle 색을 진회색으로 바꿔 두었다).
            // RecordingManager는 처음에 칠하지 않아서 여기서 평소 색을 먼저 칠한다.
            image.color = UiTheme.Raised;
        }
        var button = t.GetComponent<Button>();
        if (button != null)
        {
            var colors = button.colors;
            colors.highlightedColor = Color.white;
            colors.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
            button.colors = colors;
        }
        var text = t.GetComponentInChildren<TextMeshProUGUI>(true);
        if (text != null)
        {
            if (font != null) text.font = font;
            text.text = label;
            text.color = UiTheme.TextBody;
            text.fontStyle = FontStyles.Bold;
            text.fontSize = 26f;
        }
    }

    // 사각 테두리 → 둥근 진회색 테두리. Mask로 안쪽 영상도 둥근 모서리 안에서만 보이게 한다.
    private static void StyleFrame(Transform root, string name)
    {
        Transform t = FindDeep(root, name);
        if (t == null) return;
        var image = t.GetComponent<Image>();
        if (image == null) return;
        image.sprite = UiSprites.RoundedRect(64, 22f);
        image.type = Image.Type.Sliced;
        image.color = UiTheme.Border;
        if (t.GetComponent<Mask>() == null) t.gameObject.AddComponent<Mask>().showMaskGraphic = true;
    }

    private static Canvas FindCanvasNamed(string name)
    {
        foreach (var c in FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (c.name == name && c.isRootCanvas) return c;
        }
        return null;
    }

    /// <summary>씬에서 쓰는 한글 폰트(Pretendard)를 찾는다. 없으면 null(기본 폰트 그대로).</summary>
    public static TMP_FontAsset FindKoreanFont()
    {
        foreach (var t in FindObjectsByType<TextMeshProUGUI>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (t.font != null && t.font.name.Contains("Pretendard")) return t.font;
        }
        foreach (var t in FindObjectsByType<TextMeshPro>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (t.font != null && t.font.name.Contains("Pretendard")) return t.font;
        }
        return null;
    }

    private static Transform FindDeep(Transform parent, string name)
    {
        if (parent.name == name) return parent;
        for (int i = 0; i < parent.childCount; i++)
        {
            Transform found = FindDeep(parent.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }
}
