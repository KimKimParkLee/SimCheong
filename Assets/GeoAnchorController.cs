using UnityEngine;
using System.Collections;
using Esri.ArcGISMapsSDK.Components;
using Esri.GameEngine.Geometry;
using Esri.ArcGISMapsSDK.Utils.GeoCoord;
using Esri.GameEngine.Extent;
using Unity.Mathematics;

public class GeoAnchorController : MonoBehaviour
{
    [SerializeField] private ArcGISMapComponent arcGISMap;
    [SerializeField] private ArcGISLocationComponent playerLocation;
    [SerializeField] private Transform arTracker;

    [SerializeField] private bool useGps = true;
    [SerializeField] private float eyeHeight = 1.6f;
    [SerializeField] private double extentRadiusMeters = 1000.0;
    [SerializeField] private float gpsWaitTimeoutSeconds = 10f;

    private const double MetersPerDegreeLat = 111320.0;

    private Vector3 arStartPosition;
    private double startLon, startLat;
    private float yawOffsetDegrees;
    private bool anchored = false;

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
                heading = Input.compass.trueHeading;
                gotGps = true;
                Debug.Log($"[GeoAnchor] GPS 획득: lon={lon:F6}, lat={lat:F6}, heading={heading:F1}");
            }
        }

        if (!gotGps)
        {
            Debug.Log("[GeoAnchor] GPS 미사용/실패 - Inspector 폴백 위치 사용");
            var fallback = playerLocation.Position;
            lon = fallback.X;
            lat = fallback.Y;
            heading = playerLocation.Rotation.Heading;

            // 안전장치: 폴백 값조차 0,0(정의 안 된 좌표)이면 명시적으로 경고하고 중단
            if (lon == 0 && lat == 0)
            {
                Debug.LogError("[GeoAnchor] 폴백 위경도가 설정 안 됨(0,0) - Inspector에서 ArcGIS Location의 Position을 먼저 설정하세요");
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
        playerLocation.Rotation = new ArcGISRotation(heading, 90, 0);

        yield return new WaitForSeconds(1.5f);

        arStartPosition = arTracker.position;
        float arStartYaw = arTracker.eulerAngles.y;
        yawOffsetDegrees = Mathf.DeltaAngle(arStartYaw, (float)heading);

        anchored = true;
        Debug.Log("[GeoAnchor] 앵커링 완료, 이제부터 AR 상대이동 반영 시작");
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
        {
            return;
        }

        playerLocation.Position = new ArcGISPoint(newLon, newLat, eyeHeight, ArcGISSpatialReference.WGS84());

        // 핵심 변경: 합쳐진 쿼터니언을 분해하지 않고,
        // yaw와 pitch를 arTracker의 "원본" 값에서 각각 따로 뽑아서 조합
        float rawYaw = arTracker.eulerAngles.y;
        float correctedYaw = (rawYaw + yawOffsetDegrees + 360f) % 360f;

        float rawPitch = arTracker.eulerAngles.x;
        float signedPitch = rawPitch > 180f ? rawPitch - 360f : rawPitch;

        // ArcGIS의 Pitch는 "0=바로 아래(nadir), 90=수평"인 것으로 추정됨
        // (Unity의 "0=수평, 90=아래"와 정반대 기준점)
        float arcgisPitch = 90f - signedPitch;

        playerLocation.Rotation = new ArcGISRotation(correctedYaw, arcgisPitch, 0);
    }

    public Vector3 ConvertArLocalOffsetToWorld(Vector3 arLocalPointFromTracker)
    {
        Quaternion yawOnlyOffset = Quaternion.Euler(0f, yawOffsetDegrees, 0f);
        Vector3 offsetFromTracker = arLocalPointFromTracker - arTracker.position;
        Vector3 correctedOffset = yawOnlyOffset * offsetFromTracker;
        return playerLocation.transform.position + correctedOffset;
    }
}