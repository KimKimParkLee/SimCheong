using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 11/24: 시작 때 한 번 잡은 GPS 기준점의 오차를 걷는 동안 1초마다 GPS로 조금씩 고친다.
///
/// 예전에는 GPS를 시작할 때 4초만 읽고 그 뒤로는 AR 이동만 따라갔다(GeoAnchorController). 시작 GPS가 몇 m 틀리면
/// 그 오차가 걷는 내내 남고 AR 오차도 쌓여, 3D 지도 건물이 길 위로 왔다(11/23 걷기). 그러면 바닥 광선이 건물 벽에
/// 먼저 맞아 관측이 버려진다(11/22 걷기 벽 샘플 984개).
///
/// 폰 GPS는 1초 사이에도 3~5m씩 튀어서 값을 그대로 쓰면 사용자 위치가 튄다. 그래서 GPS 하나마다 차이의 일부(Gain)만,
/// 최대 MaxStepPerReading m만 목표에 더하고, 실제 위치는 매 프레임 MaxRate m/s 넘지 않게 목표를 따라간다.
/// 걷는 중에는 GPS가 늦게 들어오므로 GPS가 찍힌 시각의 AR 위치와 비교한다(위치 기록 HistorySeconds초).
///
/// 위치는 시작점 기준 (동쪽 m, 북쪽 m)이다. 옮긴 만큼 추적 중인 물체와 걷는 방향 기록도 같이 옮겨야
/// 사용자와 물체 사이 거리·속도가 바뀌지 않는다(GeoAnchorController.WorldShifted).
///
/// 11/25: MaxErrorMeters 넘는 차이는 GPS가 튄 것으로 보고 버렸는데, 11/24 20분 걷기에서는 AR 위치가 튀고(15초에 67m)
/// 방향이 반대라 차이가 38~180m였고 GPS는 정확도 3.8m로 멀쩡했다. 그래서 하나도 못 고쳤다.
/// 크게 어긋난 GPS가 연달아 같은 쪽으로(서로 SnapSpreadMeters m 안) 오면, GPS가 아니라 AR·기준점이 틀린 것으로 보고
/// 마지막 차이만큼 한 번에 옮긴다(Snapped). 정확도 SnapGoodAccuracy m 이하면 SnapCount번, SnapMaxAccuracy m 이하면 SnapCountFair번이다
/// (11/24에는 정확도 6.9~7.9m 구간이 길었다). 다만 그 차이가 GPS가 한 번에 튀어서 생겼으면(건물 옆 반사) GpsJumpWaitSeconds초 넘게
/// 이어질 때만 옮긴다. AR이 튀었거나 서서히 벌어진 차이는 바로 센다.
/// </summary>
public class GpsFollow
{
    public const float Gain = 0.2f; // GPS 하나가 목표를 차이의 이 비율만큼 옮긴다(정확도 GoodAccuracy m 이하일 때)
    public const float GoodAccuracy = 4f; // 정확도가 이보다 나쁘면 Gain을 비례해서 줄인다(8m면 절반)
    public const float MaxStepPerReading = 0.3f; // GPS 하나가 목표를 옮기는 최대 거리(m)
    public const float MaxRate = 0.3f; // 실제 위치가 목표를 따라가는 최대 속도(m/s)
    public const float DeadbandMeters = 1f; // 차이가 이보다 작으면 고치지 않는다(GPS 흔들림을 쫓지 않게)
    public const float MaxErrorMeters = 25f; // 차이가 이보다 크면 GPS가 튄 것으로 보고 버린다
    public const float MaxFixAgeSeconds = 3f; // GPS가 찍힌 지 이보다 오래됐거나
    public const float MaxFixAheadSeconds = 1f; // 폰 시계보다 이만큼 넘게 앞서면 버린다(시계가 어긋남)
    public const float HistorySeconds = 4f;
    private const float HistoryStepSeconds = 0.1f;
    public const int SnapCount = 5; // 정확도 SnapGoodAccuracy 이하 GPS가 이만큼 연달아 크게 어긋나면 한 번에 옮긴다
    public const float SnapGoodAccuracy = 6f;
    public const int SnapCountFair = 8; // 정확도 SnapMaxAccuracy 이하면 이만큼 연달아야 한다
    public const float SnapMaxAccuracy = 8f;
    public const float SnapSpreadMeters = 15f; // 그 차이들이 평균에서 이 안에 모여 있어야 한다(같은 쪽으로 어긋남)
    public const float SnapMaxGapSeconds = 10f; // 크게 어긋난 GPS 사이가 이보다 벌어지면 처음부터 센다
    public const float GpsJumpMeters = 10f; // 직전 GPS에서 AR 이동과 이만큼 넘게 다르게 GPS가 바뀌면 GPS가 튄 것
    public const float GpsJumpWaitSeconds = 45f; // GPS가 튀어서 생긴 큰 차이는 이만큼 넘게 이어져야 옮긴다
    private const double JumpCheckMaxGapSeconds = 3.0; // 직전 GPS가 이보다 오래됐으면 튐을 판단하지 않는다

    public enum Result { Applied, InDeadband, Stale, TooFar, Snapped }

    private readonly List<(double time, Vector2 position)> history = new List<(double, Vector2)>();
    private readonly List<(Vector2 error, float accuracy)> farErrors = new List<(Vector2, float)>();
    private double lastFarTime = double.NegativeInfinity;
    private double farSince;
    private bool farFromGpsJump; // 지금 이어지는 큰 차이가 GPS가 튀면서 시작됐는지
    private Vector2 pendingJump; // 한 번에 옮긴 양. 다음 Step이 돌려준다
    private bool hasLastFix;
    private double lastFixTime;
    private Vector2 lastFixGps, lastFixAr;

    /// <summary>지금 사용자 위치에 더하고 있는 보정(동·북 m).</summary>
    public Vector2 Offset { get; private set; }

    /// <summary>보정이 따라가는 목표(동·북 m).</summary>
    public Vector2 Target { get; private set; }

    /// <summary>시작점 기준 AR 위치(동·북 m, 보정 전)를 기록한다. 매 프레임 불러도 HistoryStepSeconds마다만 남긴다.</summary>
    public void RecordPosition(double time, Vector2 arPosition)
    {
        if (history.Count > 0)
        {
            if (time < history[history.Count - 1].time) history.Clear(); // 시계가 거꾸로 가면 처음부터
            else if (time - history[history.Count - 1].time < HistoryStepSeconds) return;
        }
        history.Add((time, arPosition));
        while (history.Count > 1 && time - history[0].time > HistorySeconds) history.RemoveAt(0);
    }

    /// <summary>
    /// GPS 하나를 반영한다. now와 fixTime은 같은 시계(유닉스 초)다. gps는 시작점 기준(동·북 m), accuracy는 GPS가 알려준 정확도(m).
    /// error에는 GPS가 찍힌 시각의 보정된 위치와 GPS의 차이를 돌려준다.
    /// </summary>
    public Result AddReading(double now, double fixTime, Vector2 gps, float accuracy, out Vector2 error)
    {
        error = Vector2.zero;
        double age = now - fixTime;
        if (age > MaxFixAgeSeconds || age < -MaxFixAheadSeconds) return Result.Stale;
        if (!TryGetPositionAt(fixTime, out Vector2 arAtFix)) return Result.Stale;

        // 직전 GPS 뒤로 GPS만 크게 바뀌었으면(AR은 그만큼 안 움직임) GPS가 튄 것이다.
        bool gpsJumped = false;
        if (hasLastFix && fixTime - lastFixTime <= JumpCheckMaxGapSeconds)
        {
            Vector2 gpsStep = gps - lastFixGps, arStep = arAtFix - lastFixAr;
            gpsJumped = (gpsStep - arStep).magnitude > GpsJumpMeters && gpsStep.magnitude > arStep.magnitude;
        }
        hasLastFix = true;
        lastFixTime = fixTime;
        lastFixGps = gps;
        lastFixAr = arAtFix;

        error = gps - (arAtFix + Target);
        float size = error.magnitude;
        if (size > MaxErrorMeters) return AddFarReading(now, error, accuracy, gpsJumped);
        farErrors.Clear();
        if (size < DeadbandMeters) return Result.InDeadband;

        float gain = Gain * Mathf.Min(1f, GoodAccuracy / Mathf.Max(accuracy, 0.1f));
        Target += Vector2.ClampMagnitude(error * gain, MaxStepPerReading);
        return Result.Applied;
    }

    // 크게 어긋난 GPS. 같은 쪽으로 연달아 어긋나면 한 번에 옮긴다.
    private Result AddFarReading(double now, Vector2 error, float accuracy, bool gpsJumped)
    {
        if (accuracy <= 0f || accuracy > SnapMaxAccuracy) return Result.TooFar;
        if (now - lastFarTime > SnapMaxGapSeconds) farErrors.Clear();
        if (farErrors.Count == 0)
        {
            farSince = now;
            farFromGpsJump = gpsJumped;
        }
        lastFarTime = now;
        farErrors.Add((error, accuracy));
        while (farErrors.Count > SnapCountFair) farErrors.RemoveAt(0);
        if (farFromGpsJump && now - farSince < GpsJumpWaitSeconds) return Result.TooFar;

        // 최근 SnapCount개가 모두 좋은 정확도면 SnapCount개, 아니면 SnapCountFair개를 본다.
        int need = SnapCountFair;
        if (farErrors.Count >= SnapCount)
        {
            bool allGood = true;
            for (int i = farErrors.Count - SnapCount; i < farErrors.Count; i++) allGood &= farErrors[i].accuracy <= SnapGoodAccuracy;
            if (allGood) need = SnapCount;
        }
        if (farErrors.Count < need) return Result.TooFar;

        Vector2 mean = Vector2.zero;
        for (int i = farErrors.Count - need; i < farErrors.Count; i++) mean += farErrors[i].error;
        mean /= need;
        for (int i = farErrors.Count - need; i < farErrors.Count; i++)
        {
            if (Vector2.Distance(farErrors[i].error, mean) > SnapSpreadMeters) return Result.TooFar;
        }

        Target += error;
        Offset += error;
        pendingJump += error;
        farErrors.Clear();
        return Result.Snapped;
    }

    /// <summary>
    /// 보정을 목표 쪽으로 deltaTime만큼(최대 MaxRate m/s) 옮기고, 이번에 옮긴 양(동·북 m)을 돌려준다.
    /// 직전에 한 번에 옮긴 양(Snapped)도 여기 더해서 돌려준다.
    /// </summary>
    public Vector2 Step(float deltaTime)
    {
        Vector2 moved = pendingJump;
        pendingJump = Vector2.zero;
        if (deltaTime <= 0f) return moved;
        Vector2 next = Vector2.MoveTowards(Offset, Target, MaxRate * deltaTime);
        moved += next - Offset;
        Offset = next;
        return moved;
    }

    /// <summary>
    /// 기록 중 time 앞뒤 두 점을 선형 보간한 AR 위치(보정 전)다. 기록보다 오래된 시각이면 false, 마지막 기록보다 뒤면 마지막 위치다.
    /// 11/25: 방향 비교(HeadingFollow)도 GPS가 찍힌 시각의 AR 위치를 여기서 가져간다.
    /// </summary>
    public bool TryGetPositionAt(double time, out Vector2 position)
    {
        position = Vector2.zero;
        if (history.Count == 0 || time < history[0].time) return false;
        for (int i = history.Count - 1; i >= 0; i--)
        {
            if (history[i].time > time) continue;
            if (i == history.Count - 1)
            {
                position = history[i].position;
                return true;
            }
            var (t0, p0) = history[i];
            var (t1, p1) = history[i + 1];
            float f = t1 > t0 ? (float)((time - t0) / (t1 - t0)) : 0f;
            position = Vector2.Lerp(p0, p1, f);
            return true;
        }
        return false;
    }
}
