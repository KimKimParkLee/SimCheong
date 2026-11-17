using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// AR 평면 감지로 찾은 "실제 바닥 높이"를 알려 준다 (찬빈 11/12 (3)의 4번, 성운 11/12 (1)·(2)).
///
/// 지도(ArcGIS) 지형은 실제 바닥과 높이가 어긋나거나 비어 있을 수 있다. AR 평면은 실제 바닥을 잡지만
/// 가까운 몇 m만 덮는다. 그래서 평면에 직접 광선을 쏘지 않고, 평면에서 바닥 높이(world y)만 가져다 쓴다.
/// 이 높이를 광선 계산에 어떻게 쓸지는 B(찬빈)가 1단계 로그를 보고 정한다. 이 파일은 높이만 준다.
///
/// - 씬의 ARPlaneManager가 없거나 꺼져 있으면 높이가 없다(TryGetGroundHeight가 false). 지금 main이 이 상태라 동작은 그대로다.
/// - 켜져 있어도 시작하고 몇 초는 평면이 없다. 그동안도 false다. 에디터·리플레이에는 AR 평면이 없어서 늘 false다.
/// - 앱 시작 때 스스로 생성되므로 씬을 수정할 필요가 없다 (ArTrackingMonitor와 같은 방식).
/// - 폰 확인용으로 5초마다 [A 바닥] 로그에 폰 높이(AR 카메라와 AR 바닥 평면의 높이 차)를 남긴다.
///
/// 좌표 주의(찬빈 11/15 (1)): AR 평면과 AR 카메라(ARCameraManager가 붙은 카메라)는 AR 세션 좌표다.
/// 씬의 Camera.main은 GeoPlayer(지도 위 사용자, 높이 eyeHeight 고정)라서 AR 평면과 높이 기준이 다르다.
/// 그래서 평면을 고를 때(카메라 아래 0.5~2.5m)도 AR 카메라 높이를 쓴다. 예전(#157)에는 Camera.main을 써서 둘을 섞었다.
/// TryGetGroundHeight의 값도 AR 세션 좌표라, 지형·GeoPlayer와 바로 비교하지 말고 AR 카메라 높이와만 빼서 쓴다(TryGetPhoneHeight).
/// </summary>
public class GroundPlaneHeight : MonoBehaviour
{
    private const float UpdateIntervalSeconds = 0.5f; // 평면 목록을 다시 보는 간격. 평면은 천천히 바뀐다
    private const float LogIntervalSeconds = 5f;
    private const float SearchIntervalSeconds = 5f; // ARPlaneManager를 못 찾았을 때 다시 찾는 간격

    private static GroundPlaneHeight instance;

    private ARPlaneManager planeManager;
    private ARCameraManager arCameraManager;
    private float nextSearchTime;
    private readonly List<GroundHeightEstimator.PlaneSample> samples = new List<GroundHeightEstimator.PlaneSample>();
    private float? groundY;
    private float? arCameraY;
    private int lastPlaneCount;
    private int lastUsableCount;
    private float nextUpdateTime;
    private float nextLogTime;
    private bool loggedOff;

    /// <summary>AR 평면 감지가 켜져 있는지. 씬에 ARPlaneManager가 없거나 꺼져 있으면 false다.</summary>
    public static bool IsPlaneDetectionOn => instance != null && instance.planeManager != null && instance.planeManager.isActiveAndEnabled;

    /// <summary>
    /// AR 평면으로 찾은 바닥 높이(AR 세션 좌표의 world y). 평면 감지가 꺼져 있거나, 아직 쓸 만한 수평 평면이 없으면 false다.
    /// AR 카메라와 같은 좌표라서 AR 카메라 높이와 빼서 쓴다. 지형·GeoPlayer 높이와는 기준이 달라 바로 비교하면 안 된다.
    /// </summary>
    public static bool TryGetGroundHeight(out float worldY)
    {
        worldY = 0f;
        if (instance == null || !instance.groundY.HasValue || !IsPlaneDetectionOn) return false;
        worldY = instance.groundY.Value;
        return true;
    }

    /// <summary>
    /// AR 평면으로 잰 폰 높이(m): AR 카메라가 AR 바닥 평면보다 얼마나 위에 있는지. 평면이 없으면 false다.
    /// B가 GeoPlayer의 eyeHeight(지금 1.5m 고정)를 실제 폰 높이로 맞출 때 쓴다(찬빈 11/15 (1)).
    /// </summary>
    public static bool TryGetPhoneHeight(out float meters)
    {
        meters = 0f;
        if (!TryGetGroundHeight(out float floorY) || !instance.arCameraY.HasValue) return false;
        meters = instance.arCameraY.Value - floorY;
        return true;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateOnStartup()
    {
        if (instance != null) return;
        var host = new GameObject("GroundPlaneHeight");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<GroundPlaneHeight>();
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextUpdateTime) return;
        nextUpdateTime = now + UpdateIntervalSeconds;

        if ((planeManager == null || arCameraManager == null) && now >= nextSearchTime)
        {
            // 씬이 다시 로드되면 찾아 둔 것이 사라지므로 다시 찾는다. 없는 씬(에디터 테스트 등)에서는 가끔만 찾는다.
            if (planeManager == null) planeManager = FindFirstObjectByType<ARPlaneManager>(FindObjectsInactive.Include);
            // AR 카메라. Camera.main(GeoPlayer)이 아니다.
            if (arCameraManager == null) arCameraManager = FindFirstObjectByType<ARCameraManager>(FindObjectsInactive.Include);
            nextSearchTime = now + SearchIntervalSeconds;
        }

        if (!IsPlaneDetectionOn || arCameraManager == null)
        {
            groundY = null;
            arCameraY = null;
            LogOffOnce();
            return;
        }
        loggedOff = false;

        CollectSamples(arCameraManager.transform.position);
        float cameraY = arCameraManager.transform.position.y;
        arCameraY = cameraY;
        groundY = GroundHeightEstimator.TryPick(samples, cameraY, out float y, out lastUsableCount) ? y : (float?)null;

        if (now >= nextLogTime)
        {
            nextLogTime = now + LogIntervalSeconds;
            Debug.Log(FormatLog(lastPlaneCount, lastUsableCount, cameraY, groundY));
        }
    }

    /// <summary>
    /// 로그 한 줄. 예: [A 바닥] 평면 4개(쓸 만한 수평 2) 폰 높이 1.32m (AR 카메라 y=0.18, 바닥 y=-1.14)
    /// </summary>
    public static string FormatLog(int planeCount, int usableCount, float arCameraY, float? floorY)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        string body = floorY.HasValue
            ? $"폰 높이 {(arCameraY - floorY.Value).ToString("F2", c)}m (AR 카메라 y={arCameraY.ToString("F2", c)}, 바닥 y={floorY.Value.ToString("F2", c)})"
            : $"바닥 없음 (AR 카메라 y={arCameraY.ToString("F2", c)})";
        return $"[A 바닥] 평면 {planeCount}개(쓸 만한 수평 {usableCount}) {body}";
    }

    private void CollectSamples(Vector3 cameraPosition)
    {
        samples.Clear();
        lastPlaneCount = 0;
        var cameraXZ = new Vector2(cameraPosition.x, cameraPosition.z);
        foreach (ARPlane plane in planeManager.trackables)
        {
            lastPlaneCount++;
            if (plane == null || plane.subsumedBy != null) continue; // 다른 평면에 합쳐진 평면은 버린다
            samples.Add(new GroundHeightEstimator.PlaneSample(
                plane.transform.position.y,
                plane.size.x * plane.size.y,
                plane.alignment == PlaneAlignment.HorizontalUp,
                plane.trackingState == TrackingState.Tracking,
                HorizontalDistanceTo(plane, cameraXZ)));
        }
    }

    // 카메라에서 평면 가장자리까지 수평 거리(m). 카메라가 평면 위(경계 안)에 있으면 0이다(#185).
    private readonly List<Vector2> boundaryXZ = new List<Vector2>();
    private float HorizontalDistanceTo(ARPlane plane, Vector2 cameraXZ)
    {
        boundaryXZ.Clear();
        var boundary = plane.boundary; // 평면 좌표(x, z)
        for (int i = 0; i < boundary.Length; i++)
        {
            Vector3 world = plane.transform.TransformPoint(new Vector3(boundary[i].x, 0f, boundary[i].y));
            boundaryXZ.Add(new Vector2(world.x, world.z));
        }
        if (boundaryXZ.Count < 3)
        {
            Vector3 c = plane.transform.position;
            return Vector2.Distance(cameraXZ, new Vector2(c.x, c.z));
        }
        return GroundHeightEstimator.HorizontalDistance(cameraXZ, boundaryXZ);
    }

    private void LogOffOnce()
    {
        if (loggedOff) return;
        loggedOff = true;
        Debug.Log(planeManager == null
            ? "[A 바닥] 씬에 AR 평면 감지가 없음 - 지형만 씀"
            : "[A 바닥] AR 평면 감지 꺼짐 - 지형만 씀");
    }
}

/// <summary>평면 목록에서 바닥 높이를 고른다. AR 없이 테스트할 수 있게 분리했다.</summary>
public static class GroundHeightEstimator
{
    /// <summary>이보다 작은 평면은 아직 덜 자랐거나 잡음이라 쓰지 않는다(㎡).</summary>
    public const float MinArea = 0.5f;
    /// <summary>카메라가 바닥보다 최소 이만큼은 위에 있다(m). 이보다 가까운 평면은 탁자·의자 같은 것이다.</summary>
    public const float MinCameraHeight = 0.5f;
    /// <summary>폰을 든 손은 바닥에서 이보다 높지 않다(m). 이보다 먼 평면은 낮은 층·잘못 잡힌 평면이다.</summary>
    public const float MaxCameraHeight = 2.5f;
    /// <summary>
    /// 카메라와 수평으로 이보다 먼 평면은 쓰지 않는다(m, #185). AR은 지나온 평면도 세션 내내 들고 있어서,
    /// 오르막을 걸으면 아래쪽 옛 평면이 뽑혀 폰 높이가 2m 넘게 나왔다(11/17 걷기).
    /// </summary>
    public const float MaxHorizontalDistance = 3f;
    /// <summary>
    /// 수평 거리가 가장 가까운 평면과 이만큼 안쪽이면 같이 "발밑"으로 보고, 그중 가장 낮은 것을 고른다(m).
    /// 탁자·벤치가 카메라 바로 아래 있고 바닥도 둘러싸고 있을 때 바닥을 고르기 위해서다.
    /// </summary>
    public const float UnderfootTolerance = 0.5f;

    public readonly struct PlaneSample
    {
        public readonly float WorldY;
        public readonly float Area;
        public readonly bool IsHorizontalUp;
        public readonly bool IsTracking;
        /// <summary>카메라에서 평면 가장자리까지 수평 거리(m). 카메라가 평면 위에 있으면 0이다.</summary>
        public readonly float HorizontalDistance;

        public PlaneSample(float worldY, float area, bool isHorizontalUp, bool isTracking, float horizontalDistance = 0f)
        {
            WorldY = worldY;
            Area = area;
            IsHorizontalUp = isHorizontalUp;
            IsTracking = isTracking;
            HorizontalDistance = horizontalDistance;
        }
    }

    private static bool IsUsable(PlaneSample p, float cameraY)
    {
        if (!p.IsHorizontalUp || !p.IsTracking || p.Area < MinArea) return false;
        float below = cameraY - p.WorldY;
        if (below < MinCameraHeight || below > MaxCameraHeight) return false;
        return p.HorizontalDistance <= MaxHorizontalDistance;
    }

    /// <summary>
    /// 발밑 바닥 높이를 고른다. 위를 보는 수평 평면 중 충분히 크고, 카메라 아래 0.5~2.5m이고, 수평으로 3m 안인 평면만 쓴다.
    /// 그중 카메라에서 수평으로 가장 가까운 평면(카메라가 위에 있으면 0)을 발밑으로 보고,
    /// 그와 0.5m 안쪽 평면들 중 가장 낮은 높이를 고른다. 탁자·벤치가 같이 잡혀도 바닥이 더 낮기 때문이다.
    /// 예전(#168)에는 거리 제한 없이 가장 낮은 평면을 골라, 오르막에서 지나온 낮은 평면이 뽑혔다(#185).
    /// </summary>
    public static bool TryPick(IReadOnlyList<PlaneSample> planes, float cameraY, out float groundY, out int usableCount)
    {
        groundY = 0f;
        usableCount = 0;
        if (planes == null) return false;

        float nearest = float.PositiveInfinity;
        for (int i = 0; i < planes.Count; i++)
        {
            if (!IsUsable(planes[i], cameraY)) continue;
            usableCount++;
            nearest = Mathf.Min(nearest, planes[i].HorizontalDistance);
        }
        if (usableCount == 0) return false;

        bool found = false;
        for (int i = 0; i < planes.Count; i++)
        {
            PlaneSample p = planes[i];
            if (!IsUsable(p, cameraY) || p.HorizontalDistance > nearest + UnderfootTolerance) continue;
            if (!found || p.WorldY < groundY)
            {
                groundY = p.WorldY;
                found = true;
            }
        }
        return found;
    }

    /// <summary>
    /// 점에서 다각형(평면 경계, 수평 x·z)까지의 거리. 점이 다각형 안에 있으면 0이다. 꼭짓점이 3개 미만이면 무한대다.
    /// </summary>
    public static float HorizontalDistance(Vector2 point, IReadOnlyList<Vector2> polygon)
    {
        if (polygon == null || polygon.Count < 3) return float.PositiveInfinity;

        bool inside = false;
        float best = float.PositiveInfinity;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            Vector2 a = polygon[i], b = polygon[j];
            // 짝홀 규칙: 점에서 +x로 쏜 반직선이 변을 몇 번 지나는지
            if ((a.y > point.y) != (b.y > point.y)
                && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                inside = !inside;
            best = Mathf.Min(best, DistanceToSegment(point, a, b));
        }
        return inside ? 0f : best;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lengthSq = ab.sqrMagnitude;
        float t = lengthSq > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / lengthSq) : 0f;
        return Vector2.Distance(p, a + t * ab);
    }
}
