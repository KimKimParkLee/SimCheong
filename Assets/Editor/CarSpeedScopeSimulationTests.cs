using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// 차 위험 판정을 앱 흐름대로 시뮬레이션해서 주차 통로 오탐과, 다가오는 차를 위험으로 알렸을 때 부딪히기까지 남은 시간을 잰다.
// ParkedRowSimulationTests와 달리 앱 흐름을 따른다.
//   - 탐지는 쉬지 않고 이어서 돈다. 주기 시작에 캡처한 관측이 주기 끝에 들어온다(탐지 지연 = 한 주기).
//   - 움직이는 물체는 15m 밖이면 버린다(ObstaclePlacer.GetMaxDistanceForLabel).
//   - 10m 안에 들어와 배치된(visualsSpawned) 트랙만 판정한다(ObstaclePlacer.ApplyTrackVisuals, HazardEventPublisher.Tick).
//   - 판정·이벤트는 매 프레임(30fps) HazardEventPublisher.Tick으로 낸다. 사용자는 1.3m/s로 걷는다.
//
// 11/20 비교(시드 20개, "위험 시 남은 초(놓침)"). 주차A = 복도 반폭 2m·폰 방향 0°에서 5m 밖 차로 위험이 된 트랙 수,
// 주차B = 반폭 1.25m(씬)·폰이 걷는 방향보다 10° 돌아감(11/18 걷기에서 11~13°)에서 위험이 된 트랙 수(길 위에 차 없음).
// 다가옴으로 믿는 차 최고 속도(HazardEvaluator.MaxCarApproachSpeed)별. 상한보다 빠르게 보이는 차는 위험 없이 주의(비프)만 낸다.
// "5m 안 위험"은 빠르게 보이는 차도 5m 안에서는 예전 기준대로 위험으로 알리는 안이다(채택 안 함, 아래).
//   간격 0.4초          | 주차A 주차B | 3m/s       5m/s        10m/s
//   이전(상한 없음)      |  2.50  2.80 | 1.5초(1)   0.80초(1)   0.2초(4)
//   8m/s               |  1.90  2.05 | 1.5초(1)   0.83초(1)   비프만
//   지금 7m/s           |  1.85  1.85 | 1.5초(1)   0.83초(1)   비프만
//   7m/s, 5m 안 위험     |  2.05  2.55 | 1.5초(1)   0.83초(1)   0.0초(7)
//   6m/s               |  1.70  1.70 | 1.5초(1)   0.66초(2)   비프만
//   간격 0.3초
//   이전(상한 없음)      |  3.75  4.20 | 1.5초(0)   1.00초(1)   0.3초(1)
//   8m/s               |  2.35  2.95 | 1.5초(0)   0.98초(1)   비프만
//   지금 7m/s           |  1.95  2.70 | 1.5초(0)   0.91초(1)   비프만
//   7m/s, 5m 안 위험     |  2.50  3.30 | 1.5초(0)   0.91초(1)   0.05초(5)
//   6m/s               |  1.75  2.65 | 1.5초(0)   0.78초(1)   비프만
// 함께 본 다른 안(채택 안 함)
//   - 7m/s, 5m 안 위험: 빠른 차는 탐지 지연(한 주기) 동안 3~4m를 와서, 트랙이 5m 안이 될 때 실제 차는 거의 부딪히는 자리다(남은 0~0.05초).
//     대신 복도로 끌려온 옆 주차 차의 위치가 튈 때 위험이 돼서 주차B 오탐이 덜 줄었다.
//   - 같은 차로 이어 붙이는 최고 속도(WorldTracker maxVehicleSpeed)도 6m/s로 같이 줄이기: 오탐이 더 줄지 않았다
//     (0.3초 간격 주차A 1.75 → 2.30, 0.4초 간격 주차B 1.70 → 2.15).
//   - 5m/s: 0.4초 간격 주차A 1.40·주차B 1.50으로 조금 더 줄지만 5m/s 차를 20번 중 9번 놓친다.
//   - 차는 움직임과 상관없이 복도 안 5m면 위험: 주차B가 2.8 → 28.9번. 폰 방향이 걷는 방향과 어긋나면 옆 주차 차가 복도에 들어온다.
//   - 1m/s(시속 4km)로 다가오는 차는 지금도 위험이 되지 않고 비프만 난다(약 3.7초 전). MinVehicleApproachSpeed 2m/s 아래라서다.
public class CarSpeedScopeSimulationTests
{
    private const float FrameTime = 1f / 30f;
    private const float HallwayLength = 15f;
    private const float StaticImminentDistance = 5f;
    private const float HoldSeconds = 1f;
    private const float WalkSpeed = 1.3f;
    private const float EyeHeight = 1.5f;
    private const float MaxVisibleDistance = 15f;
    private const float MinVisibleDistance = 2f;
    private const float SpawnDistance = 10f; // ObstaclePlacer: 움직이는 물체는 10m 안에서 배치
    private const float HalfFovTan = 0.53f; // 세로 폰 가로 시야 약 ±28°
    private const float LateralNoise = 0.15f;
    private const float RowOffset = 1.8f; // 통로 가운데에서 양쪽 주차 차까지(m)
    private const float CarSpacing = 2.5f; // 주차 칸 폭(m)
    private const int Seeds = 20;

    private float interval;
    private float halfWidth;
    private float detectProbability;
    private float radialNoise;

    private float now;
    private WorldTracker tracker;
    private HazardEventPublisher publisher;
    private GameObject playerObject;
    private Transform player;
    private System.Random random;
    private readonly List<int> imminentStarted = new List<int>();
    private readonly List<int> raised = new List<int>();

    [SetUp]
    public void SetUp()
    {
        playerObject = new GameObject("CarSpeedScope Player");
        player = playerObject.transform;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    // 11/20 걷는 방향 복도·멈춘 차 판정 보강(SideParkedCarSimulationTests) 뒤: 0.4초 간격 주차A 1.75·주차B 0.25번, 0.3초 간격 1.80·0.30번.
    // 주차B는 폰이 걷는 방향보다 10° 돌아 있어서 걷는 방향 복도로 크게 줄었다.
    [TestCase(0.4f, 1.9f, 0.4f)]
    [TestCase(0.3f, 2.0f, 0.5f)]
    public void ParkedRowRarelyRaisesCarDanger(float detectionInterval, float maxFarStraight, float maxTurned)
    {
        interval = detectionInterval;
        float straight = ParkedRow(2f, 0f, true);
        float turned = ParkedRow(1.25f, 10f, false);
        Debug.Log($"[차 속도 범위] 간격 {interval:F1}초: 주차A {straight:F2}번, 주차B {turned:F2}번");
        Assert.That(straight, Is.LessThanOrEqualTo(maxFarStraight));
        Assert.That(turned, Is.LessThanOrEqualTo(maxTurned));
    }

    // 주차장·골목에서 천천히 다가오는 차는 위험으로 알린다.
    [TestCase(0.4f, 3f, 1.2f, 2)]
    [TestCase(0.4f, 5f, 0.7f, 2)]
    [TestCase(0.3f, 3f, 1.2f, 1)]
    [TestCase(0.3f, 5f, 0.8f, 2)]
    public void SlowOncomingCarIsImminent(float detectionInterval, float speed, float minSecondsLeft, int maxMissed)
    {
        interval = detectionInterval;
        var (left, missed, beepLeft) = Oncoming(speed);
        Debug.Log($"[차 속도 범위] 간격 {interval:F1}초, {speed:F0}m/s로 다가오는 차: 위험 때 {left:F2}초 남음(놓침 {missed}/{Seeds}), 비프 때 {beepLeft:F2}초 남음");
        Assert.That(missed, Is.LessThanOrEqualTo(maxMissed));
        Assert.That(left, Is.GreaterThanOrEqualTo(minSecondsLeft));
    }

    // 빠르게 보이는 차(HazardEvaluator.MaxCarApproachSpeed 초과)는 위험 없이 주의(비프)로만 알린다. 경고에서 빠지지는 않는다.
    [TestCase(0.4f, 10f)]
    [TestCase(0.3f, 10f)]
    public void FastCarIsOnlyLowTone(float detectionInterval, float speed)
    {
        interval = detectionInterval;
        var (left, missed, beepLeft) = Oncoming(speed);
        Debug.Log($"[차 속도 범위] 간격 {interval:F1}초, {speed:F0}m/s로 다가오는 차: 위험 {Seeds - missed}/{Seeds}번(그때 {left:F2}초 남음), " +
            $"비프 때 {beepLeft:F2}초 남음");
        Assert.That(beepLeft, Is.GreaterThan(0f), "비프는 난다");
        Assert.That(missed, Is.EqualTo(Seeds), "다가옴 위험은 시작하지 않는다");
    }

    private void Reset(int seed, float yawDegrees)
    {
        now = 10f;
        random = new System.Random(seed);
        tracker = new WorldTracker(() => now);
        tracker.SetDetectionInterval(interval);
        publisher = new HazardEventPublisher();
        publisher.ObservedMaxAgeSeconds = tracker.StillLostTimeoutSeconds;
        publisher.HazardChanged += e =>
        {
            if (e.Change == HazardChange.Cleared) return;
            if (e.Level == HazardLevel.Imminent && e.PreviousLevel != HazardLevel.Imminent) imminentStarted.Add(e.TrackId);
            if (e.Change == HazardChange.Raised) raised.Add(e.TrackId);
        };
        player.position = new Vector3(0f, EyeHeight, 0f);
        player.rotation = Quaternion.Euler(0f, yawDegrees, 0f);
    }

    // 주차 줄 사이 통로 40m를 걷는다. onlyFar면 5m 밖 차로 위험이 된 트랙만, 아니면 위험이 된 트랙을 모두 센다(시드 평균).
    private float ParkedRow(float width, float yaw, bool onlyFar)
    {
        halfWidth = width;
        detectProbability = 0.5f; // 11/13: 대상 탐지의 58%가 땅을 못 찾아 버려졌다
        radialNoise = 0.08f;
        var parked = new List<Vector3>();
        for (float z = 4f; z <= 60f; z += CarSpacing)
        {
            parked.Add(new Vector3(-RowOffset, 0f, z));
            parked.Add(new Vector3(RowOffset, 0f, z));
        }

        int total = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(seed, yaw);
            var falseTracks = new HashSet<int>();
            while (player.position.z < 40f)
            {
                RunCycle(parked, Vector3.zero, id =>
                {
                    WorldTrack t = tracker.GetAllTracks().Find(x => x.id == id);
                    if (t == null) return;
                    if (onlyFar && Flat(Nearest(parked, t.position) - player.position).magnitude <= StaticImminentDistance) return;
                    falseTracks.Add(id);
                }, null);
            }
            total += falseTracks.Count;
        }
        return total / (float)Seeds;
    }

    // 통로 가운데로 다가오는 차. 처음 위험이 된 때와 처음 이벤트(비프)가 난 때 부딪히기까지 남은 시간(시드 평균, 놓침 제외).
    private (float imminentLeft, int missed, float beepLeft) Oncoming(float speed)
    {
        halfWidth = 1.25f;
        detectProbability = 0.75f;
        radialNoise = 0.04f;
        float imminentSum = 0f, beepSum = 0f;
        int missed = 0, beeps = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(1000 + seed, 0f);
            var cars = new List<Vector3> { new Vector3(0.3f, 0f, 25f) };
            Vector3 velocity = Vector3.back * speed;
            float imminentLeft = -1f, beepLeft = -1f;
            while (cars[0].z - player.position.z > 1f && imminentLeft < 0f)
            {
                RunCycle(cars, velocity,
                    id => { if (imminentLeft < 0f) imminentLeft = SecondsLeft(cars[0], speed); },
                    id => { if (beepLeft < 0f) beepLeft = SecondsLeft(cars[0], speed); });
            }
            if (imminentLeft < 0f) missed++;
            else imminentSum += imminentLeft;
            if (beepLeft >= 0f) { beepSum += beepLeft; beeps++; }
        }
        return (imminentSum / Mathf.Max(1, Seeds - missed), missed, beepSum / Mathf.Max(1, beeps));
    }

    private float SecondsLeft(Vector3 car, float speed) => Mathf.Max(0f, car.z - player.position.z) / (speed + WalkSpeed);

    // 주기 시작에 캡처하고, 주기 동안 차와 사용자가 움직이며 매 프레임 판정하고, 주기 끝에 관측을 넣는다.
    private void RunCycle(List<Vector3> cars, Vector3 carVelocity, System.Action<int> onImminentStart, System.Action<int> onRaised)
    {
        List<Vector3> captured = Observe(cars);
        int frames = Mathf.Max(1, Mathf.RoundToInt(interval / FrameTime));
        float dt = interval / frames;
        for (int i = 0; i < frames; i++)
        {
            now += dt;
            for (int c = 0; c < cars.Count; c++) cars[c] += carVelocity * dt;
            player.position += Vector3.forward * (WalkSpeed * dt);
            tracker.ExtrapolateMovingTracks(dt);
            Tick(onImminentStart, onRaised);
        }

        foreach (Vector3 observation in captured)
        {
            var (track, _) = tracker.Update(DetectionLabels.Car, observation, false, player.position, interval);
            if (track.state == WorldTrackState.Confirmed && !track.visualsSpawned && Vector3.Distance(track.position, player.position) <= SpawnDistance)
                track.visualsSpawned = true;
        }
        tracker.UpdateStatesAndRemove(30f, player.position, null);
        Tick(onImminentStart, onRaised);
    }

    private void Tick(System.Action<int> onImminentStart, System.Action<int> onRaised)
    {
        imminentStarted.Clear();
        raised.Clear();
        publisher.Tick(tracker.GetAllTracks(), player, HallwayLength, halfWidth, StaticImminentDistance, HoldSeconds, now, now, false, false);
        foreach (int id in imminentStarted) onImminentStart?.Invoke(id);
        foreach (int id in raised) onRaised?.Invoke(id);
    }

    // 폰이 보는 방향 기준 시야 안의 차를 확률적으로 관측하고, 거리·옆 흔들림을 넣고, 순서를 섞는다.
    private List<Vector3> Observe(List<Vector3> cars)
    {
        var observations = new List<Vector3>();
        Vector3 eye = Flat(player.position);
        Vector3 forward = Flat(player.forward).normalized;
        Vector3 right = Flat(player.right).normalized;
        foreach (Vector3 car in cars)
        {
            Vector3 offset = Flat(car - eye);
            float ahead = Vector3.Dot(offset, forward);
            float distance = offset.magnitude;
            if (ahead < MinVisibleDistance || distance > MaxVisibleDistance) continue;
            if (Mathf.Abs(Vector3.Dot(offset, right)) / ahead > HalfFovTan) continue;
            if (random.NextDouble() > detectProbability) continue;

            Vector3 radial = offset / distance;
            Vector3 lateral = new Vector3(radial.z, 0f, -radial.x);
            observations.Add(eye + radial * (distance * (1f + radialNoise * Gaussian())) + lateral * (LateralNoise * Gaussian()));
        }

        for (int i = observations.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (observations[i], observations[j]) = (observations[j], observations[i]);
        }
        return observations;
    }

    private static Vector3 Nearest(List<Vector3> cars, Vector3 position)
    {
        Vector3 best = cars[0];
        float bestDistance = float.MaxValue;
        foreach (Vector3 car in cars)
        {
            float d = Flat(car - position).magnitude;
            if (d < bestDistance) { bestDistance = d; best = car; }
        }
        return best;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private float Gaussian()
    {
        double u1 = 1.0 - random.NextDouble();
        double u2 = random.NextDouble();
        return (float)(System.Math.Sqrt(-2.0 * System.Math.Log(u1)) * System.Math.Cos(2.0 * System.Math.PI * u2));
    }
}
