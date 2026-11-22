using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

// B-1: 탐지 결과가 라벨·크기·거리 필터를 거쳐 트래커에 들어가는지 검증한다. raycast는 가짜로 대신한다.
public class DetectionFrameProcessorTests
{
    private static readonly Vector2Int PortraitImage = new Vector2Int(480, 640);
    private const float Tolerance = 0.0001f;

    private float now;
    private WorldTracker tracker;
    private DetectionFrameProcessor processor;
    private List<Vector2> rayPoints;
    private Queue<float?> rayDistances;
    private List<WorldTrack> observed;

    [SetUp]
    public void SetUp()
    {
        now = 10f;
        tracker = new WorldTracker(() => now);
        rayPoints = new List<Vector2>();
        rayDistances = new Queue<float?>();
        observed = new List<WorldTrack>();
        processor = new DetectionFrameProcessor(tracker, FakeRaycast, observed.Add);
    }

    // 큐에 넣은 거리를 차례로 돌려주고, 비었으면 5m를 돌려준다. null은 지면에 안 맞은 경우다.
    private bool FakeRaycast(in DetectionFrame frame, Vector2 boundsPoint, out Vector3 hit, out float distance)
    {
        rayPoints.Add(boundsPoint);
        float? next = rayDistances.Count > 0 ? rayDistances.Dequeue() : 5f;
        hit = new Vector3(boundsPoint.x, 0f, next ?? 0f);
        distance = next ?? 0f;
        return next.HasValue;
    }

    [Test]
    public void IrrelevantLabelIsNotRaycast()
    {
        Process(Stock("bench", new Rect(0.3f, 0.3f, 0.4f, 0.4f)));

        CollectionAssert.IsEmpty(rayPoints);
        CollectionAssert.IsEmpty(tracker.GetAllTracks());
    }

    [TestCase(DetectionLabels.Car, ModelKeys.Stock, 10f, false)] // 대각선 14.1
    [TestCase(DetectionLabels.Car, ModelKeys.Stock, 12f, true)] // 대각선 17
    [TestCase(DetectionLabels.Person, ModelKeys.Stock, 12f, false)]
    [TestCase(DetectionLabels.Person, ModelKeys.Stock, 16f, true)] // 대각선 22.6
    [TestCase(DetectionLabels.Bollard, ModelKeys.Custom, 16f, false)]
    [TestCase(DetectionLabels.Bollard, ModelKeys.Custom, 25f, true)] // 대각선 35.4
    public void SmallBoxesAreIgnoredByLabel(string label, string modelKey, float sidePixels, bool expected)
    {
        var bounds = new Rect(0.4f, 0.4f, sidePixels / PortraitImage.x, sidePixels / PortraitImage.y);
        EnqueueDistances(3f, 3f, 3f, 3f); // 고정물 거리 제한(6m) 안에서 크기 조건만 본다

        Process(new DetectionResult(modelKey, 0, label, 0.9f, bounds));

        Assert.AreEqual(expected, tracker.GetAllTracks().Count == 1);
    }

    // #145: 차량 트랙의 관측 기록에 탐지 상자와 받아들인 바닥 광선 거리(중앙값)가 들어간다.
    [Test]
    public void VehicleObservationRecordsBoxAndRange()
    {
        var bounds = new Rect(0.31f, 0.40f, 0.43f, 0.22f);
        EnqueueDistances(7f, 7.2f, 7.1f, 7.4f);

        Process(Stock(DetectionLabels.Car, bounds));

        WorldTrack track = tracker.GetAllTracks()[0];
        Assert.AreEqual(1, track.measuredHistoryBoxes.Count);
        Assert.AreEqual(bounds, track.measuredHistoryBoxes[0]);
        Assert.AreEqual(7.2f, track.measuredHistoryRanges[0], Tolerance, "샘플 4개 중 가운데 둘의 먼 쪽");
    }

    [Test]
    public void HugeBoxIsIgnored()
    {
        var frame = Frame(new Vector2Int(1080, 1440), Stock(DetectionLabels.Car, new Rect(0f, 0f, 1f, 1f)));

        processor.Process(frame, Vector3.zero);

        CollectionAssert.IsEmpty(tracker.GetAllTracks());
    }

    [Test]
    public void SamplesThreeBottomPointsAndOneBelow()
    {
        Process(Stock(DetectionLabels.Car, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));

        Assert.AreEqual(4, rayPoints.Count);
        AssertPoint(0.28f, 0.8f, rayPoints[0]);
        AssertPoint(0.40f, 0.8f, rayPoints[1]);
        AssertPoint(0.52f, 0.8f, rayPoints[2]);
        AssertPoint(0.40f, 0.8f + 20f / PortraitImage.y, rayPoints[3]); // 8%는 25.6픽셀이라 상한 20픽셀에 걸린다
    }

    [Test]
    public void ExtendedSampleIsEightPercentOfASmallBox()
    {
        Process(Stock(DetectionLabels.Car, new Rect(0.2f, 0.3f, 0.4f, 0.1f)));

        AssertPoint(0.40f, 0.4f + 0.1f * 0.08f, rayPoints[3]);
    }

    [Test]
    public void MedianDistanceBecomesTheTrackPosition()
    {
        EnqueueDistances(5f, 4f, 6f, 7f); // 정렬하면 4, 5, 6, 7이고 중앙값은 먼 쪽인 6이다

        Process(Stock(DetectionLabels.Car, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));

        Assert.AreEqual(6f, tracker.GetAllTracks()[0].position.z, Tolerance);
    }

    [Test]
    public void WidelySpreadSamplesAreDiscarded()
    {
        EnqueueDistances(2f, 2f, 2f, 20f);

        Process(Stock(DetectionLabels.Car, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));

        CollectionAssert.IsEmpty(tracker.GetAllTracks());
    }

    [Test]
    public void OneHitIsEnough()
    {
        rayDistances.Enqueue(null);
        rayDistances.Enqueue(null);
        rayDistances.Enqueue(6f);
        rayDistances.Enqueue(null);

        Process(Stock(DetectionLabels.Car, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));

        Assert.AreEqual(6f, tracker.GetAllTracks()[0].position.z, Tolerance);
    }

    [Test]
    public void NoHitAddsNothing()
    {
        for (int i = 0; i < 4; i++) rayDistances.Enqueue(null);

        Process(Stock(DetectionLabels.Car, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));

        CollectionAssert.IsEmpty(tracker.GetAllTracks());
    }

    [TestCase(DetectionLabels.Car, ModelKeys.Stock, 1.4f, false)] // 너무 가까우면 계산 오류로 본다
    [TestCase(DetectionLabels.Car, ModelKeys.Stock, 14.9f, true)]
    [TestCase(DetectionLabels.Car, ModelKeys.Stock, 15.1f, false)]
    // #146: 고정물은 3.5m였는데, 11/17 걷기에서 볼라드를 6~7m에서 잡고도 버려서 2m 안팎에서야 경고했다. 이제 6m까지 받는다.
    [TestCase(DetectionLabels.Bollard, ModelKeys.Custom, 3.6f, true)]
    [TestCase(DetectionLabels.Bollard, ModelKeys.Custom, 5.9f, true)]
    [TestCase(DetectionLabels.Bollard, ModelKeys.Custom, 6.1f, false)]
    [TestCase(DetectionLabels.Stairs, ModelKeys.Custom, 5.9f, true)]
    public void DistanceLimitsFollowLabel(string label, string modelKey, float distance, bool expected)
    {
        EnqueueDistances(distance, distance, distance, distance);

        Process(new DetectionResult(modelKey, 0, label, 0.9f, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));

        Assert.AreEqual(expected, tracker.GetAllTracks().Count == 1);
    }

    [TestCase(DetectionLabels.Bollard, ModelKeys.Custom, true)]
    [TestCase(DetectionLabels.Stairs, ModelKeys.Custom, true)]
    [TestCase(DetectionLabels.Car, ModelKeys.Stock, false)]
    public void ContractLabelsDecideWhetherTrackIsStatic(string label, string modelKey, bool expected)
    {
        EnqueueDistances(3f, 3f, 3f, 3f);

        Process(new DetectionResult(modelKey, 0, label, 0.9f, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));

        WorldTrack track = tracker.GetAllTracks()[0];
        Assert.AreEqual(label, track.label);
        Assert.AreEqual(expected, track.isStatic);
    }

    // 소문자 전환 뒤에도 차량 판정이 살아 있어야 한다. 한 번만 봐도 바로 확정된다.
    [TestCase(DetectionLabels.Bicycle)]
    [TestCase(DetectionLabels.Motorcycle)]
    [TestCase(DetectionLabels.Truck)]
    public void VehicleLabelsConfirmOnFirstObservation(string label)
    {
        Process(Stock(label, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));

        Assert.AreEqual(WorldTrackState.Confirmed, tracker.GetAllTracks()[0].state);
    }

    [Test]
    public void EachResultIsTrackedAndReported()
    {
        Process(
            Stock(DetectionLabels.Car, new Rect(0.1f, 0.3f, 0.2f, 0.4f)),
            Stock(DetectionLabels.Person, new Rect(0.6f, 0.3f, 0.2f, 0.4f)));

        Assert.AreEqual(2, tracker.GetAllTracks().Count);
        Assert.AreEqual(2, observed.Count);
        Assert.AreEqual(DetectionLabels.Car, observed[0].label);
        Assert.AreEqual(DetectionLabels.Person, observed[1].label);
    }

    [Test]
    public void FrameWithoutImageSizeIsIgnored()
    {
        processor.Process(Frame(Vector2Int.zero, Stock(DetectionLabels.Car, new Rect(0.2f, 0.3f, 0.4f, 0.5f))), Vector3.zero);

        CollectionAssert.IsEmpty(rayPoints);
    }

    // #114: 폰에서 경고가 없을 때 어느 단계에서 빠졌는지 알 수 있어야 한다.
    [Test]
    public void CountsShowWhereResultsDropOut()
    {
        Rect box = new Rect(0.2f, 0.3f, 0.4f, 0.5f);
        for (int i = 0; i < 4; i++) rayDistances.Enqueue(null);
        EnqueueDistances(2f, 2f, 2f, 20f);
        EnqueueDistances(20f, 20f, 20f, 20f);
        EnqueueDistances(1f, 1f, 1f, 1f);
        EnqueueDistances(6f, 6f, 6f, 6f);

        Process(
            Stock("laptop", box),
            Stock(DetectionLabels.Person, new Rect(0.5f, 0.5f, 0.01f, 0.01f)),
            Stock(DetectionLabels.Person, box),
            Stock(DetectionLabels.Person, box),
            Stock(DetectionLabels.Person, box),
            Stock(DetectionLabels.Person, box),
            Stock(DetectionLabels.Person, box));

        DetectionFrameProcessor.StageCounts counts = processor.TakeCounts();
        Assert.AreEqual(6, counts.Relevant);
        Assert.AreEqual(1, counts.BoxSize);
        Assert.AreEqual(1, counts.NoGround);
        Assert.AreEqual(1, counts.Spread);
        Assert.AreEqual(1, counts.TooFar);
        Assert.AreEqual(1, counts.TooNear);
        Assert.AreEqual(1, counts.Accepted);
        Assert.AreEqual(6f, counts.LastAcceptedDistance, Tolerance);
    }

    // #123: "가까움"으로 버린 관측 중 사람 수와 가장 짧은 광선 길이·수평 거리를 남긴다. 바로 앞 사람이 실제로 버려지는지 걷기에서 본다.
    [Test]
    public void TooNearCountsPeopleAndNearestRange()
    {
        Rect box = new Rect(0.2f, 0.3f, 0.4f, 0.5f);
        EnqueueDistances(1.2f, 1.2f, 1.2f, 1.2f);
        EnqueueDistances(1.0f, 1.0f, 1.0f, 1.0f);

        Process(Stock(DetectionLabels.Person, box), Stock(DetectionLabels.Car, box));

        DetectionFrameProcessor.StageCounts counts = processor.TakeCounts();
        Assert.AreEqual(2, counts.TooNear);
        Assert.AreEqual(1, counts.TooNearPerson);
        Assert.AreEqual(1.0f, counts.TooNearMinRange, Tolerance);
        Assert.That(counts.TooNearMinHorizontal, Is.InRange(1.0f, 1.2f)); // 가짜 광선은 화면 x를 옆 거리로 쓴다
        Assert.AreEqual(0, processor.TakeCounts().TooNearPerson, "가져가면 0부터 다시 센다");
    }

    [Test]
    public void TakingCountsStartsAgainFromZero()
    {
        Process(Stock(DetectionLabels.Person, new Rect(0.2f, 0.3f, 0.4f, 0.5f)));
        processor.TakeCounts();

        Assert.AreEqual(0, processor.TakeCounts().Relevant);
    }

    private void Process(params DetectionResult[] results)
    {
        processor.Process(Frame(PortraitImage, results), Vector3.zero);
    }

    // #162: 아이폰 영상(1440x1920)에서 2m 앞 사람처럼 화면을 크게 덮은 상자도 버리지 않는다. 예전 900px 상한에 걸렸다.
    [Test]
    public void LargeBoxOnHighResolutionImageIsKept()
    {
        EnqueueDistances(2f, 2f, 2f, 2f);

        processor.Process(Frame(new Vector2Int(1440, 1920), Stock(DetectionLabels.Person, new Rect(0.3f, 0.1f, 0.4f, 0.8f))), Vector3.zero);

        DetectionFrameProcessor.StageCounts counts = processor.TakeCounts();
        Assert.AreEqual(0, counts.BoxSize);
        Assert.AreEqual(1, counts.Accepted);
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
    }

    // #229: 프레임의 캡처 시점 카메라 회전으로 폰이 돈 각도를 재서 차 관측마다 남긴다. 결과가 없는 프레임도 회전 기록에 들어간다.
    [Test]
    public void CameraTurnIsRecordedPerVehicleObservation()
    {
        var empty = new DetectionResult[0];
        var car = new[] { Stock(DetectionLabels.Car, new Rect(0.4f, 0.4f, 0.2f, 0.2f)) };
        processor.Process(TurnedFrame(0.0, 0f, empty), Vector3.zero);
        processor.Process(TurnedFrame(0.3, 3f, car), Vector3.zero); // 걸을 때 흔들림 정도
        processor.Process(TurnedFrame(0.6, 25f, car), Vector3.zero); // 0.6초에 25° — 빨리 돈다

        WorldTrack track = tracker.GetAllTracks()[0];
        Assert.AreEqual(2, track.measuredHistoryTurns.Count);
        Assert.AreEqual(3f, track.measuredHistoryTurns[0], 0.01f);
        Assert.AreEqual(25f, track.measuredHistoryTurns[1], 0.01f);
        Assert.AreEqual(0, WorldTracker.SteadyObservationCount(track));
    }

    // 11/23 내려가는 계단(11/22 16:39:25 지하도 입구 stairs 0.91, 상자 0.99x0.27 아래 끝 1.00): 바닥 광선이 모두 실패해도
    // 카메라 정면 1.5m에 놓고 아래쪽 계단으로 남긴다. 예전에는 "지면 없음"으로 버려졌다.
    [Test]
    public void DownStairsAtFeetWithoutGroundIsPlacedRightAhead()
    {
        EnqueueMisses(4);

        processor.Process(TurnedFrame(1.0, 0f, new[] { Custom(DetectionLabels.Stairs, 0.91f, Rect.MinMaxRect(0.01f, 0.73f, 1.00f, 1.00f)) }), Vector3.zero);

        WorldTrack stairs = tracker.GetAllTracks().Single();
        Assert.AreEqual(StairsDirection.Down, stairs.stairsDirection);
        Assert.AreEqual(WorldTrackState.Confirmed, stairs.state, "첫 관측으로 확정(두 번째 관측은 계단 끝 약 1m 전이었다)");
        Assert.AreEqual(1.5f, stairs.position.z, Tolerance, "카메라(0, 1, 0) 정면 1.5m");
        Assert.AreEqual(0f, stairs.position.x, Tolerance);
        DetectionFrameProcessor.StageCounts counts = processor.TakeCounts();
        Assert.AreEqual(1, counts.StairsRightAhead);
    }

    // 바닥이 너무 멀게(계단 아래층) 나와도 바로 앞에 놓는다. 가깝게 맞으면(2m) 그 자리를 쓴다.
    [TestCase(6f, 1.5f)]
    [TestCase(2f, 2f)]
    public void DownStairsAtFeetUsesGroundOnlyWhenNear(float groundDistance, float expectedZ)
    {
        EnqueueDistances(groundDistance, groundDistance, groundDistance, groundDistance);

        processor.Process(TurnedFrame(1.0, 0f, new[] { Custom(DetectionLabels.Stairs, 0.9f, Rect.MinMaxRect(0.05f, 0.75f, 0.95f, 0.98f)) }), Vector3.zero);

        Assert.AreEqual(expectedZ, tracker.GetAllTracks().Single().position.z, Tolerance);
    }

    // 바로 앞 배치는 아래쪽 모양 + 신뢰도 0.8 이상 + 발밑부터 정면을 덮을 때만이다. 줄무늬 보도블록을 계단으로 잡은 가짜(11/22 16:32~16:34,
    // conf 0.70~0.84, 위쪽 끝 0.55~0.68)와 올라가는 계단(위로 높은 상자)은 바닥을 못 찾으면 예전처럼 버린다.
    [TestCase(0.78f, 0.68f, 1.00f, 0.07f, 0.94f, "가짜 16:32:55, 신뢰도 낮음")]
    [TestCase(0.82f, 0.59f, 0.92f, 0.05f, 0.95f, "가짜 16:32:34, 모양 애매(위쪽 끝 0.59)")]
    [TestCase(0.94f, 0.34f, 1.00f, 0.00f, 1.00f, "올라가는 계단 16:40:10")]
    [TestCase(0.90f, 0.75f, 0.98f, 0.60f, 0.98f, "정면을 안 덮음")]
    [TestCase(0.90f, 0.70f, 0.85f, 0.05f, 0.95f, "발밑에 안 닿음")]
    public void StairsNotPlacedRightAheadUnlessDownAtFeet(float confidence, float top, float bottom, float left, float right, string why)
    {
        EnqueueMisses(4);

        processor.Process(TurnedFrame(1.0, 0f, new[] { Custom(DetectionLabels.Stairs, confidence, Rect.MinMaxRect(left, top, right, bottom)) }), Vector3.zero);

        Assert.IsEmpty(tracker.GetAllTracks(), why);
    }

    // 11/22 걷기 상자로 위쪽·아래쪽 계단을 가른다(상자 위쪽 끝 0.66 이상 아래쪽, 0.58 이하 위쪽, 그 사이는 모름 = C가 "계단").
    [TestCase(0.73f, 1.00f, StairsDirection.Down)] // 16:39:25 0.99x0.27
    [TestCase(0.82f, 1.00f, StairsDirection.Down)] // 16:39:30 0.75x0.18
    [TestCase(0.71f, 0.88f, StairsDirection.Down)] // 16:39:28 아래 끝 0.90
    [TestCase(0.34f, 1.00f, StairsDirection.Up)] // 16:40:10 1.00x0.66
    [TestCase(0.23f, 0.57f, StairsDirection.Up)] // 16:40:19 0.86x0.34 (먼 계단)
    [TestCase(0.53f, 1.00f, StairsDirection.Up)] // 16:40:18 0.80x0.48 → 위쪽 끝 0.52~0.53
    [TestCase(0.62f, 0.95f, StairsDirection.Unknown)] // 두 모양 사이
    public void StairsDirectionFromBoxShape(float top, float bottom, StairsDirection expected)
    {
        Assert.AreEqual(expected, DetectionFrameProcessor.ClassifyStairs(Rect.MinMaxRect(0.05f, top, 0.95f, bottom)));
    }

    // 11/23: 계단 줄무늬가 횡단보도로 잡혀 "정면 횡단보도"가 났다(crosswalk#550, 계단 끝 1.8m). 3초 안에 본 계단 3m 안 횡단보도는 버린다.
    [Test]
    public void CrosswalkNearRecentStairsIsDropped()
    {
        EnqueueMisses(4);
        processor.Process(TurnedFrame(1.0, 0f, new[] { Custom(DetectionLabels.Stairs, 0.91f, Rect.MinMaxRect(0.01f, 0.73f, 1.00f, 0.99f)) }), Vector3.zero);
        now += 1f;
        EnqueueDistances(2f, 2f, 2f, 2f);

        processor.Process(TurnedFrame(2.0, 0f, new[] { new DetectionResult(ModelKeys.Crosswalk, 0, DetectionLabels.Crosswalk, 0.63f, Rect.MinMaxRect(0.08f, 0.69f, 0.68f, 0.80f)) }), Vector3.zero);

        Assert.That(tracker.GetAllTracks().Select(t => t.label), Is.EquivalentTo(new[] { DetectionLabels.Stairs }));
        Assert.AreEqual(1, processor.TakeCounts().CrosswalkOnStairs);

        now += 3.5f; // 계단을 본 지 3초가 넘으면 횡단보도를 받는다
        EnqueueDistances(2f, 2f, 2f, 2f);
        processor.Process(TurnedFrame(5.5, 0f, new[] { new DetectionResult(ModelKeys.Crosswalk, 0, DetectionLabels.Crosswalk, 0.63f, Rect.MinMaxRect(0.08f, 0.69f, 0.68f, 0.80f)) }), Vector3.zero);
        Assert.AreEqual(2, tracker.GetAllTracks().Count);
    }

    // #277 규민 리뷰: 같은 계단을 "위쪽" → "아래쪽"으로 바꿔 말하지 않게, 다른 방향은 연속 3번 보여야 바뀐다. 모르는 관측은 세지 않는다.
    [Test]
    public void StairsDirectionNeedsThreeInARowToFlip()
    {
        var track = new WorldTrack { label = DetectionLabels.Stairs };
        DetectionFrameProcessor.UpdateStairsDirection(track, StairsDirection.Up);
        Assert.AreEqual(StairsDirection.Up, track.stairsDirection, "처음 본 방향은 바로");

        DetectionFrameProcessor.UpdateStairsDirection(track, StairsDirection.Down);
        DetectionFrameProcessor.UpdateStairsDirection(track, StairsDirection.Unknown);
        DetectionFrameProcessor.UpdateStairsDirection(track, StairsDirection.Down);
        Assert.AreEqual(StairsDirection.Up, track.stairsDirection, "두 번은 그대로");
        DetectionFrameProcessor.UpdateStairsDirection(track, StairsDirection.Up);
        DetectionFrameProcessor.UpdateStairsDirection(track, StairsDirection.Down);
        DetectionFrameProcessor.UpdateStairsDirection(track, StairsDirection.Down);
        Assert.AreEqual(StairsDirection.Up, track.stairsDirection, "중간에 위쪽이 보이면 다시 센다");
        DetectionFrameProcessor.UpdateStairsDirection(track, StairsDirection.Down);
        Assert.AreEqual(StairsDirection.Down, track.stairsDirection, "연속 3번이면 바뀐다");
    }

    // 올라가는 계단(위쪽)에서 걷다가 계단을 내려다본 관측(아래쪽 모양, 발밑 조건은 아님)이 새 트랙이 돼도, 바로 전 계단의 방향을 물려받아 "위쪽"을 유지한다.
    [Test]
    public void NewStairsTrackInheritsDirectionOfStairsJustSeen()
    {
        WorldTrack up = SeeUpStairsAt2Meters();

        now += 1.5f;
        EnqueueDistances(4f, 4f, 4f, 4f); // 바닥은 찾음(z 4m), 신뢰도 0.75라 발밑 아래쪽 계단 조건은 아님
        processor.Process(FrameAt(2.5f, Custom(DetectionLabels.Stairs, 0.75f, Rect.MinMaxRect(0.02f, 0.75f, 0.98f, 1.0f))), new Vector3(0f, 1f, 2.5f));

        WorldTrack next = tracker.GetAllTracks().Single(t => t != up);
        Assert.AreEqual(StairsDirection.Up, next.stairsDirection, "아래쪽 모양 관측 한 번으로는 바뀌지 않는다");
    }

    // #277 규민 리뷰: 육교처럼 위쪽 계단을 다 올라가자마자 아래쪽 계단이면, 새 계단의 첫 관측이 발밑 아래쪽 계단(신뢰도 0.8 이상, 바로 앞)일 때
    // 위쪽을 물려받지 않고 바로 아래쪽이다. 내려가는 계단이 가장 위험하다.
    [Test]
    public void NewDownStairsAtFeetDoesNotInheritUp()
    {
        WorldTrack up = SeeUpStairsAt2Meters();

        now += 1.5f;
        EnqueueMisses(4);
        processor.Process(FrameAt(2.5f, Custom(DetectionLabels.Stairs, 0.9f, Rect.MinMaxRect(0.02f, 0.75f, 0.98f, 1.0f))), new Vector3(0f, 1f, 2.5f));

        WorldTrack next = tracker.GetAllTracks().Single(t => t != up);
        Assert.AreEqual(4f, next.position.z, Tolerance, "2.5m 걸어간 카메라 정면 1.5m라 새 트랙");
        Assert.AreEqual(StairsDirection.Down, next.stairsDirection);
        Assert.AreEqual(WorldTrackState.Confirmed, next.state);
    }

    private WorldTrack SeeUpStairsAt2Meters()
    {
        EnqueueDistances(2f, 2f, 2f, 2f);
        processor.Process(TurnedFrame(1.0, 0f, new[] { Custom(DetectionLabels.Stairs, 0.93f, Rect.MinMaxRect(0.0f, 0.3f, 1.0f, 0.97f)) }), Vector3.zero);
        WorldTrack up = tracker.GetAllTracks().Single();
        Assert.AreEqual(StairsDirection.Up, up.stairsDirection);
        return up;
    }

    // 카메라가 +Z로 cameraZ m 걸어간 자리(높이 1m, 정면 +Z)에서 찍은 프레임.
    private static DetectionFrame FrameAt(float cameraZ, DetectionResult result)
    {
        return new DetectionFrame(2, 2.5, 2.6, PortraitImage, DetectionStatus.Success, new[] { result }, new Dictionary<string, ModelRunStatus>(),
            new CameraProjection(new Vector3(0f, 1f, cameraZ), Quaternion.identity, Matrix4x4.identity, null, legacyViewport: true));
    }

    // #277 성운 리뷰: 한 번만 낮은 신뢰도(0.72)로 잡힌 임시 계단(횡단보도 줄무늬를 계단으로 본 것일 수 있다) 근처 횡단보도는 버리지 않는다.
    [Test]
    public void CrosswalkNearTentativeLowConfidenceStairsIsKept()
    {
        EnqueueDistances(2f, 2f, 2f, 2f);
        processor.Process(TurnedFrame(1.0, 0f, new[] { Custom(DetectionLabels.Stairs, 0.72f, Rect.MinMaxRect(0.05f, 0.62f, 0.95f, 0.9f)) }), Vector3.zero);
        Assert.AreEqual(WorldTrackState.Tentative, tracker.GetAllTracks().Single().state);
        now += 1f;
        EnqueueDistances(2f, 2f, 2f, 2f);

        processor.Process(TurnedFrame(2.0, 0f, new[] { new DetectionResult(ModelKeys.Crosswalk, 0, DetectionLabels.Crosswalk, 0.63f, Rect.MinMaxRect(0.08f, 0.69f, 0.68f, 0.80f)) }), Vector3.zero);

        Assert.That(tracker.GetAllTracks().Select(t => t.label), Is.EquivalentTo(new[] { DetectionLabels.Stairs, DetectionLabels.Crosswalk }));
        Assert.AreEqual(0, processor.TakeCounts().CrosswalkOnStairs);
    }

    private void EnqueueMisses(int count)
    {
        for (int i = 0; i < count; i++) rayDistances.Enqueue(null);
    }

    private static DetectionResult Custom(string label, float confidence, Rect bounds)
    {
        return new DetectionResult(ModelKeys.Custom, 0, label, confidence, bounds);
    }

    private static DetectionFrame TurnedFrame(double capturedAt, float yaw, DetectionResult[] results)
    {
        var projection = new CameraProjection(Vector3.up, Quaternion.Euler(0f, yaw, 0f), Matrix4x4.identity, null, legacyViewport: true);
        return new DetectionFrame(1, capturedAt, capturedAt + 0.1, PortraitImage, DetectionStatus.Success, results, new Dictionary<string, ModelRunStatus>(), projection);
    }

    private void EnqueueDistances(params float[] distances)
    {
        foreach (float distance in distances) rayDistances.Enqueue(distance);
    }

    private static DetectionResult Stock(string label, Rect bounds)
    {
        return new DetectionResult(ModelKeys.Stock, 0, label, 0.9f, bounds);
    }

    private static DetectionFrame Frame(Vector2Int imageSize, params DetectionResult[] results)
    {
        return new DetectionFrame(1, 1.0, 1.1, imageSize, DetectionStatus.Success, results, new Dictionary<string, ModelRunStatus>(), null);
    }

    private static void AssertPoint(float x, float y, Vector2 actual)
    {
        Assert.AreEqual(x, actual.x, Tolerance);
        Assert.AreEqual(y, actual.y, Tolerance);
    }
}
