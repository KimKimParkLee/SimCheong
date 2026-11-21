using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// #36(B-6): 합성 관측으로 WorldTracker의 차량 추적을 검증한다. 모델 추론, AR, 씬은 실행하지 않는다.
// 실제 파이프라인처럼 매 프레임 움직이는 트랙을 예측 이동하고, 추론 주기마다 관측과 정리를 실행한다.
public class WorldTrackerTests
{
    private const float InferInterval = 0.3f;
    private const int FramesPerCycle = 9;
    private const float RemovalDistance = 30f;
    private const float KmhToMs = 1f / 3.6f;

    private float now;
    private float cycleTime;
    private WorldTracker tracker;
    private List<WorldTrack> removed;

    [SetUp]
    public void SetUp()
    {
        now = 10f;
        cycleTime = InferInterval;
        removed = new List<WorldTrack>();
        tracker = new WorldTracker(() => now);
    }

    [TestCase("car", 30f)]
    [TestCase("car", 50f)]
    [TestCase("truck", 50f)]
    [TestCase("bus", 40f)]
    [TestCase("motorcycle", 40f)]
    [TestCase("bicycle", 20f)]
    public void ApproachingVehicleKeepsOneTrack(string label, float kmh)
    {
        DriveAndObserve(label, new Vector3(0f, 0f, 25f), Vector3.back * (kmh * KmhToMs), 5);

        WorldTrack track = SingleTrack();
        Assert.AreEqual(5, track.hitCount);
        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
    }

    [TestCase(30f)]
    [TestCase(50f)]
    public void CrossingVehicleKeepsOneTrack(float kmh)
    {
        DriveAndObserve("car", new Vector3(-12f, 0f, 5f), Vector3.right * (kmh * KmhToMs), 5);

        Assert.AreEqual(5, SingleTrack().hitCount);
    }

    [Test]
    public void VehicleIsConfirmedOnFirstObservation()
    {
        RunCycle(("car", new Vector3(0f, 0f, 10f)));

        Assert.AreEqual(WorldTrackState.Confirmed, SingleTrack().state);
    }

    [Test]
    public void VehicleHasApproachHistoryAfterSecondObservation()
    {
        DriveAndObserve("car", new Vector3(0f, 0f, 15f), Vector3.back * (50f * KmhToMs), 2);

        List<Vector3> history = SingleTrack().positionHistory;
        Assert.That(history.Count, Is.GreaterThanOrEqualTo(2));
        Assert.That(history[history.Count - 1].magnitude, Is.LessThan(history[0].magnitude - 0.2f));
    }

    // #145: 차량 관측 기록에 상자와 거리를 위치와 같은 순서로 남기고, 오래된 것은 같이 버린다.
    [Test]
    public void VehicleMeasurementKeepsBoxAndRangeInStep()
    {
        for (int i = 0; i < 7; i++)
        {
            tracker.Update("car", new Vector3(0f, 0f, 10f - i * 0.1f), false, Vector3.zero, 0f, new Rect(0.1f * i, 0.4f, 0.2f, 0.2f), 10f - i * 0.1f);
            now += InferInterval;
        }

        WorldTrack track = SingleTrack();
        Assert.AreEqual(track.measuredHistory.Count, track.measuredHistoryBoxes.Count);
        Assert.AreEqual(track.measuredHistory.Count, track.measuredHistoryRanges.Count);
        Assert.AreEqual(5, track.measuredHistory.Count);
        Assert.AreEqual(0.6f, track.measuredHistoryBoxes[4].x, 1e-5f, "마지막 관측의 상자");
        Assert.AreEqual(9.4f, track.measuredHistoryRanges[4], 1e-5f);
        Assert.AreEqual(0.2f, track.measuredHistoryBoxes[0].x, 1e-5f, "오래된 두 개는 같이 버린다");
    }

    [Test]
    public void VehicleVelocityMatchesActualSpeed()
    {
        Vector3 velocity = Vector3.back * (50f * KmhToMs);

        DriveAndObserve("car", new Vector3(0f, 0f, 25f), velocity, 4);

        AssertVelocityClose(velocity, SingleTrack().velocity);
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void VehicleTrackSurvivesMissedDetections(int missedCycles)
    {
        Vector3 start = new Vector3(0f, 0f, 25f);
        Vector3 velocity = Vector3.back * (40f * KmhToMs);

        DriveAndObserve("car", start, velocity, 3);
        for (int i = 0; i < missedCycles; i++) RunCycle();
        Vector3 reappeared = start + velocity * (InferInterval * (2 + missedCycles + 1));
        RunCycle(("car", reappeared));

        WorldTrack track = SingleTrack();
        Assert.AreEqual(4, track.hitCount);
        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
        AssertVelocityClose(velocity, track.velocity);
    }

    [Test]
    public void SideBySideVehiclesStaySeparate()
    {
        Vector3 velocity = Vector3.back * (30f * KmhToMs);
        Vector3 left = new Vector3(-1.5f, 0f, 20f);
        Vector3 right = new Vector3(1.5f, 0f, 20f);

        for (int i = 0; i < 4; i++)
        {
            Vector3 travelled = velocity * (InferInterval * i);
            RunCycle(("car", left + travelled), ("car", right + travelled));
        }

        List<WorldTrack> tracks = tracker.GetAllTracks();
        Assert.AreEqual(2, tracks.Count);
        Assert.AreEqual(4, tracks[0].hitCount);
        Assert.AreEqual(4, tracks[1].hitCount);
    }

    [Test]
    public void ParkedVehiclesStaySeparateAndStill()
    {
        Vector3 first = new Vector3(-1.5f, 0f, 10f);
        Vector3 second = new Vector3(1.5f, 0f, 10f);

        for (int i = 0; i < 5; i++) RunCycle(("car", first), ("car", second));

        List<WorldTrack> tracks = tracker.GetAllTracks();
        Assert.AreEqual(2, tracks.Count);
        Assert.AreEqual(0f, Vector3.Distance(first, tracks[0].position), 0.01f);
        Assert.AreEqual(0f, Vector3.Distance(second, tracks[1].position), 0.01f);
    }

    [Test]
    public void StoppedVehicleDoesNotAbsorbDistantObservation()
    {
        Vector3 parked = new Vector3(0f, 0f, 10f);
        for (int i = 0; i < 5; i++) RunCycle(("car", parked));

        RunCycle(("car", parked + Vector3.right * 3f));

        Assert.AreEqual(2, tracker.GetAllTracks().Count);
    }

    [Test]
    public void BrakingVehicleKeepsOneTrack()
    {
        Vector3 position = new Vector3(0f, 0f, 20f);
        int observations = 0;
        for (float speed = 8f; speed > 0f; speed -= 1.2f)
        {
            RunCycle(("car", position));
            observations++;
            position += Vector3.back * (speed * InferInterval);
        }
        for (int i = 0; i < 4; i++)
        {
            RunCycle(("car", position));
            observations++;
        }

        WorldTrack track = SingleTrack();
        Assert.AreEqual(observations, track.hitCount);
        Assert.IsTrue(track.BehavesStatic);
    }

    [Test]
    public void StoppedVehicleDrivingAwayKeepsOneTrack()
    {
        Vector3 start = new Vector3(0f, 0f, 10f);
        for (int i = 0; i < 5; i++) RunCycle(("car", start));

        const float acceleration = 2f;
        for (int i = 1; i <= 5; i++)
        {
            float elapsed = InferInterval * i;
            RunCycle(("car", start + Vector3.forward * (0.5f * acceleration * elapsed * elapsed)));
        }

        Assert.AreEqual(10, SingleTrack().hitCount);
    }

    [Test]
    public void ImplausibleJumpStartsNewTrack()
    {
        RunCycle(("car", new Vector3(0f, 0f, 20f)));
        RunCycle(("car", new Vector3(0f, 0f, 10f)));

        Assert.AreEqual(2, tracker.GetAllTracks().Count);
    }

    [Test]
    public void EstimatedSpeedIsCapped()
    {
        RunCycle(("car", new Vector3(0f, 0f, 20f)));
        RunCycle(("car", new Vector3(0f, 0f, 14f)));

        Assert.That(SingleTrack().velocity.magnitude, Is.LessThanOrEqualTo(17.01f));
    }

    [Test]
    public void StaleSingleDetectionDoesNotAbsorbLaterVehicle()
    {
        RunCycle(("car", new Vector3(0f, 0f, 10f)));
        for (int i = 0; i < 3; i++) RunCycle();

        RunCycle(("car", new Vector3(0f, 0f, 6f)));

        Assert.AreEqual(2, tracker.GetAllTracks().Count);
    }

    [Test]
    public void FlickeringMovingVehicleIsNotJudgedAsStopped()
    {
        Vector3 start = new Vector3(0f, 0f, 28f);
        Vector3 velocity = Vector3.back * (30f * KmhToMs);

        // 두 주기마다 한 번씩만 잡혀도, 예측이 정확하다는 이유로 정차로 판정되면 안 된다.
        for (int i = 0; i < 6; i++)
        {
            RunCycle(("car", start + velocity * (InferInterval * 2 * i)));
            RunCycle();
        }

        WorldTrack track = SingleTrack();
        Assert.AreEqual(6, track.hitCount);
        Assert.IsFalse(track.BehavesStatic);
    }

    [Test]
    public void SingleVehicleDetectionIsRemovedOverTime()
    {
        RunCycle(("car", new Vector3(0f, 0f, 10f)));

        for (int i = 0; i < 10; i++) RunCycle();

        Assert.AreEqual(1, removed.Count);
        Assert.AreEqual(0, tracker.GetAllTracks().Count);
    }

    [Test]
    public void SameFrameDuplicateDetectionsMerge()
    {
        Vector3 position = new Vector3(0f, 0f, 10f);

        RunCycle(("car", position), ("car", position + Vector3.right * 0.5f));

        Assert.AreEqual(2, SingleTrack().hitCount);
    }

    [Test]
    public void DifferentLabelsDoNotMerge()
    {
        Vector3 position = new Vector3(0f, 0f, 10f);

        RunCycle(("car", position), ("person", position));

        Assert.AreEqual(2, tracker.GetAllTracks().Count);
    }

    [Test]
    public void PersonStillNeedsTwoObservations()
    {
        Vector3 position = new Vector3(0f, 0f, 10f);

        RunCycle(("person", position));
        Assert.AreEqual(WorldTrackState.Tentative, SingleTrack().state);

        RunCycle(("person", position + Vector3.back * 0.4f));
        Assert.AreEqual(WorldTrackState.Confirmed, SingleTrack().state);
    }

    [Test]
    public void PersonGateStaysNarrow()
    {
        RunCycle(("person", new Vector3(0f, 0f, 10f)));
        RunCycle(("person", new Vector3(0f, 0f, 8f)));

        Assert.AreEqual(2, tracker.GetAllTracks().Count);
    }

    [Test]
    public void StaticObstacleIsNotRemovedOverTime()
    {
        Vector3 position = new Vector3(0f, 0f, 3f);
        RunCycle(("bollard", position));
        RunCycle(("bollard", position));

        for (int i = 0; i < 20; i++) RunCycle();

        Assert.AreEqual(0, removed.Count);
        Assert.AreEqual(WorldTrackState.Confirmed, SingleTrack().state);
    }

    [Test]
    public void StaticObstacleFirstObservationErrorIsCorrected()
    {
        Vector3 actual = new Vector3(0f, 0f, 3f);

        RunCycle(("bollard", actual + Vector3.right * 1.2f));
        for (int i = 0; i < 3; i++) RunCycle(("bollard", actual));

        Assert.That(Vector3.Distance(actual, SingleTrack().position), Is.LessThan(0.01f));
    }

    [Test]
    public void ConfirmedStaticObstacleKeepsPosition()
    {
        Vector3 actual = new Vector3(0f, 0f, 3f);
        for (int i = 0; i < 4; i++) RunCycle(("bollard", actual));
        SingleTrack().positionConfirmed = true;

        for (int i = 0; i < 3; i++) RunCycle(("bollard", actual + Vector3.right * 1f));

        Assert.That(Vector3.Distance(actual, SingleTrack().position), Is.LessThan(0.01f));
    }

    [Test]
    public void UnconfirmedTrackIsRemovedAndDoesNotConfirmLaterObservation()
    {
        RunCycle(("person", new Vector3(0f, 0f, 10f)));
        for (int i = 0; i < 10; i++) RunCycle();

        Assert.AreEqual(1, removed.Count);
        Assert.AreEqual(0, tracker.GetAllTracks().Count);

        RunCycle(("person", new Vector3(0f, 0f, 10.3f)));
        Assert.AreEqual(WorldTrackState.Tentative, SingleTrack().state);
    }

    [TestCase(0.1f, 1f)]
    [TestCase(2f, 4f)]
    [TestCase(10f, 6f)]
    public void DetectionIntervalScaleIsLimited(float interval, float expected)
    {
        tracker.SetDetectionInterval(interval);

        Assert.AreEqual(expected, tracker.IntervalScale, 0.0001f);
    }

    // #112: 폰처럼 탐지가 2초에 한 번이어도(B-9) 걷는 사람과 차를 같은 트랙으로 이어야 한다.
    private const float PhoneInterval = 2f;
    private const float WalkingSpeed = 1.4f;

    [Test]
    public void SlowDetectionWalkingPersonKeepsOneTrackWithRealSpeed()
    {
        UseSlowDetection();
        Vector3 velocity = Vector3.back * WalkingSpeed;
        for (int i = 0; i < 5; i++) RunCycle(("person", new Vector3(0f, 0f, 9f) + velocity * (PhoneInterval * i)));

        WorldTrack track = SingleTrack();
        Assert.AreEqual(5, track.hitCount);
        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
        AssertVelocityClose(velocity, track.velocity);
    }

    [Test]
    public void SlowDetectionApproachingPersonHasHistoryAfterSecondObservation()
    {
        UseSlowDetection();
        RunCycle(("person", new Vector3(0f, 0f, 9f)));
        RunCycle(("person", new Vector3(0f, 0f, 9f - WalkingSpeed * PhoneInterval)));

        WorldTrack track = SingleTrack();
        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
        Assert.AreEqual(2, track.positionHistory.Count);
        Assert.That(track.positionHistory[1].magnitude, Is.LessThan(track.positionHistory[0].magnitude - 0.2f));
    }

    [Test]
    public void SlowDetectionPeopleWalkingSideBySideStaySeparate()
    {
        UseSlowDetection();
        Vector3 step = Vector3.back * (WalkingSpeed * PhoneInterval);
        Vector3 left = new Vector3(-0.75f, 0f, 9f);
        Vector3 right = new Vector3(0.75f, 0f, 9f);
        for (int i = 0; i < 4; i++) RunCycle(("person", left + step * i), ("person", right + step * i));

        List<WorldTrack> tracks = tracker.GetAllTracks();
        Assert.AreEqual(2, tracks.Count);
        Assert.AreEqual(4, tracks[0].hitCount);
        Assert.AreEqual(4, tracks[1].hitCount);
    }

    [TestCase(30f, 4)]
    [TestCase(50f, 3)]
    public void SlowDetectionCrossingVehicleKeepsOneTrack(float kmh, int observations)
    {
        UseSlowDetection();
        Vector3 velocity = Vector3.right * (kmh * KmhToMs);
        for (int i = 0; i < observations; i++) RunCycle(("car", new Vector3(-28f, 0f, 5f) + velocity * (PhoneInterval * i)));

        WorldTrack track = SingleTrack();
        Assert.AreEqual(observations, track.hitCount);
        AssertVelocityClose(velocity, track.velocity);
    }

    [Test]
    public void SlowDetectionVehicleSurvivesTwoMissedDetections()
    {
        UseSlowDetection();
        Vector3 start = new Vector3(-20f, 0f, 5f);
        Vector3 velocity = Vector3.right * (15f * KmhToMs);
        RunCycle(("bicycle", start));
        RunCycle(("bicycle", start + velocity * PhoneInterval));
        RunCycle();
        RunCycle();
        RunCycle(("bicycle", start + velocity * (PhoneInterval * 4)));

        WorldTrack track = SingleTrack();
        Assert.AreEqual(3, track.hitCount);
        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
    }

    // #113 리뷰: 서 있던 사람이 떠나면, 그 자리의 트랙은 놓친 탐지 몇 번 뒤에 지워져야 한다(예전 방식은 32초).
    // 잠깐 가려진 정도로는 지워지면 안 된다.
    [Test]
    public void SlowDetectionStoppedPersonWhoLeftIsRemovedAfterFewMissedDetections()
    {
        UseSlowDetection();
        Vector3 spot = new Vector3(0f, 0f, 4f);
        for (int i = 0; i < 4; i++) RunCycle(("person", spot));
        Assert.IsTrue(SingleTrack().BehavesStatic);

        for (int i = 0; i < 3; i++) RunCycle();
        Assert.AreEqual(1, tracker.GetAllTracks().Count, "탐지 세 번(6초) 가려진 정도로는 남아 있어야 한다.");

        for (int i = 0; i < 5; i++) RunCycle();
        Assert.AreEqual(0, tracker.GetAllTracks().Count, "16초 안에 지워져야 한다.");
    }

    [Test]
    public void StillTimeoutFollowsMissedDetections()
    {
        Assert.AreEqual(3f, tracker.StillLostTimeoutSeconds, 0.0001f);

        tracker.SetDetectionInterval(PhoneInterval);

        Assert.AreEqual(6f, tracker.StillLostTimeoutSeconds, 0.0001f);
    }

    // #139: custom을 번갈아 돌리면 볼라드·계단은 custom 결과를 3번 놓칠 때까지 기다린다. 탐지 간격 기준보다 짧아지지 않는다.
    [Test]
    public void CustomTimeoutFollowsCustomInterval()
    {
        tracker.SetDetectionInterval(1.2f);
        Assert.AreEqual(3.6f, tracker.CustomStillLostTimeoutSeconds, 0.0001f, "custom 간격을 모르면 탐지 간격 기준과 같다.");

        tracker.SetCustomDetectionInterval(2.4f);
        Assert.AreEqual(3.6f, tracker.StillLostTimeoutSeconds, 0.0001f, "stock 라벨 기준은 그대로다.");
        Assert.AreEqual(7.2f, tracker.CustomStillLostTimeoutSeconds, 0.0001f);

        tracker.SetCustomDetectionInterval(0.6f);
        Assert.AreEqual(3.6f, tracker.CustomStillLostTimeoutSeconds, 0.0001f, "탐지 간격 기준보다 짧아지지 않는다.");
    }

    // #113 리뷰: 탐지가 빠르면 사람의 첫 위치를 이력에 넣지 않는다. 두 번째 관측의 위치 흔들림만으로 긴박이 되지 않게 한다.
    [Test]
    public void PersonAtNormalSpeedDoesNotKeepFirstPosition()
    {
        RunCycle(("person", new Vector3(0f, 0f, 9f)));
        RunCycle(("person", new Vector3(0f, 0f, 8.6f)));

        Assert.AreEqual(1, SingleTrack().positionHistory.Count);
    }

    // #121: 폰에서 3.5m 앞에 서 있는 사람의 위치가 탐지마다 약 0.7m 범위로 흔들렸다. 그래도 멈춘 것으로 봐야 한다.
    [Test]
    public void StandingPersonWithJitterIsJudgedStill()
    {
        for (int i = 0; i < 8; i++) RunCycle(("person", new Vector3(0f, 0f, 3.5f + (i % 2 == 0 ? -0.35f : 0.35f))));

        Assert.IsTrue(SingleTrack().BehavesStatic);
    }

    [Test]
    public void SlowDetectionStandingPersonWithJitterIsJudgedStill()
    {
        UseSlowDetection();
        for (int i = 0; i < 4; i++) RunCycle(("person", new Vector3(0f, 0f, 3.5f + (i % 2 == 0 ? 0f : 0.3f) - (i == 2 ? 0.3f : 0f))));

        Assert.IsTrue(SingleTrack().BehavesStatic);
    }

    // 흔들림을 견디게 하면서 걷는 사람까지 멈춘 것으로 보면 안 된다. 탐지가 빠를 때가 더 어렵다.
    [TestCase(1.2f)]
    [TestCase(1.4f)]
    public void WalkingPersonIsNotJudgedStill(float speed)
    {
        for (int i = 0; i < 12; i++)
        {
            RunCycle(("person", new Vector3(0f, 0f, 9f - speed * InferInterval * i)));
            Assert.IsFalse(SingleTrack().BehavesStatic, $"{i}번째 관측에서 멈춘 것으로 봤다.");
        }
    }

    [Test]
    public void StandingPersonWhoStartsWalkingKeepsOneTrack()
    {
        Vector3 spot = new Vector3(0f, 0f, 4f);
        for (int i = 0; i < 8; i++) RunCycle(("person", spot));
        Assert.IsTrue(SingleTrack().BehavesStatic);

        for (int i = 1; i <= 8; i++) RunCycle(("person", spot + Vector3.forward * (WalkingSpeed * InferInterval * i)));

        WorldTrack track = SingleTrack();
        Assert.AreEqual(16, track.hitCount);
        Assert.IsFalse(track.BehavesStatic);
    }

    // #143: 11/10 실외에서 걷는 사람의 트랙이 1~2m 뒤처졌다. 다음 관측까지 위치가 멈춰 있었고, 탐지 지연을 보정하지 않았다.
    // 탐지 간격 0.5초, 캡처부터 결과까지 0.4초(Flip5 실외)로 흉내 낸다.
    private const float LatencyInterval = 0.5f;
    private const float Latency = 0.4f;

    [Test]
    public void WalkingPersonPositionKeepsUpDespiteDetectionLatency()
    {
        float t0 = now;
        Vector3 start = new Vector3(0f, 0f, 4f);
        Vector3 velocity = Vector3.forward * WalkingSpeed;
        float worst = 0f;
        RunWithLatency("person", t => start + velocity * (t - t0), 12, t => Vector3.zero, (cycle, t) =>
        {
            if (cycle < 8) return; // 속도를 알아 가는 처음 몇 번은 뺀다
            worst = Mathf.Max(worst, Vector3.Distance(SingleTrack().position, start + velocity * (t - t0)));
        });

        Assert.That(worst, Is.LessThan(0.3f), "걷는 사람의 트랙이 지금 위치보다 뒤처졌다.");
        Assert.AreEqual(12, SingleTrack().hitCount);
    }

    // 11/10 실외: 걸으면서 주차된 차 옆을 지나가면 보이는 차 바닥 지점이 사용자를 따라 미끄러져 차가 걷는 속도로 움직이는 것처럼 보였다.
    // 그 속도로 예측하면 트랙이 차보다 앞으로 나가 사용자 쪽으로 끌려왔다. 보이는 중인 차는 예측하지 않으므로
    // 차 몸체(옆 1.8m, 앞 4~8.5m) 근처에 있어야 한다. 다가오는 차의 지연 보정은 주차된 차와 가르는 기준을 정한 뒤에 넣는다.
    [Test]
    public void WalkingPastParkedCarDoesNotPullTrackAhead()
    {
        float t0 = now;
        System.Func<float, Vector3> userAt = t => Vector3.forward * (WalkingSpeed * (t - t0));
        float worst = 0f;
        RunWithLatency("car", t => new Vector3(1.8f, 0f, Mathf.Clamp(userAt(t).z + 1f, 4f, 8.5f)), 14, userAt, (cycle, t) =>
        {
            foreach (WorldTrack track in tracker.GetAllTracks())
            {
                Vector3 p = track.position;
                worst = Mathf.Max(worst, Vector2.Distance(new Vector2(p.x, p.z), new Vector2(1.8f, Mathf.Clamp(p.z, 4f, 8.5f))));
            }
        });

        Assert.That(worst, Is.LessThan(0.5f), "주차된 차의 트랙이 차 몸체를 벗어났다.");
    }

    // 11/10 실외 car#61: 주차된 차의 두 번째 관측이 2m 튀어서, 그 속도(4m/s)로 예측한 트랙이 관측보다 3.7m 사용자 쪽으로 왔다.
    // 보이는 중인 차는 그 속도로 예측하지 않는다.
    [Test]
    public void ParkedCarJumpOnSecondObservationIsNotPredicted()
    {
        float t0 = now;
        Vector3 rear = new Vector3(1.8f, 0f, 6f);
        Vector3 front = new Vector3(1.8f, 0f, 8f);
        float worst = 0f;
        RunWithLatency("car", t => Mathf.RoundToInt((t - t0) / LatencyInterval) % 2 == 0 ? rear : front, 4, t => Vector3.zero, (cycle, t) =>
        {
            // 튄 관측이 다른 차로 갈라질 수 있어서 보이는 트랙을 모두 본다.
            // 놓친(Lost) 트랙은 #112부터 마지막 속도로 예측해 옮겨서 여기서는 빼고, 따로 다룬다(#143).
            foreach (WorldTrack track in tracker.GetAllTracks())
            {
                if (track.state == WorldTrackState.Lost) continue;
                worst = Mathf.Max(worst, Mathf.Max(track.position.z - front.z, rear.z - track.position.z));
            }
        });

        Assert.That(worst, Is.LessThan(0.5f), "두 번 본 차가 튄 관측의 속도로 예측됐다.");
    }

    // #121 회귀: 지연을 보정해도, 흔들리는 서 있는 사람은 제자리 근처에 있고 멈춘 것으로 봐야 한다.
    [Test]
    public void StandingPersonWithJitterStaysInPlaceDespiteDetectionLatency()
    {
        float t0 = now;
        Vector3 spot = new Vector3(0f, 0f, 3.5f);
        float worst = 0f;
        RunWithLatency("person", t => spot + Vector3.forward * (Mathf.RoundToInt((t - t0) / LatencyInterval) % 2 == 0 ? -0.35f : 0.35f), 10, t => Vector3.zero,
            (cycle, t) =>
            {
                if (tracker.GetAllTracks().Count == 0) return; // 첫 결과가 오기 전
                worst = Mathf.Max(worst, Vector3.Distance(SingleTrack().position, spot));
            });

        Assert.IsTrue(SingleTrack().BehavesStatic);
        Assert.That(worst, Is.LessThan(0.6f), "서 있는 사람의 트랙이 흔들림보다 크게 움직였다.");
    }

    // 11/10 실외 person#208: 같은 방향으로 약 3m 앞서 걷던 사람이 30초 동안 0~1m로 계산돼 "바로 앞" 위험이 났다.
    [Test]
    public void PersonWalkingAheadOfUserStaysAheadAndIsNotImminent()
    {
        var playerObject = new GameObject("#143 Player");
        try
        {
            Transform player = playerObject.transform;
            float t0 = now;
            Vector3 velocity = Vector3.forward * WalkingSpeed;
            System.Func<float, Vector3> playerAt = t => velocity * (t - t0);
            float nearest = float.MaxValue;
            bool imminent = false;
            RunWithLatency("person", t => new Vector3(0f, 0f, 3f) + velocity * (t - t0), 16, playerAt, (cycle, t) =>
            {
                player.position = playerAt(t);
                if (cycle < 6) return;
                WorldTrack track = SingleTrack();
                nearest = Mathf.Min(nearest, Vector3.Distance(track.position, player.position));
                imminent |= HazardEvaluator.Evaluate(track, player, 15f, 2f, 5f) == HazardDecision.Imminent;
            });

            Assert.That(nearest, Is.GreaterThan(2.5f), "3m 앞서 걷는 사람이 가깝게 계산됐다.");
            Assert.IsFalse(imminent, "같은 방향으로 앞서 걷는 사람은 다가오지 않는다.");
        }
        finally
        {
            Object.DestroyImmediate(playerObject);
        }
    }

    // #143 리뷰: 보이는 중인 사람도 매 프레임 속도로 옮기므로, 바닥 지점이 튄 순간 속도가 그대로 쓰이면 안 된다.
    // 탐지 간격이 짧으면(0.1초) 1m만 튀어도 10m/s가 된다. 저장하는 속도부터 사람의 최고 속도로 자른다.
    [Test]
    public void PersonVelocityIsCappedWhenObservationJumps()
    {
        cycleTime = 0.1f;
        RunCycle(("person", new Vector3(0f, 0f, 4f)));
        RunCycle(("person", new Vector3(0f, 0f, 5f)));

        WorldTrack track = SingleTrack();
        Assert.AreEqual(2, track.hitCount);
        Assert.That(track.velocity.magnitude, Is.LessThanOrEqualTo(2.5f + 0.0001f), "튄 관측의 순간 속도가 그대로 저장됐다.");
    }

    // 주기 시작에 캡처하고 Latency 뒤에 결과를 반영한다. 매 프레임 움직이는 트랙을 예측 이동하고, 주기 시작마다 정리한다.
    // onFrame은 매 프레임 (주기 번호, 지금 시각)으로 불린다.
    private void RunWithLatency(string label, System.Func<float, Vector3> truePosition, int cycles,
        System.Func<float, Vector3> playerPosition, System.Action<int, float> onFrame)
    {
        const int frames = 10;
        float frameTime = LatencyInterval / frames;
        int arrivalFrame = Mathf.RoundToInt(Latency / frameTime);
        bool isStatic = ObstaclePlacer.IsStaticClass(label);
        for (int cycle = 0; cycle < cycles; cycle++)
        {
            tracker.UpdateStatesAndRemove(RemovalDistance, playerPosition(now), removed.Add);
            float capturedAt = now;
            Vector3 observed = truePosition(capturedAt);
            for (int frame = 1; frame <= frames; frame++)
            {
                now += frameTime;
                tracker.ExtrapolateMovingTracks(frameTime);
                if (frame == arrivalFrame) tracker.Update(label, observed, isStatic, playerPosition(now), now - capturedAt);
                onFrame(cycle, now);
            }
        }
    }

    private void UseSlowDetection()
    {
        cycleTime = PhoneInterval;
        tracker.SetDetectionInterval(PhoneInterval);
    }

    private void DriveAndObserve(string label, Vector3 start, Vector3 velocity, int observations)
    {
        for (int i = 0; i < observations; i++)
        {
            RunCycle((label, start + velocity * (InferInterval * i)));
        }
    }

    // 추론 한 주기: 프레임 시간을 진행한 뒤 관측을 반영하고 오래된 트랙을 정리한다.
    private void RunCycle(params (string label, Vector3 position)[] observations)
    {
        float frameTime = cycleTime / FramesPerCycle;
        for (int i = 0; i < FramesPerCycle; i++)
        {
            now += frameTime;
            tracker.ExtrapolateMovingTracks(frameTime);
        }

        foreach (var observation in observations)
        {
            bool isStatic = ObstaclePlacer.IsStaticClass(observation.label);
            tracker.Update(observation.label, observation.position, isStatic, Vector3.zero);
        }

        tracker.UpdateStatesAndRemove(RemovalDistance, Vector3.zero, removed.Add);
    }

    // #145: 한 번 본 주차 차 트랙에 옆 차 관측이 붙어 "움직인" 뒤, 떠났다는 자리에서 차가 다시 탐지되면 그 움직임은 믿지 않는다.
    [Test]
    public void ParkedSpotSeenAgainContradictsMotion()
    {
        Vector3 first = new Vector3(1.8f, 0f, 12.5f);
        Vector3 neighbor = new Vector3(1.8f, 0f, 10f);
        RunCycle(("car", first));
        RunCycle(("car", neighbor));
        WorldTrack hopped = SingleTrack();
        Assert.IsFalse(hopped.motionContradicted);

        RunCycle(("car", first));
        Assert.IsTrue(hopped.motionContradicted, "떠난 자리에서 차가 보이면 일단 의심한다.");
        Assert.IsFalse(hopped.contradictionConfirmed, "한 번은 지나가는 차일 수 있다.");

        RunCycle(("car", first));

        Assert.IsTrue(hopped.motionContradicted, "떠난 자리에 차가 그대로 있다.");
        Assert.IsTrue(hopped.contradictionConfirmed);
        Assert.AreEqual(2, tracker.GetAllTracks().Count);
    }

    // #158 리뷰 1: 같은 차선으로 뒤따라오는 차의 관측이 앞차가 지나간 자리에 찍혀도, 앞차는 계속 다가오는 차여야 한다.
    [TestCase(5f)]
    [TestCase(8f)]
    public void FollowingCarDoesNotHideLeadingCar(float gap)
    {
        var playerObject = new GameObject("#158 Player");
        try
        {
            Vector3 lead = new Vector3(0.3f, 0f, 20f);
            Vector3 step = Vector3.back * (5f * InferInterval);
            for (int i = 0; i < 8; i++)
            {
                RunCycle(("car", lead + step * i), ("car", lead + Vector3.forward * gap + step * i));
            }

            WorldTrack leading = null;
            foreach (WorldTrack t in tracker.GetAllTracks())
            {
                if (leading == null || t.position.z < leading.position.z) leading = t;
            }
            Assert.AreEqual(2, tracker.GetAllTracks().Count);
            Assert.IsFalse(leading.motionContradicted);
            Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.Evaluate(leading, playerObject.transform, 15f, 2f, 5f));
        }
        finally
        {
            Object.DestroyImmediate(playerObject);
        }
    }

    // #158 리뷰 2: 사용자 바로 앞 주차 차가 사용자 쪽으로 출발하면 처음 3m 안에서도 위험이다.
    [TestCase(1f)]
    [TestCase(2f)]
    public void ParkedCarPullingOutRightAheadIsImminent(float speed)
    {
        var playerObject = new GameObject("#158 Player");
        try
        {
            Vector3 spot = new Vector3(0.5f, 0f, 3.5f);
            for (int i = 0; i < 5; i++) RunCycle(("car", spot));
            WorldTrack track = SingleTrack();
            Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.Evaluate(track, playerObject.transform, 15f, 2f, 5f));

            for (int i = 1; i <= 4; i++)
            {
                RunCycle(("car", spot + Vector3.back * (speed * InferInterval * i)));
                Assert.AreSame(track, SingleTrack());
                Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.Evaluate(track, playerObject.transform, 15f, 2f, 5f), $"{i}번째 관측");
            }
        }
        finally
        {
            Object.DestroyImmediate(playerObject);
        }
    }

    // #145, 11/13 실외 car#277: 주차 차 옆을 지나가면 보이는 바닥 지점이 사용자 쪽으로 미끄러져 멈춤이 풀렸다.
    // 그 속도(약 2.7m/s)로 다가오는 차가 되고, 놓친 뒤에는 예측 위치로 1.6m 앞 "위험"이 났다.
    [Test]
    public void ParkedCarSlidingWhileWalkingPastIsNotApproachingOrPredicted()
    {
        var playerObject = new GameObject("#145 Player");
        try
        {
            // 5m 밖이라 "가까운 차" 규칙이 아니라 다가옴 판정만 본다. 5m 안이면 서 있을 때처럼 위험이다.
            Vector3 spot = new Vector3(1.8f, 0f, 9f);
            for (int i = 0; i < 5; i++) RunCycle(("car", spot));
            WorldTrack track = SingleTrack();
            Assert.IsTrue(track.BehavesStatic);

            for (int i = 1; i <= 3; i++) RunCycle(("car", spot + Vector3.back * (0.8f * i)));
            Assert.AreSame(track, SingleTrack());
            Assert.IsFalse(track.BehavesStatic, "미끄러진 바닥 지점 때문에 멈춤은 풀린다.");
            Assert.IsTrue(WorldTracker.IsNearParkedSpot(track));
            Assert.AreNotEqual(HazardDecision.Imminent,
                HazardEvaluator.Evaluate(track, playerObject.transform, 15f, 2f, 5f), "주차 자리 근처에서는 다가오는 차가 아니다.");

            float lastZ = track.position.z;
            for (int i = 0; i < 3; i++) RunCycle();
            Assert.AreEqual(WorldTrackState.Lost, track.state);
            Assert.AreEqual(lastZ, track.position.z, 0.01f, "놓친 뒤에도 예측해서 옮기지 않는다.");
        }
        finally
        {
            Object.DestroyImmediate(playerObject);
        }
    }

    // 주차 자리에서 출발해 다가오는 차는 3m를 벗어나면 다시 다가오는 차로 본다.
    [Test]
    public void CarLeavingParkedSpotIsApproachingAfterThreeMeters()
    {
        var playerObject = new GameObject("#145 Player");
        try
        {
            Vector3 spot = new Vector3(0f, 0f, 10f);
            for (int i = 0; i < 5; i++) RunCycle(("car", spot));

            WorldTrack track = SingleTrack();
            for (int i = 1; i <= 2; i++) RunCycle(("car", spot + Vector3.back * (1f * i)));
            Assert.IsTrue(WorldTracker.IsNearParkedSpot(track));

            for (int i = 3; i <= 4; i++) RunCycle(("car", spot + Vector3.back * (1f * i)));
            Assert.AreSame(track, SingleTrack());
            Assert.IsFalse(WorldTracker.IsNearParkedSpot(track));
            Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.Evaluate(track, playerObject.transform, 15f, 2f, 5f));
        }
        finally
        {
            Object.DestroyImmediate(playerObject);
        }
    }

    // #169: 혼자 빠르게 다가오는 차는 관측 2번에 위험이다. 11/20부터 7m/s(HazardEvaluator.MaxCarApproachSpeed)까지만이라 6.5m/s로 본다.
    [Test]
    public void LoneFastCarIsImminentOnSecondSighting()
    {
        var playerObject = new GameObject("#169 Player");
        try
        {
            RunCycle(("car", new Vector3(0.3f, 0f, 12f)));
            RunCycle(("car", new Vector3(0.3f, 0f, 10.05f))); // 6.5m/s
            WorldTrack track = SingleTrack();
            Assert.IsFalse(track.startedNearOtherVehicle);
            Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.Evaluate(track, playerObject.transform, 15f, 2f, 5f));
        }
        finally
        {
            Object.DestroyImmediate(playerObject);
        }
    }

    // #170 리뷰: 혼자 선 차가 두 관측에서 위치 흔들림(15m에서 0.8m)만큼 반대로 튀면 0.3초 사이 5.3m/s로 보인다.
    // 이동이 흔들림의 2배보다 크지 않으면 관측 2번 예외를 쓰지 않는다.
    [Test]
    public void LoneParkedCarJitterIsNotImminentOnSecondSighting()
    {
        var playerObject = new GameObject("#170 Player");
        try
        {
            RunCycle(("car", new Vector3(0.3f, 0f, 15.78f)));
            RunCycle(("car", new Vector3(0.3f, 0f, 14.22f)));
            WorldTrack track = SingleTrack();
            Assert.IsFalse(track.startedNearOtherVehicle);
            Assert.That(track.lastRawVelocity.magnitude, Is.GreaterThan(HazardEvaluator.FastVehicleTwoHitSpeed), "속도만 보면 빠른 차처럼 보인다.");
            Assert.AreNotEqual(HazardDecision.Imminent, HazardEvaluator.Evaluate(track, playerObject.transform, 15f, 2f, 5f));
        }
        finally
        {
            Object.DestroyImmediate(playerObject);
        }
    }

    // 주변에 다른 차가 있으면 옆 차로 옮겨 붙었을 수 있어서 관측 3번(방향 일관)까지 기다린다.
    [Test]
    public void FastCarNextToAnotherCarWaitsForThirdSighting()
    {
        var playerObject = new GameObject("#169 Player");
        try
        {
            Vector3 parked = new Vector3(2f, 0f, 10f);
            for (int i = 0; i < 3; i++) RunCycle(("car", parked));

            RunCycle(("car", parked), ("car", new Vector3(0.3f, 0f, 12f)));
            RunCycle(("car", parked), ("car", new Vector3(0.3f, 0f, 10.05f))); // 6.5m/s
            WorldTrack moving = null;
            foreach (WorldTrack t in tracker.GetAllTracks()) if (Mathf.Abs(t.lastMeasuredPosition.x - 0.3f) < 0.01f) moving = t;
            Assert.IsNotNull(moving);
            Assert.IsTrue(moving.startedNearOtherVehicle);
            Assert.AreNotEqual(HazardDecision.Imminent, HazardEvaluator.Evaluate(moving, playerObject.transform, 15f, 2f, 5f), "관측 2번으로는 아직 아니다.");

            RunCycle(("car", parked), ("car", new Vector3(0.3f, 0f, 8.1f)));
            Assert.AreEqual(HazardDecision.Imminent, HazardEvaluator.Evaluate(moving, playerObject.transform, 15f, 2f, 5f), "관측 3번째에 위험이다.");
        }
        finally
        {
            Object.DestroyImmediate(playerObject);
        }
    }

    // 계속 달리는 차는 지나온 자리에서 다시 탐지될 일이 없다.
    [Test]
    public void DrivingCarMotionIsNotContradicted()
    {
        DriveAndObserve("car", new Vector3(0f, 0f, 25f), Vector3.back * 8f, 5);

        WorldTrack track = SingleTrack();
        Assert.IsFalse(track.motionContradicted);
        Assert.AreEqual(4, track.rawVelocityCount);
    }

    // #240(11/21 필로티 주차장): 가까운 차 관측이 잇는 범위(1.2m) 밖으로 튀어도, 3m 안에 같은 라벨 차 트랙이 있으면 새 트랙을 만들지 않고 유지한다.
    // 속도·관측 기록은 그대로 두고 위치만 반 옮긴다. 기본은 꺼져 있고 걷기에서 b_car_keep 스위치로 켠다.
    [Test]
    public void CloseCarJumpKeepsTrackWithoutNewVelocity()
    {
        bool keep = WorldTracker.KeepCloseCars;
        WorldTracker.KeepCloseCars = true;
        WorldTrack parked = ObserveCarTimes(new Vector3(0f, 0f, 3f), 4, 3f);
        Vector3 before = parked.position;
        Vector3 velocity = parked.velocity;
        int measured = parked.measuredHistory.Count;

        now += InferInterval;
        Vector3 jump = new Vector3(2.0f, 0f, 3.5f);
        var (track, isNew) = tracker.Update(DetectionLabels.Car, jump, false, Vector3.zero, 0f, default, 3.2f);
        WorldTracker.KeepCloseCars = keep;

        Assert.IsFalse(isNew);
        Assert.AreSame(parked, track);
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
        Assert.That(Vector3.Distance(Vector3.Lerp(before, jump, 0.5f), parked.position), Is.LessThan(0.001f), "위치만 반 옮긴다");
        Assert.AreEqual(velocity, parked.velocity, "속도는 그대로");
        Assert.AreEqual(measured, parked.measuredHistory.Count, "관측 기록에 넣지 않는다");
        Assert.AreEqual(now, parked.lastUpdateTime, 0.0001f, "아직 보이는 것으로 유지한다");
    }

    // 멀거나(6m 넘게), 3m 넘게 떨어졌거나, 차가 아니거나, 스위치로 끄면 예전처럼 새 트랙이다.
    [TestCase("car", 3.0f, 3.5f, 8f, true)]
    [TestCase("car", 3.5f, 3.0f, 3.2f, true)]
    [TestCase("person", 2.5f, 3.0f, 3.2f, true)]
    [TestCase("car", 2.0f, 3.5f, 3.2f, false)]
    public void CloseCarKeepOnlyForNearCarJumps(string label, float jumpX, float jumpZ, float range, bool keepOn)
    {
        bool keep = WorldTracker.KeepCloseCars;
        WorldTracker.KeepCloseCars = keepOn;
        ObserveTimes(label, new Vector3(0f, 0f, 3f), 4, 3f);

        now += InferInterval;
        var (_, isNew) = tracker.Update(label, new Vector3(jumpX, 0f, jumpZ), false, Vector3.zero, 0f, default, range);
        WorldTracker.KeepCloseCars = keep;

        if (label == DetectionLabels.Car && keepOn && range < WorldTracker.CloseCarRange && jumpX < WorldTracker.CloseCarKeepRadius)
            Assert.IsFalse(isNew);
        else
            Assert.IsTrue(isNew);
    }

    private WorldTrack ObserveCarTimes(Vector3 position, int times, float range) => ObserveTimes(DetectionLabels.Car, position, times, range);

    private WorldTrack ObserveTimes(string label, Vector3 position, int times, float range)
    {
        WorldTrack track = null;
        for (int i = 0; i < times; i++)
        {
            now += InferInterval;
            track = tracker.Update(label, position, false, Vector3.zero, 0f, default, range).track;
        }
        return track;
    }

    private WorldTrack SingleTrack()
    {
        List<WorldTrack> tracks = tracker.GetAllTracks();
        Assert.AreEqual(1, tracks.Count, "차량 하나가 트랙 하나로 이어져야 한다.");
        return tracks[0];
    }

    private static void AssertVelocityClose(Vector3 expected, Vector3 actual)
    {
        Assert.That(Vector3.Distance(expected, actual), Is.LessThan(expected.magnitude * 0.2f),
            $"expected {expected}, actual {actual}");
    }
}
