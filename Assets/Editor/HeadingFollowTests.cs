using NUnit.Framework;
using UnityEngine;

// 11/25: 걸은 길의 GPS 방향으로 시작 방향을 고치는 HeadingFollow와, 크게 어긋난 좋은 GPS로 기준점을 옮기는 GpsFollow Snapped.
// 11/24 20분 걷기: 나침반이 약 170° 틀리고 AR 위치가 15초에 67m 튀어 GPS 차이 38~180m, 보정 0번이었다.
public class HeadingFollowTests
{
    private const float Accuracy = 3.8f; // 11/24 걷기 GPS 정확도

    private static Vector2 Turn(Vector2 v, float degrees)
    {
        Vector3 r = Quaternion.Euler(0f, degrees, 0f) * new Vector3(v.x, 0f, v.y);
        return new Vector2(r.x, r.z);
    }

    // 겹치지 않는 작은 흔들림(±amplitude m). 같은 입력이면 같은 값이다.
    private static Vector2 Jitter(int i, float amplitude) =>
        new Vector2(Mathf.Sin(i * 1.7f), Mathf.Cos(i * 2.3f)) * amplitude;

    // 북쪽으로 speed m/s로 걷는 동안 1초마다 GPS(정답 위치 + 흔들림)와 AR(정답을 headingError만큼 돌린 위치)을 넣는다.
    private static (int applies, float lastCorrection) Walk(HeadingFollow follow, float headingError, float seconds,
        float speed = 1.4f, float noise = 0f, System.Func<int, Vector2> arJump = null)
    {
        int applies = 0;
        float last = 0f;
        for (int i = 0; i <= seconds; i++)
        {
            Vector2 truth = new Vector2(0f, speed * i);
            Vector2 gps = truth + Jitter(i, noise);
            Vector2 ar = Turn(truth, -headingError) + (arJump?.Invoke(i) ?? Vector2.zero);
            if (follow.AddFix(1000.0 + i, gps, ar, Accuracy, out float correction) == HeadingFollow.Result.Apply)
            {
                applies++;
                last = correction;
                headingError -= correction; // 고친 만큼 그 뒤 AR이 맞아진다(기준을 다시 잡은 것처럼 점을 새로 모은다)
            }
        }
        return (applies, last);
    }

    [Test]
    public void ReversedHeading_IsCorrectedOnceAfterWalking()
    {
        var follow = new HeadingFollow();
        var (applies, correction) = Walk(follow, 170f, 60f);
        Assert.AreEqual(1, applies, "한 번 고치면 그 뒤로는 맞아서 다시 고치지 않는다.");
        Assert.That(Mathf.Abs(Mathf.DeltaAngle(correction, 170f)), Is.LessThan(3f));
    }

    [Test]
    public void ReversedHeading_WithNoisyGps_IsStillCorrected()
    {
        var follow = new HeadingFollow();
        var (applies, correction) = Walk(follow, 170f, 90f, noise: 2f);
        Assert.GreaterOrEqual(applies, 1);
        Assert.That(Mathf.Abs(Mathf.DeltaAngle(correction, 170f)), Is.LessThan(15f));
    }

    [Test]
    public void TinyHeadingError_IsLeftAlone()
    {
        var follow = new HeadingFollow();
        var (applies, _) = Walk(follow, 5f, 120f, noise: 0.5f);
        Assert.AreEqual(0, applies, "10° 안의 오차는 고치지 않는다.");
    }

    [Test]
    public void ModerateHeadingError_WithSteadyGps_IsCorrected()
    {
        // 11/25: 25° 문턱 하나였을 때는 20° 오차가 그대로 남았다(10m 옆 건물이 3.5m 밀림). 추정이 잘 모이면 고친다.
        var follow = new HeadingFollow();
        var (applies, correction) = Walk(follow, 18f, 60f, noise: 0.3f);
        Assert.AreEqual(1, applies);
        Assert.That(Mathf.Abs(correction - 18f), Is.LessThan(4f));
    }

    [Test]
    public void ScatteredEstimates_AreNotApplied()
    {
        // 추정이 30°, 0°, 15°처럼 흩어지면 평균(15°)이 흩어짐(15°)의 2배보다 작아 고치지 않는다.
        // GPS 점 사이를 15m로 두어 추정 하나가 GPS 한 칸이 되게 한다(추정마다 각도가 정확히 30·0·15°).
        var follow = new HeadingFollow();
        float[] errors = { 30f, 0f, 15f };
        int applies = 0, estimates = 0;
        Vector2 gps = Vector2.zero, ar = Vector2.zero;
        for (int i = 0; i < 30; i++)
        {
            Vector2 move = new Vector2(0f, HeadingFollow.MinGpsBaseline);
            gps += move;
            ar += Turn(move, -errors[i % errors.Length]);
            var result = follow.AddFix(1000.0 + i, gps, ar, Accuracy, out _);
            if (result == HeadingFollow.Result.Apply) applies++;
            if (result == HeadingFollow.Result.Estimated) estimates++;
        }
        Assert.Greater(estimates, 10);
        Assert.AreEqual(0, applies);
    }

    [Test]
    public void CorrectHeading_WithNoisyGps_IsNotChanged()
    {
        var follow = new HeadingFollow();
        var (applies, _) = Walk(follow, 0f, 180f, noise: 2f);
        Assert.AreEqual(0, applies);
    }

    [Test]
    public void StandingStill_WithGpsDrift_NeverEstimates()
    {
        var follow = new HeadingFollow();
        for (int i = 0; i < 120; i++)
        {
            // AR은 제자리, GPS만 ±8m 떠돈다
            var result = follow.AddFix(1000.0 + i, Jitter(i, 8f), Vector2.zero, Accuracy, out _);
            Assert.AreNotEqual(HeadingFollow.Result.Apply, result);
        }
        Assert.AreEqual(0, follow.EstimateCount);
    }

    [Test]
    public void ArJump_SegmentIsRejected_AndHeadingStaysCorrect()
    {
        // 방향은 맞는데 10초째 AR 위치가 서쪽으로 60m 튄다(11/24처럼). 튄 구간은 길이가 안 맞아 버리고, 방향은 고치지 않는다.
        var follow = new HeadingFollow();
        var (applies, _) = Walk(follow, 0f, 90f, arJump: i => i >= 10 ? new Vector2(-60f, 30f) : Vector2.zero);
        Assert.AreEqual(0, applies);
    }

    [Test]
    public void PoorAccuracyGps_IsNotUsed()
    {
        var follow = new HeadingFollow();
        for (int i = 0; i < 60; i++)
        {
            Vector2 truth = new Vector2(0f, 1.4f * i);
            Assert.AreEqual(HeadingFollow.Result.Waiting, follow.AddFix(1000.0 + i, truth, Turn(truth, -170f), 12f, out _));
        }
    }

    // ---- GpsFollow: 크게 어긋난 좋은 GPS가 연달아 오면 한 번에 옮긴다 ----

    private static GpsFollow Standing(out double now)
    {
        var follow = new GpsFollow();
        now = 1000.0;
        for (int i = 0; i <= 40; i++) follow.RecordPosition(now - 4.0 + i * 0.1, Vector2.zero);
        return follow;
    }

    [Test]
    public void ConsistentFarError_WithGoodGps_SnapsAtFifthReading()
    {
        var follow = Standing(out double now);
        Vector2 trueOffset = new Vector2(51.4f, -24.8f); // 11/24 15:53 차이
        for (int i = 1; i <= GpsFollow.SnapCount; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            var result = follow.AddReading(now, now, trueOffset + Jitter(i, 2f), Accuracy, out _);
            if (i < GpsFollow.SnapCount) Assert.AreEqual(GpsFollow.Result.TooFar, result);
            else Assert.AreEqual(GpsFollow.Result.Snapped, result);
        }
        Vector2 moved = follow.Step(1f / 30f);
        Assert.That(Vector2.Distance(follow.Offset, trueOffset), Is.LessThan(3f), "마지막 차이만큼 한 번에 옮긴다.");
        Assert.That(Vector2.Distance(moved, follow.Offset), Is.LessThan(1e-3f), "옮긴 양은 다음 Step이 한 번에 돌려준다(트랙도 같이 옮기게).");
        Assert.AreEqual(Vector2.zero, follow.Step(1f / 30f), "한 번만 돌려준다.");
    }

    [Test]
    public void FewFarReadings_DoNotSnap()
    {
        var follow = Standing(out double now);
        for (int i = 1; i <= GpsFollow.SnapCount - 1; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            follow.AddReading(now, now, new Vector2(40f, 0f), Accuracy, out _);
        }
        now += 1.0;
        follow.RecordPosition(now, Vector2.zero);
        Assert.AreEqual(GpsFollow.Result.Applied, follow.AddReading(now, now, new Vector2(3f, 0f), Accuracy, out _), "정상 GPS가 끼면 처음부터 센다.");
        for (int i = 1; i <= GpsFollow.SnapCount - 1; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            Assert.AreEqual(GpsFollow.Result.TooFar, follow.AddReading(now, now, new Vector2(40f, 0f), Accuracy, out _));
        }
        Assert.That(follow.Target.magnitude, Is.LessThan(1f));
    }

    [Test]
    public void FarErrors_InDifferentDirections_DoNotSnap()
    {
        var follow = Standing(out double now);
        for (int i = 1; i <= 10; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            Vector2 gps = (i % 2 == 0 ? Vector2.right : Vector2.left) * 40f; // 좌우로 튀는 GPS
            Assert.AreEqual(GpsFollow.Result.TooFar, follow.AddReading(now, now, gps, Accuracy, out _));
        }
    }

    [Test]
    public void FarErrors_WithPoorAccuracy_DoNotSnap()
    {
        var follow = Standing(out double now);
        for (int i = 1; i <= 12; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            Assert.AreEqual(GpsFollow.Result.TooFar, follow.AddReading(now, now, new Vector2(40f, 0f), 8.5f, out _));
        }
    }

    [Test]
    public void FarErrors_WithFairAccuracy_SnapAtEighthReading()
    {
        // 11/24에는 정확도 6.9~7.9m 구간이 길었다. 6m만 세면 큰 차이가 영영 안 고쳐졌다(시뮬레이션 70~99m).
        var follow = Standing(out double now);
        for (int i = 1; i <= GpsFollow.SnapCountFair; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            var result = follow.AddReading(now, now, new Vector2(40f, 0f) + Jitter(i, 2f), 7f, out _);
            Assert.AreEqual(i < GpsFollow.SnapCountFair ? GpsFollow.Result.TooFar : GpsFollow.Result.Snapped, result);
        }
    }

    [Test]
    public void GpsJump_IsFollowedOnlyAfterItLasts()
    {
        // 서 있는데 GPS만 한 번에 40m 튀어 그대로 머문다(건물 옆 반사). 45초 안에는 옮기지 않고, 그보다 오래 이어지면 옮긴다.
        var follow = Standing(out double now);
        for (int i = 1; i <= 3; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            follow.AddReading(now, now, Jitter(i, 1f), Accuracy, out _);
        }
        double jumpTime = now + 1.0;
        int snappedAt = -1;
        for (int i = 1; i <= 60; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            if (follow.AddReading(now, now, new Vector2(0f, 40f) + Jitter(i, 1f), Accuracy, out _) == GpsFollow.Result.Snapped)
            {
                snappedAt = i;
                break;
            }
        }
        Assert.That(snappedAt, Is.GreaterThan(0), "오래 이어지면 결국 옮긴다.");
        Assert.That(now - jumpTime, Is.GreaterThanOrEqualTo(GpsFollow.GpsJumpWaitSeconds - 1.0), "튄 뒤 45초 안에는 옮기지 않는다.");
    }

    [Test]
    public void ArJump_IsFollowedQuickly()
    {
        // GPS는 그대로인데 AR 위치가 한 번에 60m 튄다(11/24 15:53). 이건 GPS가 아니라 AR이 틀린 것이라 바로 센다.
        var follow = Standing(out double now);
        for (int i = 1; i <= 3; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, Vector2.zero);
            follow.AddReading(now, now, Jitter(i, 1f), Accuracy, out _);
        }
        Vector2 jumped = new Vector2(-60f, 30f);
        for (int i = 1; i <= GpsFollow.SnapCount; i++)
        {
            now += 1.0;
            follow.RecordPosition(now, jumped);
            var result = follow.AddReading(now, now, Jitter(i, 1f), Accuracy, out _);
            Assert.AreEqual(i < GpsFollow.SnapCount ? GpsFollow.Result.TooFar : GpsFollow.Result.Snapped, result);
        }
    }

    // ---- 11/24 20분 걷기 재현: GeoAnchorController의 위치 계산(기준 다시 잡기 + GPS 보정)을 그대로 따라 한다 ----

    [Test]
    public void Walk1124_ReversedCompassAndArJump_EndsNearTruth()
    {
        var gpsFollow = new GpsFollow();
        var heading = new HeadingFollow();
        float yaw = 170f; // 정답 yaw는 0인데 나침반이 170° 틀렸다
        Vector2 mappedBase = Vector2.zero;
        Vector2 arStart = Vector2.zero;
        const float dt = 0.1f;
        double t0 = 1000.0;
        int snaps = 0, rotations = 0;

        // 정답 경로: 북쪽 60초 → 동쪽 60초 → 남쪽 60초, 초속 1.3m
        Vector2 Truth(float t)
        {
            const float v = 1.3f;
            if (t < 60f) return new Vector2(0f, v * t);
            if (t < 120f) return new Vector2(v * (t - 60f), v * 60f);
            return new Vector2(v * 60f, v * 60f - v * (t - 120f));
        }
        // AR 추적 좌표(정답과 같은 축). 8초째 서쪽으로 60m 튄다(11/24 15:53:10~25처럼).
        Vector2 Ar(float t) => Truth(t) + (t >= 8f ? new Vector2(-60f, 30f) : Vector2.zero);
        Vector2 Mapped(float t) => mappedBase + Turn(Ar(t) - arStart, yaw);

        float nextGps = 1f;
        int reading = 0;
        float tEnd = 180f;
        for (float t = 0f; t < tEnd; t += dt)
        {
            double now = t0 + t;
            gpsFollow.RecordPosition(now, Mapped(t));
            if (t >= nextGps)
            {
                nextGps += 1f;
                reading++;
                float fixT = t - 1f; // GPS는 1초 늦다
                Vector2 gps = Truth(fixT) + Jitter(reading, 2f);
                if (gpsFollow.AddReading(now, now - 1.0, gps, Accuracy, out _) == GpsFollow.Result.Snapped) snaps++;
                if (gpsFollow.TryGetPositionAt(now - 1.0, out Vector2 arAtFix)
                    && heading.AddFix(now - 1.0, gps, arAtFix, Accuracy, out float correction) == HeadingFollow.Result.Apply)
                {
                    // GeoAnchorController.RotateHeading과 같다: 지금 위치는 그대로 두고 그 뒤 이동만 새 방향
                    mappedBase = Mapped(t);
                    arStart = Ar(t);
                    yaw += correction;
                    rotations++;
                }
            }
            gpsFollow.Step(dt);
        }

        Vector2 estimate = Mapped(tEnd) + gpsFollow.Offset;
        float error = Vector2.Distance(estimate, Truth(tEnd));
        Assert.GreaterOrEqual(snaps, 1, "처음 크게 어긋난 위치는 한 번에 옮긴다.");
        Assert.GreaterOrEqual(rotations, 1, "걸은 길로 방향을 고친다.");
        Assert.That(Mathf.Abs(Mathf.DeltaAngle(yaw, 0f)), Is.LessThan(15f), $"yaw {yaw:F1}");
        Assert.That(error, Is.LessThan(8f), $"3분 뒤 위치 오차 {error:F1}m (예전에는 수백 m로 커졌다)");
    }

    // ---- 방향을 돌릴 때 트랙·걷는 방향 기록도 같이 돈다 ----

    [Test]
    public void WorldTrackerRotate_KeepsRelativeGeometryAroundUser()
    {
        float clock = 0f;
        var tracker = new WorldTracker(() => clock);
        Vector3 player = new Vector3(5f, 0f, 5f);
        for (int i = 0; i < 4; i++)
        {
            clock = i * 0.5f;
            tracker.Update("car", player + new Vector3(0f, 0f, 10f - i), false, player);
        }
        WorldTrack car = tracker.GetAllTracks()[0];
        float distance = Vector3.Distance(car.position, player);
        Vector3 velocity = car.velocity;

        tracker.Rotate(player, 90f);

        Assert.That(Mathf.Abs(Vector3.Distance(car.position, player) - distance), Is.LessThan(1e-3f));
        Vector3 offset = car.position - player;
        Assert.That(offset.x, Is.GreaterThan(5f), "정면(북)에 있던 차가 90° 돌면 동쪽에 있다.");
        Assert.That(Mathf.Abs(offset.z), Is.LessThan(1e-3f));
        Assert.That(Vector3.Distance(car.velocity, Quaternion.Euler(0f, 90f, 0f) * velocity), Is.LessThan(1e-3f), "속도도 같이 돈다.");
        Assert.That(Vector3.Distance(car.positionHistory[0], player + Quaternion.Euler(0f, 90f, 0f) * new Vector3(0f, 0f, 10f)), Is.LessThan(0.5f));
    }

    [Test]
    public void WalkingDirectionRotate_TurnsWithPhone()
    {
        var walking = new WalkingDirection();
        const float frame = 1f / 30f;
        float now = 10f;
        Vector3 position = Vector3.zero;
        for (float t = 0f; t < 2f; t += frame)
        {
            now += frame;
            position += Vector3.forward * (1.4f * frame);
            walking.Update(now, position, Vector3.forward);
        }

        // 방향을 90° 고치면 폰 방향과 그 뒤 이동이 동쪽이 된다. 기록도 같이 돌려야 바로 걷는 방향을 쓴다.
        walking.Rotate(position, 90f);
        now += frame;
        position += Vector3.right * (1.4f * frame);
        Vector3 direction = walking.Update(now, position, Vector3.right);
        Assert.IsTrue(walking.FollowsWalking);
        Assert.That(Vector3.Angle(direction, Vector3.right), Is.LessThan(2f));
    }
}
