using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 11/25: 걷는 동안 걸은 길의 GPS 방향과 AR 방향을 비교해, 시작 방향(나침반)이 크게 틀렸으면 고친다.
///
/// 11/24 20분 걷기에서 정렬 걷기 15초 동안 GPS가 1.8m도 안 움직여 방향 재확정이 시간 초과됐고,
/// 나침반 값 그대로 시작했다. 그 나침반이 약 170° 반대여서 GPS로는 남쪽으로 46m 갈 때 AR은 북쪽으로 51m 갔다.
/// 방향이 틀리면 걸을수록 위치 차이가 커져(38 → 180m) GpsFollow가 위치를 고칠 수 없다.
///
/// GPS가 MinGpsBaseline m 넘게 움직인 가장 최근 구간에서, 같은 시각들의 AR 이동과 방향 차이를 잰다.
/// 두 이동 거리가 크게 다르면(AR 위치가 튀었거나 GPS가 튐) 버린다. 서로 MinEstimateSpacing m 넘게 떨어진
/// 추정 RequiredEstimates개를 모아, 평균에서 가장 벗어난 정도(흩어짐)가 AgreeDegrees 안이고
/// 평균이 MinApplyDegrees와 흩어짐의 SpreadFactor배보다 클 때만 고친다.
/// 11/25 시뮬레이션: 25° 문턱 하나로는 GPS가 많이 흔들리는 곳(σ4~5m)에서 맞는 방향을 29~47° 틀어지게 돌렸고,
/// GPS가 좋은 곳에서는 20° 오차가 그대로 남아 10m 옆 건물이 3.5m 밀렸다. 그래서 추정이 잘 모이면 작은 오차도 고치고, 흩어지면 큰 오차도 기다린다.
/// 남은 위치 차이는 GpsFollow가 고친다.
///
/// 위치는 시작점 기준 (동쪽 m, 북쪽 m)이다. AR 위치는 GPS 보정을 더하기 전 값이라 보정·기준점 옮김과 상관없다.
/// </summary>
public class HeadingFollow
{
    public const float MaxAccuracy = 8f; // 이보다 정확도가 나쁜 GPS는 쓰지 않는다(GeoAnchorController와 같은 기준)
    public const float MinGpsBaseline = 20f; // GPS가 이만큼 넘게 움직인 구간만 잰다(GPS 3~5m 흔들림 때문)
    public const float MinArBaseline = 10f; // 같은 구간 AR 이동이 이보다 짧으면 버린다
    public const float MinLengthRatio = 0.6f; // AR 이동 / GPS 이동이 이 범위를 벗어나면 어느 한쪽이 튄 것으로 보고 버린다
    public const float MaxLengthRatio = 1.6f;
    public const float MaxBaselineSeconds = 90f; // 이보다 오래된 GPS 점은 지운다
    public const float MinEstimateSpacing = 5f; // 추정끼리 GPS가 이만큼 넘게 움직여야 다른 추정으로 센다(같은 흔들림을 여러 번 세지 않게)
    public const float EstimateMaxAgeSeconds = 60f;
    // 11/25 시뮬레이션(26가지 × 시드 20개)에서 고른 값: 15m·3개·10°는 잘못 돌림이 4배로 늘었고(GPS 흔들림이 몇 초씩 이어져
    // 짧은 구간에서는 진짜 오차처럼 일관되게 보인다), 20m·4개·12°·2.5배가 평균 오차·잘못 돌림·끝 방향 오차 모두 가장 작았다.
    public const int RequiredEstimates = 4;
    public const float AgreeDegrees = 20f; // 추정들이 평균에서 이보다 벗어나면 아직 고치지 않는다
    public const float MinApplyDegrees = 12f; // 평균이 이보다 작게 틀리면 고치지 않는다
    public const float SpreadFactor = 2.5f; // 평균이 흩어짐의 이 배수보다 작으면 흔들림과 구분이 안 되어 고치지 않는다

    public enum Result { Waiting, Rejected, Estimated, Apply }

    private readonly List<(double time, Vector2 gps, Vector2 ar)> points = new List<(double, Vector2, Vector2)>();
    private readonly List<(double time, float degrees)> estimates = new List<(double, float)>();
    private Vector2? lastEstimateGps;

    /// <summary>마지막 추정(도, 오른쪽 +). 아직 없으면 null. 로그용.</summary>
    public float? LastEstimate { get; private set; }

    /// <summary>지금 모인 추정 수. 로그용.</summary>
    public int EstimateCount => estimates.Count;

    /// <summary>방향을 고친 뒤처럼 기준이 바뀌었을 때 모은 점과 추정을 지운다.</summary>
    public void Reset()
    {
        points.Clear();
        estimates.Clear();
        lastEstimateGps = null;
        LastEstimate = null;
    }

    /// <summary>
    /// GPS 하나와 그 GPS가 찍힌 시각의 AR 위치를 넣는다. Apply를 돌려주면 correctionDegrees만큼 방향(yaw)에 더한다.
    /// 고친 뒤에는 이 객체가 스스로 Reset된다.
    /// </summary>
    public Result AddFix(double time, Vector2 gps, Vector2 arAtFix, float accuracy, out float correctionDegrees)
    {
        correctionDegrees = 0f;
        if (accuracy <= 0f || accuracy > MaxAccuracy) return Result.Waiting;
        if (points.Count > 0 && time <= points[points.Count - 1].time) points.Clear(); // 시계가 거꾸로 가면 처음부터

        points.Add((time, gps, arAtFix));
        while (points.Count > 1 && time - points[0].time > MaxBaselineSeconds) points.RemoveAt(0);
        while (estimates.Count > 0 && time - estimates[0].time > EstimateMaxAgeSeconds) estimates.RemoveAt(0);

        if (lastEstimateGps.HasValue && Vector2.Distance(gps, lastEstimateGps.Value) < MinEstimateSpacing) return Result.Waiting;

        // GPS가 MinGpsBaseline 넘게 떨어진 가장 최근 점
        int start = -1;
        for (int i = points.Count - 2; i >= 0; i--)
        {
            if (Vector2.Distance(gps, points[i].gps) >= MinGpsBaseline) { start = i; break; }
        }
        if (start < 0) return Result.Waiting;

        Vector2 gpsMoved = gps - points[start].gps;
        Vector2 arMoved = arAtFix - points[start].ar;
        float ratio = arMoved.magnitude / gpsMoved.magnitude;
        if (arMoved.magnitude < MinArBaseline || ratio < MinLengthRatio || ratio > MaxLengthRatio) return Result.Rejected;

        float estimate = Mathf.DeltaAngle(Heading(arMoved), Heading(gpsMoved));
        estimates.Add((time, estimate));
        LastEstimate = estimate;
        lastEstimateGps = gps;
        while (estimates.Count > RequiredEstimates) estimates.RemoveAt(0);
        if (estimates.Count < RequiredEstimates) return Result.Estimated;

        float mean = CircularMean(estimates);
        float spread = 0f;
        foreach (var (_, degrees) in estimates) spread = Mathf.Max(spread, Mathf.Abs(Mathf.DeltaAngle(mean, degrees)));
        if (spread > AgreeDegrees) return Result.Estimated;
        if (Mathf.Abs(mean) < Mathf.Max(MinApplyDegrees, SpreadFactor * spread)) return Result.Estimated;

        correctionDegrees = mean;
        Reset();
        return Result.Apply;
    }

    // 북쪽 0°, 동쪽 90°(오른쪽 +)
    private static float Heading(Vector2 v) => Mathf.Atan2(v.x, v.y) * Mathf.Rad2Deg;

    private static float CircularMean(List<(double time, float degrees)> list)
    {
        float sin = 0f, cos = 0f;
        foreach (var (_, degrees) in list)
        {
            sin += Mathf.Sin(degrees * Mathf.Deg2Rad);
            cos += Mathf.Cos(degrees * Mathf.Deg2Rad);
        }
        return Mathf.Atan2(sin, cos) * Mathf.Rad2Deg;
    }
}
