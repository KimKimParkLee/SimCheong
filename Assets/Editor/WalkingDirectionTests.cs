using NUnit.Framework;
using UnityEngine;

// 11/20: 위험 판정 복도의 방향(WalkingDirection). 걷고 있으면 걷는 방향, 서 있으면 폰 방향이다.
public class WalkingDirectionTests
{
    private const float FrameTime = 1f / 30f;

    private WalkingDirection walking;
    private float now;
    private Vector3 position;

    [SetUp]
    public void SetUp()
    {
        walking = new WalkingDirection();
        now = 10f;
        position = Vector3.zero;
    }

    // speed m/s로 heading° 방향으로 seconds초 걷고, 마지막 복도 방향을 돌려준다. 폰은 phoneYaw°를 본다.
    private Vector3 Walk(float speed, float heading, float phoneYaw, float seconds)
    {
        Vector3 step = Quaternion.Euler(0f, heading, 0f) * Vector3.forward * (speed * FrameTime);
        Vector3 phone = Quaternion.Euler(0f, phoneYaw, 0f) * Vector3.forward;
        Vector3 result = phone;
        for (float t = 0f; t < seconds; t += FrameTime)
        {
            now += FrameTime;
            position += step;
            result = walking.Update(now, position, phone);
        }
        return result;
    }

    private static float Yaw(Vector3 v) => Vector3.SignedAngle(Vector3.forward, v, Vector3.up);

    [Test]
    public void StandingStillUsesPhoneDirection()
    {
        Vector3 forward = Walk(0f, 0f, 40f, 3f);
        Assert.That(Yaw(forward), Is.EqualTo(40f).Within(0.1f));
        Assert.IsFalse(walking.FollowsWalking);
    }

    // 11/18 밤: 걷는 방향보다 폰이 11~13° 차 쪽으로 돌아 있었다. 복도는 걷는 방향이어야 한다.
    [Test]
    public void WalkingWithPhoneTurnedUsesWalkingDirection()
    {
        Vector3 forward = Walk(1.3f, 0f, 12f, 2f);
        Assert.That(Yaw(forward), Is.EqualTo(0f).Within(0.5f));
        Assert.IsTrue(walking.FollowsWalking);
        Assert.That(walking.PhoneAngle, Is.EqualTo(12f).Within(0.5f));
    }

    [Test]
    public void NeedsHalfAWindowOfWalkingFirst()
    {
        Vector3 forward = Walk(1.3f, 0f, 12f, WalkingDirection.WindowSeconds * 0.4f);
        Assert.That(Yaw(forward), Is.EqualTo(12f).Within(0.1f));
        Assert.IsFalse(walking.FollowsWalking);
    }

    // 걷기 시작은 0.5m/s, 멈춤은 0.3m/s라 그 사이 속도에서는 지금 상태를 유지한다.
    [Test]
    public void SpeedBetweenStopAndStartKeepsCurrentState()
    {
        Walk(0.4f, 0f, 12f, 2f);
        Assert.IsFalse(walking.FollowsWalking, "0.4m/s로 걷기 시작하지는 않는다");

        Walk(1.0f, 0f, 12f, 2f);
        Assert.IsTrue(walking.FollowsWalking);
        Walk(0.4f, 0f, 12f, 2f);
        Assert.IsTrue(walking.FollowsWalking, "걷던 중 0.4m/s로 느려져도 걷는 방향을 유지한다");
        Walk(0.1f, 0f, 12f, 2f);
        Assert.IsFalse(walking.FollowsWalking);
    }

    // 모퉁이·옆을 비출 때: 걷는 방향과 폰 방향이 30° 넘게 다르면 폰 방향을 쓴다.
    [Test]
    public void LargePhoneAngleUsesPhoneDirection()
    {
        Vector3 forward = Walk(1.3f, 0f, 45f, 2f);
        Assert.That(Yaw(forward), Is.EqualTo(45f).Within(0.1f));
        Assert.IsFalse(walking.FollowsWalking);
        Assert.That(walking.PhoneAngle, Is.EqualTo(45f).Within(0.5f));
    }

    // AR 위치가 순간 튀면(초속 3m 넘게) 걸음으로 보지 않고 처음부터 다시 잰다.
    [Test]
    public void PositionJumpRestartsMeasurement()
    {
        Walk(1.3f, 0f, 12f, 2f);
        Assert.IsTrue(walking.FollowsWalking);

        now += FrameTime;
        position += Vector3.right * 5f;
        Vector3 forward = walking.Update(now, position, Quaternion.Euler(0f, 12f, 0f) * Vector3.forward);
        Assert.That(Yaw(forward), Is.EqualTo(12f).Within(0.1f));
        Assert.IsFalse(walking.FollowsWalking);
    }

    // 폰이 바로 아래를 봐서 폰 방향을 모르면 걷는 방향을, 서 있으면 복도 없음(0)을 돌려준다.
    [Test]
    public void PhoneLookingStraightDownUsesWalkingOrNothing()
    {
        Assert.That(walking.Update(now, position, Vector3.down), Is.EqualTo(Vector3.zero));

        Vector3 step = Vector3.forward * (1.3f * FrameTime);
        Vector3 forward = Vector3.zero;
        for (float t = 0f; t < 2f; t += FrameTime)
        {
            now += FrameTime;
            position += step;
            forward = walking.Update(now, position, Vector3.down);
        }
        Assert.That(Yaw(forward), Is.EqualTo(0f).Within(0.5f));
    }
}
