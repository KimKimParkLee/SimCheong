using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// 옆 주차 차가 복도로 끌려와 "정면 2~3m 자동차" 위험이 되는지(11/18 밤 car#80·#88, 11/19 car#99), 앱 흐름대로 잰다.
// 다른 시뮬레이션은 바닥 지점을 차 범퍼에 두고 흔들림만 넣었다. 여기서는 차 바닥 사각형을 폰 화면에 투영해 상자를 만들고,
// DetectionFrameProcessor처럼 상자 맨 아래 줄 20·50·80%와 조금 아래 한 곳 중 거리 중앙값을 바닥 지점으로 쓴다.
// 옆 차가 화면 옆 끝에 잘리면 맨 아래 줄 광선이 차 앞 빈 통로 바닥에 맞아, 바닥 지점이 차보다 걷는 길 쪽으로 당겨진다.
// 흐름은 CarSpeedScopeSimulationTests와 같다(탐지 지연 한 주기, 10m 안 배치, 30fps HazardEventPublisher.Tick, 1.3m/s 보행).
//
// 11/20 결과(시드 20개, 탐지 간격 0.3초). 옆 줄 = 40m 걸을 때 옆 주차 차로 위험이 된 트랙 수, 길 위 = 멈춘 차 첫 위험 거리(놓침/20).
// "전"은 #232까지(폰 방향 복도, 차 정지 판정은 WorldTracker의 0.3m 3번 연속만), "후"는 이번 변경이다.
//   - 멈춘 차 판정 보강(HazardEvaluator.LooksStoppedVehicle)
//   - 걷는 방향 복도(WalkingDirection)
//   - 멈춘 차는 복도 ±0.9m(HazardEvaluator.StoppedVehicleHalfWidth)
//   옆 줄(범퍼 / 폰)    1.0m 0°  1.0m 10°  1.5m 0°  1.5m 10°  1.8m 10°
//     전                1.20     2.15      0.75     1.25      0.65
//     후                1.35     0.65      0.50     0.40      0.30
//   길 위(왼쪽 끝 / 폰)  가운데 0°   -0.3m -10°   0.1m 걸침 0°   0.1m 10°   0.1m -10°
//     전                3.8m(6)    3.4m(7)      3.9m(7)       3.1m(9)    2.9m(7)
//     후                4.6m(0)    4.8m(0)      3.8m(0)       3.9m(0)    4.5m(0)
// 함께 본 다른 안(채택 안 함)
//   - 멈춘 차 판정만 보강(폰 방향 복도): 폰 10°에서 범퍼 1.0m 옆 줄이 5.70번이 됐다. 지금 헛경고가 적은 건 정지 판정이 깨져서였다.
//   - 멈춘 차 복도 폭 1.25m(그대로)·1.0m: 범퍼 1.0m·폰 0°에서 2.95·1.90번. 0.8m: 끝만 걸친 차를 1~2번 놓쳤다(0.5m는 판정 보강 전에 16번).
//     앱은 차 위치를 상자 아래 한 점으로 잡아서, 정면의 넓은 차도 약 0.5m, 끝만 걸친 차는 약 1m 옆으로 잡힌다.
//   - 화면 옆 끝에 잘린 상자의 멈춘 차는 위험을 새로 시작하지 않기: 로그 사례(car#80·#88·#99)는 막지만, 길 위 멈춘 차도 가까이 가면 잘려서
//     놓침이 20번 중 20번까지 늘었다.
// 11/22 깔때기 복도(HazardEvaluator.HallwayHalfWidthAt, 0m ±0.75 → 5m ±0.8 → 8m ±1.25, 깔때기 밖 네모 안은 옆 = 주의). 걷는 방향 복도, 전 → 후.
//   옆 줄(범퍼 / 폰)    1.0m 0°  1.0m 10°  1.5m 0°  1.5m 10°  1.8m 0°  1.8m 10°
//     전(11/22 main)    1.45     0.65      0.60     0.40      0.55     0.35
//     깔때기            0.45     0.00      0.35     0.10      0.35     0.15
//   길 위 멈춘 차(왼쪽 끝 / 폰)  -0.9m ±10°  -0.3m -10°  0.1m 0°      0.1m 10°     0.1m -10°
//     전                        4.9m(0)     4.8m(0)     3.8m(0)      3.9m(0)      4.5m(0)
//     깔때기                    4.9m(0)     4.8m(0)     2.5m(1)      3.9m(2)      4.0m(1)
//   방향 오차(폰 방향 복도 ±8°·±10°): 가운데 차 놓침 0, 끝만 걸친 차는 복도가 차 반대쪽으로 돌면 6/20(FrontCarWithHallwayDirectionError).
//   옆 차로(안쪽 옆면 1.0m, 4m/s)로 다가오는 차: 위험 2/20, 옆 안내 17/20(CarInSideLaneGetsSideGuidance).
//   발밑 반폭 0.6m 비교(규민 요청): 옆 줄 1.0m 0° 0.30번으로 조금 더 줄지만 끝만 걸친 차 놓침이 0° 4번·10° 4번으로 늘어 0.75m로 했다.
// 모퉁이를 꺾을 때 걷는 방향은 최근 1초 이동이라 늦게 따라온다. 꺾는 동안은 폰 방향과 30° 넘게 달라 폰 방향을 써서 늦어지지 않았다(CornerTurn).
public class SideParkedCarSimulationTests
{
    private const float Interval = 0.3f; // Flip5
    private const float FrameTime = 1f / 30f;
    private const float HallwayLength = 15f;
    private const float HallwayHalfWidth = 1.25f; // 씬 값
    private const float StaticImminentDistance = 5f;
    private const float HoldSeconds = 1f;
    private const float WalkSpeed = 1.3f;
    private const float EyeHeight = 1.5f;
    private const float CarHeight = 1.45f;
    private const float TanHalfWidth = 0.53f; // 세로 폰 가로 시야 약 ±28°
    private const float TanHalfHeight = 0.71f; // 세로 시야(3:4)
    private const float MaxDistance = 15f; // 움직이는 물체는 15m 밖이면 버린다(ObstaclePlacer.GetMaxDistanceForLabel)
    private const float SpawnDistance = 10f; // 움직이는 물체는 10m 안에서 배치
    private const float CarWidth = 1.8f;
    private const float CarLength = 4.7f;
    private const float CarSpacing = 2.5f; // 주차 칸 폭
    private const float AisleWidth = 6f; // 주차장 통로 폭
    private const int Seeds = 20;

    private float detectProbability;
    private float radialNoise;
    private const float LateralNoise = 0.15f;

    private float now;
    private WorldTracker tracker;
    private HazardEventPublisher publisher;
    private GameObject playerObject;
    private Transform player;
    private System.Random random;
    private readonly List<int> imminentStarted = new List<int>();
    // 11/22 깔때기: 움직이는 대상이 옆 안내(주의 + 왼쪽·오른쪽)로 나간 트랙
    private readonly HashSet<int> sideGuided = new HashSet<int>();

    // 바닥 사각형(x는 걷는 길 기준 오른쪽 +, z는 앞 +)
    private struct Footprint
    {
        public float xMin, xMax, zMin, zMax;
        public Footprint(float xMin, float xMax, float zMin, float zMax) { this.xMin = xMin; this.xMax = xMax; this.zMin = zMin; this.zMax = zMax; }
    }

    private struct Observation
    {
        public Vector3 point;
        public Rect box;
        public float range;
    }

    [SetUp]
    public void SetUp()
    {
        playerObject = new GameObject("SideParkedCar Player");
        player = playerObject.transform;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    // 주차장 통로(폭 6m)를 40m 걷는 동안 옆 줄 주차 차(통로 쪽 범퍼가 걷는 길에서 nearBumper m)로 위험이 된 트랙 수(시드 평균).
    // 차는 걷는 길에 없으니 모두 오탐이다. 폰은 걷는 방향보다 yaw°만큼 가까운 줄 쪽으로 돌아 있다(11/18 밤 11~13°).
    // 스위치(b_phone_hallway)로 폰 방향 복도로 돌렸을 때의 숫자도 같이 남긴다. 기준값은 걷는 방향 복도로 본다.
    [TestCase(1.5f, 0f, 0.65f)]
    [TestCase(1.5f, 10f, 0.55f)]
    [TestCase(1.8f, 0f, 0.55f)]
    [TestCase(1.8f, 10f, 0.45f)]
    [TestCase(1f, 0f, 1.5f)]
    [TestCase(1f, 10f, 0.8f)]
    [TestCase(3f, 10f, 0.2f)]
    public void SideRowRarelyRaisesCarDanger(float nearBumper, float yaw, float maxAverage)
    {
        float phone = SideRow(nearBumper, yaw, false);
        float walking = SideRow(nearBumper, yaw, true);
        Debug.Log($"[옆 주차 차] 범퍼 {nearBumper:F1}m 옆, 폰 {yaw:F0}°: 40m에 위험 폰 방향 복도 {phone:F2}번 → 걷는 방향 복도 {walking:F2}번");
        Assert.That(walking, Is.LessThanOrEqualTo(maxAverage));
    }

    // 걷는 길 앞 20m에 세로로 멈춘 차. 차 왼쪽 끝이 걷는 길에서 leftEdge m(음수면 길을 덮음). 몇 m 앞에서 처음 위험이 되는지.
    // 0.1m 걸친 차도 어깨(반폭 약 0.25m)가 부딪힌다. 폰 방향 복도(스위치)로 돌려도 놓치면 안 된다.
    [TestCase(-0.9f, 0f)]
    [TestCase(-0.9f, 10f)]
    [TestCase(-0.9f, -10f)]
    [TestCase(-0.3f, 0f)]
    [TestCase(-0.3f, -10f)]
    [TestCase(0.1f, 0f)]
    [TestCase(0.1f, 10f)]
    [TestCase(0.1f, -10f)]
    public void StoppedCarInPathIsImminent(float leftEdge, float yaw)
    {
        var (phone, phoneMissed) = InPathCar(leftEdge, yaw, false);
        var (walking, walkingMissed) = InPathCar(leftEdge, yaw, true);
        Debug.Log($"[길 위 멈춘 차] 왼쪽 끝 {leftEdge:F1}m, 폰 {yaw:F0}°: 첫 위험 폰 방향 복도 {phone:F1}m(놓침 {phoneMissed}) → 걷는 방향 복도 {walking:F1}m(놓침 {walkingMissed})/{Seeds}");
        // 11/22 깔때기 복도(5m 안 ±0.75~0.8m): 길을 덮은 차(왼쪽 끝 -0.9·-0.3m)는 그대로 놓침 0이다.
        // 끝만 걸친 차(0.1m)는 바닥 지점이 약 1m 옆으로 잡혀 깔때기 경계라, 20번 중 1~2번은 위험 대신 옆(비프)으로만 알리고
        // 첫 위험도 늦어졌다(폰 0°: 3.8 → 2.5m). 발밑 반폭 0.6m면 놓침이 4번이라 0.75m로 했다(PR #264 다음 PR에 숫자).
        bool edgeOnly = leftEdge > 0f;
        Assert.That(walkingMissed, Is.LessThanOrEqualTo(edgeOnly ? 2 : 0));
        Assert.That(walking, Is.GreaterThanOrEqualTo(edgeOnly ? 2.0f : 3.5f));
        // 스위치로 폰 방향 복도로 돌리면 폰이 차 반대쪽으로 10° 돌아 있을 때 끝만 걸친 차를 놓친다(11/20 5번, 깔때기 6번, 11/20 전 6~9번).
        Assert.That(phoneMissed, Is.LessThanOrEqualTo(edgeOnly ? 6 : 5), "스위치로 폰 방향 복도로 돌려도 예전보다 많이 놓치지 않는다");
    }

    // 11/22 깔때기(성운 요청): 걷는 방향을 잘못 잡았을 때 정면 멈춘 차를 놓치는지. 폰 방향 복도(스위치)를 ±8°·±10° 돌려 방향 오차를 흉내 낸다.
    // 가운데 차(왼쪽 끝 -0.9m)와 끝만 걸친 차(0.1m)의 첫 위험 거리(놓침/20)를 남긴다.
    [TestCase(-0.9f)]
    [TestCase(0.1f)]
    public void FrontCarWithHallwayDirectionError(float leftEdge)
    {
        var text = new System.Text.StringBuilder();
        int centerMissed = 0;
        foreach (float error in new[] { -10f, -8f, 0f, 8f, 10f })
        {
            var (distance, missed) = InPathCar(leftEdge, error, false);
            text.Append($" {error:+0;-0;0}° {distance:F1}m(놓침 {missed})");
            if (leftEdge < 0f) centerMissed += missed;
        }
        Debug.Log($"[방향 오차] 왼쪽 끝 {leftEdge:F1}m 첫 위험:{text} /{Seeds}");
        Assert.That(centerMissed, Is.EqualTo(0), "길 가운데 차는 방향이 10° 틀려도 놓치지 않는다");
    }

    // 11/22 깔때기: 인도 옆 차로(안쪽 옆면이 걷는 길에서 innerSide m)로 차가 마주 온다(11/22 횡단보도 앞 옆 1.05~1.14m 차·오토바이).
    // 위험이 된 시드 수와, 옆 안내(주의 + 오른쪽)가 나간 시드 수를 남긴다. 길 가운데로 오는 차는 CarComingThroughParkingAisleIsImminent가 본다.
    [TestCase(1.0f, 4f)]
    [TestCase(1.5f, 4f)]
    public void CarInSideLaneGetsSideGuidance(float innerSide, float speed)
    {
        detectProbability = 0.75f;
        radialNoise = 0.04f;
        int imminentRuns = 0, sideRuns = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            float carZ = 25f;
            var cars = new List<Footprint> { new Footprint(innerSide, innerSide + CarWidth, carZ, carZ + CarLength) };
            Reset(2600 + seed, 0f, true, false);
            var started = new HashSet<int>();
            while (carZ - player.position.z > 1f)
            {
                RunCycle(cars, started);
                carZ -= speed * Interval;
                cars[0] = new Footprint(innerSide, innerSide + CarWidth, carZ, carZ + CarLength);
            }
            if (started.Count > 0) imminentRuns++;
            if (sideGuided.Count > 0) sideRuns++;
        }
        Debug.Log($"[옆 차로 다가오는 차] 안쪽 옆면 {innerSide:F1}m {speed:F0}m/s: 위험 {imminentRuns}/{Seeds}, 옆 안내 {sideRuns}/{Seeds}");
        // 옆 안내(Left·Right)는 네모 복도(±1.25m) 안 + 깔때기 밖에만 붙는다(#264 규민 리뷰). 안쪽 옆면 1.5m 차는 바닥 지점이 네모 밖이라
        // 옆 안내 대상이 아니다. 대신 위험도 아니어야 한다.
        if (innerSide <= 1f) Assert.That(sideRuns, Is.GreaterThan(0), "네모 안 옆으로 다가오는 차는 옆 안내로 알린다");
        else Assert.That(imminentRuns, Is.EqualTo(0), "네모 밖 옆 차로 차는 위험이 아니다");
    }

    // 8m 걷고 오른쪽으로 90° 꺾는다(반지름 1m, 약 1.2초). 꺾은 길 7m 앞에 멈춘 차가 있다. 원래 길 꺾는 곳 4m 앞에도 멈춘 차가 있다.
    // 꺾은 길 차를 몇 m 앞에서 알리는지, 원래 길 차가 꺾기 시작한 뒤 위험이 되는지(헛경고) 잰다. 폰은 몸과 같이 돈다.
    [TestCase(0f)]
    [TestCase(10f)]
    public void CornerTurnDoesNotDelayNewPath(float yaw)
    {
        var (phoneAhead, phoneMissed, phoneOld) = Corner(yaw, false);
        var (walkingAhead, walkingMissed, walkingOld) = Corner(yaw, true);
        Debug.Log($"[모퉁이] 폰 {yaw:F0}°: 꺾은 길 차 첫 위험 폰 방향 복도 {phoneAhead:F1}m(놓침 {phoneMissed}) → 걷는 방향 복도 {walkingAhead:F1}m(놓침 {walkingMissed}), " +
            $"꺾은 뒤 원래 길 차 위험 {phoneOld}번 → {walkingOld}번 /{Seeds}");
        Assert.That(walkingMissed, Is.EqualTo(0));
        Assert.That(walkingAhead, Is.GreaterThanOrEqualTo(phoneAhead - 0.3f));
        Assert.That(walkingOld, Is.LessThanOrEqualTo(phoneOld));
    }

    private (float ahead, int missed, int oldStarts) Corner(float yaw, bool walkingCorridor)
    {
        detectProbability = 0.75f;
        radialNoise = 0.04f;
        float cornerX = CornerRadius, cornerZ = CornerAt + CornerRadius; // 꺾은 뒤 길은 z = cornerZ, +x 방향
        var newPathCar = new Footprint(cornerX + 7f, cornerX + 7f + CarLength, cornerZ - CarWidth / 2f, cornerZ + CarWidth / 2f);
        var oldPathCar = new Footprint(-CarWidth / 2f, CarWidth / 2f, CornerAt + 4f, CornerAt + 4f + CarLength);
        var cars = new List<Footprint> { newPathCar, oldPathCar };
        float sum = 0f;
        int missed = 0, oldStarts = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(700 + seed, yaw, walkingCorridor, true);
            var started = new HashSet<int>();
            var oldIds = new HashSet<int>();
            float first = -1f;
            while (newPathCar.xMin - player.position.x > 1f && first < 0f)
            {
                started.Clear();
                RunCycle(cars, started);
                if (traveled < CornerAt) continue; // 꺾기 전 원래 길 차 위험은 맞는 경고다
                foreach (int id in started)
                {
                    WorldTrack t = tracker.GetAllTracks().Find(x => x.id == id);
                    if (t == null) continue;
                    if (t.position.x > cornerX + 3f) { if (first < 0f) first = newPathCar.xMin - player.position.x; }
                    else oldIds.Add(id);
                }
            }
            oldStarts += oldIds.Count > 0 ? 1 : 0;
            if (first < 0f) missed++;
            else sum += first;
        }
        return (sum / Mathf.Max(1, Seeds - missed), missed, oldStarts);
    }

    private float SideRow(float nearBumper, float yaw, bool walkingCorridor)
    {
        detectProbability = 0.5f; // 11/13: 대상 탐지의 58%가 땅을 못 찾아 버려졌다
        radialNoise = 0.08f;
        var cars = new List<Footprint>();
        float far = AisleWidth - nearBumper;
        for (float z = 4f; z <= 60f; z += CarSpacing)
        {
            cars.Add(new Footprint(nearBumper, nearBumper + CarLength, z - CarWidth / 2f, z + CarWidth / 2f));
            cars.Add(new Footprint(-far - CarLength, -far, z - CarWidth / 2f, z + CarWidth / 2f));
        }

        int total = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(seed, yaw, walkingCorridor, false);
            var started = new HashSet<int>();
            while (player.position.z < 40f) RunCycle(cars, started);
            total += started.Count;
        }
        return total / (float)Seeds;
    }

    private (float distance, int missed) InPathCar(float leftEdge, float yaw, bool walkingCorridor)
    {
        detectProbability = 0.75f;
        radialNoise = 0.04f;
        var cars = new List<Footprint> { new Footprint(leftEdge, leftEdge + CarWidth, 20f, 20f + CarLength) };
        float sum = 0f;
        int missed = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(500 + seed, yaw, walkingCorridor, false);
            var started = new HashSet<int>();
            float first = -1f;
            while (20f - player.position.z > 1f && first < 0f)
            {
                RunCycle(cars, started);
                if (started.Count > 0) first = 20f - player.position.z;
            }
            if (first < 0f) missed++;
            else sum += first;
        }
        return (sum / Mathf.Max(1, Seeds - missed), missed);
    }

    private void Reset(int seed, float yaw, bool walkingCorridor, bool turn)
    {
        now = 10f;
        random = new System.Random(seed);
        tracker = new WorldTracker(() => now);
        tracker.SetDetectionInterval(Interval);
        publisher = new HazardEventPublisher { UseWalkingDirection = walkingCorridor };
        publisher.ObservedMaxAgeSeconds = tracker.StillLostTimeoutSeconds;
        publisher.HazardChanged += e =>
        {
            if (e.Change != HazardChange.Cleared && e.Level == HazardLevel.Imminent && e.PreviousLevel != HazardLevel.Imminent)
            {
                imminentStarted.Add(e.TrackId);
                imminentStartCount++;
            }
            if (e.Change != HazardChange.Cleared && e.Level == HazardLevel.Caution && e.PathSide != PathSide.OnPath && !e.IsStatic)
                sideGuided.Add(e.TrackId);
        };
        sideGuided.Clear();
        phoneYaw = yaw;
        turnAtCorner = turn;
        traveled = 0f;
        elapsed = 0f;
        imminentStartCount = 0;
        MovePlayer(0f);
    }

    // 11/21 필로티 주차장(차 3대가 1~3m 앞): 서서 폰을 좌우로 돌리면 같은 차가 새 트랙으로 계속 다시 잡혀
    // 3분에 차 트랙이 #90까지 올라가고 위험 시작이 29번, 화면에 모형이 8개까지 떴다.
    // 나란히 선 주차 차 3대(2.5m 간격, 범퍼 2.5m 앞) 앞에 서서 폰을 ±35°로 6초마다 왕복하며 30초 동안 본다.
    private float panAmplitude;
    private float elapsed;
    private int imminentStartCount;

    // #240 가까운 차 트랙 유지(WorldTracker.KeepCloseCars) 끔 → 켬: 트랙 27.9 → 6.6개, 위험 시작 10.3 → 6.1번, 화면 동시 5.6 → 3.2개.
    [Test]
    public void PanningAtCloseParkedCarsKeepsOneTrackPerCar()
    {
        bool keep = WorldTracker.KeepCloseCars;
        WorldTracker.KeepCloseCars = false;
        var (oldTracks, oldStarts, oldShown) = PanAtParkedCars(2.5f, 2.5f);
        WorldTracker.KeepCloseCars = true;
        var (tracks, starts, maxShown) = PanAtParkedCars(2.5f, 2.5f);
        WorldTracker.KeepCloseCars = keep;
        Debug.Log($"[필로티 주차] 차 3대 앞 2.5m에서 폰 좌우 30초: 차 트랙 {oldTracks:F1} → {tracks:F1}개, 위험 시작 {oldStarts:F1} → {starts:F1}번, " +
            $"화면에 동시에 {oldShown:F1} → {maxShown:F1}개");
        Assert.That(tracks, Is.LessThanOrEqualTo(10f));
        // 11/23 느린 차 오래 기억(WorldTracker.KeepsLikeStill): 트랙 6.6 → 5.9개(번호 바뀜 줄어듦), 위험 시작 5.8 → 7.1번, 화면 동시 3.2개 그대로.
        // 늘어난 위험 시작은 기억해 둔 같은 트랙이 폰을 다시 돌려 볼 때 다시 위험에 들어간 것이라, 새 트랙마다 나오던 "처음" 음성은 오히려 줄어든다.
        Assert.That(starts, Is.LessThanOrEqualTo(7.5f));
        Assert.That(maxShown, Is.InRange(2.5f, 4f), "차 3대가 대략 3개로 보인다(옆 차끼리 합쳐지지 않는다)");
    }

    // #240 유지 규칙의 안전 확인: 멀리서 먼저 잡힌 차는 자기 트랙이 있어서 그대로다.
    // 나란히 선 차 3대 중 정면 가운데 차로 걸어갈 때, 그 차를 몇 m에서 처음 위험으로 알리는지(유지 규칙 끔과 같아야 한다).
    [TestCase(2.3f)]
    [TestCase(2.5f)]
    public void WalkingToMiddleOfThreeCarsIsImminent(float spacing)
    {
        bool keep = WorldTracker.KeepCloseCars;
        WorldTracker.KeepCloseCars = false;
        var (offDistance, offMissed) = WalkToMiddleCar(spacing);
        WorldTracker.KeepCloseCars = true;
        var (distance, missed) = WalkToMiddleCar(spacing);
        WorldTracker.KeepCloseCars = keep;
        Debug.Log($"[가운데 차] 간격 {spacing:F1}m: 첫 위험 유지 끔 {offDistance:F1}m(놓침 {offMissed}) → 켬 {distance:F1}m(놓침 {missed})/{Seeds}");
        Assert.That(missed, Is.LessThanOrEqualTo(offMissed));
        Assert.That(distance, Is.GreaterThanOrEqualTo(offDistance - 0.3f));
    }

    // #240 유지 규칙의 안전 확인: 폭 5m 주차 통로 가운데로 마주 오는 차가 옆 주차 차 트랙에 흡수되지 않는다.
    [TestCase(3f)]
    [TestCase(5f)]
    public void CarComingThroughParkingAisleIsImminent(float speed)
    {
        bool keep = WorldTracker.KeepCloseCars;
        WorldTracker.KeepCloseCars = false;
        var (offDistance, offMissed) = AisleOncoming(speed);
        WorldTracker.KeepCloseCars = true;
        var (distance, missed) = AisleOncoming(speed);
        WorldTracker.KeepCloseCars = keep;
        Debug.Log($"[통로 다가오는 차] {speed:F0}m/s: 첫 위험 유지 끔 {offDistance:F1}m(놓침 {offMissed}) → 켬 {distance:F1}m(놓침 {missed})/{Seeds}");
        Assert.That(missed, Is.LessThanOrEqualTo(offMissed));
        Assert.That(distance, Is.GreaterThanOrEqualTo(offDistance - 0.5f));
    }

    // 11/21: 폭 5m 주차 통로 가운데로 천천히(1.5m/s, 시속 5.4km) 오는 차. 예전(다가옴 기준 2m/s)에는 20번 중 17번 위험으로 못 알렸다.
    // 길 한가운데 차는 사용자 쪽으로 1.2m/s부터 다가옴으로 본다(HazardEvaluator.SlowCarApproachSpeed). 놓침 3번, 첫 위험 약 5m.
    // 1.0m/s 차는 기록만 한다(놓침 18 → 13번).
    [Test]
    public void SlowCarInParkingAisleIsImminent()
    {
        var (distance, missed) = AisleOncoming(1.5f);
        var (slowerDistance, slowerMissed) = AisleOncoming(1f);
        Debug.Log($"[통로 느린 차] 1.5m/s: 첫 위험 {distance:F1}m(놓침 {missed}/{Seeds}), 1.0m/s: {slowerDistance:F1}m(놓침 {slowerMissed}/{Seeds})");
        Assert.That(missed, Is.LessThanOrEqualTo(4));
        Assert.That(distance, Is.GreaterThanOrEqualTo(4f));
    }

    private (float distance, int missed) WalkToMiddleCar(float spacing)
    {
        detectProbability = 0.75f;
        radialNoise = 0.04f;
        float sum = 0f;
        int missed = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            var cars = new List<Footprint>();
            for (int i = -1; i <= 1; i++) cars.Add(new Footprint(i * spacing - CarWidth / 2f, i * spacing + CarWidth / 2f, 12f, 12f + CarLength));
            Reset(1500 + seed, 0f, true, false);
            var started = new HashSet<int>();
            float first = -1f;
            while (12f - player.position.z > 1f && first < 0f)
            {
                started.Clear();
                RunCycle(cars, started);
                foreach (int id in started)
                {
                    WorldTrack t = tracker.GetAllTracks().Find(x => x.id == id);
                    if (t != null && Mathf.Abs(t.position.x) < 1.2f) { first = 12f - player.position.z; break; }
                }
            }
            if (first < 0f) missed++;
            else sum += first;
        }
        return (sum / Mathf.Max(1, Seeds - missed), missed);
    }

    // 폭 5m 통로(양쪽 주차 차 범퍼가 ±2.5m), 사용자는 가운데를 걷고, 차가 통로 가운데로 마주 온다.
    private (float distance, int missed) AisleOncoming(float speed)
    {
        detectProbability = 0.75f;
        radialNoise = 0.04f;
        float sum = 0f;
        int missed = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            var cars = new List<Footprint>();
            for (float z = 4f; z <= 40f; z += CarSpacing)
            {
                cars.Add(new Footprint(2.5f, 2.5f + CarLength, z - CarWidth / 2f, z + CarWidth / 2f));
                cars.Add(new Footprint(-2.5f - CarLength, -2.5f, z - CarWidth / 2f, z + CarWidth / 2f));
            }
            float carZ = 22f;
            cars.Add(new Footprint(-0.6f, 1.2f, carZ, carZ + CarLength));
            int mover = cars.Count - 1;
            Reset(1300 + seed, 0f, true, false);
            var started = new HashSet<int>();
            float first = -1f;
            while (carZ - player.position.z > 1f && first < 0f)
            {
                started.Clear();
                RunCycle(cars, started);
                carZ -= speed * Interval;
                cars[mover] = new Footprint(-0.6f, 1.2f, carZ, carZ + CarLength);
                foreach (int id in started)
                {
                    WorldTrack t = tracker.GetAllTracks().Find(x => x.id == id);
                    if (t != null && Mathf.Abs(t.position.x - 0.3f) < 1.2f && Mathf.Abs(t.position.z - carZ) < 3f) { first = carZ - player.position.z; break; }
                }
            }
            if (first < 0f) missed++;
            else sum += first;
        }
        return (sum / Mathf.Max(1, Seeds - missed), missed);
    }

    private (float tracks, float starts, float maxShown) PanAtParkedCars(float bumper, float spacing)
    {
        detectProbability = 0.75f;
        radialNoise = 0.04f;
        var cars = new List<Footprint>();
        for (int i = -1; i <= 1; i++)
            cars.Add(new Footprint(i * spacing - CarWidth / 2f, i * spacing + CarWidth / 2f, bumper, bumper + CarLength));

        float trackSum = 0f, startSum = 0f, shownSum = 0f;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(900 + seed, 0f, true, false);
            panAmplitude = 35f;
            var ids = new HashSet<int>();
            var started = new HashSet<int>();
            int maxShown = 0;
            while (elapsed < 30f)
            {
                RunCycle(cars, started);
                int shown = 0;
                foreach (WorldTrack t in tracker.GetAllTracks())
                {
                    ids.Add(t.id);
                    if (t.visualsSpawned) shown++;
                }
                maxShown = Mathf.Max(maxShown, shown);
            }
            trackSum += ids.Count;
            startSum += imminentStartCount;
            shownSum += maxShown;
            panAmplitude = 0f;
        }
        return (trackSum / Seeds, startSum / Seeds, shownSum / Seeds);
    }

    // 걸은 거리(traveled)로 사용자 위치와 몸 방향을 정한다. 폰은 몸 방향보다 phoneYaw°만큼 돌아 있다.
    // 꺾을 때는 CornerAt m 걷고 반지름 CornerRadius m로 오른쪽 90°를 돈 뒤 +x로 걷는다.
    private const float CornerAt = 8f;
    private const float CornerRadius = 1f;
    private float traveled;
    private float phoneYaw;
    private bool turnAtCorner;

    private void MovePlayer(float dt)
    {
        elapsed += dt;
        if (panAmplitude > 0f)
        {
            // 서서 폰만 좌우로 돌린다(6초 왕복).
            player.position = new Vector3(0f, EyeHeight, 0f);
            player.rotation = Quaternion.Euler(0f, panAmplitude * Mathf.Sin(2f * Mathf.PI * elapsed / 6f), 0f);
            return;
        }
        traveled += WalkSpeed * dt;
        float x, z, heading;
        float arc = Mathf.PI / 2f * CornerRadius;
        if (!turnAtCorner || traveled <= CornerAt) { x = 0f; z = traveled; heading = 0f; }
        else if (traveled <= CornerAt + arc)
        {
            float theta = (traveled - CornerAt) / CornerRadius;
            x = CornerRadius - CornerRadius * Mathf.Cos(theta);
            z = CornerAt + CornerRadius * Mathf.Sin(theta);
            heading = theta * Mathf.Rad2Deg;
        }
        else { x = CornerRadius + (traveled - CornerAt - arc); z = CornerAt + CornerRadius; heading = 90f; }
        player.position = new Vector3(x, EyeHeight, z);
        player.rotation = Quaternion.Euler(0f, heading + phoneYaw, 0f);
    }

    // 주기 시작에 캡처하고, 주기 동안 사용자가 걸으며 매 프레임 판정하고, 주기 끝에 관측을 넣는다.
    private void RunCycle(List<Footprint> cars, HashSet<int> started)
    {
        List<Observation> captured = Observe(cars);
        int frames = Mathf.Max(1, Mathf.RoundToInt(Interval / FrameTime));
        float dt = Interval / frames;
        for (int i = 0; i < frames; i++)
        {
            now += dt;
            MovePlayer(dt);
            tracker.ExtrapolateMovingTracks(dt);
            Tick(started);
        }

        foreach (Observation o in captured)
        {
            var (track, _) = tracker.Update(DetectionLabels.Car, o.point, false, player.position, Interval, o.box, o.range, 0.8f, 0f);
            if (track.state == WorldTrackState.Confirmed && !track.visualsSpawned && Vector3.Distance(track.position, player.position) <= SpawnDistance)
                track.visualsSpawned = true;
        }
        tracker.UpdateStatesAndRemove(30f, player.position, null);
        Tick(started);
    }

    private void Tick(HashSet<int> started)
    {
        imminentStarted.Clear();
        publisher.Tick(tracker.GetAllTracks(), player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now, false, false);
        foreach (int id in imminentStarted) started.Add(id);
    }

    private List<Observation> Observe(List<Footprint> cars)
    {
        var observations = new List<Observation>();
        foreach (Footprint car in cars)
        {
            if (random.NextDouble() > detectProbability) continue;
            if (TryObserve(car, out Observation o)) observations.Add(o);
        }
        for (int i = observations.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (observations[i], observations[j]) = (observations[j], observations[i]);
        }
        return observations;
    }

    // 차 바닥 사각형을 폰 화면에 투영해 상자를 만들고, 상자 맨 아래 줄 광선으로 바닥 지점을 고른다(DetectionFrameProcessor.SampleGround).
    private bool TryObserve(Footprint car, out Observation observation)
    {
        observation = default;
        Vector3 eye = Flat(player.position);
        Vector3 forward = Flat(player.forward).normalized;
        Vector3 right = Flat(player.right).normalized;

        float uMin = float.MaxValue, uMax = float.MinValue, nearest = float.MaxValue;
        bool cutLeft = false, cutRight = false, any = false;
        const int steps = 24;
        for (int i = 0; i <= steps; i++)
        {
            float tx = Mathf.Lerp(car.xMin, car.xMax, i / (float)steps);
            float tz = Mathf.Lerp(car.zMin, car.zMax, i / (float)steps);
            Consider(new Vector3(tx, 0f, car.zMin));
            Consider(new Vector3(tx, 0f, car.zMax));
            Consider(new Vector3(car.xMin, 0f, tz));
            Consider(new Vector3(car.xMax, 0f, tz));
        }
        if (!any) return false;

        void Consider(Vector3 p)
        {
            Vector3 offset = p - eye;
            float ahead = Vector3.Dot(offset, forward);
            float side = Vector3.Dot(offset, right);
            if (ahead < 0.3f)
            {
                if (side > 0f) cutRight = true; else cutLeft = true;
                return;
            }
            if (side > TanHalfWidth * ahead) { cutRight = true; return; }
            if (side < -TanHalfWidth * ahead) { cutLeft = true; return; }
            any = true;
            float u = side / ahead;
            uMin = Mathf.Min(uMin, u);
            uMax = Mathf.Max(uMax, u);
            nearest = Mathf.Min(nearest, ahead);
        }

        if (cutLeft) uMin = -TanHalfWidth;
        if (cutRight) uMax = TanHalfWidth;
        // 화면 아래 끝보다 가까운 바닥은 안 보인다. 그때 상자 아래 끝은 화면 아래 끝이다.
        float bottom = Mathf.Max(nearest, EyeHeight / TanHalfHeight);

        var samples = new List<Vector3>();
        foreach (float t in new[] { 0.2f, 0.5f, 0.8f })
        {
            float u = Mathf.Lerp(uMin, uMax, t);
            samples.Add(eye + right * (u * bottom) + forward * bottom);
        }
        float extended = bottom * 0.93f;
        samples.Add(eye + right * ((uMin + uMax) / 2f * extended) + forward * extended);
        samples.Sort((a, b) => Flat(a - eye).magnitude.CompareTo(Flat(b - eye).magnitude));
        Vector3 ground = samples[samples.Count / 2]; // 짝수면 먼 쪽(앱과 같음)

        Vector3 flat = ground - eye;
        float distance = flat.magnitude;
        if (distance > MaxDistance) return false;
        Vector3 radial = flat / distance;
        Vector3 lateral = new Vector3(radial.z, 0f, -radial.x);
        ground = eye + radial * (distance * (1f + radialNoise * Gaussian())) + lateral * (LateralNoise * Gaussian());

        float yMax = Mathf.Min(1f, 0.5f + EyeHeight / bottom / (2f * TanHalfHeight));
        float yMin = 0.5f + (EyeHeight - CarHeight) / (nearest + CarLength) / (2f * TanHalfHeight);
        float xMin = Mathf.Clamp01(0.5f + uMin / (2f * TanHalfWidth));
        float xMax = Mathf.Clamp01(0.5f + uMax / (2f * TanHalfWidth));
        observation = new Observation
        {
            point = ground,
            box = Rect.MinMaxRect(xMin, yMin, xMax, yMax),
            range = Mathf.Sqrt(distance * distance + EyeHeight * EyeHeight),
        };
        return true;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private float Gaussian()
    {
        double u1 = 1.0 - random.NextDouble();
        double u2 = random.NextDouble();
        return (float)(System.Math.Sqrt(-2.0 * System.Math.Log(u1)) * System.Math.Cos(2.0 * System.Math.PI * u2));
    }
}
