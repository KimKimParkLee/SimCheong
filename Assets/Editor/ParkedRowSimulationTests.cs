using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// #145: 주차 차가 줄지어 선 통로를 걸을 때 "다가오는 차" 오탐이 나는지 합성 관측으로 잰다.
// 11/13 실외 15분 걷기에서 차 위험 51번 중 약 31번이 주차된 차를 다가오는 차로 본 것이었고, 대부분 주차장 통로였다.
// 실제 탐지처럼 관측이 자주 빠지고(땅을 못 찾음 등), 멀수록 거리가 흔들리고, 탐지 순서가 섞인다.
// 같은 설정으로 진짜 다가오는 차를 몇 m에서 처음 "위험"으로 알리는지도 잰다.
public class ParkedRowSimulationTests
{
    private const float InferInterval = 0.3f;
    private const int FramesPerCycle = 9;
    private const float FrameTime = InferInterval / FramesPerCycle;
    private const float HallwayLength = 15f;
    private const float HallwayHalfWidth = 2f;
    private const float StaticImminentDistance = 5f;
    private const float WalkSpeed = 1.3f;

    private const float RowOffset = 1.8f; // 통로 가운데에서 양쪽 주차 차 앞 범퍼까지(m)
    private const float CarSpacing = 2.5f; // 주차 칸 폭(m)
    private const float MaxVisibleDistance = 15f;
    private const float MinVisibleDistance = 2f;
    private const float HalfFovTan = 0.53f; // 세로 폰 가로 시야 약 ±28°
    private float DetectProbability = 0.5f; // 11/13: 대상 탐지의 58%가 땅을 못 찾아 버려졌다
    private float RadialNoiseRatio = 0.08f; // 바닥 지점 거리 흔들림(표준편차, 거리 비율)
    private const float LateralNoise = 0.15f;
    private const int Seeds = 20;

    private float now;
    private WorldTracker tracker;
    private GameObject playerObject;
    private Transform player;
    private System.Random random;

    [SetUp]
    public void SetUp()
    {
        playerObject = new GameObject("#145 Player");
        player = playerObject.transform;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    private void Reset(int seed)
    {
        now = 10f;
        random = new System.Random(seed);
        tracker = new WorldTracker(() => now);
        tracker.SetDetectionInterval(InferInterval);
        player.position = new Vector3(0f, 1.5f, 0f);
        player.rotation = Quaternion.identity;
    }

    // 통로를 40m 걷는 동안, 5m 밖에서 다가오는 차로 "위험"이 된 트랙 수(시드 평균).
    // 결과는 시드가 고정이라 매번 같다. 2026-11-13 기준값(main → #158). 오탐은 5m 밖에서 다가오는 차로 위험이 된 트랙 수다.
    // 5m 안 복도의 주차 차는 서 있어도 위험이 맞아서 세지 않는다.
    //   탐지 50%·흔들림 8%: 주차 오탐 13.3 → 5.4번
    //   탐지 75%·흔들림 4%: 주차 오탐 7.8 → 2.6번, 다가오는 차 5m/s 첫 위험 8.3 → 8.2m(놓침 1), 10m/s 6.8m(놓침 6) 그대로
    // #169(빠르고 주변에 차가 없으면 관측 2번): 주차 오탐 그대로, 5m/s 9.4m(놓침 1), 10m/s 6.8 → 9.4m(놓침 6 → 0), 14m/s 놓침 11 → 4
    // 뒤따라오는 차를 근거에서 빼기 전(#158 1차)은 4.4번·2.2번이었다. 그 대신 앞차를 놓치지 않는다(WorldTrackerTests.FollowingCarDoesNotHideLeadingCar).
    // 빠른 차는 15m 안에서 세 번 보기 전에 가까워져서, 주변에 차가 없으면 관측 2번으로 본다(#169). 남은 놓침은 두 번도 못 본 경우다.
    // 11/20: 7m/s(HazardEvaluator.MaxCarApproachSpeed)보다 빠르게 보이는 차는 위험 없이 주의로만 알려서 10·14m/s 케이스를 뺐다.
    //   5m/s 첫 위험은 8.4m(놓침 1)다. 빠른 차는 CarSpeedScopeSimulationTests가 앱 흐름대로 본다.
    [TestCase(0.5f, 0.08f, 6f)]
    [TestCase(0.75f, 0.04f, 3f)]
    public void ParkedRowRarelyLooksLikeAnApproachingCar(float detectProbability, float radialNoise, float maxAverage)
    {
        DetectProbability = detectProbability;
        RadialNoiseRatio = radialNoise;
        float average = ParkedRowFalseApproaches();
        Debug.Log($"[#145 시뮬] 탐지 {detectProbability:P0}·흔들림 {radialNoise:P0}: 주차 통로 40m 5m 밖 다가옴 위험 평균 {average:F2}번");
        Assert.That(average, Is.LessThanOrEqualTo(maxAverage));
    }

    [TestCase(3f, 8f, 1)]
    [TestCase(5f, 8f, 1)]
    public void OncomingCarIsStillImminent(float speed, float minDistance, int maxMissed)
    {
        DetectProbability = 0.75f;
        RadialNoiseRatio = 0.04f;
        var (distance, missed) = OncomingCarFirstImminentDistance(speed);
        Debug.Log($"[#145 시뮬] {speed:F0}m/s로 다가오는 차: 첫 위험 평균 {distance:F1}m, 놓침 {missed}/{Seeds}");
        Assert.That(distance, Is.GreaterThanOrEqualTo(minDistance));
        Assert.That(missed, Is.LessThanOrEqualTo(maxMissed));
    }

    // #169: 같은 차선 5m 뒤에 차가 따라와도 앞차를 위험으로 알린다.
    [Test]
    public void LeadingCarWithFollowerIsImminent()
    {
        DetectProbability = 0.75f;
        RadialNoiseRatio = 0.04f;
        int missed = FollowingLeaderMissed(5f);
        Debug.Log($"[#145 시뮬] 뒤따르는 차가 있을 때 앞차 놓침 {missed}/{Seeds}");
        Assert.That(missed, Is.LessThanOrEqualTo(2));
    }

    private int FollowingLeaderMissed(float gap)
    {
        int missed = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(2000 + seed);
            Vector3 lead = new Vector3(0.3f, 0f, 20f);
            bool warned = false;
            while (lead.z - player.position.z > 1f && !warned)
            {
                Cycle(new List<Vector3> { lead, lead + Vector3.forward * gap });
                foreach (WorldTrack t in tracker.GetAllTracks())
                {
                    if (Evaluate(t) == HazardDecision.Imminent && Flat(t.position - lead).magnitude < 2f) { warned = true; break; }
                }
                lead += Vector3.back * (5f * InferInterval);
                player.position += Vector3.forward * (WalkSpeed * InferInterval);
            }
            if (!warned) missed++;
        }
        return missed;
    }

    private float ParkedRowFalseApproaches()
    {
        var parked = new List<Vector3>();
        for (float z = 4f; z <= 60f; z += CarSpacing)
        {
            parked.Add(new Vector3(-RowOffset, 0f, z));
            parked.Add(new Vector3(RowOffset, 0f, z));
        }

        int total = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(seed);
            var falseTracks = new HashSet<int>();
            while (player.position.z < 40f)
            {
                Cycle(parked);
                foreach (WorldTrack t in tracker.GetAllTracks())
                {
                    // 5m 안 복도의 차는 서 있어도 위험이 맞다. 그 밖에서 다가오는 차로 위험이 된 것만 오탐으로 센다.
                    if (Evaluate(t) == HazardDecision.Imminent && Flat(t.position - player.position).magnitude > StaticImminentDistance) falseTracks.Add(t.id);
                }
                player.position += Vector3.forward * (WalkSpeed * InferInterval);
            }
            total += falseTracks.Count;
        }

        return total / (float)Seeds;
    }

    // 통로 가운데로 다가오는 차를 처음 "위험"으로 알린 거리(시드 평균). 사용자는 걷는다.
    private (float distance, int missed) OncomingCarFirstImminentDistance(float speed)
    {
        float sum = 0f;
        int missed = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(1000 + seed);
            Vector3 car = new Vector3(0.3f, 0f, 25f);
            float firstDistance = -1f;
            while (car.z - player.position.z > 1f)
            {
                Cycle(new List<Vector3> { car });
                foreach (WorldTrack t in tracker.GetAllTracks())
                {
                    if (Evaluate(t) == HazardDecision.Imminent) { firstDistance = car.z - player.position.z; break; }
                }
                if (firstDistance >= 0f) break;
                car += Vector3.back * (speed * InferInterval);
                player.position += Vector3.forward * (WalkSpeed * InferInterval);
            }
            if (firstDistance < 0f) missed++;
            else sum += firstDistance;
        }

        return (sum / Mathf.Max(1, Seeds - missed), missed);
    }

    // 탐지 한 번: 보이는 차를 확률적으로 관측하고, 거리 흔들림을 넣고, 순서를 섞어 넣는다.
    private void Cycle(List<Vector3> cars)
    {
        for (int i = 0; i < FramesPerCycle; i++)
        {
            now += FrameTime;
            tracker.ExtrapolateMovingTracks(FrameTime);
        }

        var observations = new List<Vector3>();
        Vector3 eye = player.position;
        foreach (Vector3 car in cars)
        {
            float dz = car.z - eye.z;
            if (dz < MinVisibleDistance || dz > MaxVisibleDistance) continue;
            if (Mathf.Abs(car.x - eye.x) / dz > HalfFovTan) continue;
            if (random.NextDouble() > DetectProbability) continue;

            Vector3 flat = new Vector3(car.x - eye.x, 0f, dz);
            float distance = flat.magnitude;
            Vector3 radial = flat / distance;
            Vector3 lateral = new Vector3(radial.z, 0f, -radial.x);
            Vector3 noisy = new Vector3(eye.x, 0f, eye.z)
                + radial * (distance * (1f + RadialNoiseRatio * Gaussian()))
                + lateral * (LateralNoise * Gaussian());
            observations.Add(noisy);
        }

        for (int i = observations.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (observations[i], observations[j]) = (observations[j], observations[i]);
        }

        foreach (Vector3 observation in observations)
        {
            tracker.Update(DetectionLabels.Car, observation, false, player.position);
        }
        tracker.UpdateStatesAndRemove(30f, player.position, null);
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private float Gaussian()
    {
        double u1 = 1.0 - random.NextDouble();
        double u2 = random.NextDouble();
        return (float)(System.Math.Sqrt(-2.0 * System.Math.Log(u1)) * System.Math.Cos(2.0 * System.Math.PI * u2));
    }

    private HazardDecision Evaluate(WorldTrack track)
    {
        return HazardEvaluator.Evaluate(track, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance);
    }
}
