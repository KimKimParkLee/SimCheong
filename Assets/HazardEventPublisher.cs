using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 트랙마다 위험을 판정해서 위험 이벤트로 내보낸다. 소리·깜빡임은 모른다 - 어떻게 표현할지는 C(HazardPresenter)가 정한다.
/// MonoBehaviour가 아니라서 폰 없이 테스트할 수 있다.
///
///   - 판정은 매 프레임 한다. 위험이 생기거나 단계·근거(Evidence)가 바뀌면 바로 보낸다.
///   - 거리·방향만 바뀌면 UpdateIntervalSeconds마다 보낸다.
///   - 판정 기준을 벗어나면 Cleared(Resolved), 트래커에서 사라지면 Cleared(TrackExpired)를 보낸다.
///   - 탐지 입력이 끊기면 움직이는 물체는 Stale(위치를 모름), 고정물과 멈춘 물체는 Lost로 보낸다.
///     고정물은 사용자 위치가 AR로 계속 갱신되어 거리가 맞으므로 경고를 유지한다. Stale은 비프에서 빠지기 때문이다.
///     입력이 끊긴 동안 사라진 트랙은 Cleared(InputUnavailable)로 보낸다.
///   - AR 트래킹이 끊기면 사용자 위치 자체를 믿을 수 없어 고정물까지의 거리도 틀린다. 그래서 모두 Stale로 보낸다.
/// </summary>
public class HazardEventPublisher : IHazardEventSource
{
    public const float UpdateIntervalSeconds = 0.2f; // C가 가짜 이벤트(FakeHazardEventSource)로 테스트한 주기와 같다

    // 성공 프레임이 이 시간 동안 없으면 탐지 입력이 오래된 것으로 본다. 추론 주기(0.3~0.5초)의 세 번 이상이다.
    public const float InputStaleSeconds = 1.5f;

    // 이보다 오래 안 보였으면 Observed가 아니다. 트래커가 멈춘 물체를 Lost로 바꾸는 기준(3초)과 같다.
    // 라벨이 정적인 물체(볼라드 등)는 트래커가 Lost로 바꾸지 않아서 이 값으로 판단한다.
    private const float ObservedMaxAgeSeconds = 3f;

    private readonly Dictionary<int, HazardEvent> active = new Dictionary<int, HazardEvent>();
    private readonly HashSet<int> trackIdsThisTick = new HashSet<int>();
    private readonly List<int> idsToClear = new List<int>();
    private float nextUpdateTime = float.NegativeInfinity;
    private bool warnedNoSubscriber;

    public event Action<HazardEvent> HazardChanged;
    public IReadOnlyCollection<HazardEvent> ActiveHazards => active.Values;

    /// <param name="now">트래커와 같은 시계(Time.time). 판정과 유지 시간에 쓴다.</param>
    /// <param name="realtimeNow">이벤트에 넣는 계약 시각(Time.realtimeSinceStartupAsDouble).</param>
    /// <param name="inputAgeSeconds">마지막으로 탐지에 성공한 뒤 지난 시간. OnDeviceDetector.GetInputAgeSeconds를 넘긴다.</param>
    /// <param name="trackingLost">AR 트래킹이 끊겼는지. ArTrackingMonitor.IsTrackingLost를 넘긴다.</param>
    public void Tick(
        IReadOnlyList<WorldTrack> tracks,
        Transform player,
        float hallwayLength,
        float hallwayHalfWidth,
        float staticImminentDistance,
        float holdSeconds,
        float now,
        double realtimeNow,
        double inputAgeSeconds,
        bool trackingLost)
    {
        bool inputStale = inputAgeSeconds > InputStaleSeconds;
        bool sendValues = now >= nextUpdateTime;
        if (sendValues) nextUpdateTime = now + UpdateIntervalSeconds;

        trackIdsThisTick.Clear();
        for (int i = 0; i < tracks.Count; i++)
        {
            WorldTrack track = tracks[i];
            if (!track.visualsSpawned) continue; // 아직 멀어서 내부적으로만 추적 중인 트랙은 판단 대상이 아니다
            trackIdsThisTick.Add(track.id);

            HazardDecision evaluated = HazardEvaluator.Evaluate(track, player, hallwayLength, hallwayHalfWidth, staticImminentDistance);
            HazardDecision decision = HazardEvaluator.ApplyImminentHold(track, evaluated, now, holdSeconds);
            Publish(track, ToLevel(decision), player, sendValues, inputStale, trackingLost, now, realtimeNow);
        }

        idsToClear.Clear();
        foreach (int id in active.Keys)
        {
            if (!trackIdsThisTick.Contains(id)) idsToClear.Add(id);
        }
        // 입력이 끊겨서 사라진 것과, 입력은 있는데 오래 안 보여서 사라진 것을 구분한다. 둘 다 안전이 확인된 것은 아니다.
        HazardClearReason removedReason = inputStale || trackingLost ? HazardClearReason.InputUnavailable : HazardClearReason.TrackExpired;
        foreach (int id in idsToClear) Clear(active[id], removedReason, realtimeNow);
    }

    public void ClearAll(HazardClearReason reason, double realtimeNow)
    {
        idsToClear.Clear();
        idsToClear.AddRange(active.Keys);
        foreach (int id in idsToClear) Clear(active[id], reason, realtimeNow);
    }

    private void Publish(WorldTrack track, HazardLevel level, Transform player, bool sendValues, bool inputStale, bool trackingLost, float now, double realtimeNow)
    {
        bool wasActive = active.TryGetValue(track.id, out HazardEvent last);

        if (level == HazardLevel.None)
        {
            if (wasActive) Clear(last, HazardClearReason.Resolved, realtimeNow);
            return;
        }

        HazardEvidence evidence = GetEvidence(track, inputStale, trackingLost, now);
        if (wasActive && !sendValues && last.Level == level && last.Evidence == evidence) return;

        // 수평 거리다. 사용자 위치가 눈높이라 3D 거리는 1.5m 아래로 내려가지 않아서, "바로 앞" 안내가 나오지 않는다.
        Vector3 offset = track.position - player.position;
        offset.y = 0f;

        Emit(new HazardEvent(
            track.id,
            wasActive ? HazardChange.Updated : HazardChange.Raised,
            level,
            wasActive ? last.Level : HazardLevel.None,
            evidence,
            HazardClearReason.None,
            track.label,
            track.BehavesStatic,
            offset.magnitude,
            GetBearing(player, offset),
            GetClosingSpeed(track, offset),
            evidence == HazardEvidence.Predicted || evidence == HazardEvidence.Stale ? (Vector3?)null : track.position, // 확인된 바닥이 아니다
            realtimeNow - (now - track.lastUpdateTime), // 트래커 시계의 경과 시간을 계약 시각으로 옮긴다
            realtimeNow));
    }

    private void Clear(HazardEvent last, HazardClearReason reason, double realtimeNow)
    {
        Emit(new HazardEvent(
            last.TrackId,
            HazardChange.Cleared,
            HazardLevel.None,
            last.Level,
            last.Evidence,
            reason,
            last.Label,
            last.IsStatic,
            last.DistanceMeters,
            last.BearingDegrees,
            last.ClosingSpeedMetersPerSecond,
            last.GroundPositionWorld,
            last.ObservedAtSeconds,
            realtimeNow));
    }

    private void Emit(HazardEvent e)
    {
        if (e.Change == HazardChange.Cleared) active.Remove(e.TrackId);
        else active[e.TrackId] = e;

        if (HazardChanged != null)
        {
            HazardChanged(e);
            return;
        }

        // 받는 쪽이 없으면 위험을 판정하고도 아무 경고가 나가지 않는다. 씬 연결 실수를 놓치지 않게 알린다.
        if (e.Change == HazardChange.Raised && !warnedNoSubscriber)
        {
            warnedNoSubscriber = true;
            Debug.LogError("[HazardEventPublisher] 위험 이벤트를 받는 쪽이 없어 경고가 나가지 않음 - HazardPresenter의 Event Source 연결을 확인");
        }
    }

    private static HazardLevel ToLevel(HazardDecision decision)
    {
        switch (decision)
        {
            case HazardDecision.Imminent: return HazardLevel.Imminent;
            case HazardDecision.LowTone: return HazardLevel.Caution;
            default: return HazardLevel.None;
        }
    }

    private static HazardEvidence GetEvidence(WorldTrack track, bool inputStale, bool trackingLost, float now)
    {
        if (trackingLost) return HazardEvidence.Stale;
        if (inputStale) return track.BehavesStatic ? HazardEvidence.Lost : HazardEvidence.Stale;

        // Lost인 트랙 중 움직이던 것만 WorldTracker.ExtrapolateLostTracks가 위치를 예측해 옮긴다.
        if (track.state == WorldTrackState.Lost) return track.BehavesStatic ? HazardEvidence.Lost : HazardEvidence.Predicted;
        return now - track.lastUpdateTime > ObservedMaxAgeSeconds ? HazardEvidence.Lost : HazardEvidence.Observed;
    }

    // 판정의 복도 축과 같이 사용자 정면(player.forward)만 기준으로 삼는다. 오른쪽이 양수다.
    private static float? GetBearing(Transform player, Vector3 horizontalOffset)
    {
        Vector3 forward = player.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f || horizontalOffset.sqrMagnitude < 0.0001f) return null;
        return Vector3.SignedAngle(forward, horizontalOffset, Vector3.up);
    }

    // 판정의 "다가오는지"처럼 물체의 움직임만 본다. 사용자가 걷는 속도는 넣지 않는다.
    private static float? GetClosingSpeed(WorldTrack track, Vector3 horizontalOffset)
    {
        if (track.BehavesStatic) return 0f;
        if (track.hitCount < 2 || horizontalOffset.sqrMagnitude < 0.0001f) return null; // 한 번만 봐서 속도를 아직 모른다

        Vector3 velocity = track.velocity;
        velocity.y = 0f;
        return -Vector3.Dot(velocity, horizontalOffset.normalized);
    }
}
