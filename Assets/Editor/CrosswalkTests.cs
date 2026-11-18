using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

// #202: 횡단보도(A-20 모델, #200)를 "두 번 연속 보면, 정면 5m 안에서 주의 한 번"으로 알리는지 검증한다.
// 모델 추론, AR, 소리·진동은 실행하지 않는다. 사용자는 원점(바닥)에서 +Z를 보고, 횡단보도 위치는 앞쪽 끝의 바닥 지점이다.
public class CrosswalkTests
{
    private const float HallwayLength = 15f;
    private const float HallwayHalfWidth = 2f;
    private const float StaticImminentDistance = 5f;
    private const float HoldSeconds = 1f;
    private static readonly Vector2Int PortraitImage = new Vector2Int(480, 640);

    private float now;
    private WorldTracker tracker;
    private GameObject playerObject;
    private Transform player;

    [SetUp]
    public void SetUp()
    {
        now = 10f;
        tracker = new WorldTracker(() => now);
        playerObject = new GameObject("#202 Player");
        player = playerObject.transform;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    // ---------- 라벨 ----------

    [Test]
    public void CrosswalkModelResultIsRelevantOnlyAsCrosswalk()
    {
        Assert.IsTrue(DetectionFrameProcessor.IsRelevant(ModelKeys.Crosswalk, DetectionLabels.Crosswalk));
        Assert.IsFalse(DetectionFrameProcessor.IsRelevant(ModelKeys.Crosswalk, DetectionLabels.Car), "횡단보도 모델은 횡단보도만 잡는다.");
        Assert.IsFalse(DetectionFrameProcessor.IsRelevant(ModelKeys.Stock, DetectionLabels.Crosswalk));
        Assert.IsFalse(DetectionFrameProcessor.IsRelevant(ModelKeys.Custom, DetectionLabels.Crosswalk));
        Assert.IsFalse(DetectionFrameProcessor.IsCustomModelLabel(DetectionLabels.Crosswalk), "custom 간격이 아니라 횡단보도 간격을 쓴다.");
    }

    [Test]
    public void CrosswalkIsStaticAndAcceptedFartherThanOtherFixedObjects()
    {
        Assert.IsTrue(ObstaclePlacer.IsStaticClass(DetectionLabels.Crosswalk));
        Assert.AreEqual(ObstaclePlacer.CrosswalkMaxDistance, ObstaclePlacer.GetMaxDistanceForLabel(DetectionLabels.Crosswalk, true));
        Assert.AreEqual(ObstaclePlacer.StaticMaxDistance, ObstaclePlacer.GetMaxDistanceForLabel(DetectionLabels.Bollard, true), "볼라드는 그대로 6m다.");
    }

    // ---------- 탐지 처리 ----------

    // 상자 아래 끝이 화면 바닥에 닿으면 앞쪽 끝이 화면 밖이라 거리를 모른다. 바닥 지점이 사용자를 따라와 새 트랙이 생기지 않게 버린다.
    [TestCase(0.80f, true)]
    [TestCase(0.96f, true)]
    [TestCase(0.98f, false)]
    [TestCase(1.00f, false)]
    public void CrosswalkTouchingBottomEdgeIsDropped(float bottom, bool accepted)
    {
        var rays = new List<Vector2>();
        var processor = new DetectionFrameProcessor(tracker, (in DetectionFrame f, Vector2 p, out Vector3 hit, out float d) =>
        {
            rays.Add(p);
            d = 4f;
            hit = new Vector3(p.x, 0f, d);
            return true;
        });

        Process(processor, Crosswalk(new Rect(0.1f, bottom - 0.3f, 0.8f, 0.3f)));

        Assert.AreEqual(accepted, tracker.GetAllTracks().Count == 1);
        DetectionFrameProcessor.StageCounts counts = processor.TakeCounts();
        Assert.AreEqual(accepted ? 0 : 1, counts.EdgeHidden);
        if (!accepted) CollectionAssert.IsEmpty(rays, "버릴 관측은 바닥 광선도 쏘지 않는다.");
    }

    // #204 리뷰(성운): 넓은 횡단보도는 상자 아래 끝에서 정면(화면 가운데)에 가장 가까운 곳 주변만 본다.
    // 상자 전체의 20·50·80%를 보면 거리 중앙값이 옆 샘플이 되어, 정면 횡단보도가 복도(반폭 1.25m) 밖으로 나간다.
    [TestCase(0.10f, 0.90f, 0.45f, 0.55f)] // 정면에 넓게: 가운데 주변
    [TestCase(0.60f, 0.95f, 0.60f, 0.65f)] // 오른쪽 길: 가운데에 가장 가까운 왼쪽 끝 주변
    [TestCase(0.05f, 0.30f, 0.25f, 0.30f)] // 왼쪽 길: 오른쪽 끝 주변
    public void CrosswalkIsSampledNearestStraightAhead(float xMin, float xMax, float lowestX, float highestX)
    {
        var rays = new List<Vector2>();
        var processor = new DetectionFrameProcessor(tracker, (in DetectionFrame f, Vector2 p, out Vector3 hit, out float d) =>
        {
            rays.Add(p);
            d = 6f;
            hit = new Vector3(p.x, 0f, d);
            return true;
        });

        Process(processor, Crosswalk(Rect.MinMaxRect(xMin, 0.5f, xMax, 0.8f)));

        Assert.AreEqual(4, rays.Count, "아래 끝 세 곳과 그 아래 한 곳");
        foreach (Vector2 p in rays) Assert.That(p.x, Is.InRange(lowestX - 0.0001f, highestX + 0.0001f));
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
    }

    [Test]
    public void BollardIsStillSampledAcrossTheBox()
    {
        var rays = new List<Vector2>();
        var processor = new DetectionFrameProcessor(tracker, (in DetectionFrame f, Vector2 p, out Vector3 hit, out float d) =>
        {
            rays.Add(p);
            d = 3f;
            hit = new Vector3(p.x, 0f, d);
            return true;
        });

        Process(processor, new DetectionResult(ModelKeys.Custom, 0, DetectionLabels.Bollard, 0.9f, Rect.MinMaxRect(0.1f, 0.5f, 0.3f, 0.8f)));

        CollectionAssert.AreEqual(new[] { 0.14f, 0.2f, 0.26f, 0.2f }, rays.Select(p => Mathf.Round(p.x * 100f) / 100f).ToArray());
    }

    [Test]
    public void BottomEdgeRuleIsOnlyForCrosswalk()
    {
        var processor = new DetectionFrameProcessor(tracker, (in DetectionFrame f, Vector2 p, out Vector3 hit, out float d) =>
        {
            d = 3f;
            hit = new Vector3(p.x, 0f, d);
            return true;
        });

        Process(processor, new DetectionResult(ModelKeys.Custom, 0, DetectionLabels.Bollard, 0.9f, new Rect(0.4f, 0.6f, 0.1f, 0.4f)));

        Assert.AreEqual(1, tracker.GetAllTracks().Count, "볼라드는 상자가 화면 바닥에 닿아도 그대로 받는다.");
    }

    // 고정물은 6m까지인데, 횡단보도는 두 번 보고 5m 전에 알려야 해서 10m까지 받는다.
    [TestCase(DetectionLabels.Crosswalk, 9f, true)]
    [TestCase(DetectionLabels.Crosswalk, 11f, false)]
    [TestCase(DetectionLabels.Bollard, 9f, false)]
    public void CrosswalkIsAcceptedUpToTenMeters(string label, float distance, bool accepted)
    {
        var processor = new DetectionFrameProcessor(tracker, (in DetectionFrame f, Vector2 p, out Vector3 hit, out float d) =>
        {
            d = distance;
            hit = new Vector3(p.x, 0f, d);
            return true;
        });
        string modelKey = label == DetectionLabels.Crosswalk ? ModelKeys.Crosswalk : ModelKeys.Custom;

        Process(processor, new DetectionResult(modelKey, 0, label, 0.9f, new Rect(0.2f, 0.4f, 0.6f, 0.2f)));

        Assert.AreEqual(accepted, tracker.GetAllTracks().Count == 1);
    }

    // ---------- 추적: 두 번 연속 ----------

    [Test]
    public void TwoSightingsInConsecutiveCrosswalkCyclesConfirm()
    {
        tracker.SetCrosswalkDetectionInterval(1.2f);
        Observe(new Vector3(0f, 0f, 8f));
        now += 1.2f;
        WorldTrack track = Observe(new Vector3(0f, 0f, 6.5f));

        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
    }

    // 과속방지턱 흰 삼각형처럼 한 번 잘못 잡힌 것이 한 주기를 건너 또 잡혀도 확정하지 않는다. 그 뒤 바로 다음 주기에 또 보면 확정한다.
    [Test]
    public void SightingAfterSkippedCycleStartsCountingAgain()
    {
        tracker.SetCrosswalkDetectionInterval(1.2f);
        Observe(new Vector3(0f, 0f, 8f));
        now += 2.4f; // 한 주기를 건너뛰었다(창 1.8초 밖)
        WorldTrack track = Observe(new Vector3(0f, 0f, 7f));

        Assert.AreEqual(WorldTrackState.Tentative, track.state);
        Assert.AreEqual(1, track.hitCount);
        Assert.AreEqual(new Vector3(0f, 0f, 7f), track.position, "처음부터 다시 세면 옛 관측 위치도 버린다.");

        now += 1.2f;
        Observe(new Vector3(0f, 0f, 5.6f));
        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
    }

    [Test]
    public void ConsecutiveWindowFollowsMeasuredInterval()
    {
        Assert.AreEqual(3f, tracker.CrosswalkConsecutiveWindowSeconds, 0.0001f, "재기 전에는 느린 폰(2초) 기준이다.");
        tracker.SetCrosswalkDetectionInterval(1.2f);
        Assert.AreEqual(1.8f, tracker.CrosswalkConsecutiveWindowSeconds, 0.0001f);
        tracker.SetCrosswalkDetectionInterval(0.1f);
        Assert.AreEqual(0.75f, tracker.CrosswalkConsecutiveWindowSeconds, 0.0001f, "탐지 간격 하한(0.5초)보다 짧게 보지 않는다.");
    }

    [Test]
    public void ObservedTimeoutFollowsCrosswalkInterval()
    {
        tracker.SetCrosswalkDetectionInterval(2f);
        Assert.AreEqual(6f, tracker.CrosswalkStillLostTimeoutSeconds, 0.0001f, "횡단보도 결과를 3번 놓칠 때까지 기다린다.");
        tracker.SetCrosswalkDetectionInterval(0.5f);
        Assert.AreEqual(tracker.StillLostTimeoutSeconds, tracker.CrosswalkStillLostTimeoutSeconds, 0.0001f, "탐지 간격 기준보다 짧아지지 않는다.");
    }

    // 넓은 횡단보도는 바닥 지점이 옆으로 몇 m씩 옮겨 간다. 같은 트랙으로 묶어야 C가 같은 횡단보도를 또 말하지 않는다.
    [Test]
    public void SidewaysJumpStaysOneCrosswalkButNotOneBollard()
    {
        Observe(new Vector3(-1.5f, 0f, 8f));
        now += 1f;
        Observe(new Vector3(1.5f, 0f, 7.5f));
        Assert.AreEqual(1, tracker.GetAllTracks().Count, "횡단보도는 3m 옆도 같은 트랙이다.");

        tracker.Update(DetectionLabels.Bollard, new Vector3(-1.5f, 0f, 4f), true, player.position);
        tracker.Update(DetectionLabels.Bollard, new Vector3(1.5f, 0f, 4f), true, player.position);
        Assert.AreEqual(2, tracker.GetAllTracks().Count(t => t.label == DetectionLabels.Bollard), "볼라드 묶음 범위(1.5m)는 그대로다.");
    }

    // ---------- 판정 ----------

    [TestCase(0f, 4f, HazardDecision.LowTone)]
    [TestCase(0f, 5f, HazardDecision.LowTone)]
    [TestCase(0f, 6f, HazardDecision.None)] // 아직 5m 밖
    [TestCase(3f, 3f, HazardDecision.None)] // 옆길 횡단보도(복도 밖)
    [TestCase(0f, -2f, HazardDecision.None)] // 이미 지나왔다
    public void CrosswalkIsCautionOnlyInsideHallwayWithinFiveMeters(float side, float forward, HazardDecision expected)
    {
        WorldTrack track = ConfirmedTrack(DetectionLabels.Crosswalk, new Vector3(side, 0f, forward));

        Assert.AreEqual(expected, Evaluate(track));
        Assert.AreEqual(expected, HazardEvaluator.ApplyImminentHold(track, Evaluate(track), now, HoldSeconds));
    }

    [Test]
    public void BollardAtSameSpotIsStillImminent()
    {
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(ConfirmedTrack(DetectionLabels.Bollard, new Vector3(0f, 0f, 4f))));
    }

    // ---------- 이벤트 ----------

    [Test]
    public void CautionIsRaisedOnceAndKeptWhileWalkingIn()
    {
        var publisher = new HazardEventPublisher();
        var events = new List<HazardEvent>();
        publisher.HazardChanged += events.Add;
        WorldTrack track = ConfirmedTrack(DetectionLabels.Crosswalk, new Vector3(0f, 0f, 6f));
        track.visualsSpawned = true;
        var tracks = new List<WorldTrack> { track };

        for (int i = 0; i < 20; i++) // 2초 동안 6m → 3.2m로 걸어간다
        {
            Tick(publisher, tracks);
            now += 0.1f;
            player.position += Vector3.forward * 0.14f;
        }

        HazardEvent raised = events.Single(e => e.Change == HazardChange.Raised);
        Assert.AreEqual(HazardLevel.Caution, raised.Level);
        Assert.AreEqual(DetectionLabels.Crosswalk, raised.Label);
        Assert.IsTrue(raised.IsStatic);
        Assert.LessOrEqual(raised.DistanceMeters.Value, StaticImminentDistance);
        Assert.IsFalse(events.Any(e => e.Level == HazardLevel.Imminent), "횡단보도는 위험이 아니다.");
        Assert.IsFalse(events.Any(e => e.Change == HazardChange.Cleared));
    }

    // 4주기에 한 번 보니 기본 기준(3초)이면 한 번만 놓쳐도 Lost가 된다. 횡단보도 간격 기준으로 Observed를 유지한다.
    [Test]
    public void EvidenceUsesCrosswalkObservedAge()
    {
        var publisher = new HazardEventPublisher { ObservedMaxAgeSeconds = 3f, CrosswalkObservedMaxAgeSeconds = 6f };
        var events = new List<HazardEvent>();
        publisher.HazardChanged += events.Add;
        WorldTrack track = ConfirmedTrack(DetectionLabels.Crosswalk, new Vector3(0f, 0f, 4f));
        track.visualsSpawned = true;
        track.lastUpdateTime = now - 4f;

        Tick(publisher, new List<WorldTrack> { track });

        Assert.AreEqual(HazardEvidence.Observed, events.Single().Evidence);
    }

    // ---------- 로그 ----------

    [Test]
    public void CrosswalkStartIsOnlyRaisedCrosswalk()
    {
        Assert.IsTrue(HazardWarningManager.IsCrosswalkStart(Event(DetectionLabels.Crosswalk, HazardChange.Raised, HazardLevel.Caution)));
        Assert.IsFalse(HazardWarningManager.IsCrosswalkStart(Event(DetectionLabels.Crosswalk, HazardChange.Updated, HazardLevel.Caution)));
        Assert.IsFalse(HazardWarningManager.IsCrosswalkStart(Event(DetectionLabels.Car, HazardChange.Raised, HazardLevel.Caution)));
    }

    [Test]
    public void CrosswalkStartLineShowsDistanceAndSightings()
    {
        WorldTrack track = ConfirmedTrack(DetectionLabels.Crosswalk, new Vector3(0f, 0f, 4.8f));
        track.id = 41;
        track.hitCount = 4;
        track.lastUpdateTime = now - 0.6f;

        string line = HazardWarningManager.FormatCrosswalkStart(Event(DetectionLabels.Crosswalk, HazardChange.Raised, HazardLevel.Caution, 41, 4.8f), track, now);

        Assert.AreEqual("[B 횡단보도] crosswalk#41 주의 시작 거리 4.8m 방향 3° 근거 Observed | 관측 4번 위치 확정 아님 마지막 관측 0.6초 전", line);
    }

    [Test]
    public void ObservationLineShowsTrackAndMeasuredDistance()
    {
        WorldTrack track = ConfirmedTrack(DetectionLabels.Crosswalk, new Vector3(0.8f, 0f, 7.5f));
        track.id = 41;
        track.lastMeasuredPosition = new Vector3(0f, 0f, 7.9f);

        string line = OnDeviceDetector.FormatCrosswalkObservation(track, Vector3.zero, Vector3.forward);

        Assert.AreEqual("[B 횡단보도] crosswalk#41 관측 2번 Confirmed 거리 7.5m(측정 7.9m) 앞 7.5 옆 0.8m", line);
    }

    // ---------- #205: 다가가면 배치, 마지막 탐지 값 ----------

    [Test]
    public void OnlyConfirmedUnplacedCrosswalkIsPlacedWithoutSighting()
    {
        WorldTrack crosswalk = ConfirmedTrack(DetectionLabels.Crosswalk, new Vector3(0f, 0f, 4f));
        Assert.IsTrue(OnDeviceDetector.NeedsPlacementWithoutObservation(crosswalk));

        crosswalk.visualsSpawned = true;
        Assert.IsFalse(OnDeviceDetector.NeedsPlacementWithoutObservation(crosswalk), "이미 배치됐다.");

        WorldTrack tentative = ConfirmedTrack(DetectionLabels.Crosswalk, new Vector3(0f, 0f, 4f));
        tentative.state = WorldTrackState.Tentative;
        Assert.IsFalse(OnDeviceDetector.NeedsPlacementWithoutObservation(tentative), "두 번 연속 보기 전이다.");

        Assert.IsFalse(OnDeviceDetector.NeedsPlacementWithoutObservation(ConfirmedTrack(DetectionLabels.Bollard, new Vector3(0f, 0f, 4f))),
            "다른 라벨은 예전처럼 관측 때만 배치한다.");
    }

    [Test]
    public void TrackKeepsLastDetectionConfidenceBoxAndRange()
    {
        var processor = new DetectionFrameProcessor(tracker, (in DetectionFrame f, Vector2 p, out Vector3 hit, out float d) =>
        {
            d = 3.1f;
            hit = new Vector3(p.x, 0f, d);
            return true;
        });
        var bounds = new Rect(0.4f, 0.5f, 0.1f, 0.3f);

        Process(processor, new DetectionResult(ModelKeys.Custom, 1, DetectionLabels.Bollard, 0.52f, bounds));

        WorldTrack track = tracker.GetAllTracks().Single();
        Assert.AreEqual(0.52f, track.lastConfidence, 0.0001f);
        Assert.AreEqual(bounds, track.lastBox);
        Assert.AreEqual(3.1f, track.lastRange, 0.0001f);
        Assert.AreEqual(" | 마지막 탐지 conf 0.52 상자 x0.40~0.50 y0.50~0.80 광선 3.1m", HazardWarningManager.FormatLastDetection(track));
    }

    [Test]
    public void ImminentStartLineEndsWithLastDetectionForAnyLabel()
    {
        WorldTrack person = ConfirmedTrack(DetectionLabels.Person, new Vector3(0f, 0f, 3f));
        person.lastConfidence = 0.41f;
        person.lastBox = new Rect(0.2f, 0.3f, 0.1f, 0.4f);
        person.lastRange = 3f;

        string line = HazardWarningManager.FormatImminentStart(Event(DetectionLabels.Person, HazardChange.Raised, HazardLevel.Imminent), person, now);

        StringAssert.EndsWith("| 마지막 탐지 conf 0.41 상자 x0.20~0.30 y0.30~0.70 광선 3.0m", line);
        Assert.AreEqual("", HazardWarningManager.FormatLastDetection(ConfirmedTrack(DetectionLabels.Person, Vector3.zero)), "상자를 모르면 남기지 않는다.");
    }

    // ---------- 가짜 탐지기 ----------

    // 실제 탐지기처럼 4주기에 한 번(1·5·9…번째) 돌고, 쉰 차례에는 횡단보도 결과가 없다. 기본은 모델 없음이다.
    [Test]
    public void FakeDetectorRunsCrosswalkEveryFourthCycle()
    {
        var fake = new FakeDetector(() => now) { RespondImmediately = true, CrosswalkEveryCycles = 4 };
        fake.ImmediateResults = new[] { Crosswalk(new Rect(0.1f, 0.4f, 0.8f, 0.3f)) };
        var statuses = new List<ModelRunStatus>();
        var counts = new List<int>();
        fake.OnFrame += f =>
        {
            statuses.Add(f.ModelStatuses[ModelKeys.Crosswalk]);
            counts.Add(f.Results.Count(r => r.ModelKey == ModelKeys.Crosswalk));
        };

        for (int i = 0; i < 6; i++) fake.TryRequest(i);

        CollectionAssert.AreEqual(new[]
        {
            ModelRunStatus.Skipped, ModelRunStatus.Succeeded, ModelRunStatus.Skipped,
            ModelRunStatus.Skipped, ModelRunStatus.Skipped, ModelRunStatus.Succeeded,
        }, statuses);
        CollectionAssert.AreEqual(new[] { 0, 1, 0, 0, 0, 1 }, counts);

        var noModel = new FakeDetector(() => now) { RespondImmediately = true, ImmediateResults = fake.ImmediateResults };
        noModel.OnFrame += f =>
        {
            Assert.AreEqual(ModelRunStatus.NotConfigured, f.ModelStatuses[ModelKeys.Crosswalk]);
            Assert.AreEqual(0, f.Results.Count, "모델이 없으면 횡단보도 결과도 없다.");
        };
        noModel.TryRequest(1);
    }

    // ---------- 도우미 ----------

    private WorldTrack Observe(Vector3 position)
    {
        var (track, _) = tracker.Update(DetectionLabels.Crosswalk, position, true, player.position);
        return track;
    }

    private WorldTrack ConfirmedTrack(string label, Vector3 position)
    {
        return new WorldTrack
        {
            id = 1,
            label = label,
            position = position,
            lastMeasuredPosition = position,
            lastUpdateTime = now,
            isStatic = ObstaclePlacer.IsStaticClass(label),
            hitCount = 2,
            state = WorldTrackState.Confirmed,
        };
    }

    private HazardDecision Evaluate(WorldTrack track)
    {
        return HazardEvaluator.Evaluate(track, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance);
    }

    private void Tick(HazardEventPublisher publisher, List<WorldTrack> tracks)
    {
        publisher.Tick(tracks, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now + 90.0, false, false);
    }

    private static DetectionResult Crosswalk(Rect bounds)
    {
        return new DetectionResult(ModelKeys.Crosswalk, 0, DetectionLabels.Crosswalk, 0.8f, bounds);
    }

    private static void Process(DetectionFrameProcessor processor, DetectionResult result)
    {
        var frame = new DetectionFrame(1, 0.0, 0.0, PortraitImage, DetectionStatus.Success, new[] { result }, null, null);
        processor.Process(frame, Vector3.zero);
    }

    private HazardEvent Event(string label, HazardChange change, HazardLevel level, int id = 1, float distance = 4f)
    {
        return new HazardEvent(id, change, level, HazardLevel.None, HazardEvidence.Observed, HazardClearReason.None,
            label, true, distance, 3f, 0f, Vector3.zero, now, now);
    }
}
