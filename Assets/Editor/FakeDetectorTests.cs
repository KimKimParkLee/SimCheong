using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// #53(B-3): 가짜 탐지기가 IObjectDetector 계약대로, 실제 탐지기와 같은 방식으로 동작하는지 검증한다.
// 목록은 OnFrame 안에서만 유효하므로 받는 순간 복사해 둔다.
public class FakeDetectorTests
{
    private struct Seen
    {
        public DetectionFrame Frame;
        public List<DetectionResult> Results;
        public Dictionary<string, ModelRunStatus> Statuses;
    }

    private double now;
    private FakeDetector detector;
    private List<Seen> received;

    [SetUp]
    public void SetUp()
    {
        now = 5.0;
        detector = new FakeDetector(() => now);
        received = new List<Seen>();
        detector.OnFrame += frame =>
        {
            var statuses = new Dictionary<string, ModelRunStatus>();
            foreach (var pair in frame.ModelStatuses) statuses[pair.Key] = pair.Value;
            received.Add(new Seen { Frame = frame, Results = new List<DetectionResult>(frame.Results), Statuses = statuses });
        };
    }

    [Test]
    public void CompleteWithoutRequestIsAnError()
    {
        Assert.Throws<InvalidOperationException>(() => detector.Complete(DetectionStatus.Success));
        Assert.AreEqual(0, received.Count);
    }

    [Test]
    public void SecondRequestIsRejectedUntilFirstCompletes()
    {
        Assert.IsTrue(detector.TryRequest(1));
        Assert.IsFalse(detector.TryRequest(2));

        detector.Complete(DetectionStatus.Success);

        Assert.IsTrue(detector.TryRequest(3));
    }

    [Test]
    public void FrameCarriesRequestIdAndResults()
    {
        detector.TryRequest(7);
        detector.Complete(DetectionStatus.Success, Car());

        Assert.AreEqual(7, received[0].Frame.FrameId);
        Assert.AreEqual(DetectionStatus.Success, received[0].Frame.Status);
        Assert.AreEqual(1, received[0].Results.Count);
        Assert.AreEqual(DetectionLabels.Car, received[0].Results[0].Label);
    }

    [Test]
    public void FrameSeparatesCaptureAndCompletionTime()
    {
        detector.TryRequest(1);
        now = 5.2;
        detector.Complete(DetectionStatus.Success);

        Assert.AreEqual(5.0, received[0].Frame.CapturedAtSeconds);
        Assert.AreEqual(5.2, received[0].Frame.CompletedAtSeconds);
    }

    [Test]
    public void FrameHasImageSizeEvenWhenFailed()
    {
        detector.TryRequest(1);
        detector.Complete(DetectionStatus.Failed);

        Assert.That(received[0].Frame.ImageSize.x, Is.GreaterThan(0));
        Assert.That(received[0].Frame.ImageSize.y, Is.GreaterThan(received[0].Frame.ImageSize.x), "세로 화면 방향이어야 한다.");
    }

    [Test]
    public void FailedFrameHasNoResults()
    {
        detector.TryRequest(1);
        detector.Complete(DetectionStatus.Failed, Car());

        CollectionAssert.IsEmpty(received[0].Results);
    }

    [TestCase(DetectionStatus.Success, ModelRunStatus.Succeeded, ModelRunStatus.Succeeded)]
    [TestCase(DetectionStatus.PartialFailure, ModelRunStatus.Succeeded, ModelRunStatus.Failed)]
    [TestCase(DetectionStatus.Failed, ModelRunStatus.Failed, ModelRunStatus.Failed)]
    public void ModelStatusesFollowFrameStatus(DetectionStatus status, ModelRunStatus stock, ModelRunStatus custom)
    {
        detector.TryRequest(1);
        detector.Complete(status);

        Assert.AreEqual(stock, received[0].Statuses[ModelKeys.Stock]);
        Assert.AreEqual(custom, received[0].Statuses[ModelKeys.Custom]);
    }

    [Test]
    public void CustomModelCanBeMissing()
    {
        detector.CustomModelConfigured = false;

        detector.TryRequest(1);
        detector.Complete(DetectionStatus.Success);

        Assert.AreEqual(ModelRunStatus.NotConfigured, received[0].Statuses[ModelKeys.Custom]);
    }

    // #139: custom을 2번에 1번만 돌린 것처럼 보낸다. 쉰 차례는 Skipped이고 custom 결과가 없다. 프레임은 실패가 아니다.
    [Test]
    public void CustomEveryCyclesSkipsCustomOnOtherResponses()
    {
        detector.CustomEveryCycles = 2;

        for (int i = 0; i < 4; i++)
        {
            detector.TryRequest(i);
            detector.Complete(DetectionStatus.Success, Car(), Bollard());
        }

        ModelRunStatus[] expected = { ModelRunStatus.Succeeded, ModelRunStatus.Skipped, ModelRunStatus.Succeeded, ModelRunStatus.Skipped };
        for (int i = 0; i < expected.Length; i++)
        {
            Seen seen = received[i];
            bool customRan = expected[i] == ModelRunStatus.Succeeded;
            Assert.AreEqual(expected[i], seen.Statuses[ModelKeys.Custom], $"{i}번째 응답");
            Assert.AreEqual(ModelRunStatus.Succeeded, seen.Statuses[ModelKeys.Stock]);
            Assert.AreEqual(DetectionStatus.Success, seen.Frame.Status);
            Assert.AreEqual(DetectionMapping.DecideStatus(seen.Statuses.Values), seen.Frame.Status, "실제 탐지기와 같은 규칙의 상태여야 한다.");
            Assert.AreEqual(customRan ? 2 : 1, seen.Results.Count);
            Assert.IsTrue(customRan || seen.Results.TrueForAll(r => r.ModelKey == ModelKeys.Stock), "쉰 차례에는 custom 결과가 없다.");
        }
    }

    // 실패한 응답은 모델이 안 돈 것으로 보고 차례를 세지 않는다. PartialFailure는 custom이 돌다 실패한 것이라 Failed다.
    [Test]
    public void CustomTurnIgnoresFailedResponses()
    {
        detector.CustomEveryCycles = 2;
        DetectionStatus[] sent = { DetectionStatus.Success, DetectionStatus.Failed, DetectionStatus.Success, DetectionStatus.PartialFailure };
        for (int i = 0; i < sent.Length; i++)
        {
            detector.TryRequest(i);
            detector.Complete(sent[i]);
        }

        Assert.AreEqual(ModelRunStatus.Succeeded, received[0].Statuses[ModelKeys.Custom]);
        Assert.AreEqual(ModelRunStatus.Failed, received[1].Statuses[ModelKeys.Custom]);
        Assert.AreEqual(ModelRunStatus.Skipped, received[2].Statuses[ModelKeys.Custom], "실패한 응답은 세지 않아서 이번이 두 번째 차례다.");
        Assert.AreEqual(ModelRunStatus.Failed, received[3].Statuses[ModelKeys.Custom]);
    }

    [Test]
    public void ProjectionIsUnknownSoCallersUseLegacyPath()
    {
        detector.TryRequest(1);
        detector.Complete(DetectionStatus.Success);

        Assert.IsNull(received[0].Frame.Projection);
    }

    // 실제 탐지기처럼 목록을 재사용한다. 계약을 어기고 목록을 저장한 코드는 여기서 드러난다.
    [Test]
    public void ResultListsAreOnlyValidInsideOnFrame()
    {
        DetectionFrame stored = default;
        detector.OnFrame += frame => stored = frame;

        detector.TryRequest(1);
        detector.Complete(DetectionStatus.Success, Car());

        Assert.AreEqual(1, received[0].Results.Count, "OnFrame 안에서는 결과를 읽을 수 있다.");
        Assert.AreEqual(0, stored.Results.Count);
        Assert.AreEqual(0, stored.ModelStatuses.Count);
    }

    [Test]
    public void ImmediateModeRespondsInsideTryRequest()
    {
        detector.RespondImmediately = true;
        detector.ImmediateResults = new[] { Car() };
        bool requestReturned = false;
        bool respondedBeforeReturn = false;
        detector.OnFrame += _ => respondedBeforeReturn = !requestReturned;

        Assert.IsTrue(detector.TryRequest(1));
        requestReturned = true;

        Assert.IsTrue(respondedBeforeReturn, "TryRequest가 끝나기 전에 OnFrame이 불려야 한다.");
        Assert.AreEqual(1, received[0].Results.Count);
    }

    [Test]
    public void RequestDuringOnFrameIsRejected()
    {
        detector.RespondImmediately = true;
        bool? nested = null;
        detector.OnFrame += _ => nested = detector.TryRequest(2);

        Assert.IsTrue(detector.TryRequest(1));

        Assert.AreEqual(false, nested);
        Assert.AreEqual(1, received.Count);
    }

    // 계약상 false는 이전 요청이 안 끝났을 때뿐이다. 준비가 안 됐으면 Failed 프레임을 보낸다.
    [Test]
    public void NotReadyDetectorSendsFailedFrameInsteadOfRejecting()
    {
        detector.IsReady = false;
        detector.RespondImmediately = true;
        detector.ImmediateResults = new[] { Car() };

        Assert.IsTrue(detector.TryRequest(1));

        Assert.AreEqual(DetectionStatus.Failed, received[0].Frame.Status);
        CollectionAssert.IsEmpty(received[0].Results);
    }

    private static DetectionResult Car()
    {
        return new DetectionResult(ModelKeys.Stock, 2, DetectionLabels.Car, 0.9f, new Rect(0.4f, 0.5f, 0.2f, 0.2f));
    }

    private static DetectionResult Bollard()
    {
        return new DetectionResult(ModelKeys.Custom, 1, DetectionLabels.Bollard, 0.9f, new Rect(0.1f, 0.6f, 0.1f, 0.2f));
    }
}
