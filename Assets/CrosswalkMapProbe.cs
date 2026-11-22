using System.Collections.Generic;
using Esri.ArcGISMapsSDK.Components;
using UnityEngine;

/// <summary>
/// A-24: 걷는 동안 지도(오픈스트리트맵) 횡단보도가 앞쪽 가까이에 있으면 로그를 남긴다. 지금은 로그만 남기고 안내는 하지 않는다.
/// 안내로 쓰려면 B(판정)·C(음성)와 계약을 정해야 한다. 먼저 걷기 로그로 지도 위치가 실제와 맞는지 본다.
///
/// - 앱 시작 때 스스로 생성된다(ArCameraConfigProbe와 같은 방식). 씬은 안 고친다.
/// - 위치 정렬이 끝난 뒤(IsFullyReady) 1초마다 사용자 위치(GeoPlayer의 위도·경도)와 보는 방향으로 찾는다.
/// - 같은 횡단보도는 RepeatSeconds 안에 다시 남기지 않는다.
/// - 예: [A 지도 횡단보도] 앞 18m 방향 -12° 신호등 있음 (#231) | 위치 35.840946,127.131081 보는 방향 68°
/// </summary>
public class CrosswalkMapProbe : MonoBehaviour
{
    public const string ResourcePath = "Maps/crosswalks_jeonju";
    public const float MinMeters = 5f;        // 이보다 가까우면 이미 그 앞이거나 GPS 오차 안이다
    public const float MaxMeters = 25f;       // GPS 오차(6~12m)보다 충분히 멀리서 한 번 알린다
    public const float HalfAngleDegrees = 35f;
    private const float CheckSeconds = 1f;
    private const float RepeatSeconds = 60f;

    private static CrosswalkMapProbe instance;

    private List<CrosswalkMap.Crossing> crossings;
    private GeoAnchorController anchor;
    private ArcGISLocationComponent playerLocation;
    private readonly Dictionary<int, float> lastLogged = new Dictionary<int, float>();
    private float nextCheck;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateOnStartup()
    {
        if (instance != null) return;
        var host = new GameObject("CrosswalkMapProbe");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<CrosswalkMapProbe>();
        host.AddComponent<CrosswalkMapView>(); // A-25: 개발자 모드 지도 화면에 표시만
        host.AddComponent<CrosswalkSignalGuide>(); // A-32: 측정한 신호 주기로 횡단보도 신호 안내
    }

    /// <summary>A-32: 마지막으로 읽은 사용자 위치(위도·경도)와 보는 방향(북쪽 기준 시계 방향). 위치 정렬 전이면 HasUserPosition=false.</summary>
    public static bool HasUserPosition { get; private set; }
    public static double UserLat { get; private set; }
    public static double UserLon { get; private set; }
    public static float UserHeading { get; private set; }

    /// <summary>읽은 횡단보도 목록. Start 전에는 null.</summary>
    public IReadOnlyList<CrosswalkMap.Crossing> Crossings => crossings;

    /// <summary>
    /// A-28: 이 반경 안에 지도 횡단보도가 있는지. 없으면 카메라 횡단보도 모델을 드물게만 돌린다(CameraObjectDetector).
    /// GPS 오차(6~12m) + 횡단보도 모델이 잡는 거리(약 10~15m) + 1초에 걷는 거리보다 넉넉하게 잡았다.
    /// </summary>
    public const float NearbyMeters = 50f;

    /// <summary>true = 50m 안에 지도 횡단보도가 있음, false = 없음, null = 모름(위치 정렬 전·지도 없음). 1초마다 바뀐다.</summary>
    public static bool? CrosswalkNearby { get; private set; }

    void OnDestroy()
    {
        if (instance == this) instance = null;
        CrosswalkNearby = null;
        HasUserPosition = false;
    }

    void OnDisable()
    {
        CrosswalkNearby = null; // 지도가 비어 꺼지면 "모름" → 횡단보도 모델은 평소대로
        HasUserPosition = false;
    }

    void Start()
    {
        var asset = Resources.Load<TextAsset>(ResourcePath);
        crossings = CrosswalkMap.Parse(asset != null ? asset.text : null);
        Debug.Log($"[A 지도 횡단보도] 지도 횡단보도 {crossings.Count}개 읽음 (© OpenStreetMap contributors)");
        if (crossings.Count == 0) enabled = false; // 목록이 비면 CrosswalkMapView도 아무것도 안 그린다
    }

    void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextCheck) return;
        nextCheck = now + CheckSeconds;

        if (anchor == null) anchor = FindFirstObjectByType<GeoAnchorController>(FindObjectsInactive.Include);
        if (anchor == null || !anchor.IsFullyReady) { CrosswalkNearby = null; HasUserPosition = false; return; }
        if (playerLocation == null) playerLocation = anchor.PlayerTransform.GetComponent<ArcGISLocationComponent>();
        if (playerLocation == null || playerLocation.Position == null) { CrosswalkNearby = null; HasUserPosition = false; return; }

        double lon = playerLocation.Position.X;
        double lat = playerLocation.Position.Y;
        float heading = HeadingOf(anchor.PlayerTransform.forward);
        UserLat = lat;
        UserLon = lon;
        UserHeading = heading;
        HasUserPosition = true;
        CrosswalkNearby = CrosswalkMap.AnyWithin(crossings, lat, lon, NearbyMeters);

        if (!CrosswalkMap.TryFindAhead(crossings, lat, lon, heading, MinMeters, MaxMeters, HalfAngleDegrees, out CrosswalkMap.Nearby near)) return;
        if (lastLogged.TryGetValue(near.Index, out float last) && now - last < RepeatSeconds) return;
        lastLogged[near.Index] = now;
        Debug.Log(Format(near, lat, lon, heading));
    }

    /// <summary>월드 방향 벡터를 북쪽 기준 시계 방향 각도(도)로 바꾼다. ArcGIS 월드는 +Z가 북쪽, +X가 동쪽이다.</summary>
    public static float HeadingOf(Vector3 forward)
    {
        float degrees = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        return degrees < 0f ? degrees + 360f : degrees;
    }

    public static string Format(CrosswalkMap.Nearby near, double lat, double lon, float heading)
    {
        return $"[A 지도 횡단보도] 앞 {near.Meters:F0}m 방향 {near.BearingOff:F0}° {CrosswalkMap.KindName(near.Kind)} (#{near.Index})"
            + $" | 위치 {lat:F6},{lon:F6} 보는 방향 {heading:F0}°";
    }
}
