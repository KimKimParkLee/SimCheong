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
    private const float DefaultTanHalfWidth = 0.53f; // 세로 폰 가로 시야 약 ±28°(CPU 이미지 4:3)
    // 11/22: 폰 카메라 텍스처가 1920x1080(16:9)이라 실제 가로 시야가 더 좁을 수 있다(약 ±21°). 길가 주차 줄은 두 시야로 다 본다.
    private const float NarrowTanHalfWidth = 0.39f;
    private float tanHalfWidth = DefaultTanHalfWidth;
    // 11/22: 상자 맨 아래 줄 양 끝 바닥 지점(BoxGroundEdges)을 트래커에 넣는지. 끄면 예전처럼 한 점만 넣는다(비교용).
    private bool useEdges = true;
    private const float EdgeJitter = 0.02f; // 상자 양 끝 흔들림(화면 폭 비율)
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
    private System.Random edgeRandom;
    private readonly List<int> imminentStarted = new List<int>();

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
        public BoxGroundEdges edges;
    }

    [SetUp]
    public void SetUp()
    {
        playerObject = new GameObject("SideParkedCar Player");
        player = playerObject.transform;
        tanHalfWidth = DefaultTanHalfWidth;
        useEdges = true;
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

    // 11/22 걷기(길가 주차 차 car#213·#234): 인도 오른쪽에 길과 나란히 주차된 차 줄을 따라 걷는다.
    // 차 안쪽 옆면이 걷는 길에서 innerSide m, 차 사이 1m. 40m 걷는 동안 위험이 된 트랙 수(시드 평균, 모두 오탐).
    // 끔 = 상자 양 끝 바닥 지점 없이 한 점만(예전), 켬 = 차 몸통 옆 여유(HazardEvaluator.StoppedVehicleSideClearance)·복도 밖 몸통을 본다.
    // 11/22 결과(40m당 위험 시작, 끔 → 켬)
    //   안쪽 옆면 / 폰     0.8m 0°     1.0m 0°     1.0m 10°    1.3m 0°
    //     시야 ±28°       2.55→2.15   2.00→1.70   1.55→1.40   0.95→0.55
    //     시야 ±21°       4.80→3.05   3.25→1.30   1.90→1.70   1.75→0.70
    // 같은 실행에서 길 위 멈춘 차(StoppedCarInPathIsImminent·…InNarrowView)·가운데 차·주차 통로 다가오는 차의 놓침과 첫 위험 거리는 그대로였다.
    // 차 몸통 옆 여유는 걷는 방향 복도일 때만 본다. 폰 방향 복도에서도 보면 폰이 차 반대쪽으로 10° 돈 끝만 걸친 차를 5 → 7번 놓쳤다.
    [TestCase(0.8f, 0f, false)]
    [TestCase(1.0f, 0f, false)]
    [TestCase(1.0f, 10f, false)]
    [TestCase(1.3f, 0f, false)]
    [TestCase(0.8f, 0f, true)]
    [TestCase(1.0f, 0f, true)]
    [TestCase(1.0f, 10f, true)]
    [TestCase(1.3f, 0f, true)]
    public void CurbRowRarelyRaisesCarDanger(float innerSide, float yaw, bool narrowView)
    {
        tanHalfWidth = narrowView ? NarrowTanHalfWidth : DefaultTanHalfWidth;
        useEdges = false;
        float before = CurbRow(innerSide, yaw);
        useEdges = true;
        float after = CurbRow(innerSide, yaw);
        Debug.Log($"[길가 주차 줄] 안쪽 옆면 {innerSide:F1}m, 폰 {yaw:F0}°, 시야 ±{Mathf.Atan(tanHalfWidth) * Mathf.Rad2Deg:F0}°: " +
            $"40m에 위험 양 끝 끔 {before:F2}번 → 켬 {after:F2}번");
        Assert.That(after, Is.LessThanOrEqualTo(before));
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
        Assert.That(walkingMissed, Is.EqualTo(0));
        Assert.That(walking, Is.GreaterThanOrEqualTo(3.5f));
        // 스위치로 폰 방향 복도로 돌리면 폰이 차 반대쪽으로 10° 돌아 있을 때 끝만 걸친 차를 5번 놓친다. 그래도 예전(6~9번)보다 적다.
        Assert.That(phoneMissed, Is.LessThanOrEqualTo(5), "스위치로 폰 방향 복도로 돌려도 예전보다 덜 놓친다");
    }

    // 11/22: 실제 가로 시야가 좁으면(약 ±21°) 길 위 차도 가까이서 옆 끝에 잘린다. 상자 양 끝 바닥 지점을 써도 놓치지 않는지 본다.
    [TestCase(-0.9f, 0f)]
    [TestCase(-0.3f, -10f)]
    [TestCase(0.1f, 0f)]
    [TestCase(0.1f, 10f)]
    [TestCase(0.1f, -10f)]
    public void StoppedCarInPathIsImminentInNarrowView(float leftEdge, float yaw)
    {
        tanHalfWidth = NarrowTanHalfWidth;
        useEdges = false;
        var (before, beforeMissed) = InPathCar(leftEdge, yaw, true);
        useEdges = true;
        var (walking, walkingMissed) = InPathCar(leftEdge, yaw, true);
        Debug.Log($"[길 위 멈춘 차, 좁은 시야] 왼쪽 끝 {leftEdge:F1}m, 폰 {yaw:F0}°: 첫 위험 양 끝 끔 {before:F1}m(놓침 {beforeMissed}) → 켬 {walking:F1}m(놓침 {walkingMissed})/{Seeds}");
        Assert.That(walkingMissed, Is.LessThanOrEqualTo(beforeMissed));
        Assert.That(walking, Is.GreaterThanOrEqualTo(before - 0.3f));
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

    private float CurbRow(float innerSide, float yaw)
    {
        detectProbability = 0.75f;
        radialNoise = 0.08f;
        var cars = new List<Footprint>();
        for (float z = 4f; z <= 60f; z += CarLength + 1f)
            cars.Add(new Footprint(innerSide, innerSide + CarWidth, z, z + CarLength));

        int total = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            Reset(2200 + seed, yaw, true, false);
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
        edgeRandom = new System.Random(seed + 100000); // 양 끝 흔들림은 따로 뽑아, 양 끝을 꺼도 예전과 같은 노이즈가 나오게 한다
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
        };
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
        Assert.That(starts, Is.LessThanOrEqualTo(7f));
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
            var (track, _) = tracker.Update(DetectionLabels.Car, o.point, false, player.position, Interval, o.box, o.range, 0.8f, 0f, useEdges ? o.edges : default);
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
            if (side > tanHalfWidth * ahead) { cutRight = true; return; }
            if (side < -tanHalfWidth * ahead) { cutLeft = true; return; }
            any = true;
            float u = side / ahead;
            uMin = Mathf.Min(uMin, u);
            uMax = Mathf.Max(uMax, u);
            nearest = Mathf.Min(nearest, ahead);
        }

        if (cutLeft) uMin = -tanHalfWidth;
        if (cutRight) uMax = tanHalfWidth;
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
        float scale = 1f + radialNoise * Gaussian();
        Vector3 shift = lateral * (LateralNoise * Gaussian());
        ground = eye + radial * (distance * scale) + shift;

        // 11/22: 상자 맨 아래 줄 양 끝 바닥 지점(DetectionFrameProcessor.GetBottomEdges). 같은 프레임이라 거리·옆 흔들림은 바닥 지점과 같고,
        // 상자 양 끝은 따로 화면 폭의 EdgeJitter만큼 흔들린다. 화면 끝에 잘린 쪽은 화면 끝이다.
        float edgeMin = cutLeft ? uMin : uMin + EdgeJitter * 2f * tanHalfWidth * Gaussian(edgeRandom);
        float edgeMax = cutRight ? uMax : uMax + EdgeJitter * 2f * tanHalfWidth * Gaussian(edgeRandom);
        Vector3 leftEdge = eye + (right * (edgeMin * bottom) + forward * bottom) * scale + shift;
        Vector3 rightEdge = eye + (right * (edgeMax * bottom) + forward * bottom) * scale + shift;

        float yMax = Mathf.Min(1f, 0.5f + EyeHeight / bottom / (2f * TanHalfHeight));
        float yMin = 0.5f + (EyeHeight - CarHeight) / (nearest + CarLength) / (2f * TanHalfHeight);
        float xMin = Mathf.Clamp01(0.5f + uMin / (2f * tanHalfWidth));
        float xMax = Mathf.Clamp01(0.5f + uMax / (2f * tanHalfWidth));
        observation = new Observation
        {
            point = ground,
            box = Rect.MinMaxRect(xMin, yMin, xMax, yMax),
            range = Mathf.Sqrt(distance * distance + EyeHeight * EyeHeight),
            edges = new BoxGroundEdges(leftEdge, rightEdge),
        };
        return true;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private float Gaussian() => Gaussian(random);

    private static float Gaussian(System.Random source)
    {
        double u1 = 1.0 - source.NextDouble();
        double u2 = source.NextDouble();
        return (float)(System.Math.Sqrt(-2.0 * System.Math.Log(u1)) * System.Math.Cos(2.0 * System.Math.PI * u2));
    }
}
