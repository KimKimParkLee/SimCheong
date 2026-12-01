using UnityEngine;
using System.Collections;
using Esri.ArcGISMapsSDK.Components;
using Esri.ArcGISMapsSDK.Utils;
using Esri.GameEngine.Geometry;
using Esri.ArcGISMapsSDK.Utils.GeoCoord;
using Esri.GameEngine.Extent;
using Unity.Mathematics;
using UnityEngine.XR.ARFoundation;
using System.Collections.Generic;

/// <summary>
/// 현실의 GPS 좌표계와 Unity/ArcGIS 3D 월드 좌표계를 하나의 기준점으로 정렬(앵커링)하고,
/// 그 이후로는 AR 카메라의 실시간 이동(Delta)을 그 기준점 기준 위경도 이동으로 변환해
/// GeoPlayer(ArcGISLocationComponent)를 계속 갱신하는 컨트롤러.
///
/// 핵심 원칙: GPS/나침반은 "최초 1회, 최대한 정확하게" 정렬하는 데 쓰고,
/// 그 이후의 이동/회전은 AR 센서(arTracker)에 맡긴다. GPS를 매 프레임
/// 그대로 믿지 않는 이유는, 도심 환경에서 GPS/나침반이 AR 센서보다 훨씬 불안정하기 때문.
/// 11/24: 대신 걷는 동안 1초마다 GPS로 위치 오차를 천천히 고친다(GpsFollow).
/// 11/25: 좋은 GPS가 연달아 25m 넘게 같은 쪽으로 어긋나면 기준점을 한 번에 옮기고(GpsFollow Snapped),
/// 걸은 길의 GPS 방향과 AR 방향이 크게 다르면 방향도 고친다(HeadingFollow). 11/24 걷기에서 나침반이 약 170° 틀려 보정이 0번이었다.
/// </summary>
public class GeoAnchorController : MonoBehaviour
{
    [SerializeField] private ArcGISMapComponent arcGISMap;
    [SerializeField] private ArcGISLocationComponent playerLocation;
    [SerializeField] private Transform arTracker; // AR Foundation이 실시간으로 움직이는 카메라 트랜스폼
    [SerializeField] private Transform xrOrigin;   // AR 좌표계 전체를 회전시키는 기준 오브젝트
    [SerializeField] private bool useGps = true;
    [SerializeField] private float eyeHeight = 1.6f; // AR 평면으로 폰 높이를 재기 전까지 쓰는 기본값(#180)
    [SerializeField] private double extentRadiusMeters = 1000.0;
    [SerializeField] private float gpsWaitTimeoutSeconds = 10f;
    [SerializeField] private float gpsRetryIntervalSeconds = 5f; // GPS를 못 잡았을 때 다시 시도하기까지 기다리는 시간

    // #180: 바닥 광선은 GeoPlayer(Camera.main)에서 나가고 지형은 평평한 판이라, GeoPlayer 높이가 곧 "폰이 땅에서 얼마나 위에 있나"다.
    // eyeHeight(1.5m 고정)로 두면 폰을 1.3m에 들었을 때 거리가 약 15% 길게 나온다. AR 평면으로 잰 실제 폰 높이(#168
    // GroundPlaneHeight.TryGetPhoneHeight)가 그럴듯한 범위면 몇 초에 걸쳐 그 높이로 옮긴다. 한 번 잰 값은 평면이 잠깐 안 보여도 유지한다.
    // #185: 상한은 1.7m다. 높이를 높게 보면 거리가 길게 나와 경고가 늦어지므로, 높게 틀리는 쪽이 더 위험하다.
    // 11/17 걷기에서 오르막 아래쪽 옛 평면이 뽑혀 폰 높이가 2.0~2.5m로 나왔다(실제 약 1.3~1.4m). 2.2m 상한이면 GeoPlayer가 약 12분간 2m를 넘었다.
    public const float MinPhoneHeight = 0.8f;
    public const float MaxPhoneHeight = 1.7f;
    private const float eyeHeightTimeConstant = 3f; // 초. 걸을 때 폰이 위아래로 흔들리는 것까지 따라가지 않게 천천히 옮긴다
    private const float eyeHeightLogStep = 0.05f;
    private System.Func<float?> phoneHeightSource = () => GroundPlaneHeight.TryGetPhoneHeight(out float meters) ? meters : (float?)null;
    private float? measuredPhoneHeight;
    private float? currentEyeHeight;
    private float lastLoggedEyeHeight = float.NaN;

    /// <summary>지금 GeoPlayer에 쓰는 높이(m). 폰 높이를 아직 못 쟀으면 eyeHeight다.</summary>
    public float CurrentEyeHeight => currentEyeHeight ?? eyeHeight;

    // 시연 전용. 켜면 GPS를 못 잡아도 저장된 좌표로 안내를 시작한다. 실제 위치가 아니므로 사용자 빌드에서는 켜지 않는다 (C-1 Q8).
    [SerializeField] private bool allowFallbackLocation = false;
    // 에디터에서 GPS 실패 안내를 확인할 때만 켠다 (재생 중 끄면 이어서 진행). 폰 빌드에서는 무시된다.
    [SerializeField] private bool editorSimulateGpsFailure = false;
    // 에디터에서 위치 서비스가 꺼진 경우의 안내를 확인할 때만 켠다 (재생 중 끄면 이어서 진행). 폰 빌드에서는 무시된다.
    [SerializeField] private bool editorSimulateLocationServiceOff = false;

    // 이 지역의 나침반 자기편차(magnetic declination) 등을 보정하기 위한 고정 오프셋.
    // 실측을 통해 결정된 값이라, 다른 지역에서 쓸 땐 재조정이 필요할 수 있음.
    [SerializeField] private double compassCorrectionDegrees = -24.0;

    [Header("GPS 초기화 품질 기준")]
    // 이 정확도(미터/도)보다 나쁜 개별 샘플은 평균 계산에서 아예 제외한다.
    [SerializeField] private float maxAcceptableHorizontalAccuracy = 8f;
    [SerializeField] private float maxAcceptableHeadingAccuracy = 15f;
    [SerializeField] private float gpsSampleWindowSeconds = 4f; // 이 시간 동안 샘플을 모은다
    [SerializeField] private float gpsSampleInterval = 0.2f;

    [Header("초기 이동 기반 방향 재확정")]
    // 나침반은 도심에서 크게 틀어질 수 있어서(자기장 교란), 앵커링 직후 사용자가 실제로
    // 몇 미터 걸으면, 그 GPS 이동 방향과 AR이 계산한 이동 방향을 비교해 나침반 오차를
    // 딱 한 번 보정한다. 이후로는 다시 건드리지 않는다(계속 보정하면 오히려 값이 흔들림).
    [SerializeField] private float headingRecalcMinDistance = 3f; // 이만큼 걸어야 재확정 시도
    [SerializeField] private double headingRecalcMaxRadiusMeters = 15f; // 이 이상 튀면 GPS 오류로 간주하고 포기
    [SerializeField] private float headingWaitMaxSeconds = 25f; // 사용자가 안 걸어도, 이 시간 지나면 포기하고 진행 (먹통 방지)
    private bool headingRecalculated = false;
    private Vector3 initialArPositionForHeadingCheck;
    private float headingWaitStartTime;

    private const double MetersPerDegreeLat = 111320.0; // 위도 1도당 거리(m), 지구를 구로 근사한 상수

    // #160: 지도는 범위(원) 안에만 지형이 있다. 위치 정렬 때 한 번만 정하면 시작점에서 반경(씬 값 500m)을 벗어나는 순간
    // 바닥 광선이 아무 데도 안 맞아 탐지가 전부 버려졌다(11/13 실외 15분 걷기: 700m 넘는 곳에서 98%).
    // 사용자가 범위 중심에서 반경의 이 비율만큼 멀어지면 범위 중심만 사용자 위치로 옮긴다(500m면 150m).
    // 지도 원점은 그대로라 월드 좌표와 추적 중인 트랙은 흔들리지 않는다.
    public const double ExtentRecenterFraction = 0.3;
    private double extentCenterEast;  // 시작점 기준 범위 중심(m, 동쪽 +)
    private double extentCenterNorth; // 시작점 기준 범위 중심(m, 북쪽 +)
    private Vector3 arStartPosition; // tracking 기준 좌표(외부 트래커는 기존 world 좌표). 기준점과 현재 위치의 좌표계를 통일한다.
    // 11/25: 걷는 동안 방향을 고칠 때(RotateHeading) 그 순간 위치(시작점 기준 동·북 m)를 여기 두고 arStartPosition을 그 순간 AR 위치로 옮긴다.
    // 그래서 방향을 고쳐도 지금 위치는 그대로고, 그 뒤 이동만 새 방향으로 간다.
    private Vector2 mappedBase;
    private double startLon, startLat;
    private float yawOffsetDegrees; // AR 좌표계 yaw와 실제 나침반 방향 사이의 고정 오프셋
    private bool anchored = false;
    private (double lon, double lat, double heading)? gpsFix; // 비어 있으면 아직 GPS를 못 잡았다

    // 11/24: 걷는 동안 1초마다 GPS로 기준점 오차를 조금씩 고친다(GpsFollow). 이 파일이 있으면 예전처럼 시작 때 한 번만 쓴다.
    public const string GpsFollowOffSwitchFileName = "b_gps_follow_off";
    public const float GpsFollowIntervalSeconds = 1f;
    private const float GpsFollowLogIntervalSeconds = 5f;
    private readonly GpsFollow gpsFollow = new GpsFollow();
    private bool followGps = true;
    private float nextGpsFollowTime;
    private float nextGpsFollowLogTime;
    private double lastGpsFixTimestamp = double.NaN;
    private int gpsApplied, gpsDeadband, gpsStale, gpsTooFar, gpsInaccurate, gpsSnapped;
    private float inaccurateMin = float.PositiveInfinity, inaccurateMax; // 5초간 버린 GPS의 정확도 범위(m)
    private int headingRejected;
    private Vector2 lastGpsError;
    private float lastGpsAccuracy;
    private readonly HeadingFollow headingFollow = new HeadingFollow();

    /// <summary>
    /// 11/24: GPS 보정으로 사용자를 월드에서 delta(수평 m)만큼 옮겼다. 추적 중인 물체·걷는 방향 기록도 같이 옮겨야
    /// 사용자와 물체 사이 거리·속도가 그대로다(OnDeviceDetector → WorldTracker.Shift, HazardWarningManager → WalkingDirection.Shift).
    /// </summary>
    public event System.Action<Vector3> WorldShifted;

    /// <summary>
    /// 11/25: 방향을 고쳐 사용자 위치(pivot, 월드)를 중심으로 세상을 degrees만큼(위에서 봐서 시계 방향 +) 돌렸다.
    /// 추적 중인 물체·걷는 방향 기록도 같이 돌려야 사용자 기준 거리·방향이 그대로다
    /// (OnDeviceDetector → WorldTracker.Rotate, HazardWarningManager → WalkingDirection.Rotate).
    /// </summary>
    public event System.Action<Vector3, float> WorldRotated;

    /// <summary>지금 GPS 보정량(동·북 m). 로그·테스트용.</summary>
    public Vector2 GpsOffset => gpsFollow.Offset;

    public bool IsAnchored => anchored;
    public Transform PlayerTransform => playerLocation.transform;
    public Transform ArTracker => arTracker; // 에디터에서 사용자를 움직일 때 FakeHazardDriver가 쓴다
    public Quaternion CurrentPlayerRotation => playerLocation.transform.rotation;
    public float CurrentYawOffset => yawOffsetDegrees;

    // 앵커링뿐 아니라, 방향 재확정까지 끝나야 true. 로딩 화면이 이 값을 보고 넘어감.
    public bool IsFullyReady => anchored && headingRecalculated;

    // 앵커링 전 단계. 앵커링 뒤의 단계는 anchored와 headingRecalculated로 정해진다 (AnchorPhase).
    private AppPhase preAnchorPhase = AppPhase.CheckingPermission;

    /// <summary>
    /// 위치 쪽 앱 단계. 앱 상태 발행은 C의 AppModeController가 하고, 여기서는 그 재료를 알려준다.
    /// CheckingPermission(권한 대기) -> LocatingGps(S2) -> HoldingStill(S3) -> WalkingToAlign(S4) -> Guiding(S5로 넘어가도 됨).
    /// GPS를 못 잡으면 GpsFailed(E2)에 머물며 다시 시도하고, 잡으면 HoldingStill로 이어간다.
    /// </summary>
    public AppPhase AnchorPhase
    {
        get
        {
            if (!anchored) return preAnchorPhase;
            return headingRecalculated ? AppPhase.Guiding : AppPhase.WalkingToAlign;
        }
    }

    /// <summary>시연 설정이나 에디터에서 Inspector의 폴백 좌표로 진행 중이면 true. 사용자의 실제 위치가 아니다.</summary>
    public bool IsUsingFallbackLocation { get; private set; }

    /// <summary>
    /// 폰의 위치 서비스가 꺼져 있으면 true. AnchorPhase가 GpsFailed일 때 안내를 나누는 데 쓴다.
    /// 이때는 하늘이 트인 곳으로 가도 해결되지 않고, 사용자가 위치 서비스를 켜야 한다. 켜면 바로 false가 된다.
    /// </summary>
    public bool IsLocationServiceOff => useGps && (Application.isEditor ? editorSimulateLocationServiceOff : !Input.location.isEnabledByUser);

    private bool SimulatingGpsFailure => Application.isEditor && (editorSimulateGpsFailure || editorSimulateLocationServiceOff);

    /// <summary>GPS를 못 잡았을 때 저장된 좌표로 진행해도 되는지. 시연 설정, GPS를 끈 설정, 에디터에서만 허용한다.</summary>
    public static bool CanUseFallback(bool allowFallbackLocation, bool useGps, bool isEditor, bool simulatingGpsFailure)
    {
        if (simulatingGpsFailure) return false;
        return allowFallbackLocation || !useGps || isEditor;
    }

    IEnumerator Start()
    {
        // 안드로이드 첫 실행에서 권한 창이 떠 있는 동안 GPS를 켜면 실패하고 폴백 좌표로 넘어간다.
        // 거부 안내(음성·진동)는 PermissionGate가 이미 하므로, 잘못된 좌표로 시작하지 않고 여기서 기다린다.
        // 설정에서 허용하고 앱으로 돌아오면 PermissionGate가 Granted로 바꾸고, 앱을 다시 켜지 않아도 이어서 시작한다.
        yield return new WaitUntil(() => PermissionGate.IsGranted);

        preAnchorPhase = AppPhase.LocatingGps;

        try { followGps = !System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, GpsFollowOffSwitchFileName)); }
        catch (System.Exception) { followGps = true; }
        Debug.Log(followGps
            ? $"[B GPS] 걷는 동안 {GpsFollowIntervalSeconds:F0}초마다 GPS로 기준점 보정(최대 {GpsFollow.MaxRate:F1}m/s)"
            : $"[B GPS] 보정 꺼짐(스위치 {GpsFollowOffSwitchFileName}): 시작 때 한 번만 GPS 사용");

        // 실제 사용자에게는 저장된 좌표로 안내하지 않는다 (C-1 Q8). 사용자는 다른 곳 기준으로 경고가 나오는 걸 알 수 없다.
        // GPS를 잡을 때까지 다시 시도하고, 그동안 AnchorPhase로 실패를 알린다.
        while (true)
        {
            if (useGps && !SimulatingGpsFailure && Input.location.isEnabledByUser) yield return AcquireGps();
            if (gpsFix.HasValue || CanUseFallback(allowFallbackLocation, useGps, Application.isEditor, SimulatingGpsFailure)) break;

            if (preAnchorPhase != AppPhase.GpsFailed)
            {
                preAnchorPhase = AppPhase.GpsFailed;
                Debug.LogWarning("[GeoAnchor] GPS 실패 - 안내를 시작하지 않고 다시 시도");
            }
            yield return new WaitForSeconds(gpsRetryIntervalSeconds);
        }

        double lon, lat, heading;
        if (gpsFix.HasValue)
        {
            (lon, lat, heading) = gpsFix.Value;
        }
        else
        {
            // 에디터 테스트와 시연 전용. Inspector에 미리 세팅해둔 좌표를 쓴다.
            Debug.Log("[GeoAnchor] GPS 미사용/실패 - Inspector 폴백 위치 사용");
            var fallback = playerLocation.Position;
            lon = fallback.X;
            lat = fallback.Y;
            heading = playerLocation.Rotation.Heading;
            if (lon == 0 && lat == 0)
            {
                Debug.LogError("[GeoAnchor] 폴백 위경도가 설정 안 됨 - 중단");
                preAnchorPhase = AppPhase.GpsFailed;
                yield break;
            }
            IsUsingFallbackLocation = true;
        }

        startLon = lon;
        startLat = lat;

        // ArcGIS 지도 원점과 초기 반경 설정
        arcGISMap.OriginPosition = new ArcGISPoint(lon, lat, 0, ArcGISSpatialReference.WGS84());
        arcGISMap.EnableExtent = true;
        SetExtentCenter(lon, lat, 0.0, 0.0);

        playerLocation.Position = new ArcGISPoint(lon, lat, CurrentEyeHeight, ArcGISSpatialReference.WGS84());
        playerLocation.Rotation = new ArcGISRotation(heading, 0, 0);

        // 지도 로딩 전에 미리 알린다. 안내를 듣고 멈출 시간이 있어야 아래 안정화 확인이 빨리 끝난다.
        preAnchorPhase = AppPhase.HoldingStill;

        yield return new WaitForSeconds(1.5f); // 지도/타일 로딩 시간 확보

#if UNITY_EDITOR
        yield return new WaitForSeconds(0.5f);
#else
        // 실기기: AR 트래킹이 완전히 안정될 때까지 대기 (1초간 거의 안 움직여야 통과).
        // 흔들리는 채로 기준점을 잡으면 그 오차가 이후 계속 누적되기 때문.
        Vector3 lastCheckedPos = arTracker.position;
        float stableTime = 0f;
        const float requiredStableSeconds = 1.0f;
        const float stabilityThreshold = 0.05f;
        while (stableTime < requiredStableSeconds)
        {
            yield return new WaitForSeconds(0.1f);
            if (ARSession.state != ARSessionState.SessionTracking)
            {
                stableTime = 0f;
                continue;
            }
            float moved = Vector3.Distance(arTracker.position, lastCheckedPos);
            stableTime = moved < stabilityThreshold ? stableTime + 0.1f : 0f;
            lastCheckedPos = arTracker.position;
        }
#endif

        Debug.Log("[GeoAnchor] AR 안정화 확인 완료, 기준점 설정 시작");

        // 이 시점의 AR yaw와, GPS/나침반이 알려준 실제 방향(heading) 사이의 차이를
        // 고정 오프셋(yawOffsetDegrees)으로 저장. 이후 모든 AR 이동/회전은 이 오프셋을 거쳐
        // 실제 나침반 방향 기준으로 변환된다.
        xrOrigin.position = playerLocation.transform.position;
        float arStartYaw = GetArTrackingRotation().eulerAngles.y;
        yawOffsetDegrees = Mathf.DeltaAngle(arStartYaw, (float)heading);
        xrOrigin.rotation = Quaternion.Euler(0f, yawOffsetDegrees, 0f);

        arStartPosition = GetArTrackingPosition();
        anchored = true;
        initialArPositionForHeadingCheck = arStartPosition;
        headingWaitStartTime = Time.time;

        Debug.Log($"[GeoAnchor] XR Origin 앵커링 완료: pos={xrOrigin.position}, rot={xrOrigin.eulerAngles}, yawOffset={yawOffsetDegrees:F1}");
    }

    // GPS와 나침반을 잠깐 샘플링해서 gpsFix에 넣는다. 신호를 못 잡으면 gpsFix는 비어 있다.
    private IEnumerator AcquireGps()
    {
        double lon = 0, lat = 0, heading = 0;

        // 다시 시도할 때 이미 켜져 있으면 그대로 둔다. 실패했거나 꺼져 있을 때만 다시 켠다.
        LocationServiceStatus status = Input.location.status;
        if (status != LocationServiceStatus.Running && status != LocationServiceStatus.Initializing)
        {
            Input.location.Start(1f, 0.1f);
        }
        Input.compass.enabled = true;

        // GPS가 "초기화 중" 상태를 벗어날 때까지 대기 (최대 gpsWaitTimeoutSeconds)
        float waited = 0f;
        while (Input.location.status == LocationServiceStatus.Initializing && waited < gpsWaitTimeoutSeconds)
        {
            yield return new WaitForSeconds(0.5f);
            waited += 0.5f;
        }

        if (Input.location.status == LocationServiceStatus.Running)
        {
            // 단발성 측정 대신, 일정 시간 동안 여러 샘플을 모아 품질 기준을 통과한 것만 채택.
            // 위치와 방향을 서로 독립적인 품질 게이트로 각각 판단한다.
            List<(double lon, double lat)> locSamples = new List<(double, double)>();
            List<double> headingSamples = new List<double>();

            float sampleTimer = 0f;
            while (sampleTimer < gpsSampleWindowSeconds)
            {
                var data = Input.location.lastData;
                if (data.horizontalAccuracy > 0f && data.horizontalAccuracy <= maxAcceptableHorizontalAccuracy)
                {
                    locSamples.Add((data.longitude, data.latitude));
                }

                float headAcc = Input.compass.headingAccuracy;
                if (headAcc >= 0f && headAcc <= maxAcceptableHeadingAccuracy)
                {
                    headingSamples.Add(Input.compass.trueHeading);
                }

                yield return new WaitForSeconds(gpsSampleInterval);
                sampleTimer += gpsSampleInterval;
            }

            // 위치: 품질 통과 샘플의 평균. 통과한 게 하나도 없으면 마지막 raw 값으로 폴백(경고 로그)
            if (locSamples.Count > 0)
            {
                lon = 0; lat = 0;
                foreach (var s in locSamples) { lon += s.lon; lat += s.lat; }
                lon /= locSamples.Count;
                lat /= locSamples.Count;
            }
            else
            {
                var data = Input.location.lastData;
                if (data.horizontalAccuracy <= 0f || (data.longitude == 0f && data.latitude == 0f))
                {
                    Debug.LogWarning("[GeoAnchor] 위치 신호를 아직 못 잡음");
                    yield break;
                }
                lon = data.longitude;
                lat = data.latitude;
                Debug.LogWarning($"[GeoAnchor] 위치 정확도 기준 미달 - raw 값 사용 (정확도={data.horizontalAccuracy:F1}m)");
            }

            // 방향: 각도는 단순 평균이 안 되므로(0도/360도 경계 문제), sin/cos 성분을 따로
            // 더한 뒤 다시 각도로 되돌리는 "원형 평균"을 사용한다.
            if (headingSamples.Count > 0)
            {
                double sumSin = 0, sumCos = 0;
                foreach (var h in headingSamples)
                {
                    sumSin += System.Math.Sin(h * System.Math.PI / 180.0);
                    sumCos += System.Math.Cos(h * System.Math.PI / 180.0);
                }
                heading = System.Math.Atan2(sumSin, sumCos) * 180.0 / System.Math.PI;
                if (heading < 0) heading += 360.0;
            }
            else
            {
                heading = Input.compass.trueHeading;
                Debug.LogWarning("[GeoAnchor] 방향 정확도 기준 미달 - raw 값 사용");
            }

            heading += compassCorrectionDegrees;
            heading = ((heading % 360.0) + 360.0) % 360.0;

            gpsFix = (lon, lat, heading);
            Debug.Log($"[GeoAnchor] GPS 획득: lon={lon:F6}, lat={lat:F6}, heading(보정후)={heading:F1}, 위치샘플={locSamples.Count}, 방향샘플={headingSamples.Count}");
            PerformanceHUD.Instance?.ReportGps(true);
        }
    }

    /// <summary>
    /// 앵커링 직후, 사용자가 실제로 몇 미터 이동하면 딱 한 번 호출되어 yawOffsetDegrees를
    /// 보정한다. 나침반 기반 초기 방향이 부정확할 수 있다는 한계를, "실제 GPS 이동 방향"이라는
    /// 더 신뢰할 수 있는 정보로 사후 보정하는 절차. headingRecalculated가 true가 되면 이후
    /// 다시는 실행되지 않는다(반복 보정은 오히려 값을 흔들리게 만든다).
    /// </summary>
    private void TryRecalculateHeadingFromMovement()
    {
        if (headingRecalculated) return;

        // 사용자가 안 걷는 경우를 대비한 안전장치: 일정 시간 지나면 포기하고 나침반 값으로 진행
        // 11/25: 안내는 시작하되, 걷는 동안 HeadingFollow가 걸은 길의 GPS 방향으로 다시 확인한다.
        if (Time.time - headingWaitStartTime > headingWaitMaxSeconds)
        {
            headingRecalculated = true;
            Debug.LogWarning("[GeoAnchor] 방향 재확정 타임아웃 - 나침반 값으로 진행(걷는 동안 GPS로 다시 확인)");
            return;
        }

        float movedSinceAnchor = Vector3.Distance(GetArTrackingPosition(), initialArPositionForHeadingCheck);
        if (movedSinceAnchor < headingRecalcMinDistance) return;

        // 지금까지의 나침반 기반 yawOffset으로 계산한 "AR이 생각하는 이동 방향"
        Vector3 worldDelta = GetMappedArDisplacement();

        if (Input.location.status != LocationServiceStatus.Running)
        {
            headingRecalculated = true; // GPS 자체가 없으면 보정 불가, 포기
            return;
        }
        var data = Input.location.lastData;
        if (data.horizontalAccuracy <= 0f || data.horizontalAccuracy > 10f)
        {
            return; // 아직 정확도가 나쁘면, 다음 프레임에 다시 시도
        }

        // 실제 GPS 위경도 변화로부터, "진짜 이동한 방향"을 미터 단위로 계산
        double metersPerDegreeLon = MetersPerDegreeLat * System.Math.Cos(startLat * System.Math.PI / 180.0);
        double dLon = data.longitude - startLon;
        double dLat = data.latitude - startLat;
        double gpsMovedX = dLon * metersPerDegreeLon;
        double gpsMovedZ = dLat * MetersPerDegreeLat;
        Vector2 gpsMovedVec = new Vector2((float)gpsMovedX, (float)gpsMovedZ);

        if (gpsMovedVec.magnitude < headingRecalcMinDistance * 0.6f)
        {
            return; // GPS 이동량이 아직 충분히 안 쌓임, 더 기다림
        }
        if (gpsMovedVec.magnitude > headingRecalcMaxRadiusMeters)
        {
            // GPS 자체가 비정상적으로 튄 것으로 의심되는 경우 - 보정 없이 나침반 값 유지
            headingRecalculated = true;
            Debug.LogWarning("[GeoAnchor] GPS 이동량 비정상 - 방향 재계산 포기, 나침반 값 유지");
            return;
        }

        // "AR이 계산한 이동 방향"과 "GPS가 알려준 실제 이동 방향"의 각도 차이 = 나침반 오차.
        // 이 오차만큼 yawOffsetDegrees를 한 번 보정한다.
        float arHeadingDeg = Mathf.Atan2(worldDelta.x, worldDelta.z) * Mathf.Rad2Deg;
        float gpsHeadingDeg = Mathf.Atan2(gpsMovedVec.x, gpsMovedVec.y) * Mathf.Rad2Deg;
        float correction = Mathf.DeltaAngle(arHeadingDeg, gpsHeadingDeg);

        RotateHeading(correction);
        headingRecalculated = true;

        Debug.Log($"[GeoAnchor] 이동 기반 방향 재확정 완료: 보정량={correction:F1}도, 새 yawOffset={yawOffsetDegrees:F1}");
    }

    /// <summary>
    /// 매 프레임: AR 센서가 감지한 이동/회전을, 앵커링 시점의 yawOffset을 적용해
    /// 실제 위경도/방향으로 변환하고 GeoPlayer에 반영한다. 이 프로젝트의 "이동" 자체를
    /// 담당하는 핵심 루프.
    /// </summary>
    void LateUpdate()
    {
        if (!anchored || arTracker == null) return;

        TryRecalculateHeadingFromMovement();

        Vector3 worldDelta = GetMappedArDisplacement();

        double metersPerDegreeLon = MetersPerDegreeLat * System.Math.Cos(startLat * System.Math.PI / 180.0);
        if (System.Math.Abs(metersPerDegreeLon) < 0.0001) return;

        FollowGps(worldDelta, metersPerDegreeLon);

        // 시작점 기준 사용자 위치(m) = AR 이동 + GPS 보정
        double east = worldDelta.x + gpsFollow.Offset.x;
        double north = worldDelta.z + gpsFollow.Offset.y;
        double newLon = startLon + (east / metersPerDegreeLon);
        double newLat = startLat + (north / MetersPerDegreeLat);
        if (double.IsNaN(newLon) || double.IsNaN(newLat)) return;

        playerLocation.Position = new ArcGISPoint(newLon, newLat, StepEyeHeight(Time.unscaledDeltaTime), ArcGISSpatialReference.WGS84());

        if (ShouldRecenterExtent(east - extentCenterEast, north - extentCenterNorth, extentRadiusMeters))
        {
            SetExtentCenter(newLon, newLat, east, north);
            Debug.Log($"[GeoAnchor] 지도 범위 중심을 사용자 위치로 옮김: 시작점에서 동 {east:F0}m·북 {north:F0}m (반경 {extentRadiusMeters:F0}m)");
        }

        // ArcGIS의 pitch 표현 방식(0=바닥, 90=수평)에 맞추기 위해 변환
        Quaternion currentRotation = GetMappedArRotation();
        float rawPitch = currentRotation.eulerAngles.x;
        float signedPitch = rawPitch > 180f ? rawPitch - 360f : rawPitch;
        playerLocation.Rotation = new ArcGISRotation(currentRotation.eulerAngles.y, 90f - signedPitch, 0);
    }

    // 11/24: AR 위치를 기록하고, 1초마다 GPS를 하나 반영하고, 보정을 한 프레임만큼 옮긴다(GpsFollow).
    // 방향 재확정(TryRecalculateHeadingFromMovement)은 시작점 GPS와 AR 이동을 비교하므로 끝난 뒤에만 고친다.
    private void FollowGps(Vector3 worldDelta, double metersPerDegreeLon)
    {
        double unixNow = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        gpsFollow.RecordPosition(unixNow, new Vector2(worldDelta.x, worldDelta.z));
        if (!followGps || !useGps || IsUsingFallbackLocation || !headingRecalculated) return;

        float now = Time.realtimeSinceStartup;
        if (now >= nextGpsFollowTime)
        {
            nextGpsFollowTime = now + GpsFollowIntervalSeconds;
            ReadGpsForFollow(unixNow, metersPerDegreeLon);
        }

        Vector2 moved = gpsFollow.Step(Time.unscaledDeltaTime);
        if (moved != Vector2.zero) WorldShifted?.Invoke(new Vector3(moved.x, 0f, moved.y));

        if (now >= nextGpsFollowLogTime)
        {
            nextGpsFollowLogTime = now + GpsFollowLogIntervalSeconds;
            string inaccurateRange = gpsInaccurate > 0 ? $"({inaccurateMin:F0}~{inaccurateMax:F0}m)" : "";
            string heading = headingFollow.LastEstimate.HasValue ? $"{headingFollow.LastEstimate.Value:F0}°" : "없음";
            Debug.Log($"[B GPS] 보정 동 {gpsFollow.Offset.x:F1}·북 {gpsFollow.Offset.y:F1}m(목표 동 {gpsFollow.Target.x:F1}·북 {gpsFollow.Target.y:F1}m) | " +
                      $"마지막 차이 {lastGpsError.magnitude:F1}m(동 {lastGpsError.x:F1}·북 {lastGpsError.y:F1}) 정확도 {lastGpsAccuracy:F1}m | " +
                      $"5초간 반영 {gpsApplied}·작음 {gpsDeadband}·늦음 {gpsStale}·튐 {gpsTooFar}·옮김 {gpsSnapped}·부정확 {gpsInaccurate}{inaccurateRange} | " +
                      $"방향 추정 {headingFollow.EstimateCount}개 최근 {heading}·버림 {headingRejected} yaw {yawOffsetDegrees:F1}");
            gpsApplied = gpsDeadband = gpsStale = gpsTooFar = gpsInaccurate = gpsSnapped = headingRejected = 0;
            inaccurateMin = float.PositiveInfinity;
            inaccurateMax = 0f;
        }
    }

    // 11/25: 방향(yaw)을 degrees만큼 고친다. 지금 위치(mappedBase)는 그대로 두고 그 뒤 이동만 새 방향으로 가게,
    // 이 순간의 AR 위치를 새 기준(arStartPosition)으로 잡는다. 트랙·걷는 방향 기록은 사용자 위치 중심으로 같이 돌린다(WorldRotated).
    private void RotateHeading(float degrees)
    {
        if (Mathf.Approximately(degrees, 0f)) return;
        Vector3 here = GetMappedArDisplacement();
        mappedBase = new Vector2(here.x, here.z);
        arStartPosition = GetArTrackingPosition();
        yawOffsetDegrees += degrees;
        if (playerLocation != null) WorldRotated?.Invoke(playerLocation.transform.position, degrees);
    }

    private void ReadGpsForFollow(double unixNow, double metersPerDegreeLon)
    {
        if (Input.location.status != LocationServiceStatus.Running) return;
#if !UNITY_EDITOR
        if (ARSession.state != ARSessionState.SessionTracking) return; // AR 위치가 튀는 중에는 비교하지 않는다
#endif
        LocationInfo data = Input.location.lastData;
        if (data.timestamp == lastGpsFixTimestamp) return; // 새 GPS가 아직 안 왔다
        lastGpsFixTimestamp = data.timestamp;
        if (data.horizontalAccuracy <= 0f || data.horizontalAccuracy > maxAcceptableHorizontalAccuracy)
        {
            gpsInaccurate++;
            if (data.horizontalAccuracy > 0f)
            {
                inaccurateMin = Mathf.Min(inaccurateMin, data.horizontalAccuracy);
                inaccurateMax = Mathf.Max(inaccurateMax, data.horizontalAccuracy);
            }
            return;
        }

        Vector2 gps = new Vector2(
            (float)((data.longitude - startLon) * metersPerDegreeLon),
            (float)((data.latitude - startLat) * MetersPerDegreeLat));
        lastGpsAccuracy = data.horizontalAccuracy;
        switch (gpsFollow.AddReading(unixNow, data.timestamp, gps, data.horizontalAccuracy, out lastGpsError))
        {
            case GpsFollow.Result.Applied: gpsApplied++; break;
            case GpsFollow.Result.InDeadband: gpsDeadband++; break;
            case GpsFollow.Result.Stale: gpsStale++; break;
            case GpsFollow.Result.TooFar: gpsTooFar++; break;
            case GpsFollow.Result.Snapped:
                gpsSnapped++;
                Debug.LogWarning($"[B GPS] 기준점을 GPS로 옮김: 동 {lastGpsError.x:F1}·북 {lastGpsError.y:F1}m 정확도 {data.horizontalAccuracy:F1}m " +
                                 $"(GPS가 연달아 {GpsFollow.MaxErrorMeters:F0}m 넘게 같은 쪽으로 어긋남)");
                break;
        }

        // 걸은 길의 GPS 방향과 AR 방향 비교(HeadingFollow). AR 위치는 보정 전 값이라 위의 보정·옮김과 상관없다.
        if (!gpsFollow.TryGetPositionAt(data.timestamp, out Vector2 arAtFix)) return;
        switch (headingFollow.AddFix(data.timestamp, gps, arAtFix, data.horizontalAccuracy, out float correction))
        {
            case HeadingFollow.Result.Rejected: headingRejected++; break;
            case HeadingFollow.Result.Apply:
                float before = yawOffsetDegrees;
                RotateHeading(correction);
                Debug.LogWarning($"[B GPS 방향] 걸은 길의 GPS 방향과 AR 방향이 {correction:F0}° 달라 방향을 고침: yaw {before:F1} → {yawOffsetDegrees:F1} " +
                                 $"(GPS {HeadingFollow.MinGpsBaseline:F0}m 넘게 걸은 구간 {HeadingFollow.RequiredEstimates}개가 {HeadingFollow.AgreeDegrees:F0}° 안에서 같음)");
                break;
        }
    }

    // GeoPlayer 높이를 한 프레임만큼 폰 높이 쪽으로 옮기고 돌려준다(#180).
    private float StepEyeHeight(float deltaTime)
    {
        float? phone = phoneHeightSource?.Invoke();
        if (phone.HasValue && phone.Value >= MinPhoneHeight && phone.Value <= MaxPhoneHeight) measuredPhoneHeight = phone.Value;

        float target = measuredPhoneHeight ?? eyeHeight;
        float current = SmoothEyeHeight(CurrentEyeHeight, target, deltaTime);
        currentEyeHeight = current;

        if (float.IsNaN(lastLoggedEyeHeight) || Mathf.Abs(current - lastLoggedEyeHeight) >= eyeHeightLogStep)
        {
            lastLoggedEyeHeight = current;
            string source = measuredPhoneHeight.HasValue ? $"AR 평면 폰 높이 {measuredPhoneHeight.Value:F2}m" : "기본값";
            Debug.Log($"[B 높이] GeoPlayer 높이 {current:F2}m ({source})");
        }
        return current;
    }

    /// <summary>높이를 시간 상수 eyeHeightTimeConstant로 목표 쪽으로 옮긴다(#180).</summary>
    public static float SmoothEyeHeight(float current, float target, float deltaTime)
    {
        if (deltaTime <= 0f) return current;
        float alpha = 1f - Mathf.Exp(-deltaTime / eyeHeightTimeConstant);
        return Mathf.Lerp(current, target, alpha);
    }

    /// <summary>범위 중심에서 사용자까지(동·북, m)가 반경의 ExtentRecenterFraction을 넘었는지(#160).</summary>
    public static bool ShouldRecenterExtent(double eastFromCenter, double northFromCenter, double radiusMeters)
    {
        double limit = radiusMeters * ExtentRecenterFraction;
        return eastFromCenter * eastFromCenter + northFromCenter * northFromCenter > limit * limit;
    }

    // 지도 범위(원)의 중심을 정한다. Extent에서 받은 객체를 고쳐 다시 넣으면 SDK가 같은 객체라 바뀌지 않은 것으로 보고 무시한다.
    // 그래서 예전 코드의 반경(extentRadiusMeters)은 실제로 쓰이지 않고 씬의 지도 범위 값이 쓰였다(둘 다 500m). 새 객체를 넣는다.
    private void SetExtentCenter(double lon, double lat, double eastFromStart, double northFromStart)
    {
        extentCenterEast = eastFromStart;
        extentCenterNorth = northFromStart;
        arcGISMap.Extent = new ArcGISExtentInstanceData
        {
            GeographicCenter = new ArcGISPoint(lon, lat, 0, ArcGISSpatialReference.WGS84()).ToInstanceData(),
            ExtentShape = MapExtentShapes.Circle,
            ShapeDimensions = new double2(extentRadiusMeters, 0),
            UseOriginAsCenter = false,
        };
    }

    // 자식 카메라의 world pose에는 xrOrigin의 회전이 이미 포함되어 있다.
    // 먼저 tracking 좌표로 되돌려야 아래 지도 방향 보정이 한 번만 적용된다.
    // Camera Offset 등 중간 부모도 포함하기 위해 localPosition/localRotation 대신 origin 기준으로 읽는다.
    private Vector3 GetArTrackingPosition()
    {
        return xrOrigin != null && arTracker.IsChildOf(xrOrigin)
            ? xrOrigin.InverseTransformPoint(arTracker.position)
            : arTracker.position;
    }

    private Quaternion GetArTrackingRotation()
    {
        return xrOrigin != null && arTracker.IsChildOf(xrOrigin)
            ? Quaternion.Inverse(xrOrigin.rotation) * arTracker.rotation
            : arTracker.rotation;
    }

    private Vector3 GetMappedArDisplacement()
    {
        return new Vector3(mappedBase.x, 0f, mappedBase.y) + Quaternion.Euler(0f, yawOffsetDegrees, 0f) * (GetArTrackingPosition() - arStartPosition);
    }

    private Quaternion GetMappedArRotation()
    {
        return Quaternion.Euler(0f, yawOffsetDegrees, 0f) * GetArTrackingRotation();
    }

    // 특정 시점의 AR/월드 상태를 스냅샷으로 저장. OnDeviceDetector가 카메라 캡처 시점의
    // 좌표계를 나중에(추론 완료 후) 재현하기 위해 사용한다.
    public struct AnchorSnapshot
    {
        public Vector3 arTrackerPos;
        public Vector3 playerWorldPos;
        public float yawOffsetDegrees;
    }

    public AnchorSnapshot CaptureSnapshot()
    {
        return new AnchorSnapshot
        {
            arTrackerPos = arTracker.position,
            playerWorldPos = playerLocation.transform.position,
            yawOffsetDegrees = yawOffsetDegrees
        };
    }

    public static Vector3 ConvertArLocalOffsetToWorld(AnchorSnapshot snap, Vector3 arLocalPointFromTracker)
    {
        Quaternion yawOnlyOffset = Quaternion.Euler(0f, snap.yawOffsetDegrees, 0f);
        Vector3 offsetFromTracker = arLocalPointFromTracker - snap.arTrackerPos;
        return snap.playerWorldPos + yawOnlyOffset * offsetFromTracker;
    }

    public static Vector3 ConvertArLocalDirectionToWorld(AnchorSnapshot snap, Vector3 arLocalDirection)
    {
        return Quaternion.Euler(0f, snap.yawOffsetDegrees, 0f) * arLocalDirection;
    }

    // 수동 방향 확정(시연용): Origin에 반영된 방향은 유지하고 추가 방향 보정을 해제한다.
    public void ManualConfirmHeadingToCurrentDirection()
    {
        // 기존 구현의 offset=0은 카메라 world pose를 그대로 쓰는 의미였다.
        // tracking 좌표를 쓰는 자식 카메라는 Origin의 yaw를 한 번 적용해야 같은 방향을 유지한다.
        yawOffsetDegrees = xrOrigin != null && arTracker != null && arTracker.IsChildOf(xrOrigin)
            ? Mathf.DeltaAngle(0f, xrOrigin.eulerAngles.y)
            : 0f;
        headingRecalculated = true; // 자동 보정 로직(TryRecalculateHeadingFromMovement)이 이후 다시 안 건드리게 잠금

        Debug.Log("[GeoAnchor] 수동 방향 확정: 현재 보는 방향을 기준으로 확정");
    }
}
