using NUnit.Framework;
using UnityEngine;

// 11/24: 걷는 동안 1초마다 GPS로 기준점 오차를 고치는 GpsFollow와, 옮긴 만큼 트랙·걷는 방향을 같이 옮기는 Shift.
public class GpsFollowTests
{
    private const float FrameTime = 1f / 30f;

    // 서 있는 사용자(AR 위치 0)에게 시작 기준점이 trueOffset만큼 틀린 GPS를 1초마다 seconds초 동안 준다.
    // noise가 있으면 GPS마다 그 크기로 방향을 바꿔 가며 흔든다. 끝난 뒤 보정량을 돌려준다.
    private static Vector2 Run(GpsFollow follow, Vector2 trueOffset, float seconds, float accuracy = 3f, float noise = 0f)
    {
        double now = 1000.0;
        int reading = 0;
        float nextReading = 0f;
        for (float t = 0f; t < seconds; t += FrameTime)
        {
            now += FrameTime;
            follow.RecordPosition(now, Vector2.zero);
            if (t >= nextReading)
            {
                nextReading += 1f;
                Vector2 jitter = noise > 0f ? (Vector2)(Quaternion.Euler(0f, 0f, reading * 137f) * Vector2.right) * noise : Vector2.zero;
                follow.AddReading(now, now, trueOffset + jitter, accuracy, out _);
                reading++;
            }
            follow.Step(FrameTime);
        }
        return follow.Offset;
    }

    [Test]
    public void SteadyOffset_IsFollowedWithinHalfMinute()
    {
        var follow = new GpsFollow();
        Vector2 offset = Run(follow, new Vector2(4f, -2f), 30f);
        Assert.That(Vector2.Distance(offset, new Vector2(4f, -2f)), Is.LessThan(GpsFollow.DeadbandMeters + 0.1f),
            "시작 기준점이 4.5m 틀리면 30초 안에 1m 안으로 따라간다.");
    }

    [Test]
    public void Correction_NeverMovesFasterThanMaxRate()
    {
        var follow = new GpsFollow();
        double now = 1000.0;
        follow.RecordPosition(now, Vector2.zero);
        follow.AddReading(now, now, new Vector2(20f, 0f), 1f, out _);
        Vector2 moved = follow.Step(1f);
        Assert.That(moved.magnitude, Is.LessThanOrEqualTo(GpsFollow.MaxRate + 1e-4f));
        Assert.That(follow.Target.magnitude, Is.LessThanOrEqualTo(GpsFollow.MaxStepPerReading + 1e-4f), "GPS 하나가 목표를 옮기는 양도 제한한다.");
    }

    [Test]
    public void SmallDifference_IsNotChased()
    {
        var follow = new GpsFollow();
        Vector2 offset = Run(follow, new Vector2(0.6f, 0.3f), 20f);
        Assert.AreEqual(Vector2.zero, offset, "1m 안 차이는 GPS 흔들림으로 보고 고치지 않는다.");
    }

    [Test]
    public void NoisyGps_AroundTruePosition_StaysSmall()
    {
        // 기준점이 맞는데 GPS가 1초마다 4m씩 다른 방향으로 튄다.
        var follow = new GpsFollow();
        Vector2 offset = Run(follow, Vector2.zero, 60f, accuracy: 6f, noise: 4f);
        Assert.That(offset.magnitude, Is.LessThan(1.5f), "튀는 GPS를 그대로 쫓지 않는다.");
    }

    [Test]
    public void FarJump_IsIgnored()
    {
        var follow = new GpsFollow();
        double now = 1000.0;
        follow.RecordPosition(now, Vector2.zero);
        Assert.AreEqual(GpsFollow.Result.TooFar, follow.AddReading(now, now, new Vector2(40f, 0f), 3f, out _));
        Assert.AreEqual(Vector2.zero, follow.Target);
    }

    [Test]
    public void OldOrFutureFix_IsStale()
    {
        var follow = new GpsFollow();
        double now = 1000.0;
        for (int i = 0; i <= 40; i++) follow.RecordPosition(now - 4.0 + i * 0.1, Vector2.zero);
        Assert.AreEqual(GpsFollow.Result.Stale, follow.AddReading(now, now - 3.5, new Vector2(5f, 0f), 3f, out _));
        Assert.AreEqual(GpsFollow.Result.Stale, follow.AddReading(now, now + 2.0, new Vector2(5f, 0f), 3f, out _));
    }

    [Test]
    public void WalkingWithLateGps_ComparesWithPositionAtFixTime()
    {
        // 기준점은 맞고, 동쪽으로 1.4m/s로 걷는다. GPS는 1초 늦게 들어온다(찍힌 시각 = 1초 전 위치).
        // 지금 위치와 비교하면 매번 1.4m 뒤로 끌려가지만, 찍힌 시각의 위치와 비교하면 고칠 것이 없다.
        var follow = new GpsFollow();
        double now = 1000.0;
        float nextReading = 1f;
        for (float t = 0f; t < 30f; t += FrameTime)
        {
            now += FrameTime;
            follow.RecordPosition(now, new Vector2(1.4f * t, 0f));
            if (t >= nextReading)
            {
                nextReading += 1f;
                float fixT = t - 1f;
                follow.AddReading(now, now - 1.0, new Vector2(1.4f * fixT, 0f), 3f, out _);
            }
            follow.Step(FrameTime);
        }
        Assert.That(follow.Offset.magnitude, Is.LessThan(0.2f));
    }

    [Test]
    public void WorldTrackerShift_KeepsRelativePositionsAndVelocity()
    {
        float clock = 0f;
        var tracker = new WorldTracker(() => clock);
        Vector3 player = Vector3.zero;
        for (int i = 0; i < 4; i++)
        {
            clock = i * 0.5f;
            tracker.Update("car", new Vector3(0f, 0f, 10f - i * 1f), false, player);
        }
        WorldTrack car = tracker.GetAllTracks()[0];
        Vector3 before = car.position;
        Vector3 velocity = car.velocity;
        int historyCount = car.positionHistory.Count;
        Vector3 firstHistory = car.positionHistory[0];

        var delta = new Vector3(0.3f, 5f, -0.2f);
        tracker.Shift(delta);

        var flat = new Vector3(0.3f, 0f, -0.2f);
        Assert.That(Vector3.Distance(car.position, before + flat), Is.LessThan(1e-4f), "높이는 옮기지 않는다.");
        Assert.AreEqual(velocity, car.velocity);
        Assert.AreEqual(historyCount, car.positionHistory.Count);
        Assert.That(Vector3.Distance(car.positionHistory[0], firstHistory + flat), Is.LessThan(1e-4f));

        // 옮긴 사용자 기준으로 같은 자리에서 다음 관측이 오면 같은 트랙으로 이어진다.
        clock = 2f;
        var (track, isNew) = tracker.Update("car", new Vector3(0f, 0f, 6f) + flat, false, player + flat);
        Assert.IsFalse(isNew);
        Assert.AreSame(car, track);
    }

    [Test]
    public void WalkingDirectionShift_DoesNotBendDirection()
    {
        var walking = new WalkingDirection();
        float now = 10f;
        Vector3 position = Vector3.zero;
        Vector3 phone = Vector3.forward;
        Vector3 direction = phone;
        for (float t = 0f; t < 2f; t += FrameTime)
        {
            now += FrameTime;
            position += Vector3.forward * (1.4f * FrameTime);
            // 걷는 동안 GPS 보정으로 사용자를 매 프레임 동쪽으로 0.3m/s 옮기고, 기록도 같이 옮긴다.
            Vector3 shift = Vector3.right * (GpsFollow.MaxRate * FrameTime);
            position += shift;
            walking.Shift(shift);
            direction = walking.Update(now, position, phone);
        }
        Assert.IsTrue(walking.FollowsWalking);
        Assert.That(Vector3.Angle(direction, Vector3.forward), Is.LessThan(0.5f), "옮긴 양이 걸음으로 잡히지 않는다.");
    }
}
