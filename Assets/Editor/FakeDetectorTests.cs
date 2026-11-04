using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// #53(B-3): 가짜 탐지기가 IObjectDetector 계약대로 동작하는지 검증한다. Contract 호출 규칙은 ContractsTests에도 있다.
public class FakeDetectorTests
{
    private double now;
    private FakeDetector detector;
    private List<DetectionFrame> received;

    [SetUp]
    public void SetUp()
    {
        now = 5.0;
        detector = new FakeDetector(() => now);
        received = new List<DetectionFrame>();
        detector.OnFrame += received.Add;
    }

    [Test]
    public void NotReadyDetectorRejectsRequest()
    {
        detector.IsReady = false;

        Assert.IsFalse(detector.TryRequest(1));

        detector.IsReady = true;
        Assert.IsTrue(detector.TryRequest(1));
    }

    [Test]
    public void CompleteWithoutRequestIsAnError()
    {
        Assert.Throws<InvalidOperationException>(() => detector.Complete(DetectionStatus.Success));
        Assert.AreEqual(0, received.Count);
    }

    [Test]
    public void FrameCarriesRequestIdAndResults()
    {
        var car = new DetectionResult(ModelKeys.Stock, 2, DetectionLabels.Car, 0.9f, new Rect(0.4f, 0.5f, 0.2f, 0.2f));

        detector.TryRequest(7);
        detector.Complete(DetectionStatus.Success, car);

        DetectionFrame frame = received[0];
        Assert.AreEqual(7, frame.FrameId);
        Assert.AreEqual(DetectionStatus.Success, frame.Status);
        Assert.AreEqual(1, frame.Results.Count);
        Assert.AreEqual(DetectionLabels.Car, frame.Results[0].Label);
    }

    [Test]
    public void FrameSeparatesCaptureAndCompletionTime()
    {
        detector.TryRequest(1);
        now = 5.2;
        detector.Complete(DetectionStatus.Success);

        Assert.AreEqual(5.0, received[0].CapturedAtSeconds);
        Assert.AreEqual(5.2, received[0].CompletedAtSeconds);
    }

    [Test]
    public void FrameHasImageSizeEvenWhenFailed()
    {
        detector.TryRequest(1);
        detector.Complete(DetectionStatus.Failed);

        Assert.That(received[0].ImageSize.x, Is.GreaterThan(0));
        Assert.That(received[0].ImageSize.y, Is.GreaterThan(received[0].ImageSize.x), "세로 화면 방향이어야 한다.");
    }

    [TestCase(DetectionStatus.Success, ModelRunStatus.Succeeded, ModelRunStatus.NotConfigured)]
    [TestCase(DetectionStatus.PartialFailure, ModelRunStatus.Succeeded, ModelRunStatus.Failed)]
    [TestCase(DetectionStatus.Failed, ModelRunStatus.Failed, ModelRunStatus.NotConfigured)]
    public void ModelStatusesFollowFrameStatus(DetectionStatus status, ModelRunStatus stock, ModelRunStatus custom)
    {
        detector.TryRequest(1);
        detector.Complete(status);

        Assert.AreEqual(stock, received[0].ModelStatuses[ModelKeys.Stock]);
        Assert.AreEqual(custom, received[0].ModelStatuses[ModelKeys.Custom]);
    }

    [Test]
    public void ProjectionIsUnknownSoCallersUseLegacyPath()
    {
        detector.TryRequest(1);
        detector.Complete(DetectionStatus.Success);

        Assert.IsNull(received[0].Projection);
    }
}
