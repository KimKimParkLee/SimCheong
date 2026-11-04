using NUnit.Framework;
using UnityEngine;

// #41(B-7): 합성 관측으로 위험 판정을 검증한다. 모델 추론, AR, 소리·깜빡임은 실행하지 않는다.
// 플레이어는 처음에 원점에서 +Z를 본다.
public class HazardEvaluatorTests
{
    private const float InferInterval = 0.3f;
    private const int FramesPerCycle = 9;
    private const float FrameTime = InferInterval / FramesPerCycle;
    private const float HallwayLength = 15f;
    private const float HallwayHalfWidth = 2f;
    private const float StaticImminentDistance = 5f;
    private const float WalkSpeed = 1.4f;
    private const float HoldSeconds = 1f;

    private float now;
    private WorldTracker tracker;
    private GameObject playerObject;
    private Transform player;
    private bool imminentSeen;

    [SetUp]
    public void SetUp()
    {
        now = 10f;
        imminentSeen = false;
        tracker = new WorldTracker(() => now);
        playerObject = new GameObject("#41 Player");
        player = playerObject.transform;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    [TestCase("car")]
    [TestCase("truck")]
    [TestCase("person")]
    public void StoppedObjectIsImminentWhenWalkingToward(string label)
    {
        Vector3 position = new Vector3(0f, 0f, 12f);
        WorldTrack track = null;

        while (position.z - player.position.z > 4f)
        {
            track = Observe(label, position);
            player.position += Vector3.forward * (WalkSpeed * InferInterval);
        }

        Assert.AreEqual(1, tracker.GetAllTracks().Count);
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    [Test]
    public void StoppedObjectBeyondLimitStaysLowTone()
    {
        WorldTrack track = ObserveTimes("car", new Vector3(0f, 0f, 8f), 5);

        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    [Test]
    public void StoppedObjectOutsideHallwayIsNotWarned()
    {
        WorldTrack track = ObserveTimes("car", new Vector3(4f, 0f, 3f), 5);

        Assert.AreEqual(HazardDecision.None, Evaluate(track));
    }

    [Test]
    public void StoppedObjectBehindPlayerIsNotWarned()
    {
        WorldTrack track = ObserveTimes("person", new Vector3(0f, 0f, -3f), 5);

        Assert.AreEqual(HazardDecision.None, Evaluate(track));
    }

    [Test]
    public void ObjectNotYetJudgedStoppedStaysLowTone()
    {
        WorldTrack track = ObserveTimes("car", new Vector3(0f, 0f, 4f), 2);

        Assert.IsFalse(track.BehavesStatic);
        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    [Test]
    public void StoppedVehicleKeepsPositionAndWarningWhileLost()
    {
        WorldTrack track = BrakeToStopAt4Meters();
        Assert.IsTrue(track.BehavesStatic);
        Vector3 stopped = track.position;

        for (int i = 0; i < 20; i++) Advance();

        Assert.AreEqual(WorldTrackState.Lost, track.state);
        Assert.That(Vector3.Distance(stopped, track.position), Is.LessThan(0.01f));
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    [Test]
    public void StoppedVehicleDrivingAwayIsNoLongerImminent()
    {
        WorldTrack track = ObserveTimes("car", new Vector3(0f, 0f, 4f), 5);
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));

        const float acceleration = 2f;
        for (int i = 1; i <= 6; i++)
        {
            float elapsed = InferInterval * i;
            track = Observe("car", new Vector3(0f, 0f, 4f + 0.5f * acceleration * elapsed * elapsed));
        }

        Assert.AreEqual(1, tracker.GetAllTracks().Count);
        Assert.IsFalse(track.BehavesStatic);
        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    [Test]
    public void ApproachingVehicleInHallwayIsImminent()
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(0f, 0f, 15f - 2.5f * i));

        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    [Test]
    public void DistantApproachingVehicleIsStillImminent()
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(0f, 0f, 14.5f - 0.6f * i));

        Assert.That(track.position.z, Is.GreaterThan(StaticImminentDistance));
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    [Test]
    public void RecedingVehicleInHallwayIsLowTone()
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(0f, 0f, 5f + 2.5f * i));

        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    [Test]
    public void VehicleHeadingIntoHallwayIsLowTone()
    {
        WorldTrack track = null;
        for (int i = 0; i < 2; i++) track = Observe("car", new Vector3(-5f + 1.5f * i, 0f, 8f));

        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    [Test]
    public void VehicleTravellingOutsideHallwayIsNotWarned()
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(-6f, 0f, 3f + 2.5f * i));

        Assert.AreEqual(HazardDecision.None, Evaluate(track));
    }

    [TestCase(0f, 3f, HazardDecision.Imminent)]
    [TestCase(0f, 6f, HazardDecision.None)]
    [TestCase(3f, 3f, HazardDecision.None)]
    [TestCase(0f, -3f, HazardDecision.None)]
    public void StaticObstacleUsesHallwayAndDistance(float x, float z, HazardDecision expected)
    {
        WorldTrack track = ObserveTimes("Bollard", new Vector3(x, 0f, z), 2);

        Assert.AreEqual(expected, Evaluate(track));
    }

    [Test]
    public void HallwayFollowsPlayerRotation()
    {
        WorldTrack track = ObserveTimes("car", new Vector3(4f, 0f, 0f), 5);
        Assert.AreEqual(HazardDecision.None, Evaluate(track));

        player.rotation = Quaternion.Euler(0f, 90f, 0f);

        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    // #51: HazardWarningManager처럼 매 프레임 판정하면서, 서 있는 사람이 한 번 살짝 움직이는 상황을 재현한다.
    [Test]
    public void StandingPersonSmallMoveStaysImminent()
    {
        Vector3 position = new Vector3(0f, 0f, 4f);
        WorldTrack track = null;
        for (int i = 0; i < 5; i++) track = ObserveEvaluatingEveryFrame("person", position, track);
        Assert.AreEqual(HazardDecision.Imminent, EvaluateWithHold(track));

        Vector3 moved = position + Vector3.forward * 0.4f;
        ObserveEvaluatingEveryFrame("person", moved, track);
        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track), "정차 판정은 바로 풀린다. 유지가 필요한 이유다.");

        for (int i = 0; i < 4; i++) ObserveEvaluatingEveryFrame("person", moved, track);

        Assert.IsTrue(track.BehavesStatic);
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
    }

    [Test]
    public void ImminentHoldKeepsLevelUntilHoldEnds()
    {
        var track = new WorldTrack();

        Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.ApplyImminentHold(track, HazardDecision.Imminent, 10f, HoldSeconds));
        Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.ApplyImminentHold(track, HazardDecision.LowTone, 10.9f, HoldSeconds));
        Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.ApplyImminentHold(track, HazardDecision.None, 10.9f, HoldSeconds));
        Assert.AreEqual(HazardDecision.LowTone, HazardEvaluator.ApplyImminentHold(track, HazardDecision.LowTone, 11.1f, HoldSeconds));
        Assert.AreEqual(HazardDecision.None, HazardEvaluator.ApplyImminentHold(track, HazardDecision.None, 11.1f, HoldSeconds));
    }

    [Test]
    public void ImminentHoldRestartsWhileStillImminent()
    {
        var track = new WorldTrack();

        HazardEvaluator.ApplyImminentHold(track, HazardDecision.Imminent, 10f, HoldSeconds);
        HazardEvaluator.ApplyImminentHold(track, HazardDecision.Imminent, 10.8f, HoldSeconds);

        Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.ApplyImminentHold(track, HazardDecision.LowTone, 11.5f, HoldSeconds));
    }

    [TestCase(HazardDecision.LowTone)]
    [TestCase(HazardDecision.None)]
    public void ImminentHoldDoesNotRaiseWithoutPriorImminent(HazardDecision decision)
    {
        var track = new WorldTrack();

        Assert.AreEqual(decision, HazardEvaluator.ApplyImminentHold(track, decision, 10f, HoldSeconds));
    }

    // 8m/s에서 서서히 감속해 z=4에 멈춘 차. 정차 판정이 날 때까지 계속 관측한다.
    private WorldTrack BrakeToStopAt4Meters()
    {
        float[] positions = { 10f, 7.6f, 5.8f, 4.6f, 4f, 4f, 4f, 4f };
        WorldTrack track = null;
        foreach (float z in positions) track = Observe("car", new Vector3(0f, 0f, z));
        return track;
    }

    private WorldTrack ObserveTimes(string label, Vector3 position, int times)
    {
        WorldTrack track = null;
        for (int i = 0; i < times; i++) track = Observe(label, position);
        return track;
    }

    private WorldTrack Observe(string label, Vector3 position)
    {
        AdvanceFrames();
        var (track, _) = tracker.Update(label, position, ObstaclePlacer.IsStaticClass(label), player.position);
        tracker.UpdateStatesAndRemove(30f, player.position, null);
        return track;
    }

    private void Advance()
    {
        AdvanceFrames();
        tracker.UpdateStatesAndRemove(30f, player.position, null);
    }

    // 프레임마다 유지 시간을 적용해 판정한다. 이미 긴박이었던 트랙은 한 프레임도 풀리면 안 된다.
    private WorldTrack ObserveEvaluatingEveryFrame(string label, Vector3 position, WorldTrack track)
    {
        for (int i = 0; i < FramesPerCycle; i++)
        {
            now += FrameTime;
            tracker.ExtrapolateLostTracks(FrameTime);
            if (track == null) continue;

            HazardDecision decision = EvaluateWithHold(track);
            if (imminentSeen) Assert.AreEqual(HazardDecision.Imminent, decision, "긴박이 중간에 풀렸다.");
            if (decision == HazardDecision.Imminent) imminentSeen = true;
        }

        var (observed, _) = tracker.Update(label, position, ObstaclePlacer.IsStaticClass(label), player.position);
        tracker.UpdateStatesAndRemove(30f, player.position, null);
        return observed;
    }

    private HazardDecision EvaluateWithHold(WorldTrack track)
    {
        return HazardEvaluator.ApplyImminentHold(track, Evaluate(track), now, HoldSeconds);
    }

    private void AdvanceFrames()
    {
        for (int i = 0; i < FramesPerCycle; i++)
        {
            now += FrameTime;
            tracker.ExtrapolateLostTracks(FrameTime);
        }
    }

    private HazardDecision Evaluate(WorldTrack track)
    {
        return HazardEvaluator.Evaluate(track, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance);
    }
}
