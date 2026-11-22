using System.Collections.Generic;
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

    // 11/22: 차량 관측 기록에 상자 맨 아래 줄 양 끝의 바닥 지점이 들어간다. 20%·80% 샘플을 직선으로 늘린 점이다.
    // 가짜 raycast는 바닥 지점 x를 화면 x로 두므로 양 끝 x는 상자 xMin·xMax다.
    [Test]
    public void VehicleObservationRecordsBottomEdges()
    {
        var bounds = new Rect(0.31f, 0.40f, 0.43f, 0.22f);
        EnqueueDistances(7f, 7.2f, 7.1f, 7.4f);

        Process(Stock(DetectionLabels.Car, bounds));

        BoxGroundEdges edges = tracker.GetAllTracks()[0].measuredHistoryEdges[0];
        Assert.IsTrue(edges.Known);
        Assert.AreEqual(bounds.xMin, edges.Left.x, Tolerance);
        Assert.AreEqual(bounds.xMax, edges.Right.x, Tolerance);
        Assert.AreEqual(7f - 0.1f / 3f, edges.Left.z, Tolerance, "20% 7m, 80% 7.1m를 왼쪽으로 늘림");
        Assert.AreEqual(7.1f + 0.1f / 3f, edges.Right.z, Tolerance);
    }

    // 20%나 80% 샘플이 바닥에 안 맞으면 양 끝을 모른다(판정은 예전대로).
    [Test]
    public void BottomEdgesAreUnknownWhenSideSampleMisses()
    {
        rayDistances.Enqueue(7f);
        rayDistances.Enqueue(7.2f);
        rayDistances.Enqueue(null);
        rayDistances.Enqueue(7.4f);

        Process(Stock(DetectionLabels.Car, new Rect(0.31f, 0.40f, 0.43f, 0.22f)));

        Assert.IsFalse(tracker.GetAllTracks()[0].measuredHistoryEdges[0].Known);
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
