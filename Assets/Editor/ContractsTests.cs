using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// #46(B-1): 계약의 필드 매핑과 탐지기 호출 규칙을 검증한다. 모델 추론과 AR은 실행하지 않는다.
public class ContractsTests
{
    [Test]
    public void DetectionResultKeepsEachValue()
    {
        var bounds = new Rect(0.1f, 0.2f, 0.3f, 0.4f);

        var result = new DetectionResult(ModelKeys.Custom, 7, DetectionLabels.Bollard, 0.9f, bounds);

        Assert.AreEqual("custom", result.ModelKey);
        Assert.AreEqual(7, result.ClassId);
        Assert.AreEqual("bollard", result.Label);
        Assert.AreEqual(0.9f, result.Confidence);
        Assert.AreEqual(bounds, result.Bounds);
    }

    [Test]
    public void DetectionFrameKeepsEachValue()
    {
        var results = new List<DetectionResult>();
        var statuses = new Dictionary<string, ModelRunStatus> { { ModelKeys.Custom, ModelRunStatus.NotConfigured } };

        var imageSize = new Vector2Int(480, 640);

        var frame = new DetectionFrame(3, 1.5, 1.7, imageSize, DetectionStatus.PartialFailure, results, statuses, null);

        Assert.AreEqual(3, frame.FrameId);
        Assert.AreEqual(1.5, frame.CapturedAtSeconds);
        Assert.AreEqual(1.7, frame.CompletedAtSeconds);
        Assert.AreEqual(imageSize, frame.ImageSize);
        Assert.AreEqual(DetectionStatus.PartialFailure, frame.Status);
        Assert.AreSame(results, frame.Results);
        Assert.AreSame(statuses, frame.ModelStatuses);
        Assert.IsNull(frame.Projection);
    }

    [Test]
    public void HazardEventKeepsEachValue()
    {
        var ground = new Vector3(1f, 2f, 3f);

        var hazard = new HazardEvent(
            trackId: 11,
            change: HazardChange.Updated,
            level: HazardLevel.Imminent,
            previousLevel: HazardLevel.Caution,
            evidence: HazardEvidence.Predicted,
            clearReason: HazardClearReason.TrackExpired,
            label: DetectionLabels.Car,
            isStatic: true,
            distanceMeters: 4.5f,
            bearingDegrees: -30f,
            closingSpeedMetersPerSecond: 2.5f,
            groundPositionWorld: ground,
            observedAtSeconds: 8.5,
            emittedAtSeconds: 9.5);

        Assert.AreEqual(11, hazard.TrackId);
        Assert.AreEqual(HazardChange.Updated, hazard.Change);
        Assert.AreEqual(HazardLevel.Imminent, hazard.Level);
        Assert.AreEqual(HazardLevel.Caution, hazard.PreviousLevel);
        Assert.AreEqual(HazardEvidence.Predicted, hazard.Evidence);
        Assert.AreEqual(HazardClearReason.TrackExpired, hazard.ClearReason);
        Assert.AreEqual("car", hazard.Label);
        Assert.IsTrue(hazard.IsStatic);
        Assert.AreEqual(4.5f, hazard.DistanceMeters);
        Assert.AreEqual(-30f, hazard.BearingDegrees);
        Assert.AreEqual(2.5f, hazard.ClosingSpeedMetersPerSecond);
        Assert.AreEqual(ground, hazard.GroundPositionWorld);
        Assert.AreEqual(8.5, hazard.ObservedAtSeconds);
        Assert.AreEqual(9.5, hazard.EmittedAtSeconds);
    }

    [Test]
    public void UnknownHazardValuesStayNullInsteadOfZero()
    {
        var hazard = new HazardEvent(1, HazardChange.Raised, HazardLevel.Caution, HazardLevel.None, HazardEvidence.Lost,
            HazardClearReason.None, DetectionLabels.Person, false, null, null, null, null, 1.0, 1.0);

        Assert.IsFalse(hazard.DistanceMeters.HasValue);
        Assert.IsFalse(hazard.BearingDegrees.HasValue);
        Assert.IsFalse(hazard.ClosingSpeedMetersPerSecond.HasValue);
        Assert.IsFalse(hazard.GroundPositionWorld.HasValue);
    }

    [Test]
    public void DetectorRejectsRequestWhileBusyAndReportsOnce()
    {
        var detector = new FakeDetector();
        var received = new List<long>();
        detector.OnFrame += frame => received.Add(frame.FrameId);

        Assert.IsTrue(detector.TryRequest(1));
        Assert.IsFalse(detector.TryRequest(2), "이전 요청이 끝나기 전에는 false여야 한다.");

        detector.Complete(DetectionStatus.Success);
        Assert.IsTrue(detector.TryRequest(3));
        detector.Complete(DetectionStatus.Success);

        CollectionAssert.AreEqual(new long[] { 1, 3 }, received);
    }

    [Test]
    public void EmptySuccessAndFailureAreDistinguishable()
    {
        var detector = new FakeDetector();
        var received = new List<DetectionFrame>();
        detector.OnFrame += received.Add;

        detector.TryRequest(1);
        detector.Complete(DetectionStatus.Success);
        detector.TryRequest(2);
        detector.Complete(DetectionStatus.Failed);

        Assert.AreEqual(0, received[0].Results.Count);
        Assert.AreEqual(DetectionStatus.Success, received[0].Status);
        Assert.AreEqual(0, received[1].Results.Count);
        Assert.AreEqual(DetectionStatus.Failed, received[1].Status);
    }

    // 계약대로 구현할 수 있는지 확인하는 최소 구현. 합의 후 B-3 FakeDetector로 발전시킨다.
    private class FakeDetector : IObjectDetector
    {
        private long? pendingFrameId;

        public bool IsReady => true;
        public Texture2D LatestRotatedTexture => null;
        public event Action<DetectionFrame> OnFrame;

        public bool TryRequest(long frameId)
        {
            if (pendingFrameId.HasValue) return false;
            pendingFrameId = frameId;
            return true;
        }

        public void Complete(DetectionStatus status)
        {
            long frameId = pendingFrameId.Value;
            pendingFrameId = null;
            OnFrame?.Invoke(new DetectionFrame(frameId, 1.0, 1.1, new Vector2Int(480, 640), status, new List<DetectionResult>(),
                new Dictionary<string, ModelRunStatus>(), null));
        }
    }
}
