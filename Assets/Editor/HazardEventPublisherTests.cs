using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

// #70(B-2): 판정 결과가 계약대로 위험 이벤트로 나가는지 검증한다. 소리·깜빡임·모델 추론은 실행하지 않는다.
// 플레이어는 눈높이(1.5m)에 서서 +Z를 보고, 물체 위치는 바닥(y=0)이다.
public class HazardEventPublisherTests
{
    private const float HallwayLength = 15f;
    private const float HallwayHalfWidth = 2f;
    private const float StaticImminentDistance = 5f;
    private const float HoldSeconds = 1f;
    private const double RealtimeOffset = 90.0;
    private const float Interval = HazardEventPublisher.UpdateIntervalSeconds;
    private const float FrameTime = 0.033f;
    private const float Tolerance = 0.001f;

    private float now;
    private bool inputStale;
    private bool trackingLost;
    private int nextId;
    private HazardEventPublisher publisher;
    private List<HazardEvent> events;
    private List<WorldTrack> tracks;
    private GameObject playerObject;
    private Transform player;

    [SetUp]
    public void SetUp()
    {
        now = 10f;
        inputStale = false;
        trackingLost = false;
        nextId = 1;
        publisher = new HazardEventPublisher();
        events = new List<HazardEvent>();
        publisher.HazardChanged += events.Add;
        tracks = new List<WorldTrack>();
        playerObject = new GameObject("#70 Player");
        player = playerObject.transform;
        player.position = new Vector3(0f, 1.5f, 0f);
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    [Test]
    public void RaisedOnceWithValuesWhenHazardAppears()
    {
        Vector3 position = new Vector3(0f, 0f, 3f);
        WorldTrack track = AddTrack("bollard", position);

        Tick();

        HazardEvent e = events.Single();
        Assert.AreEqual(track.id, e.TrackId);
        Assert.AreEqual(HazardChange.Raised, e.Change);
        Assert.AreEqual(HazardLevel.Imminent, e.Level);
        Assert.AreEqual(HazardLevel.None, e.PreviousLevel);
        Assert.AreEqual(HazardEvidence.Observed, e.Evidence);
        Assert.AreEqual(HazardClearReason.None, e.ClearReason);
        Assert.IsTrue(e.IsStatic);
        Assert.AreEqual(position, e.GroundPositionWorld);
        Assert.AreEqual(1, publisher.ActiveHazards.Count);
    }

    [Test]
    public void TrackBeforeVisualsSpawnIsNotReported()
    {
        AddTrack("bollard", new Vector3(0f, 0f, 3f)).visualsSpawned = false;

        Tick();

        CollectionAssert.IsEmpty(events);
    }

    [Test]
    public void SafeTrackSendsNothing()
    {
        AddTrack("bollard", new Vector3(0f, 0f, 10f));

        Tick();

        CollectionAssert.IsEmpty(events);
    }

    [Test]
    public void SameLevelSendsValuesOnlyAtInterval()
    {
        AddTrack("bollard", new Vector3(0f, 0f, 3f));
        Tick();

        player.position += Vector3.forward * 0.5f;
        now += Interval * 0.5f;
        Tick();
        Assert.AreEqual(1, events.Count, "주기 전에는 값만 바뀌어도 보내지 않는다.");

        now += Interval;
        Tick();

        HazardEvent updated = events.Last();
        Assert.AreEqual(2, events.Count);
        Assert.AreEqual(HazardChange.Updated, updated.Change);
        Assert.AreEqual(HazardLevel.Imminent, updated.Level);
        Assert.AreEqual(HazardLevel.Imminent, updated.PreviousLevel);
        Assert.AreEqual(2.5f, updated.DistanceMeters.Value, Tolerance);
    }

    [Test]
    public void LevelChangeIsSentWithoutWaitingForInterval()
    {
        Vector3 position = new Vector3(0f, 0f, 10f);
        WorldTrack track = AddTrack("car", position);
        Tick();
        Assert.AreEqual(HazardLevel.Caution, events.Single().Level);

        track.positionHistory.Add(position + Vector3.forward);
        track.positionHistory.Add(position);
        // #145: 차는 관측 3번 이상 + 2m/s 이상일 때만 다가오는 것으로 본다. 이 테스트는 단계가 바뀌는 순간 바로 보내는지만 본다.
        track.hitCount = HazardEvaluator.MinVehicleApproachHits;
        track.velocity = Vector3.back * 3f;
        // 최근 두 관측 사이 속도도 일관돼야 한다(#145 주차 통로).
        track.lastRawVelocity = track.velocity;
        track.previousRawVelocity = track.velocity;
        track.rawVelocityCount = 2;
        // #220: 최근 관측 전체로도 위치 흔들림보다 많이 움직였어야 한다(1초에 3m).
        track.measuredHistory.Add(position + Vector3.forward * 3f);
        track.measuredHistoryTimes.Add(now - 1f);
        track.measuredHistory.Add(position);
        track.measuredHistoryTimes.Add(now);
        now += FrameTime;
        Tick();

        HazardEvent updated = events.Last();
        Assert.AreEqual(2, events.Count);
        Assert.AreEqual(HazardChange.Updated, updated.Change);
        Assert.AreEqual(HazardLevel.Imminent, updated.Level);
        Assert.AreEqual(HazardLevel.Caution, updated.PreviousLevel);
    }

    [Test]
    public void ClearedAsResolvedOnlyAfterImminentHold()
    {
        AddTrack("bollard", new Vector3(0f, 0f, 3f));
        Tick();
        player.rotation = Quaternion.Euler(0f, 180f, 0f); // 뒤돌면 복도에서 벗어난다

        now += HoldSeconds * 0.5f;
        Tick();
        Assert.AreEqual(HazardLevel.Imminent, publisher.ActiveHazards.Single().Level, "유지 시간 동안은 풀리지 않는다.");

        now += HoldSeconds;
        Tick();

        HazardEvent cleared = events.Last();
        Assert.AreEqual(HazardChange.Cleared, cleared.Change);
        Assert.AreEqual(HazardClearReason.Resolved, cleared.ClearReason);
        Assert.AreEqual(HazardLevel.None, cleared.Level);
        Assert.AreEqual(HazardLevel.Imminent, cleared.PreviousLevel);
        CollectionAssert.IsEmpty(publisher.ActiveHazards);
    }

    [Test]
    public void TrackRemovedFromTrackerIsClearedAsExpired()
    {
        WorldTrack track = AddTrack("bollard", new Vector3(0f, 0f, 3f));
        Tick();

        tracks.Clear();
        now += FrameTime;
        Tick();

        HazardEvent cleared = events.Last();
        Assert.AreEqual(track.id, cleared.TrackId);
        Assert.AreEqual(HazardChange.Cleared, cleared.Change);
        Assert.AreEqual(HazardClearReason.TrackExpired, cleared.ClearReason);
        CollectionAssert.IsEmpty(publisher.ActiveHazards);
    }

    [Test]
    public void ClearAllSendsReasonForEveryActiveHazardOnce()
    {
        AddTrack("bollard", new Vector3(0f, 0f, 3f));
        AddTrack("bollard", new Vector3(1f, 0f, 3f));
        Tick();
        events.Clear();

        publisher.ClearAll(HazardClearReason.SessionReset, now + RealtimeOffset);
        publisher.ClearAll(HazardClearReason.SessionReset, now + RealtimeOffset);

        Assert.AreEqual(2, events.Count);
        Assert.IsTrue(events.All(e => e.Change == HazardChange.Cleared && e.ClearReason == HazardClearReason.SessionReset));
        CollectionAssert.IsEmpty(publisher.ActiveHazards);
    }

    [Test]
    public void ActiveHazardsIsCurrentWhenEventArrives()
    {
        var counts = new List<int>();
        publisher.HazardChanged += e => counts.Add(publisher.ActiveHazards.Count);
        AddTrack("bollard", new Vector3(0f, 0f, 3f));
        Tick();

        tracks.Clear();
        now += FrameTime;
        Tick();

        CollectionAssert.AreEqual(new[] { 1, 0 }, counts);
    }

    [Test]
    public void MovingTrackThatIsLostIsPredictedWithoutGroundPosition()
    {
        WorldTrack track = AddTrack("car", new Vector3(0f, 0f, 8f));
        track.state = WorldTrackState.Lost;

        Tick();

        HazardEvent e = events.Single();
        Assert.AreEqual(HazardEvidence.Predicted, e.Evidence);
        Assert.IsFalse(e.GroundPositionWorld.HasValue, "예측 위치를 확인된 바닥으로 보내면 안 된다.");
        Assert.AreEqual(8f, e.DistanceMeters.Value, Tolerance);
    }

    [Test]
    public void StoppedTrackThatIsLostKeepsWarningAtKnownPosition()
    {
        Vector3 position = new Vector3(0f, 0f, 3f);
        WorldTrack track = AddTrack("car", position);
        track.stillFrameCount = 3;
        track.velocity = new Vector3(0f, 0f, -5f);
        track.state = WorldTrackState.Lost;

        Tick();

        HazardEvent e = events.Single();
        Assert.AreEqual(HazardLevel.Imminent, e.Level);
        Assert.AreEqual(HazardEvidence.Lost, e.Evidence);
        Assert.IsTrue(e.IsStatic);
        Assert.AreEqual(position, e.GroundPositionWorld);
        Assert.AreEqual(0f, e.ClosingSpeedMetersPerSecond, "정차 직전에 남은 속도를 보내면 안 된다.");
    }

    [Test]
    public void LabelStaticTrackUnseenForLongIsLostButStillWarns()
    {
        AddTrack("bollard", new Vector3(0f, 0f, 4f));
        Tick();
        Assert.AreEqual(HazardEvidence.Observed, events.Single().Evidence);

        now += 3.1f;
        Tick();

        HazardEvent updated = events.Last();
        Assert.AreEqual(HazardEvidence.Lost, updated.Evidence);
        Assert.AreEqual(HazardLevel.Imminent, updated.Level);
        Assert.AreEqual(new Vector3(0f, 0f, 4f), updated.GroundPositionWorld);
    }

    [Test]
    public void EvidenceChangeIsSentWithoutWaitingForInterval()
    {
        WorldTrack track = AddTrack("car", new Vector3(0f, 0f, 8f));
        Tick();

        track.state = WorldTrackState.Lost;
        now += FrameTime;
        Tick();

        Assert.AreEqual(2, events.Count);
        Assert.AreEqual(HazardEvidence.Predicted, events.Last().Evidence);
    }

    // 수평 거리가 아니면 눈높이 때문에 항상 1.5m 이상이 되어 "바로 앞" 안내가 나오지 않는다.
    [Test]
    public void DistanceIsHorizontalNotFromEyeHeight()
    {
        AddTrack("bollard", new Vector3(0f, 0f, 1f));

        Tick();

        Assert.AreEqual(1f, events.Single().DistanceMeters.Value, Tolerance);
    }

    [TestCase(0f, 0f, 3f, 0f)]
    [TestCase(1.5f, 0f, 1.5f, 45f)]
    [TestCase(-1.5f, 0f, 1.5f, -45f)]
    public void BearingIsPositiveToTheRight(float x, float y, float z, float expected)
    {
        AddTrack("bollard", new Vector3(x, y, z));

        Tick();

        Assert.AreEqual(expected, events.Single().BearingDegrees.Value, Tolerance);
    }

    // 사용자가 돌아도 사용자 정면 기준으로 한 번만 계산한다. 방향이 두 번 적용되면 값이 틀어진다.
    [TestCase(3f, 0f, 0f, 0f)]
    [TestCase(1.5f, 0f, -1.5f, 45f)]
    [TestCase(1.5f, 0f, 1.5f, -45f)]
    public void BearingFollowsPlayerRotationOnce(float x, float y, float z, float expected)
    {
        player.rotation = Quaternion.Euler(0f, 90f, 0f); // +X를 본다. 오른쪽은 -Z다
        AddTrack("bollard", new Vector3(x, y, z));

        Tick();

        Assert.AreEqual(expected, events.Single().BearingDegrees.Value, Tolerance);
    }

    [TestCase(-3f, 3f)]
    [TestCase(3f, -3f)]
    public void ClosingSpeedIsPositiveWhenApproaching(float velocityZ, float expected)
    {
        AddTrack("car", new Vector3(0f, 0f, 6f)).velocity = new Vector3(0f, 0f, velocityZ);

        Tick();

        Assert.AreEqual(expected, events.Single().ClosingSpeedMetersPerSecond.Value, Tolerance);
    }

    [Test]
    public void ClosingSpeedIsUnknownAfterSingleSighting()
    {
        AddTrack("car", new Vector3(0f, 0f, 6f)).hitCount = 1;

        Tick();

        Assert.IsFalse(events.Single().ClosingSpeedMetersPerSecond.HasValue, "모르는 값을 0으로 채우면 안 된다.");
    }

    [Test]
    public void TimesUseContractClock()
    {
        AddTrack("car", new Vector3(0f, 0f, 6f)).lastUpdateTime = now - 0.25f;

        Tick();

        HazardEvent e = events.Single();
        Assert.AreEqual(now + RealtimeOffset, e.EmittedAtSeconds, Tolerance);
        Assert.AreEqual(now + RealtimeOffset - 0.25, e.ObservedAtSeconds, Tolerance);
    }

    // 차량이 잠깐 안 보여도 같은 id로 경고가 이어지고, 추적이 끝나야 안전 확인 없이 해제된다.
    [Test]
    public void ApproachingCarStaysOneHazardUntilTrackExpires()
    {
        var tracker = new WorldTracker(() => now);
        const float inferInterval = 0.3f;
        const int framesPerCycle = 9;

        for (int cycle = 0; cycle < 6; cycle++)
        {
            RunFrames(tracker, framesPerCycle, inferInterval / framesPerCycle);
            // 0.3초에 0.75m = 2.5m/s. #145에서 차는 2m/s 이상만 다가오는 것으로 봐서 경계값(2m/s)을 피했다.
            var (track, _) = tracker.Update("car", new Vector3(0f, 0f, 14f - 0.75f * cycle), false, player.position);
            track.visualsSpawned = true;
            tracker.UpdateStatesAndRemove(30f, player.position, null);
        }

        for (int cycle = 0; cycle < 8; cycle++)
        {
            RunFrames(tracker, framesPerCycle, inferInterval / framesPerCycle);
            tracker.UpdateStatesAndRemove(30f, player.position, null);
        }
        RunFrames(tracker, 1, FrameTime);

        Assert.AreEqual(1, events.Select(e => e.TrackId).Distinct().Count(), "추적이 끊겨 id가 바뀌면 안 된다.");
        Assert.AreEqual(HazardChange.Raised, events.First().Change);
        Assert.IsTrue(events.Any(e => e.Level == HazardLevel.Imminent));
        Assert.IsTrue(events.Any(e => e.Evidence == HazardEvidence.Predicted), "안 보이는 동안 예측으로 경고를 유지한다.");
        Assert.AreEqual(1, events.Count(e => e.Change == HazardChange.Cleared));
        Assert.AreEqual(HazardClearReason.TrackExpired, events.Last().ClearReason);
    }

    // 정지 장애물로 걸어가면 경고가 끊기지 않고, "바로 앞" 거리까지 내려가며, 지나친 뒤에 해제된다.
    [Test]
    public void WalkingPastBollardWarnsContinuouslyUntilPassed()
    {
        const float walkSpeed = 1.4f;
        const float obstacleZ = 10f;
        WorldTrack track = AddTrack("bollard", new Vector3(0f, 0f, obstacleZ));
        track.visualsSpawned = false;

        while (player.position.z < obstacleZ + 3f)
        {
            player.position += Vector3.forward * (walkSpeed * FrameTime);
            now += FrameTime;
            track.lastUpdateTime = now;
            if (Vector3.Distance(track.position, player.position) <= StaticImminentDistance) track.visualsSpawned = true;
            Tick();
        }

        Assert.AreEqual(HazardChange.Raised, events.First().Change);
        Assert.AreEqual(1, events.Count(e => e.Change == HazardChange.Raised), "경고가 중간에 끊겼다 다시 시작되면 안 된다.");
        Assert.IsTrue(events.Any(e => e.DistanceMeters < 1.5f), "바로 앞 거리까지 값이 내려가야 한다.");
        Assert.IsTrue(events.Where(e => e.Change != HazardChange.Cleared).All(e => e.Level == HazardLevel.Imminent));
        Assert.AreEqual(HazardClearReason.Resolved, events.Last().ClearReason);
    }

    [Test]
    public void MissingSubscriberIsLoggedOnce()
    {
        var unsubscribed = new HazardEventPublisher();
        AddTrack("bollard", new Vector3(0f, 0f, 3f));
        LogAssert.Expect(LogType.Error, new Regex("위험 이벤트를 받는 쪽이 없어"));

        unsubscribed.Tick(tracks, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now + RealtimeOffset, inputStale, trackingLost);
        AddTrack("bollard", new Vector3(1f, 0f, 3f));
        now += Interval;
        unsubscribed.Tick(tracks, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now + RealtimeOffset, inputStale, trackingLost);

        Assert.AreEqual(2, unsubscribed.ActiveHazards.Count);
    }

    // 씬에서 HazardPresenter의 Event Source에 HazardWarningManager를 넣었을 때 실제 판정이 표현 쪽까지 도착하는지 본다.
    [Test]
    public void PresenterConnectedToManagerReceivesHazards()
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        var managerObject = new GameObject("#70 Manager");
        var presenterObject = new GameObject("#70 Presenter");
        try
        {
            var manager = managerObject.AddComponent<HazardWarningManager>();
            var presenter = presenterObject.AddComponent<HazardPresenter>();
            typeof(HazardPresenter).GetField("eventSource", Private).SetValue(presenter, manager);
            typeof(HazardPresenter).GetMethod("OnEnable", Private).Invoke(presenter, null);
            var managerPublisher = (HazardEventPublisher)typeof(HazardWarningManager).GetField("publisher", Private).GetValue(manager);

            AddTrack("bollard", new Vector3(0f, 0f, 3f));
            managerPublisher.Tick(tracks, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now + RealtimeOffset, inputStale, trackingLost);
            Assert.AreEqual(HazardLevel.Imminent, presenter.ActiveHazards.Single().Level);
            Assert.AreEqual(1, manager.ActiveHazards.Count);

            tracks.Clear();
            now += FrameTime;
            managerPublisher.Tick(tracks, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now + RealtimeOffset, inputStale, trackingLost);
            CollectionAssert.IsEmpty(presenter.ActiveHazards);

            typeof(HazardPresenter).GetMethod("OnDisable", Private).Invoke(presenter, null);
        }
        finally
        {
            Object.DestroyImmediate(presenterObject);
            Object.DestroyImmediate(managerObject);
        }
    }

    // #85: 입력이 끊기면 움직이는 물체는 위치를 모른다. 바닥 위치도 보내지 않는다.
    [Test]
    public void MovingTrackBecomesStaleWhenInputStops()
    {
        AddTrack("car", new Vector3(0f, 0f, 8f));
        Tick();
        Assert.AreEqual(HazardEvidence.Observed, events.Last().Evidence);

        inputStale = true;
        now += FrameTime;
        Tick();

        HazardEvent e = events.Last();
        Assert.AreEqual(2, events.Count, "근거가 바뀌면 주기를 기다리지 않는다.");
        Assert.AreEqual(HazardEvidence.Stale, e.Evidence);
        Assert.IsFalse(e.GroundPositionWorld.HasValue);
    }

    // Stale은 HazardPresenter가 비프에서 뺀다. 고정물을 Stale로 보내면 입력이 끊겼을 때 앞의 볼라드 경고가 사라진다.
    [Test]
    public void StaticObstacleKeepsWarningWhenInputStops()
    {
        Vector3 position = new Vector3(0f, 0f, 4f);
        AddTrack("bollard", position);
        Tick();

        inputStale = true;
        player.position += Vector3.forward * 1f;
        now += Interval;
        Tick();

        HazardEvent e = events.Last();
        Assert.AreEqual(HazardEvidence.Lost, e.Evidence);
        Assert.AreEqual(HazardLevel.Imminent, e.Level);
        Assert.AreEqual(position, e.GroundPositionWorld);
        Assert.AreEqual(3f, e.DistanceMeters.Value, Tolerance, "사용자가 걸으면 거리는 계속 갱신돼야 한다.");
    }

    [Test]
    public void StoppedCarKeepsWarningWhenInputStops()
    {
        WorldTrack track = AddTrack("car", new Vector3(0f, 0f, 3f));
        track.stillFrameCount = 3;
        inputStale = true;

        Tick();

        Assert.AreEqual(HazardEvidence.Lost, events.Single().Evidence);
        Assert.AreEqual(HazardLevel.Imminent, events.Single().Level);
    }

    // 고정물이 입력이 끊긴 동안 새로 복도에 들어와도 경고해야 한다.
    [Test]
    public void StaticObstacleCanStillBeRaisedWhileInputIsDown()
    {
        inputStale = true;
        AddTrack("bollard", new Vector3(0f, 0f, 3f));

        Tick();

        Assert.AreEqual(HazardChange.Raised, events.Single().Change);
        Assert.AreEqual(HazardEvidence.Lost, events.Single().Evidence);
    }

    [Test]
    public void TrackRemovedWhileInputIsDownIsClearedAsInputUnavailable()
    {
        AddTrack("car", new Vector3(0f, 0f, 8f));
        Tick();

        tracks.Clear();
        inputStale = true;
        now += FrameTime;
        Tick();

        Assert.AreEqual(HazardChange.Cleared, events.Last().Change);
        Assert.AreEqual(HazardClearReason.InputUnavailable, events.Last().ClearReason);
    }

    [Test]
    public void EvidenceReturnsToObservedWhenInputRecovers()
    {
        AddTrack("car", new Vector3(0f, 0f, 8f));
        inputStale = true;
        Tick();
        Assert.AreEqual(HazardEvidence.Stale, events.Last().Evidence);

        inputStale = false;
        now += FrameTime;
        Tick();

        Assert.AreEqual(HazardEvidence.Observed, events.Last().Evidence);
        Assert.IsTrue(events.Last().GroundPositionWorld.HasValue);
    }

    // 탐지가 멈춘 뒤 차는 예측을 거쳐 Stale이 되고, 안전 확인 없이 입력 끊김으로 해제된다.
    [Test]
    public void MovingCarAfterDetectionStopsEndsAsInputUnavailable()
    {
        var tracker = new WorldTracker(() => now);
        const float inferInterval = 0.3f;
        const int framesPerCycle = 9;
        float lastInput = now;

        for (int cycle = 0; cycle < 6; cycle++)
        {
            inputStale = now - lastInput > OnDeviceDetector.MinInputStaleSeconds;
            RunFrames(tracker, framesPerCycle, inferInterval / framesPerCycle);
            var (track, _) = tracker.Update("car", new Vector3(0f, 0f, 14f - 0.6f * cycle), false, player.position);
            track.visualsSpawned = true;
            lastInput = now;
            inputStale = false;
            tracker.UpdateStatesAndRemove(30f, player.position, null);
        }

        for (int cycle = 0; cycle < 8; cycle++)
        {
            inputStale = now - lastInput > OnDeviceDetector.MinInputStaleSeconds;
            RunFrames(tracker, framesPerCycle, inferInterval / framesPerCycle);
            inputStale = now - lastInput > OnDeviceDetector.MinInputStaleSeconds;
            tracker.UpdateStatesAndRemove(30f, player.position, null);
        }
        RunFrames(tracker, 1, FrameTime);

        Assert.IsTrue(events.Any(e => e.Evidence == HazardEvidence.Predicted));
        Assert.IsTrue(events.Any(e => e.Evidence == HazardEvidence.Stale));
        Assert.AreEqual(HazardClearReason.InputUnavailable, events.Last().ClearReason);
    }

    // 트래킹이 끊기면 사용자 위치를 믿을 수 없다. 입력 끊김과 달리 고정물까지의 거리도 틀리므로 Stale로 보낸다.
    [TestCase("bollard")]
    [TestCase("car")]
    public void EveryHazardBecomesStaleWhenTrackingIsLost(string label)
    {
        AddTrack(label, new Vector3(0f, 0f, 3f));
        Tick();
        Assert.AreEqual(HazardEvidence.Observed, events.Last().Evidence);

        trackingLost = true;
        now += FrameTime;
        Tick();

        Assert.AreEqual(2, events.Count, "근거가 바뀌면 주기를 기다리지 않는다.");
        Assert.AreEqual(HazardEvidence.Stale, events.Last().Evidence);
        Assert.IsFalse(events.Last().GroundPositionWorld.HasValue);
    }

    [Test]
    public void StoppedCarIsStaleWhenTrackingIsLost()
    {
        AddTrack("car", new Vector3(0f, 0f, 3f)).stillFrameCount = 3;
        trackingLost = true;

        Tick();

        Assert.AreEqual(HazardEvidence.Stale, events.Single().Evidence);
    }

    [Test]
    public void TrackRemovedWhileTrackingIsLostIsClearedAsInputUnavailable()
    {
        AddTrack("car", new Vector3(0f, 0f, 8f));
        Tick();

        tracks.Clear();
        trackingLost = true;
        now += FrameTime;
        Tick();

        Assert.AreEqual(HazardClearReason.InputUnavailable, events.Last().ClearReason);
    }

    [Test]
    public void EvidenceReturnsAfterTrackingRecovers()
    {
        AddTrack("bollard", new Vector3(0f, 0f, 3f));
        trackingLost = true;
        Tick();

        trackingLost = false;
        now += FrameTime;
        Tick();

        Assert.AreEqual(HazardEvidence.Observed, events.Last().Evidence);
        Assert.IsTrue(events.Last().GroundPositionWorld.HasValue);
    }

    // #112: 탐지가 느리면 고정물을 Observed로 보는 시간도 늘어난다. 한 번 놓쳤다고 Lost가 되면 안 된다.
    [Test]
    public void LabelStaticTrackStaysObservedWithLongerMaxAge()
    {
        publisher.ObservedMaxAgeSeconds = 12f;
        AddTrack("bollard", new Vector3(0f, 0f, 4f));

        now += 4.1f;
        Tick();

        Assert.AreEqual(HazardEvidence.Observed, events.Last().Evidence);
    }

    // #139: custom을 2번에 1번 돌려 볼라드가 2.4초마다 관측되면, custom이 한 번 놓쳐도(4.8초) Observed로 남는다.
    [Test]
    public void CustomLabelUsesCustomMaxAge()
    {
        publisher.ObservedMaxAgeSeconds = 3.6f;
        publisher.CustomObservedMaxAgeSeconds = 7.2f;
        AddTrack("bollard", new Vector3(0f, 0f, 4f));

        now += 4.8f;
        Tick();
        Assert.AreEqual(HazardEvidence.Observed, events.Last().Evidence);

        now += 2.5f;
        Tick();
        Assert.AreEqual(HazardEvidence.Lost, events.Last().Evidence, "custom 결과를 3번 놓치면 Lost다.");
    }

    // #139: stock 라벨은 매 프레임 관측되므로 custom 기준을 쓰지 않는다.
    [Test]
    public void StockLabelKeepsObservedMaxAge()
    {
        publisher.ObservedMaxAgeSeconds = 3.6f;
        publisher.CustomObservedMaxAgeSeconds = 7.2f;
        AddTrack("car", new Vector3(0f, 0f, 3f)).stillFrameCount = 3;

        now += 4.8f;
        Tick();

        Assert.AreEqual(HazardEvidence.Lost, events.Last().Evidence);
    }

    // #222: 놓친 멈춘 사람(5초 전 관측)이 남은 자리는 위험을 새로 시작하지 않고 주의까지만 올린다(11/18 person#206·#290·#405).
    // 다시 보이면 위험이다.
    [Test]
    public void LostStoppedPersonStartsOnlyCautionUntilSeenAgain()
    {
        WorldTrack track = AddTrack(DetectionLabels.Person, new Vector3(0f, 0f, 2.5f));
        track.stillFrameCount = 3;
        track.state = WorldTrackState.Lost;
        track.lastUpdateTime = now - 5f;

        Tick();

        HazardEvent e = events.Single();
        Assert.AreEqual(HazardEvidence.Lost, e.Evidence);
        Assert.AreEqual(HazardLevel.Caution, e.Level);

        track.state = WorldTrackState.Confirmed;
        track.lastUpdateTime = now;
        now += FrameTime;
        Tick();

        Assert.AreEqual(HazardEvidence.Observed, events.Last().Evidence);
        Assert.AreEqual(HazardLevel.Imminent, events.Last().Level);
    }

    // #222: 놓친 사이 예측 위치(Predicted)만으로는 사람 위험을 새로 시작하지 않는다(11/18 person#457, 밤 #153).
    [Test]
    public void PredictedPersonStartsOnlyCaution()
    {
        WorldTrack track = AddTrack(DetectionLabels.Person, new Vector3(0f, 0f, 2.5f));
        track.positionHistory.Add(new Vector3(0f, 0f, 4f));
        track.positionHistory.Add(new Vector3(0f, 0f, 2.5f));
        track.velocity = Vector3.back;
        track.state = WorldTrackState.Lost;

        Tick();

        HazardEvent e = events.Single();
        Assert.AreEqual(HazardEvidence.Predicted, e.Evidence);
        Assert.AreEqual(HazardLevel.Caution, e.Level);
    }

    // #222: 보이는 동안 위험이던 사람은 놓쳐도 위험을 이어간다. 가까이 와서 화면에서 빠지는 경우(#123)를 끊지 않는다.
    [Test]
    public void PersonImminentWhileSeenStaysImminentWhenLost()
    {
        WorldTrack track = AddTrack(DetectionLabels.Person, new Vector3(0f, 0f, 2.5f));
        track.stillFrameCount = 3;
        Tick();
        Assert.AreEqual(HazardLevel.Imminent, events.Single().Level);

        track.state = WorldTrackState.Lost;
        now += 3.5f;
        Tick();

        Assert.AreEqual(HazardEvidence.Lost, events.Last().Evidence);
        Assert.AreEqual(HazardLevel.Imminent, events.Last().Level);
    }

    // #222: 볼라드는 가까이 가면 화면 아래로 빠져 Lost가 되는 게 정상이라, Lost로도 위험을 새로 시작한다.
    [Test]
    public void LostBollardStillStartsImminent()
    {
        WorldTrack track = AddTrack("bollard", new Vector3(0f, 0f, 2.5f));
        track.lastUpdateTime = now - 4f;

        Tick();

        HazardEvent e = events.Single();
        Assert.AreEqual(HazardEvidence.Lost, e.Evidence);
        Assert.AreEqual(HazardLevel.Imminent, e.Level);
    }

    // 11/20: 걷고 있으면 복도는 걷는 방향이다. 폰이 25° 오른쪽을 봐도 걷는 방향(+Z) 복도 밖의 볼라드는 위험이 아니다.
    // 11/22 깔때기 복도: 볼라드는 폰 방향 선 위 4.9m(걷는 방향으로는 옆 2.07m라 네모 ±2m 밖).
    private static readonly Vector3 BollardOnPhoneLine = Quaternion.Euler(0f, 25f, 0f) * new Vector3(0f, 0f, 4.9f) + new Vector3(0f, -1.5f, 0f);

    [Test]
    public void WalkingHallwayIgnoresObstacleOnlyInPhoneDirection()
    {
        player.rotation = Quaternion.Euler(0f, 25f, 0f);
        WalkForward(2f);
        AddTrack("bollard", player.position + BollardOnPhoneLine);

        Tick();

        Assert.That(Vector3.Angle(publisher.HallwayForward, Vector3.forward), Is.LessThan(1f));
        Assert.IsTrue(publisher.Walking.FollowsWalking);
        Assert.IsEmpty(events);
    }

    // b_phone_hallway 스위치(UseWalkingDirection = false)면 예전처럼 폰 방향 복도다.
    [Test]
    public void PhoneHallwaySwitchUsesPhoneDirection()
    {
        publisher.UseWalkingDirection = false;
        player.rotation = Quaternion.Euler(0f, 25f, 0f);
        WalkForward(2f);
        AddTrack("bollard", player.position + BollardOnPhoneLine);

        Tick();

        Assert.That(Vector3.Angle(publisher.HallwayForward, player.rotation * Vector3.forward), Is.LessThan(1f));
        Assert.AreEqual(HazardLevel.Imminent, events.Single().Level);
    }

    // 11/22 깔때기 복도: 깔때기 밖 옆(네모 안) 대상은 주의 + 왼쪽·오른쪽(PathSide)으로 보낸다. 위험은 길 위(OnPath)다.
    [Test]
    public void SideObjectIsCautionWithPathSide()
    {
        WorldTrack left = AddTrack("bollard", new Vector3(-1.1f, 0f, 3f));
        WorldTrack ahead = AddTrack("bollard", new Vector3(0.2f, 0f, 3.5f));

        Tick();

        HazardEvent leftEvent = events.Single(e => e.TrackId == left.id);
        HazardEvent aheadEvent = events.Single(e => e.TrackId == ahead.id);
        Assert.AreEqual(HazardLevel.Caution, leftEvent.Level);
        Assert.AreEqual(PathSide.Left, leftEvent.PathSide);
        Assert.AreEqual(HazardLevel.Imminent, aheadEvent.Level);
        Assert.AreEqual(PathSide.OnPath, aheadEvent.PathSide);
    }

    // 11/22: 위험이던 차가 깔때기 선 바로 밖(4m 앞 옆 0.9m, 깔때기 0.79m)으로 흔들려도 위험이 그대로다(+0.2m). 1.05m로 나가면 옆으로 바뀐다.
    [Test]
    public void ImminentCarWobblingAtFunnelEdgeStaysImminent()
    {
        WorldTrack track = AddTrack("car", new Vector3(0.6f, 0f, 4f));
        track.stillFrameCount = 3;
        Tick();
        Assert.AreEqual(HazardLevel.Imminent, events.Last().Level);

        track.position = new Vector3(0.9f, 0f, 4f);
        for (int i = 0; i < 60; i++) { now += FrameTime; Tick(); } // 유지 시간(1초)보다 길게
        Assert.AreEqual(HazardLevel.Imminent, events.Last().Level, "깔때기 선 + 0.2m 안이라 그대로");

        track.position = new Vector3(1.05f, 0f, 4f);
        for (int i = 0; i < 60; i++) { now += FrameTime; Tick(); }
        Assert.AreEqual(HazardLevel.Caution, events.Last().Level);
        Assert.AreEqual(PathSide.Right, events.Last().PathSide);
    }

    // AR 트래킹이 끊기면 사용자 위치를 믿을 수 없어 폰 방향으로 돌아간다.
    [Test]
    public void TrackingLostFallsBackToPhoneDirection()
    {
        player.rotation = Quaternion.Euler(0f, 25f, 0f);
        WalkForward(2f);
        trackingLost = true;
        now += FrameTime;
        Tick();

        Assert.IsFalse(publisher.Walking.FollowsWalking);
        Assert.That(Vector3.Angle(publisher.HallwayForward, player.rotation * Vector3.forward), Is.LessThan(1f));
    }

    // 우선순위 6(먼 사람을 5m로): 상자 높이 × 광선 거리가 0.5보다 작은 사람은 너무 가깝게 잡힌 것이라 위험을 새로 시작하지 않는다.
    // 4m에 상자 높이 0.08(약 0.3)은 15m쯤 먼 어른이다. 거리가 맞으면 어른 약 1.2, 어린이 약 0.8이다.
    [TestCase(0.08f, HazardLevel.Caution)]
    [TestCase(0.20f, HazardLevel.Imminent)]
    [TestCase(0.30f, HazardLevel.Imminent)]
    public void PersonTooSmallForRangeStartsOnlyCaution(float boxHeight, HazardLevel expected)
    {
        WorldTrack track = AddTrack("person", new Vector3(0.2f, 0f, 4f));
        track.stillFrameCount = 3;
        track.lastBox = new Rect(0.45f, 0.4f, 0.06f, boxHeight);
        track.lastRange = 4f;

        Tick();

        Assert.AreEqual(expected, events.Single().Level);
    }

    // 잘린 상자(가까운 사람의 머리·발이 화면 밖)와 이미 위험이던 사람은 그대로다.
    [Test]
    public void PersonSizeCheckSkipsCutBoxAndKeepsImminent()
    {
        WorldTrack cut = AddTrack("person", new Vector3(0.2f, 0f, 4f));
        cut.stillFrameCount = 3;
        cut.lastBox = Rect.MinMaxRect(0.4f, 0.9f, 0.5f, 1f);
        cut.lastRange = 4f;

        WorldTrack seen = AddTrack("person", new Vector3(-0.3f, 0f, 3f));
        seen.stillFrameCount = 3;
        seen.lastBox = new Rect(0.3f, 0.3f, 0.1f, 0.4f);
        seen.lastRange = 3f;
        Tick();
        seen.lastBox = new Rect(0.3f, 0.3f, 0.1f, 0.1f); // 위험이 된 뒤 작은 상자 관측
        now += FrameTime;
        Tick();

        Assert.That(events.Where(e => e.TrackId == cut.id).Select(e => e.Level), Is.All.EqualTo(HazardLevel.Imminent));
        Assert.That(events.Where(e => e.TrackId == seen.id).Select(e => e.Level), Is.All.EqualTo(HazardLevel.Imminent));
    }

    // 1.3m/s로 +Z를 seconds초 걸으며 프레임마다 판정한다(트랙 없음).
    private void WalkForward(float seconds)
    {
        for (float t = 0f; t < seconds; t += FrameTime)
        {
            now += FrameTime;
            player.position += Vector3.forward * (1.3f * FrameTime);
            Tick();
        }
    }

    private WorldTrack AddTrack(string label, Vector3 position)
    {
        var track = new WorldTrack
        {
            id = nextId++,
            label = label,
            position = position,
            lastMeasuredPosition = position,
            lastUpdateTime = now,
            isStatic = ObstaclePlacer.IsStaticClass(label),
            hitCount = 2,
            state = WorldTrackState.Confirmed,
            visualsSpawned = true
        };
        tracks.Add(track);
        return track;
    }

    private void RunFrames(WorldTracker tracker, int frames, float frameTime)
    {
        for (int i = 0; i < frames; i++)
        {
            now += frameTime;
            tracker.ExtrapolateMovingTracks(frameTime);
            publisher.Tick(tracker.GetAllTracks(), player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now + RealtimeOffset, inputStale, trackingLost);
        }
    }

    private void Tick()
    {
        publisher.Tick(tracks, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now + RealtimeOffset, inputStale, trackingLost);
    }
}
