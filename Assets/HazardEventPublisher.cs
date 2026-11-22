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

    // 이보다 오래 안 보였으면 Observed가 아니다. 트래커가 멈춘 물체를 Lost로 바꾸는 기준(WorldTracker.StillLostTimeoutSeconds)과 같다.
    // 라벨이 정적인 물체(볼라드 등)는 트래커가 Lost로 바꾸지 않아서 이 값으로 판단한다. 탐지가 느리면 HazardWarningManager가 늘린다.
    public float ObservedMaxAgeSeconds { get; set; } = 3f;

    // custom 모델 라벨(볼라드·계단)은 custom이 돈 프레임에만 관측된다. custom을 번갈아 돌리면(B-11) 간격이 길어져서,
    // 위 기준을 그대로 쓰면 custom 결과를 한 번만 놓쳐도 Lost가 된다. C는 Lost인 대상의 반복 안내를 하지 않는다(#139).
    // ObservedMaxAgeSeconds보다 짧게 쓰지는 않는다. HazardWarningManager가 WorldTracker.CustomStillLostTimeoutSeconds로 채운다.
    public float CustomObservedMaxAgeSeconds { get; set; } = 3f;

    // #202: 횡단보도는 횡단보도 모델이 돈 프레임에만 관측된다(4주기에 한 번). custom과 같은 이유로 그 간격에 맞춘다.
    // HazardWarningManager가 WorldTracker.CrosswalkStillLostTimeoutSeconds로 채운다.
    public float CrosswalkObservedMaxAgeSeconds { get; set; } = 3f;

    // 11/20: 걷고 있으면 복도를 걷는 방향으로 둔다(WalkingDirection). 끄면 예전처럼 항상 폰 방향이다.
    // 폰에서 끄는 스위치는 HazardWarningManager가 읽는다(b_phone_hallway 파일).
    public bool UseWalkingDirection { get; set; } = true;

    /// <summary>마지막 Tick에서 판정에 쓴 복도 방향(수평 단위 벡터, 모르면 0). 화면의 복도 표시도 이 방향을 써야 판정과 맞는다.</summary>
    public Vector3 HallwayForward { get; private set; }

    /// <summary>마지막 Tick의 복도 방향 정보(걷는 방향을 썼는지, 폰 방향과의 차이). 로그용.</summary>
    public WalkingDirection Walking => walking;

    private readonly WalkingDirection walking = new WalkingDirection();
    private readonly Dictionary<int, HazardEvent> active = new Dictionary<int, HazardEvent>();
    private readonly HashSet<int> trackIdsThisTick = new HashSet<int>();
    private readonly HashSet<int> loggedFarPersons = new HashSet<int>();
    private readonly List<int> idsToClear = new List<int>();
    private float nextUpdateTime = float.NegativeInfinity;
    private bool warnedNoSubscriber;

    public event Action<HazardEvent> HazardChanged;
    public IReadOnlyCollection<HazardEvent> ActiveHazards => active.Values;

    /// <param name="now">트래커와 같은 시계(실제 시간, 초). 판정과 유지 시간에 쓴다.</param>
    /// <param name="realtimeNow">이벤트에 넣는 계약 시각(Time.realtimeSinceStartupAsDouble).</param>
    /// <param name="inputStale">탐지 입력이 끊겼는지. OnDeviceDetector.IsInputStale을 넘긴다.</param>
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
        bool inputStale,
        bool trackingLost)
    {
        bool sendValues = now >= nextUpdateTime;
        if (sendValues) nextUpdateTime = now + UpdateIntervalSeconds;

        // AR 트래킹이 끊기면 사용자 위치를 믿을 수 없어 걷는 방향도 처음부터 다시 잰다.
        if (trackingLost || !UseWalkingDirection) walking.Reset();
        HallwayForward = UseWalkingDirection && !trackingLost
            ? walking.Update(now, player.position, player.forward)
            : FlatForward(player);

        trackIdsThisTick.Clear();
        for (int i = 0; i < tracks.Count; i++)
        {
            WorldTrack track = tracks[i];
            if (!track.visualsSpawned) continue; // 아직 멀어서 내부적으로만 추적 중인 트랙은 판단 대상이 아니다
            trackIdsThisTick.Add(track.id);

            // 11/22 깔때기 복도: 지금 위험으로 알리는 중이면 깔때기 선에서만 풀리는 폭을 넓힌다(HazardEvaluator.FunnelReleaseMargin).
            bool imminentNow = active.TryGetValue(track.id, out HazardEvent current) && current.Level == HazardLevel.Imminent;
            HazardDecision evaluated = HazardEvaluator.Evaluate(track, player, HallwayForward, hallwayLength, hallwayHalfWidth, staticImminentDistance,
                imminentNow, out PathSide side);
            HazardDecision decision = HazardEvaluator.ApplyImminentHold(track, evaluated, now, holdSeconds);
            if (decision == HazardDecision.Imminent) side = PathSide.OnPath; // 풀린 뒤 1초 유지 중인 위험도 길 위로 보낸다
            Publish(track, ToLevel(decision), side, player, sendValues, inputStale, trackingLost, now, realtimeNow);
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
        walking.Reset();
        loggedFarPersons.Clear();
    }

    private static Vector3 FlatForward(Transform player)
    {
        Vector3 forward = player.forward;
        forward.y = 0f;
        return forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.zero;
    }

    private void Publish(WorldTrack track, HazardLevel level, PathSide side, Transform player, bool sendValues, bool inputStale, bool trackingLost, float now, double realtimeNow)
    {
        bool wasActive = active.TryGetValue(track.id, out HazardEvent last);

        if (level == HazardLevel.None)
        {
            if (wasActive) Clear(last, HazardClearReason.Resolved, realtimeNow);
            return;
        }

        HazardEvidence evidence = GetEvidence(track, inputStale, trackingLost, now);
        bool wasImminent = wasActive && last.Level == HazardLevel.Imminent;
        if (level == HazardLevel.Imminent && !wasImminent && !CanStartImminent(track.label, evidence)) level = HazardLevel.Caution;
        // 우선순위 6: 상자에 비해 너무 가깝게 잡힌 사람(먼 사람을 5m로)은 위험을 새로 시작하지 않는다. 트랙마다 한 번 로그를 남긴다.
        if (level == HazardLevel.Imminent && !wasImminent && HazardEvaluator.PersonLooksFartherThanMeasured(track))
        {
            level = HazardLevel.Caution;
            if (loggedFarPersons.Add(track.id))
                Debug.Log($"[B 사람 거리 의심] {track.label}#{track.id} 광선 {track.lastRange:F1}m 상자 높이 {track.lastBox.height:F2} " +
                    $"높이×광선 {track.lastBox.height * track.lastRange:F2}(기준 {HazardEvaluator.MinPersonSizeRange:F1}) → 위험 대신 주의");
        }
        StairsDirection stairs = track.label == DetectionLabels.Stairs ? track.stairsDirection : StairsDirection.Unknown;
        if (wasActive && !sendValues && last.Level == level && last.Evidence == evidence && last.PathSide == side && last.StairsDirection == stairs) return;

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
            realtimeNow,
            side,
            stairs));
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
            realtimeNow,
            last.PathSide,
            last.StairsDirection));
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

    /// <summary>
    /// #222: 이 근거로 위험을 새로 시작할 수 있는지. 이미 위험이던 트랙은 근거가 바뀌어도 위험을 이어간다(Publish).
    /// 11/18 낮 걷기에서 사람 위험 시작 34번 중 5번은 놓친 사람이 떠난 자리였다. 멈춘 사람은 고정물처럼 복도 안 5m면 위험인데,
    /// 놓친 뒤에도 그 자리에 남아 사용자가 다가가면 Lost 근거로 새 위험이 됐다(3.9~5.5초 전 관측). 지나가던 사람은 놓친 사이
    /// 예측 위치(Predicted)가 복도로 들어와 새 위험이 됐다. 그 사람이 아직 있는지 모르는데 C는 "바로 앞 사람"을 말하고 강하게 진동한다.
    /// 그래서 사람은 지금 보이는 관측으로만 위험을 새로 시작하고, 그 밖에는 주의(비프)까지만 올린다.
    /// 볼라드·계단은 가까이 가면 화면 아래로 빠져 Lost가 되는 게 정상이고, 차는 놓쳐도 예측으로 알려야 해서 그대로 둔다.
    /// </summary>
    public static bool CanStartImminent(string label, HazardEvidence evidence)
    {
        return evidence == HazardEvidence.Observed || label != DetectionLabels.Person;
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

    private HazardEvidence GetEvidence(WorldTrack track, bool inputStale, bool trackingLost, float now)
    {
        if (trackingLost) return HazardEvidence.Stale;
        if (inputStale) return track.BehavesStatic ? HazardEvidence.Lost : HazardEvidence.Stale;

        // 움직이는 트랙은 WorldTracker.ExtrapolateMovingTracks가 매 프레임 옮긴다. Lost면 관측 없이 예측만 한 위치다.
        // 주차 자리 근처의 차는 예측해서 옮기지 않으므로 Predicted가 아니다(#145).
        if (track.state == WorldTrackState.Lost) return track.BehavesStatic || WorldTracker.IsNearParkedSpot(track) ? HazardEvidence.Lost : HazardEvidence.Predicted;
        float maxAge = DetectionFrameProcessor.IsCustomModelLabel(track.label)
            ? Mathf.Max(ObservedMaxAgeSeconds, CustomObservedMaxAgeSeconds)
            : track.label == DetectionLabels.Crosswalk
                ? Mathf.Max(ObservedMaxAgeSeconds, CrosswalkObservedMaxAgeSeconds)
                : ObservedMaxAgeSeconds;
        return now - track.lastUpdateTime > maxAge ? HazardEvidence.Lost : HazardEvidence.Observed;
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
