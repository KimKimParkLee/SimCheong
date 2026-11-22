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

    // 0.3초에 1.5m = 5m/s.
    [Test]
    public void ApproachingVehicleInHallwayIsImminent()
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(0f, 0f, 15f - 1.5f * i));

        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    // 11/20: MaxCarApproachSpeed(7m/s)보다 빠르게 보이는 차는 다가옴으로 보지 않고 주의로만 알린다. 0.3초에 2.5m(8.3m/s).
    // 마지막 관측 10m(5m 밖)와 3.5m(스무딩한 위치 약 4.1m, 5m 안) 모두 같다.
    [TestCase(15f)]
    [TestCase(8.5f)]
    public void FastApproachingCarIsOnlyLowTone(float startZ)
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(0f, 0f, startZ - 2.5f * i));

        Assert.That(track.velocity.magnitude, Is.GreaterThan(HazardEvaluator.MaxCarApproachSpeed));
        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    // 자전거는 인도에서 빠를 수 있어서 속도 상한을 쓰지 않는다.
    [Test]
    public void FastApproachingBicycleIsStillImminent()
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("bicycle", new Vector3(0f, 0f, 15f - 2.5f * i));

        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    // 0.3초에 0.75m = 2.5m/s. 예전엔 2m/s로 쟀는데, #145에서 차는 2m/s 이상만 다가오는 것으로 봐서 경계값을 피했다.
    // #220: 관측 전체로 위치 흔들림(13m에서 0.8m)의 2배보다 많이 움직여야 해서, 이 느린 차는 관측 3번(1.5m)이 아니라 4번(2.25m)에 위험이다.
    // 13m 밖에서 2.5m/s라 0.3초 늦어도 사용자에게 닿기까지 5초쯤 남는다.
    [Test]
    public void DistantApproachingVehicleIsStillImminent()
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(0f, 0f, 14.5f - 0.75f * i));
        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track), "1.5m는 흔들림 안이다");
        track = Observe("car", new Vector3(0f, 0f, 14.5f - 0.75f * 3));

        Assert.That(track.position.z, Is.GreaterThan(StaticImminentDistance));
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    // #145: 11/11 주차장에서 관측 2번짜리 차가 옆에 주차된 차 관측과 붙어 5m/s 넘게 찍혀 위험이 났다.
    // 그래서 두 번만 본 차는 세 번째 관측부터 다가오는 것으로 본다. #169부터 예외는 빠르고(5m/s 이상) 주변에 다른 차가 없던 차뿐이다
    // (WorldTrackerTests.LoneFastCarIsImminentOnSecondSighting, FastCarNextToAnotherCarWaitsForThirdSighting).
    [Test]
    public void SlowVehicleSeenTwiceIsNotYetApproaching()
    {
        WorldTrack track = null;
        for (int i = 0; i < 2; i++) track = Observe("car", new Vector3(0f, 0f, 12f - 1.2f * i)); // 4m/s
        Assert.AreEqual(2, track.hitCount);
        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track), "두 번 본 느린 차는 복도 안이면 주의까지만이다.");

        track = Observe("car", new Vector3(0f, 0f, 9.6f));
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track), "세 번째 관측부터는 다가오는 차다.");
    }

    // #145: 주차된 차는 위치가 흔들려도 다가오는 것으로 보지 않는다. 예전엔 0.2m만 가까워져도 위험이었다.
    [Test]
    public void ParkedVehicleWithJitterIsNotApproaching()
    {
        WorldTrack track = null;
        float[] jitter = { 0f, 0.3f, -0.3f, 0.3f, -0.3f };
        foreach (float dz in jitter)
        {
            track = Observe("car", new Vector3(0f, 0f, 8f + dz));
            Assert.AreNotEqual(HazardDecision.Imminent, Evaluate(track), $"흔들림 {dz}m에 위험이 났다.");
        }
    }

    // #145: 2m/s보다 느린 차(주차장에서 천천히 빠지는 차)는 복도 안이면 주의로 알린다.
    [Test]
    public void SlowCreepingVehicleIsLowTone()
    {
        WorldTrack track = null;
        for (int i = 0; i < 5; i++) track = Observe("car", new Vector3(0f, 0f, 9f - 0.4f * i)); // 약 1.3m/s

        Assert.IsFalse(track.BehavesStatic);
        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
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
        WorldTrack track = ObserveTimes("bollard", new Vector3(x, 0f, z), 2);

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

        // #121: 0.4m는 4m 거리의 위치 흔들림 안이라 멈춤 판정이 풀리지 않는다.
        Vector3 moved = position + Vector3.forward * 0.4f;
        ObserveEvaluatingEveryFrame("person", moved, track);
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track), "흔들림 정도로는 정차 판정이 풀리면 안 된다.");

        for (int i = 0; i < 4; i++) ObserveEvaluatingEveryFrame("person", moved, track);

        Assert.IsTrue(track.BehavesStatic);
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
    }

    // #121: 폰에서 3.5m 앞에 서 있는 사람의 위치가 탐지마다 약 0.7m 범위로 흔들려 위험·주의를 오갔다.
    // 한 번 위험이 되면 흔들림으로 주의로 돌아가면 안 된다.
    [Test]
    public void JitteringStandingPersonDoesNotFlicker()
    {
        bool imminent = false;
        for (int i = 0; i < 14; i++)
        {
            float jitter = i % 2 == 0 ? -0.35f : 0.35f;
            WorldTrack track = Observe("person", new Vector3(0.1f * jitter, 0f, 3.5f + jitter));
            HazardDecision decision = Evaluate(track);
            if (imminent) Assert.AreEqual(HazardDecision.Imminent, decision, $"{i}번째 관측에서 위험이 풀렸다.");
            imminent |= decision == HazardDecision.Imminent;
        }

        Assert.IsTrue(imminent, "서 있는 사람은 결국 멈춘 물체로 보고 위험이어야 한다.");
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
    }

    // #132: 판정도 안내 거리와 같은 수평 거리로 잰다. 사용자 위치가 눈높이(1.6m)라 3D로 재면 4.9m가 5m를 넘었다.
    [TestCase("bollard")]
    [TestCase("person")]
    public void StoppedObjectJustInsideFiveMetersIsImminentAtEyeHeight(string label)
    {
        player.position = new Vector3(0f, 1.6f, 0f);

        WorldTrack track = ObserveTimes(label, new Vector3(0f, 0f, 4.9f), 6);

        Assert.IsTrue(track.BehavesStatic);
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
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
    // 11/20: 서 있는 차도 관측마다 0.3m 넘게 흔들리면 정지 판정(stillFrameCount)이 계속 0이다(11/19 car#99, 5m에서 0.73~0.81m).
    // 흔들림은 오가므로 구간 처음과 끝은 거의 같다. 복도 안 5m면 서 있는 차처럼 위험이다.
    [TestCase("car")]
    [TestCase("motorcycle")]
    [TestCase("bicycle")]
    public void JitteringStoppedVehicleWithin5mIsImminent(string label)
    {
        WorldTrack track = null;
        foreach (float z in new[] { 4.0f, 4.4f, 4.0f, 4.4f, 4.05f }) track = Observe(label, new Vector3(0.3f, 0f, z));

        Assert.That(track.stillFrameCount, Is.LessThan(3), "예전 정지 판정으로는 서 있는 차가 아니다");
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    [Test]
    public void JitteringStoppedCarBeyond5mIsLowTone()
    {
        WorldTrack track = null;
        foreach (float z in new[] { 7.0f, 7.5f, 7.0f, 7.5f, 7.05f }) track = Observe("car", new Vector3(0.3f, 0f, z));

        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    // 복도 안 5m에서 옆으로 지나가는 차(초속 2.5m)는 흔들림보다 많이 움직여서 서 있는 차가 아니다.
    [Test]
    public void CarCrossingWithin5mIsNotStopped()
    {
        WorldTrack track = null;
        foreach (float x in new[] { -1.0f, -0.25f, 0.5f, 1.25f }) track = Observe("car", new Vector3(x, 0f, 4f));

        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    // 11/22 깔때기 복도 반폭: 0m 0.75 → 5m 0.8 → 8m 1.25로 이어지고 그 뒤는 1.25다. 뒤(앞 거리 음수)는 0m 값이다.
    [TestCase(-1f, 0.75f)]
    [TestCase(0f, 0.75f)]
    [TestCase(2.5f, 0.775f)]
    [TestCase(5f, 0.8f)]
    [TestCase(6.5f, 1.025f)]
    [TestCase(8f, 1.25f)]
    [TestCase(15f, 1.25f)]
    public void FunnelHalfWidthWidensWithDistance(float forward, float expected)
    {
        Assert.AreEqual(expected, HazardEvaluator.HallwayHalfWidthAt(forward), 0.0001f);
    }

    // 11/22 깔때기 복도: 4m 앞에 서 있는 차·사람은 깔때기 반폭(0.79m) 안일 때만 위험이다(예전 차 ±0.9m, 사람 복도 폭).
    // 깔때기 밖 + 네모 안은 옆(주의, 비프)이고 왼쪽·오른쪽을 같이 준다. 11/22 걷기 길가 주차 차(옆 0.85~0.9m)가 여기다.
    [TestCase("car", 0.7f, HazardDecision.Imminent, PathSide.OnPath)]
    [TestCase("car", 0.85f, HazardDecision.LowTone, PathSide.Right)]
    [TestCase("car", -1.1f, HazardDecision.LowTone, PathSide.Left)]
    [TestCase("person", -0.7f, HazardDecision.Imminent, PathSide.OnPath)]
    [TestCase("person", 1.1f, HazardDecision.LowTone, PathSide.Right)]
    public void StoppedObjectIsImminentOnlyInFunnel(string label, float side, HazardDecision expected, PathSide expectedSide)
    {
        WorldTrack track = ObserveTimes(label, new Vector3(side, 0f, 4f), 8);

        Assert.IsTrue(track.BehavesStatic);
        Assert.AreEqual(expected, EvaluateFunnel(track, false, out PathSide pathSide));
        Assert.AreEqual(expectedSide, pathSide);
    }

    // 11/22: 이미 위험인 대상은 깔때기 선에서 0.2m 더 나가야 풀린다(위험↔옆 깜빡임 방지). 들어올 때는 여유 없이 깔때기 선이다.
    // 네모 복도 선은 넓히지 않아서, 네모 밖으로 나가면 위험이던 대상도 바로 빠진다.
    [Test]
    public void ImminentReleasesOnlyBeyondFunnelMargin()
    {
        WorldTrack track = ObserveTimes("car", new Vector3(0.9f, 0f, 4f), 8); // 4m 깔때기 반폭 0.79m

        Assert.AreEqual(HazardDecision.LowTone, EvaluateFunnel(track, false, out _), "새로 들어올 때는 깔때기 선");
        Assert.AreEqual(HazardDecision.Imminent, EvaluateFunnel(track, true, out PathSide side), "위험 중이면 0.79 + 0.2 = 0.99m까지 유지");
        Assert.AreEqual(PathSide.OnPath, side);
        Assert.AreNotEqual(HazardDecision.Imminent,
            HazardEvaluator.Evaluate(track, player, player.forward, HallwayLength, 0.85f, StaticImminentDistance, true, out _),
            "네모 복도(여기서는 0.85m) 밖이면 위험 중이어도 빠진다");
    }

    // 11/22: 계단은 폭이 넓어 깔때기 없이 네모 복도 그대로다. 같은 자리 볼라드는 옆(비프)이다.
    [Test]
    public void StairsUseFullHallwayButBollardUsesFunnel()
    {
        WorldTrack stairs = ObserveTimes(DetectionLabels.Stairs, new Vector3(1.1f, 0f, 3f), 3);
        WorldTrack bollard = ObserveTimes(DetectionLabels.Bollard, new Vector3(1.1f, 0f, 3.05f), 3);

        Assert.AreEqual(HazardDecision.Imminent, EvaluateFunnel(stairs, false, out PathSide stairsSide));
        Assert.AreEqual(PathSide.OnPath, stairsSide);
        Assert.AreEqual(HazardDecision.LowTone, EvaluateFunnel(bollard, false, out PathSide bollardSide));
        Assert.AreEqual(PathSide.Right, bollardSide);
    }

    // 11/22: 5m/s로 다가오는 차가 6m 앞 옆 1.15m(깔때기 0.93m 밖, 네모 안)면 위험이 아니라 옆 안내(주의 + 오른쪽)다.
    // 11/22 횡단보도에서 옆 1.05~1.14m로 다가온 진짜 차·오토바이가 이 경우다. 길 가운데(0.3m)로 오면 그대로 위험이다.
    [TestCase(1.15f, HazardDecision.LowTone, PathSide.Right)]
    [TestCase(0.3f, HazardDecision.Imminent, PathSide.OnPath)]
    public void OncomingCarBesideFunnelIsSideGuidance(float side, HazardDecision expected, PathSide expectedSide)
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(side, 0f, 9f - 1.5f * i));

        Assert.AreEqual(expected, EvaluateFunnel(track, false, out PathSide pathSide));
        Assert.AreEqual(expectedSide, pathSide);
    }

    // #264 규민 리뷰: Left·Right는 네모 복도 안 + 깔때기 밖에만 붙는다. 네모 밖에서 복도 쪽으로 오는 차(궤적 주의)는 OnPath다.
    // 그렇지 않으면 C가 네모 밖 차도 "오른쪽 옆 자동차"로 말한다.
    [Test]
    public void CarOutsideHallwayHeadingInIsCautionWithoutSide()
    {
        WorldTrack track = null;
        for (int i = 0; i < 3; i++) track = Observe("car", new Vector3(4f - 0.7f * i, 0f, 10f - 0.7f * i)); // 마지막 (2.6, 8.6), 네모 ±2m 밖

        Assert.AreEqual(HazardDecision.LowTone, EvaluateFunnel(track, false, out PathSide side));
        Assert.AreEqual(PathSide.OnPath, side);
    }

    private HazardDecision EvaluateFunnel(WorldTrack track, bool wasImminent, out PathSide side)
    {
        return HazardEvaluator.Evaluate(track, player, player.forward, HallwayLength, HallwayHalfWidth, StaticImminentDistance, wasImminent, out side);
    }

    // 11/20: 복도 방향(hallwayForward)을 따로 받는다. 폰이 25° 오른쪽을 봐도 걷는 방향(+Z) 복도 밖의 볼라드는 위험이 아니다.
    // 횡단보도 안내는 폰을 비춰 찾는 것이라 폰 방향 그대로다.
    // 11/22: 깔때기 복도라 볼라드를 폰 방향 선 위 4.9m에 둔다(걷는 방향으로는 옆 2.07m라 네모 ±2m 밖).
    [Test]
    public void HallwayFollowsGivenDirectionExceptCrosswalk()
    {
        player.rotation = Quaternion.Euler(0f, 25f, 0f);
        WorldTrack bollard = ObserveTimes("bollard", Quaternion.Euler(0f, 25f, 0f) * new Vector3(0f, 0f, 4.9f), 3);
        WorldTrack crosswalk = ObserveTimes(DetectionLabels.Crosswalk, new Vector3(2.5f, 0f, 3.2f), 3);

        Assert.AreEqual(HazardDecision.Imminent, Evaluate(bollard), "폰 방향 복도에서는 안");
        Assert.AreEqual(HazardDecision.None, HazardEvaluator.Evaluate(bollard, player, Vector3.forward, HallwayLength, HallwayHalfWidth, StaticImminentDistance));
        Assert.AreEqual(HazardDecision.LowTone, HazardEvaluator.Evaluate(crosswalk, player, Vector3.forward, HallwayLength, HallwayHalfWidth, StaticImminentDistance));
    }

    // 11/21: 걷는 길 한가운데(좌우 0.9m 안)로 천천히(1.5m/s, 시속 5.4km) 다가오는 차는 위험이다(SlowCarApproachSpeed 1.2m/s).
    // 같은 속도라도 길 가장자리(1.1m 옆, 복도 안)면 예전처럼 2m/s 기준이라 주의다. 옆 주차 차 흔들림 헛경고를 늘리지 않으려고 나눴다.
    // 0.3초마다 0.45m, 관측 6번(1.5초에 2.25m)이라 7.5m 거리 흔들림(1.5m)의 기준을 넘는다.
    [TestCase(0.3f, HazardDecision.Imminent)]
    [TestCase(1.1f, HazardDecision.LowTone)]
    public void SlowCarIsImminentOnlyInMiddleOfPath(float side, HazardDecision expected)
    {
        WorldTrack track = null;
        for (int i = 0; i < 6; i++) track = Observe("car", new Vector3(side, 0f, 9.5f - 0.45f * i));

        Assert.That(track.velocity.magnitude, Is.InRange(HazardEvaluator.SlowCarApproachSpeed, HazardEvaluator.MinVehicleApproachSpeed));
        Assert.AreEqual(expected, Evaluate(track));
    }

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
            tracker.ExtrapolateMovingTracks(FrameTime);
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
            tracker.ExtrapolateMovingTracks(FrameTime);
        }
    }

    private HazardDecision Evaluate(WorldTrack track)
    {
        return HazardEvaluator.Evaluate(track, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance);
    }
}
