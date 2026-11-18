using System.Collections.Generic;
using Esri.ArcGISMapsSDK.Components;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A-25: 지도(오픈스트리트맵) 횡단보도를 3인칭 지도 화면 바닥에 표시만 한다. 안내(음성)와 판정(B)에는 쓰지 않는다.
///
/// - 개발자 모드일 때만 보인다(미니맵도 개발자 모드에서만 보인다). 사용자 모드에서는 아무것도 그리지 않는다.
/// - 위치 정렬과 방향 확인(IsFullyReady) 뒤 1초마다 사용자 반경 ShowRadiusMeters 안에서 가까운 MaxMarkers개를 고른다.
///   표시 위치 = 사용자 월드 위치 + (동쪽, 북쪽) m. ArcGIS 월드는 +X가 동쪽, +Z가 북쪽이다(CrosswalkMapProbe.HeadingOf와 같은 기준).
///   GPS가 6~12m 틀릴 수 있어서 화면의 표시와 실제 횡단보도가 그만큼 어긋날 수 있다. 그걸 눈으로 보려고 만든다.
/// - 모양(A-28): 바닥에 눕힌 2.6m 원에 얇은 테두리 링 + 가운데 짧은 줄 5개(횡단보도 아이콘). 색으로 종류를 나눈다(초록 = 신호등 있음, 밝은 회색 = 없음, 중간 회색 = 표시만).
///   오픈스트리트맵 점에는 건너는 방향이 없어서, 아이콘을 사용자가 보는 방향으로 돌려 줄이 늘 가로(사다리 칸)로 보이게 한다.
/// - 머티리얼은 Resources 에셋(MaterialPath)을 쓴다. 셰이더를 런타임에 찾으면 폰 빌드에서 빠져 분홍색이 된다(HallwayVisualizer 참고).
/// - 표시 중에는 화면 오른쪽 아래에 출처(© OpenStreetMap contributors)를 띄운다. ODbL 조건이다.
/// - 성능: 사각형 최대 MaxMarkers장, 머티리얼 3개, 그림자 없음, 1초마다 위치만 바꾼다. 콜라이더는 빼서 지형 레이캐스트에 안 걸린다.
/// CrosswalkMapProbe가 같은 오브젝트에 붙인다. 씬은 안 고친다.
/// </summary>
public class CrosswalkMapView : MonoBehaviour
{
    public const string MaterialPath = "Maps/CrosswalkMapMarker";
    public const float ShowRadiusMeters = 60f;
    // 실험 스위치(앱 저장 폴더의 파일). 근처에 횡단보도가 없는 곳(책상)에서 표시를 확인할 때 쓴다.
    //   숫자(m)를 쓰면 반경을 바꾼다. "test"를 쓰면 처음 보는 방향 앞 8·12·16m에 종류별 시험 표시 3개를 더한다(로그에 [A 실험]).
    public const string SwitchFileName = "bench_map_crosswalk";
    public const int MaxMarkers = 30;
    private const float MarkerSize = 2.6f; // A-28: 얇은 링 아이콘이라 조금 작게
    private const float RefreshSeconds = 1f;
    private const float LiftMeters = 0.04f; // 지형 위로 살짝 띄워 바닥과 겹쳐 깜빡이지 않게
    private const int RenderQueue = 3050;   // 복도 판(3000)보다 나중, 위험 원(3100)보다 먼저
    private const int TextureSize = 128;
    private const string Attribution = "Crosswalks © OpenStreetMap contributors";

    // A-26: 검정·회색 화면 색 (UiTheme). 초록 = 신호등 있음, 밝은 회색 = 없음, 중간 회색 = 표시만
    private static readonly Color SignalColor = UiTheme.WithAlpha(UiTheme.Safe, 0.95f);
    private static readonly Color NoSignalColor = UiTheme.WithAlpha(UiTheme.Model, 0.95f);
    private static readonly Color MarkedOnlyColor = UiTheme.WithAlpha(UiTheme.TextSecondary, 0.95f);

    private CrosswalkMapProbe probe;
    private GeoAnchorController anchor;
    private ArcGISLocationComponent playerLocation;
    private DevModeToggle devModeToggle;
    private bool searched;
    private bool failed;
    private int groundMask;

    private Material signalMaterial, noSignalMaterial, markedOnlyMaterial;
    private Texture2D stripeTexture;
    private Transform root;
    private GameObject attribution;

    private readonly List<CrosswalkMap.Placed> found = new List<CrosswalkMap.Placed>();
    private readonly Dictionary<int, GameObject> shown = new Dictionary<int, GameObject>(); // 횡단보도 번호 → 표시
    private readonly Stack<GameObject> pool = new Stack<GameObject>();
    private readonly HashSet<int> keep = new HashSet<int>();
    private readonly List<int> drop = new List<int>();
    private float nextRefresh;
    private bool visible;
    private float radius = ShowRadiusMeters;
    private int lastLoggedCount = -1;
    private bool testPoints;
    private List<CrosswalkMap.Crossing> withTestPoints; // 시험 표시를 더한 목록 (스위치를 쓸 때만)

    void Update()
    {
        if (failed) return;
        if (!searched)
        {
            probe = GetComponent<CrosswalkMapProbe>();
            devModeToggle = FindAnyObjectByType<DevModeToggle>(FindObjectsInactive.Include);
            groundMask = Physics.DefaultRaycastLayers;
            int hazardLayer = LayerMask.NameToLayer("SpawnedHazards");
            if (hazardLayer >= 0) groundMask &= ~(1 << hazardLayer);
            ReadSwitch();
            searched = true;
        }

        if (anchor == null) anchor = FindFirstObjectByType<GeoAnchorController>(FindObjectsInactive.Include);
        bool dev = devModeToggle == null || DevModeToggle.IsOn;
        // 방향 확인까지 끝나야(IsFullyReady) 지도 방향이 맞는다. 그 전(로딩 화면)에는 출처 글자도 띄우지 않는다.
        bool ready = anchor != null && anchor.IsFullyReady && probe != null && probe.Crossings != null && probe.Crossings.Count > 0;
        SetVisible(dev && ready);
        if (!visible) return;

        float now = Time.realtimeSinceStartup;
        if (now < nextRefresh) return;
        nextRefresh = now + RefreshSeconds;
        Refresh();
    }

    void OnDestroy()
    {
        if (root != null) Destroy(root.gameObject);
        if (attribution != null) Destroy(attribution);
        if (stripeTexture != null) Destroy(stripeTexture);
        if (signalMaterial != null) Destroy(signalMaterial);
        if (noSignalMaterial != null) Destroy(noSignalMaterial);
        if (markedOnlyMaterial != null) Destroy(markedOnlyMaterial);
    }

    private void SetVisible(bool on)
    {
        if (on == visible) return;
        if (on && !EnsureResources()) return;
        visible = on;
        root.gameObject.SetActive(on);
        attribution.SetActive(on);
        if (on) nextRefresh = 0f; // 켜자마자 바로 그린다
    }

    private void Refresh()
    {
        Transform player = anchor.PlayerTransform;
        if (player == null) return;
        if (playerLocation == null) playerLocation = player.GetComponent<ArcGISLocationComponent>();
        if (playerLocation == null || playerLocation.Position == null) return;

        double lon = playerLocation.Position.X;
        double lat = playerLocation.Position.Y;
        IReadOnlyList<CrosswalkMap.Crossing> source = probe.Crossings;
        if (testPoints)
        {
            if (withTestPoints == null)
            {
                withTestPoints = new List<CrosswalkMap.Crossing>(probe.Crossings);
                float heading = CrosswalkMapProbe.HeadingOf(player.forward);
                AddTestPoint(lat, lon, heading, 8f, 's');
                AddTestPoint(lat, lon, heading + 15f, 12f, 'u');
                AddTestPoint(lat, lon, heading - 15f, 16f, 'm');
                Debug.Log($"[A 실험] 지도 횡단보도 시험 표시 3개 (보는 방향 {heading:F0}° 앞 8·12·16m)");
            }
            source = withTestPoints;
        }
        CrosswalkMap.FindWithin(source, lat, lon, radius, MaxMarkers, found);
        if (found.Count != lastLoggedCount)
        {
            lastLoggedCount = found.Count;
            string nearest = found.Count > 0 ? $", 가장 가까운 것 {found[0].Meters:F0}m (동 {found[0].East:F0}m 북 {found[0].North:F0}m)" : "";
            Debug.Log($"[A 지도 횡단보도] 지도에 {found.Count}개 표시 (반경 {radius:F0}m{nearest})");
        }

        float groundY = player.position.y - anchor.CurrentEyeHeight;
        // 아이콘의 줄이 보는 방향 기준 가로로 보이게, 사용자가 보는 방향으로 돌린다 (A-28). 1초마다라 비용은 없다시피 하다
        Quaternion facing = Quaternion.Euler(0f, CrosswalkMapProbe.HeadingOf(player.forward), 0f) * Quaternion.Euler(90f, 0f, 0f);
        keep.Clear();
        foreach (var c in found)
        {
            keep.Add(c.Index);
            if (!shown.TryGetValue(c.Index, out GameObject marker))
            {
                marker = pool.Count > 0 ? pool.Pop() : CreateMarker();
                marker.GetComponent<Renderer>().sharedMaterial = MaterialFor(c.Kind);
                marker.SetActive(true);
                shown[c.Index] = marker;
            }
            Vector3 pos = new Vector3(player.position.x + c.East, groundY, player.position.z + c.North);
            marker.transform.position = SnapToTerrain(pos) + Vector3.up * LiftMeters;
            marker.transform.rotation = facing;
        }

        drop.Clear();
        foreach (var id in shown.Keys)
        {
            if (!keep.Contains(id)) drop.Add(id);
        }
        foreach (var id in drop)
        {
            GameObject marker = shown[id];
            shown.Remove(id);
            marker.SetActive(false);
            pool.Push(marker);
        }
    }

    private void ReadSwitch()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath, SwitchFileName);
            if (!System.IO.File.Exists(path)) return;
            string text = System.IO.File.ReadAllText(path).Trim().ToLowerInvariant();
            if (text == "test")
            {
                testPoints = true;
                Debug.Log($"[A 실험] 지도 횡단보도 시험 표시 켬 ({SwitchFileName})");
            }
            else if (float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                         out float meters) && meters > 0f && meters <= 1000f)
            {
                radius = meters;
                Debug.Log($"[A 실험] 지도 횡단보도 반경 {meters:F0}m ({SwitchFileName})");
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[A 실험] {SwitchFileName} 못 읽음: {e.Message}");
        }
    }

    // 사용자 위치에서 방향(북쪽 기준 시계 방향) bearing으로 meters 떨어진 곳에 시험 표시를 더한다.
    private void AddTestPoint(double lat, double lon, float bearing, float meters, char kind)
    {
        double rad = bearing * System.Math.PI / 180.0;
        double north = meters * System.Math.Cos(rad);
        double east = meters * System.Math.Sin(rad);
        withTestPoints.Add(new CrosswalkMap.Crossing
        {
            Lat = lat + north / 111320.0,
            Lon = lon + east / (111320.0 * System.Math.Cos(lat * System.Math.PI / 180.0)),
            Kind = kind,
        });
    }

    // 지형(ArcGIS 건물·땅)에 붙인다. 못 찾으면 폰 높이로 짐작한 바닥에 둔다.
    private Vector3 SnapToTerrain(Vector3 ground)
    {
        if (Physics.Raycast(ground + Vector3.up * 3f, Vector3.down, out RaycastHit hit, 6f, groundMask, QueryTriggerInteraction.Ignore))
            return hit.point;
        return ground;
    }

    private Material MaterialFor(char kind)
    {
        switch (kind)
        {
            case 's': return signalMaterial;
            case 'm': return markedOnlyMaterial;
            default: return noSignalMaterial;
        }
    }

    private GameObject CreateMarker()
    {
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "MapCrosswalk";
        DestroyImmediate(quad.GetComponent<Collider>()); // 같은 프레임 레이캐스트에도 안 걸리게 바로 뺀다
        quad.transform.SetParent(root, false);
        quad.transform.rotation = Quaternion.Euler(90f, 0f, 0f); // 앞면이 위를 보게
        quad.transform.localScale = new Vector3(MarkerSize, MarkerSize, 1f);
        var renderer = quad.GetComponent<Renderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return quad;
    }

    private bool EnsureResources()
    {
        if (root != null) return true;
        var source = Resources.Load<Material>(MaterialPath);
        if (source == null)
        {
            Debug.LogWarning($"[A 지도 횡단보도] 표시용 머티리얼({MaterialPath})이 없어 지도 표시를 끔");
            failed = true;
            return false;
        }

        stripeTexture = MakeStripeTexture();
        signalMaterial = MakeMaterial(source, SignalColor);
        noSignalMaterial = MakeMaterial(source, NoSignalColor);
        markedOnlyMaterial = MakeMaterial(source, MarkedOnlyColor);

        root = new GameObject("MapCrosswalkMarkers").transform;
        DontDestroyOnLoad(root.gameObject);
        attribution = MakeAttribution();
        root.gameObject.SetActive(false);
        attribution.SetActive(false);
        Debug.Log("[A 지도 횡단보도] 지도 표시 켬 (개발자 모드)");
        return true;
    }

    private Material MakeMaterial(Material source, Color color)
    {
        var material = new Material(source);
        material.mainTexture = stripeTexture;
        material.color = color;
        material.renderQueue = RenderQueue;
        if (material.HasProperty("_Cull")) material.SetFloat("_Cull", 0f); // 경사에서 아래로 봐도 보이게 양면
        return material;
    }

    // 얇은 링 + 가운데 짧은 줄 5개 아이콘 (IconAlpha)
    private static Texture2D MakeStripeTexture()
    {
        var tex = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, true)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            name = "MapCrosswalkGenerated",
        };
        var pixels = new Color32[TextureSize * TextureSize];
        float half = TextureSize * 0.5f;
        for (int y = 0; y < TextureSize; y++)
        {
            for (int x = 0; x < TextureSize; x++)
            {
                float a = IconAlpha((x + 0.5f - half) / half, (y + 0.5f - half) / half);
                pixels[y * TextureSize + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(true, true);
        return tex;
    }

    /// <summary>
    /// A-28 지도 횡단보도 표시의 투명도. x·y는 -1~1(원 반지름 기준). 얇은 테두리 링 + 아주 옅은 안쪽 + 가운데 짧은 줄 5개(횡단보도 아이콘).
    /// 예전 모양(원 전체를 덮는 굵은 줄무늬)은 어두운 지도에서 너무 무거워 보였다.
    /// </summary>
    public static float IconAlpha(float x, float y)
    {
        float r = Mathf.Sqrt(x * x + y * y);
        const float aa = 0.03f;
        float inside = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f - aa, 1f, r));
        float ring = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.88f - aa, 0.88f, r)) * inside; // 바깥 12%가 링
        float a = Mathf.Max(0.08f * inside, 0.9f * ring);

        // 가운데 가로 줄 5개(y가 앞쪽): 간격 0.25, 반두께 0.065, 좌우 ±0.38. 표시를 보는 방향으로 돌려서 늘 가로로 보인다
        if (Mathf.Abs(x) <= 0.38f)
        {
            for (int i = -2; i <= 2; i++)
            {
                float dy = Mathf.Abs(y - i * 0.25f);
                float bar = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.065f - aa * 0.5f, 0.065f + aa * 0.5f, dy));
                a = Mathf.Max(a, 0.9f * bar);
            }
        }
        return a;
    }

    // 화면 오른쪽 아래 출처 글자. 터치를 막지 않게 raycastTarget을 끈다.
    private static GameObject MakeAttribution()
    {
        var canvasObject = new GameObject("MapCrosswalkAttribution");
        DontDestroyOnLoad(canvasObject);
        var canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;
        var scaler = canvasObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1080f, 1920f);
        scaler.matchWidthOrHeight = 0.5f;

        var textObject = new GameObject("Text");
        textObject.transform.SetParent(canvasObject.transform, false);
        var text = textObject.AddComponent<TextMeshProUGUI>();
        text.text = Attribution;
        text.fontSize = 24f;
        text.color = UiTheme.TextSecondary;
        text.outlineWidth = 0.25f; // 흰 화살표·밝은 지도 위에서도 읽히게 검은 테두리
        text.outlineColor = new Color32(0, 0, 0, 220);
        text.alignment = TextAlignmentOptions.BottomRight;
        text.raycastTarget = false;
        var rect = text.rectTransform;
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = new Vector2(-16f, 16f);
        rect.sizeDelta = new Vector2(700f, 40f);
        return canvasObject;
    }
}
