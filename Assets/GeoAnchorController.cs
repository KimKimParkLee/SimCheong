using UnityEngine;
using System.Collections;
using Esri.ArcGISMapsSDK.Components;
using Esri.GameEngine.Geometry;
using Esri.ArcGISMapsSDK.Utils.GeoCoord;
using Esri.GameEngine.Extent;
using Unity.Mathematics;
using UnityEngine.XR.ARFoundation;
using System.Collections.Generic;

public class GeoAnchorController : MonoBehaviour
{
    [SerializeField] private ArcGISMapComponent arcGISMap;
    [SerializeField] private ArcGISLocationComponent playerLocation;
    [SerializeField] private Transform arTracker;
    [SerializeField] private Transform xrOrigin;
    [SerializeField] private bool useGps = true;
    [SerializeField] private float eyeHeight = 1.6f;
    [SerializeField] private double extentRadiusMeters = 1000.0;
    [SerializeField] private float gpsWaitTimeoutSeconds = 10f;
    [SerializeField] private double compassCorrectionDegrees = -24.0; // 앵커링 시점, heading에 딱 한 번 적용됨

    [Header("GPS 이동 기반 방향 재계산 (현재 비활성화 - NudgeCompassCorrection 버튼으로 수동 조정 중)")]
    [SerializeField] private bool enableGpsHeadingRecalc = false;
    [SerializeField] private float minStepForSample = 1.0f;
    [SerializeField] private int maxSamples = 6;
    [SerializeField] private int minSamplesBeforeCheck = 4;
    [SerializeField] private double bearingConsistencyToleranceDeg = 20.0;

    private const double MetersPerDegreeLat = 111320.0;
    private Vector3 arStartPosition;
    private double startLon, startLat;
    private float yawOffsetDegrees;
    private bool anchored = false;
    private double lastFixLon, lastFixLat;
    private bool hasLastFix = false;
    private readonly List<double> recentBearings = new List<double>();
    private bool headingLocked = false;

    public bool IsAnchored => anchored;
    public Transform PlayerTransform => playerLocation.transform;
    public Quaternion CurrentPlayerRotation => playerLocation.transform.rotation;
    public float CurrentYawOffset => yawOffsetDegrees;

    IEnumerator Start()
    {
        double lon = 0, lat = 0, heading = 0;
        bool gotGps = false;

        if (useGps && Input.location.isEnabledByUser)
        {
            Input.location.Start(1f, 0.1f);
            Input.compass.enabled = true;
            float waited = 0f;
            while (Input.location.status == LocationServiceStatus.Initializing && waited < gpsWaitTimeoutSeconds)
            {
                yield return new WaitForSeconds(0.5f);
                waited += 0.5f;
            }
            if (Input.location.status == LocationServiceStatus.Running)
            {
                var data = Input.location.lastData;
                lon = data.longitude;
                lat = data.latitude;

                // 원형 평균으로 나침반 순간 오차 완화
                double sumSin = 0, sumCos = 0;
                for (int i = 0; i < 10; i++)
                {
                    double h = Input.compass.trueHeading;
                    sumSin += System.Math.Sin(h * System.Math.PI / 180.0);
                    sumCos += System.Math.Cos(h * System.Math.PI / 180.0);
                    yield return new WaitForSeconds(0.1f);
                }
                heading = System.Math.Atan2(sumSin, sumCos) * 180.0 / System.Math.PI;
                if (heading < 0) heading += 360.0;

                // 이 장소의 나침반 오차 보정 (예전 -24도 실측으로 찾았던 값)
                heading += compassCorrectionDegrees;
                heading = ((heading % 360.0) + 360.0) % 360.0;

                gotGps = true;
                Debug.Log($"[GeoAnchor] GPS 획득: lon={lon:F6}, lat={lat:F6}, heading(보정후)={heading:F1}");
                PerformanceHUD.Instance?.ReportGps(true);
            }
        }

        if (!gotGps)
        {
            Debug.Log("[GeoAnchor] GPS 미사용/실패 - Inspector 폴백 위치 사용");
            var fallback = playerLocation.Position;
            lon = fallback.X;
            lat = fallback.Y;
            heading = playerLocation.Rotation.Heading;
            if (lon == 0 && lat == 0)
            {
                Debug.LogError("[GeoAnchor] 폴백 위경도가 설정 안 됨 - 중단");
                yield break;
            }
        }

        startLon = lon;
        startLat = lat;

        arcGISMap.OriginPosition = new ArcGISPoint(lon, lat, 0, ArcGISSpatialReference.WGS84());
        arcGISMap.EnableExtent = true;
        var extentData = arcGISMap.Extent;
        extentData.UseOriginAsCenter = true;
        extentData.ExtentShape = MapExtentShapes.Circle;
        extentData.ShapeDimensions = new double2(extentRadiusMeters, 0);
        arcGISMap.Extent = extentData;

        playerLocation.Position = new ArcGISPoint(lon, lat, eyeHeight, ArcGISSpatialReference.WGS84());
        playerLocation.Rotation = new ArcGISRotation(heading, 0, 0);

        yield return new WaitForSeconds(1.5f);

#if UNITY_EDITOR
        yield return new WaitForSeconds(0.5f);
#else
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

        xrOrigin.position = playerLocation.transform.position;
        float arStartYaw = arTracker.eulerAngles.y;
        yawOffsetDegrees = Mathf.DeltaAngle(arStartYaw, (float)heading);
        xrOrigin.rotation = Quaternion.Euler(0f, yawOffsetDegrees, 0f);

        arStartPosition = arTracker.position;
        anchored = true;
        Debug.Log($"[GeoAnchor] XR Origin 앵커링 완료: pos={xrOrigin.position}, rot={xrOrigin.eulerAngles}, yawOffset={yawOffsetDegrees:F1}");
    }

    private double CalculateBearing(double lat1, double lon1, double lat2, double lon2)
    {
        double dLon = (lon2 - lon1) * System.Math.PI / 180.0;
        double lat1Rad = lat1 * System.Math.PI / 180.0;
        double lat2Rad = lat2 * System.Math.PI / 180.0;

        double y = System.Math.Sin(dLon) * System.Math.Cos(lat2Rad);
        double x = System.Math.Cos(lat1Rad) * System.Math.Sin(lat2Rad) -
                   System.Math.Sin(lat1Rad) * System.Math.Cos(lat2Rad) * System.Math.Cos(dLon);

        double bearing = System.Math.Atan2(y, x) * 180.0 / System.Math.PI;
        return (bearing + 360.0) % 360.0;
    }

    void Update()
    {
        if (!enableGpsHeadingRecalc) return; // 지금은 꺼둔 상태 - NudgeCompassCorrection 버튼으로 수동 조정 중
        if (!anchored || headingLocked) return;

        if (Input.location.status == LocationServiceStatus.Running)
        {
            var data = Input.location.lastData;
            if (hasLastFix)
            {
                float movedDist = Vector2.Distance(
                    new Vector2((float)data.longitude, (float)data.latitude),
                    new Vector2((float)lastFixLon, (float)lastFixLat)
                ) * 111000f;

                if (movedDist > minStepForSample)
                {
                    double gpsHeading = CalculateBearing(lastFixLat, lastFixLon, data.latitude, data.longitude);
                    recentBearings.Add(gpsHeading);
                    if (recentBearings.Count > maxSamples) recentBearings.RemoveAt(0);

                    double sumSin = 0, sumCos = 0;
                    foreach (var b in recentBearings)
                    {
                        sumSin += System.Math.Sin(b * System.Math.PI / 180.0);
                        sumCos += System.Math.Cos(b * System.Math.PI / 180.0);
                    }
                    double smoothedHeading = System.Math.Atan2(sumSin, sumCos) * 180.0 / System.Math.PI;
                    if (smoothedHeading < 0) smoothedHeading += 360.0;

                    float arYawNow = arTracker.eulerAngles.y;
                    yawOffsetDegrees = Mathf.DeltaAngle(arYawNow, (float)smoothedHeading);
                    Debug.Log($"[GpsHeading] 누적 {recentBearings.Count}개, 평균방향={smoothedHeading:F1}도");

                    if (recentBearings.Count >= minSamplesBeforeCheck)
                    {
                        double maxDiff = 0;
                        foreach (var b in recentBearings)
                            maxDiff = System.Math.Max(maxDiff, System.Math.Abs(Mathf.DeltaAngle((float)b, (float)smoothedHeading)));

                        if (maxDiff < bearingConsistencyToleranceDeg)
                        {
                            headingLocked = true;
                            Debug.Log($"[GpsHeading] 방향 확정, 이후 재계산 중단. 최종={smoothedHeading:F1}도");
                        }
                    }
                    lastFixLon = data.longitude;
                    lastFixLat = data.latitude;
                }
            }
            else
            {
                lastFixLon = data.longitude;
                lastFixLat = data.latitude;
                hasLastFix = true;
            }
        }
    }

    void LateUpdate()
    {
        if (!anchored || arTracker == null) return;

        Quaternion yawOnlyOffset = Quaternion.Euler(0f, yawOffsetDegrees, 0f);
        Vector3 arDelta = arTracker.position - arStartPosition;
        Vector3 worldDelta = yawOnlyOffset * arDelta;

        double metersPerDegreeLon = MetersPerDegreeLat * System.Math.Cos(startLat * System.Math.PI / 180.0);
        if (System.Math.Abs(metersPerDegreeLon) < 0.0001) return;

        double newLon = startLon + (worldDelta.x / metersPerDegreeLon);
        double newLat = startLat + (worldDelta.z / MetersPerDegreeLat);

        if (double.IsNaN(newLon) || double.IsNaN(newLat) || double.IsInfinity(newLon) || double.IsInfinity(newLat))
            return;

        playerLocation.Position = new ArcGISPoint(newLon, newLat, eyeHeight, ArcGISSpatialReference.WGS84());

        Quaternion currentRotation = yawOnlyOffset * arTracker.rotation;
        float rawPitch = currentRotation.eulerAngles.x;
        float signedPitch = rawPitch > 180f ? rawPitch - 360f : rawPitch;
        playerLocation.Rotation = new ArcGISRotation(currentRotation.eulerAngles.y, 90f - signedPitch, 0);
    }

    public void NudgeCompassCorrection(float delta)
    {
        yawOffsetDegrees += delta;
        Debug.Log($"[RuntimeTune] yawOffsetDegrees 조정됨: {yawOffsetDegrees:F1}");
    }

    // 예전 방식 - 이제 OnDeviceDetector는 CurrentYawOffset을 직접 쓰지만, 혹시 다른 곳에서 참조 중일 수 있어 남겨둠
    public Vector3 ConvertArLocalOffsetToWorld(Vector3 arLocalPointFromTracker)
    {
        Quaternion yawOnlyOffset = Quaternion.Euler(0f, yawOffsetDegrees, 0f);
        Vector3 offsetFromTracker = arLocalPointFromTracker - arTracker.position;
        return playerLocation.transform.position + yawOnlyOffset * offsetFromTracker;
    }

    public Vector3 ConvertArLocalDirectionToWorld(Vector3 arLocalDirection)
    {
        return Quaternion.Euler(0f, yawOffsetDegrees, 0f) * arLocalDirection;
    }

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
}