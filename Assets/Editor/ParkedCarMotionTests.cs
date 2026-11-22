using NUnit.Framework;
using UnityEngine;

// #220: 11/18 밤 걷기에서 주차된 차가 "다가오는 차" 위험이 된 두 가지 경우를 재현한다.
//   1. 한 번 본 먼 차 트랙에 다음 관측의 더 가까운 다른 차가 붙어 위치가 뛰었다(car#6·#80).
//   2. 주차 차 위치가 관측 간격(약 0.25~0.3초)마다 조금씩 밀려 연속 두 관측 사이 속도가 2m/s를 넘었다(car#2·#13).
// 다가오는 차는 예전처럼 관측 3번에 위험이어야 한다(ParkedRowSimulationTests.OncomingCarIsStillImminent도 같이 본다).
public class ParkedCarMotionTests
{
    private const float HallwayLength = 15f;
    private const float HallwayHalfWidth = 1.25f;
    private const float StaticImminentDistance = 5f;

    private float now;
    private WorldTracker tracker;
    private GameObject playerObject;
    private Transform player;

    [SetUp]
    public void SetUp()
    {
        now = 10f;
        tracker = new WorldTracker(() => now);
        tracker.SetDetectionInterval(0.3f);
        playerObject = new GameObject("#220 Player");
        player = playerObject.transform;
        player.position = Vector3.zero;
        player.rotation = Quaternion.identity;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    // car#6: 12.6m 먼 차(상자 높이 0.05)를 한 번 본 뒤 0.6초 뒤 8.1m 앞 다른 차(상자 높이 0.12)가 잡혔다.
    // 상자 높이 × 거리가 1.54배라 다른 차다. 예전에는 4.5m 떨어져도 한 번 본 차의 넓은 범위 안이라 같은 차로 이었다.
    [Test]
    public void FarCarTrackDoesNotTakeNearerOtherCar()
    {
        var (far, _) = tracker.Update(DetectionLabels.Car, new Vector3(0.5f, 0f, 12.6f), false, player.position, 0f, Rect.MinMaxRect(0.45f, 0.53f, 0.55f, 0.58f), 12.6f);
        now += 0.6f;
        var (near, isNew) = tracker.Update(DetectionLabels.Car, new Vector3(1f, 0f, 8.1f), false, player.position, 0f, Rect.MinMaxRect(0.4f, 0.49f, 0.7f, 0.61f), 8.1f);

        Assert.IsTrue(isNew, "다른 차는 새 트랙");
        Assert.AreNotSame(far, near);
        Assert.AreEqual(1, far.hitCount);
        Assert.That(far.velocity.magnitude, Is.LessThan(0.01f), "먼 차 트랙은 뛰지 않는다");
    }

    // 11/19 찬빈 걷기 영상: 같은 8m 자리에 차 모델이 두 대 겹쳐 나왔다("자동차 8m" 두 개).
    // 같은 차라도 가려지거나 상자가 흔들리면 상자 높이 × 거리가 1.45배를 넘을 수 있다. 위치가 기본 거리(1.2m) 안이면
    // 옮겨 붙은 게 아니라 같은 자리이므로 크기로 막지 않는다. 막으면 같은 자리에 새 트랙(분신)이 생긴다.
    [Test]
    public void SameSpotWithChangedBoxSizeStaysOneTrack()
    {
        WorldTrack parked = null;
        for (int i = 0; i < 4; i++)
        {
            parked = tracker.Update(DetectionLabels.Car, new Vector3(0.2f, 0f, 8f), false, player.position, 0f, Rect.MinMaxRect(0.4f, 0.5f, 0.6f, 0.6f), 8f).track;
            now += 0.3f;
        }
        // 같은 자리, 상자 높이만 0.1 → 0.17 (1.7배)
        var (same, isNew) = tracker.Update(DetectionLabels.Car, new Vector3(0.4f, 0f, 8.3f), false, player.position, 0f, Rect.MinMaxRect(0.38f, 0.46f, 0.62f, 0.63f), 8.3f);

        Assert.IsFalse(isNew, "같은 자리 관측은 새 트랙(분신)을 만들지 않는다");
        Assert.AreSame(parked, same);
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
    }

    // 11/22 성운 걷기: 서 있는 차가 8m 앞에서 시선 방향으로 1~2m 튀고 상자도 바뀌어 car#6·#7·#8 세 트랙(모형 셋)이 됐다.
    // 시선 방향 흔들림은 거리에 비례해(8m면 2m까지) 같은 차로 잇고, #220 크기 검사는 2.5m 넘게 뛸 때만 본다.
    [Test]
    public void ParkedCarDepthJumpStaysOneTrack()
    {
        WorldTrack parked = null;
        for (int i = 0; i < 4; i++)
        {
            parked = tracker.Update(DetectionLabels.Car, new Vector3(0.3f, 0f, 8f), false, player.position, 0f, Rect.MinMaxRect(0.4f, 0.5f, 0.6f, 0.6f), 8f).track;
            now += 0.3f;
        }
        Assert.IsTrue(parked.BehavesStatic, "같은 자리 4번이면 서 있는 차");
        // 1.8m 가깝게 튀고 상자 높이 0.1 → 0.17 (가려짐)
        var (same, isNew) = tracker.Update(DetectionLabels.Car, new Vector3(0.4f, 0f, 6.2f), false, player.position, 0f, Rect.MinMaxRect(0.38f, 0.46f, 0.62f, 0.63f), 6.2f);
        Assert.IsFalse(isNew, "시선 방향으로 튄 같은 차는 새 트랙(분신)이 아니다");
        Assert.AreSame(parked, same);
    }

    // 옆 칸 주차 차(옆으로 2.5m)는 시선 방향 범위를 넓혀도 다른 차다.
    [Test]
    public void ParkedCarBesideIsStillOtherCar()
    {
        WorldTrack parked = null;
        for (int i = 0; i < 4; i++)
        {
            parked = tracker.Update(DetectionLabels.Car, new Vector3(0f, 0f, 8f), false, player.position).track;
            now += 0.3f;
        }
        var (beside, isNew) = tracker.Update(DetectionLabels.Car, new Vector3(2.5f, 0f, 8f), false, player.position);
        Assert.IsTrue(isNew, "옆 칸 차는 새 트랙");
        Assert.AreNotSame(parked, beside);

        Assert.That(WorldTracker.ParkedVehicleDistance(new Vector3(0f, 0f, 8f), new Vector3(0f, 0f, 6.2f), Vector3.zero), Is.LessThan(1.2f), "8m 앞 차가 앞뒤로 1.8m 튐 (2m가 끝)");
        Assert.That(WorldTracker.ParkedVehicleDistance(new Vector3(0f, 0f, 8f), new Vector3(1.3f, 0f, 8f), Vector3.zero), Is.GreaterThan(1.2f), "옆으로 1.3m는 다른 차");
        Assert.That(WorldTracker.ParkedVehicleDistance(new Vector3(0f, 0f, 20f), new Vector3(0f, 0f, 16.5f), Vector3.zero), Is.GreaterThan(1.2f), "앞뒤 범위는 3m까지만");
    }

    // 11/22 성운 걷기: 같은 자리에 bus#4 (0.8, 7.0)와 car#9 (0.8, 7.4)가 따로 생겨 모형 두 개가 겹쳤다.
    // car·truck·bus는 한 트랙으로 잇고, 이름은 가장 많이 잡힌 라벨로 둔다. 오토바이는 따로다.
    [Test]
    public void CarTruckBusFlipIsOneTrackWithMajorityLabel()
    {
        var (track, _) = tracker.Update(DetectionLabels.Car, new Vector3(0.8f, 0f, 7.4f), false, player.position);
        now += 0.3f;
        var (bus, busNew) = tracker.Update(DetectionLabels.Bus, new Vector3(0.8f, 0f, 7.0f), false, player.position);
        Assert.IsFalse(busNew, "같은 자리 버스 라벨은 같은 차");
        Assert.AreSame(track, bus);
        Assert.AreEqual(DetectionLabels.Car, track.label, "같은 표면 처음 이름 유지");
        now += 0.3f;
        tracker.Update(DetectionLabels.Car, new Vector3(0.8f, 0f, 7.2f), false, player.position);
        Assert.AreEqual(DetectionLabels.Car, track.label);
        for (int i = 0; i < 3; i++)
        {
            now += 0.3f;
            tracker.Update(DetectionLabels.Truck, new Vector3(0.8f, 0f, 7.2f), false, player.position);
        }
        Assert.AreEqual(DetectionLabels.Truck, track.label, "트럭으로 더 많이 잡히면 트럭");
        Assert.AreEqual(1, tracker.GetAllTracks().Count);

        now += 0.3f;
        var (moto, motoNew) = tracker.Update(DetectionLabels.Motorcycle, new Vector3(0.8f, 0f, 7.2f), false, player.position);
        Assert.IsTrue(motoNew, "오토바이는 차와 묶지 않는다");
        Assert.AreNotSame(track, moto);
    }

    // 11/23(11/22 밤 성운 걷기): 차 앞에 서서 폰을 돌리면 아직 멈춤으로 확정되기 전인 주차 차가 2초 안에 지워지고
    // 다시 보일 때 새 번호(car#5 → #6 → #7 → #9)로 생겼다. 거의 안 움직이는 차는 멈춘 차처럼 오래 기억해 같은 트랙에 잇는다.
    [Test]
    public void SlowCarOutOfViewFewSecondsKeepsSameTrack()
    {
        var (car, _) = tracker.Update(DetectionLabels.Car, new Vector3(0.5f, 0f, 4f), false, player.position);
        now += 0.3f;
        tracker.Update(DetectionLabels.Car, new Vector3(0.55f, 0f, 4.05f), false, player.position);
        Assert.IsFalse(car.BehavesStatic, "관측 2번이라 아직 멈춤 확정 전");
        Assert.IsTrue(WorldTracker.KeepsLikeStill(car));

        int removed = 0;
        for (int i = 0; i < 20; i++) // 4초 동안 안 보임 (폰을 돌림)
        {
            now += 0.2f;
            tracker.ExtrapolateMovingTracks(0.2f);
            tracker.UpdateStatesAndRemove(50f, player.position, _ => removed++);
        }
        Assert.AreEqual(0, removed, "4초 못 봐도 지우지 않는다");
        Assert.That(Vector3.Distance(car.position, new Vector3(0.55f, 0f, 4.05f)), Is.LessThan(0.3f), "못 보는 동안 미끄러지지 않는다");

        var (again, isNew) = tracker.Update(DetectionLabels.Car, new Vector3(0.5f, 0f, 4.1f), false, player.position);
        Assert.IsFalse(isNew, "다시 보이면 같은 트랙");
        Assert.AreSame(car, again);
    }

    // 진짜 달리는 차는 예전처럼 빨리 정리한다(놓친 뒤 예측하며 1.5초 버팀).
    [Test]
    public void FastCarOutOfViewIsStillRemovedQuickly()
    {
        var (car, _) = tracker.Update(DetectionLabels.Car, new Vector3(0.5f, 0f, 20f), false, player.position);
        now += 0.3f;
        tracker.Update(DetectionLabels.Car, new Vector3(0.5f, 0f, 18.5f), false, player.position); // 5m/s로 다가옴
        Assert.IsFalse(WorldTracker.KeepsLikeStill(car));

        int removed = 0;
        for (int i = 0; i < 25; i++) // 5초
        {
            now += 0.2f;
            tracker.ExtrapolateMovingTracks(0.2f);
            tracker.UpdateStatesAndRemove(50f, player.position, _ => removed++);
        }
        Assert.AreEqual(1, removed, "달리는 차는 몇 초 안에 지운다");
    }

    // 같은 차가 다가오면 상자가 거리에 반비례해 커지므로 그대로 한 트랙이다.
    [Test]
    public void SameCarComingCloserKeepsOneTrack()
    {
        var (first, _) = tracker.Update(DetectionLabels.Car, new Vector3(0.3f, 0f, 12f), false, player.position, 0f, Rect.MinMaxRect(0.4f, 0.5f, 0.6f, 0.55f), 12f);
        now += 0.3f;
        var (second, isNew) = tracker.Update(DetectionLabels.Car, new Vector3(0.3f, 0f, 9f), false, player.position, 0f, Rect.MinMaxRect(0.37f, 0.49f, 0.63f, 0.5567f), 9f);

        Assert.IsFalse(isNew);
        Assert.AreSame(first, second);
        Assert.AreEqual(2, second.hitCount);
    }

    // 화면 아래에 걸려 잘린 상자는 높이가 실제보다 작아 비교하지 않는다. 가까이 다가온 차를 놓치지 않는다.
    [Test]
    public void CutBoxIsNotComparedBySize()
    {
        var (first, _) = tracker.Update(DetectionLabels.Car, new Vector3(0f, 0f, 9f), false, player.position, 0f, Rect.MinMaxRect(0.4f, 0.5f, 0.6f, 0.56f), 9f);
        now += 0.3f;
        var (second, isNew) = tracker.Update(DetectionLabels.Car, new Vector3(0f, 0f, 5f), false, player.position, 0f, Rect.MinMaxRect(0.2f, 0.4f, 0.8f, 1f), 5f);

        Assert.IsFalse(isNew);
        Assert.AreSame(first, second);
    }

    // 상자나 거리를 모르는 관측(시뮬레이션·옛 호출)은 크기로 막지 않는다.
    [Test]
    public void UnknownBoxDoesNotBlockMatching()
    {
        var (first, _) = tracker.Update(DetectionLabels.Car, new Vector3(0.5f, 0f, 12f), false, player.position);
        now += 0.6f;
        var (second, isNew) = tracker.Update(DetectionLabels.Car, new Vector3(1f, 0f, 8f), false, player.position);

        Assert.IsFalse(isNew);
        Assert.AreSame(first, second);
    }

    // car#13: 주차 차 위치가 관측마다 같은 쪽으로 0.5m씩 밀렸다(0.24초 간격, 약 2.1m/s). 연속 두 관측으로는 일관된 움직임이지만
    // 0.72초 동안 1.5m라 7m 거리 흔들림(0.8m)의 2배를 넘지 않는다. 복도 안이니 주의는 맞지만 다가오는 차 위험은 아니다.
    [Test]
    public void DriftWithinNoiseIsNotApproaching()
    {
        WorldTrack track = Observe(new Vector3(0.3f, 0f, 8f), new Vector3(0f, 0f, -0.5f), 0.24f, 4);

        Assert.That(track.velocity.magnitude, Is.GreaterThanOrEqualTo(HazardEvaluator.MinVehicleApproachSpeed), "연속 관측 속도는 기준을 넘는다");
        Assert.AreEqual(HazardDecision.LowTone, Evaluate(track));
    }

    // 다가오는 차(5m/s)는 관측 3번(0.6초에 3m)이면 위험이다. 늦어지지 않는다.
    [Test]
    public void OncomingCarIsImminentOnThirdSighting()
    {
        WorldTrack track = Observe(new Vector3(0.3f, 0f, 12f), new Vector3(0f, 0f, -1.5f), 0.3f, 3);

        Assert.AreEqual(3, track.hitCount);
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    // 탐지가 빠른 폰(0.2초 간격)에서 빠른 차(6.5m/s)도 관측 3번(0.4초에 2.6m)이면 위험이다.
    // 예전에는 7.5m/s였는데 11/20부터 7m/s(HazardEvaluator.MaxCarApproachSpeed)보다 빠른 차는 주의다.
    [Test]
    public void FastCarWithShortIntervalsIsImminentOnThirdSighting()
    {
        WorldTrack track = Observe(new Vector3(0.3f, 0f, 12f), new Vector3(0f, 0f, -1.3f), 0.2f, 3);

        Assert.AreEqual(3, track.hitCount);
        Assert.AreEqual(HazardDecision.Imminent, Evaluate(track));
    }

    // 11/18 밤 car#61: 서 있는 먼 주차 차. 1.7초 동안 거리가 14.0 → 9.0m로 줄었는데 상자 높이는 0.08 → 0.09로 그대로였다
    // (높이 × 거리 비 0.72). 상자를 모르면 예전처럼 "다가오는 차" 위험이다. 로그의 상자·거리·시간을 그대로 넣는다.
    // 위치는 광선 거리와 폰 높이 1.3m로 구한 수평 거리, 사용자는 원점에 서 있다(사용자가 걸은 몫도 차가 온 것으로 본다).
    [TestCase(false, HazardDecision.Imminent)]
    [TestCase(true, HazardDecision.LowTone)]
    public void FarCarWhoseBoxDoesNotGrowIsNotApproaching(bool withBoxes, HazardDecision expected)
    {
        (float ago, float range, Rect box)[] logged =
        {
            (1.7f, 14.0f, Rect.MinMaxRect(0.45f, 0.38f, 0.60f, 0.46f)),
            (1.3f, 13.0f, Rect.MinMaxRect(0.46f, 0.37f, 0.62f, 0.45f)),
            (0.9f, 11.7f, Rect.MinMaxRect(0.39f, 0.34f, 0.54f, 0.43f)),
            (0.4f, 10.3f, Rect.MinMaxRect(0.52f, 0.33f, 0.67f, 0.41f)),
            (0.0f, 9.0f, Rect.MinMaxRect(0.57f, 0.34f, 0.73f, 0.43f)),
        };
        float start = now;
        WorldTrack track = null;
        foreach (var (ago, range, box) in logged)
        {
            now = start + 1.7f - ago;
            float ahead = Mathf.Sqrt(range * range - 1.3f * 1.3f);
            track = withBoxes
                ? tracker.Update(DetectionLabels.Car, new Vector3(0.3f, 0f, ahead), false, player.position, 0f, box, range).track
                : tracker.Update(DetectionLabels.Car, new Vector3(0.3f, 0f, ahead), false, player.position).track;
        }

        Assert.AreEqual(5, track.hitCount, "한 트랙으로 이어진다(연속 두 관측의 크기 검사는 통과)");
        Assert.AreEqual(expected, Evaluate(track));
    }

    private WorldTrack Observe(Vector3 start, Vector3 step, float interval, int count)
    {
        WorldTrack track = null;
        for (int i = 0; i < count; i++)
        {
            if (i > 0) now += interval;
            Vector3 position = start + step * i;
            float range = position.magnitude;
            Rect box = Rect.MinMaxRect(0.4f, 0.5f, 0.6f, 0.5f + 0.6f / range); // 같은 차: 상자 높이 × 거리 일정
            track = tracker.Update(DetectionLabels.Car, position, false, player.position, 0f, box, range).track;
        }
        return track;
    }

    private HazardDecision Evaluate(WorldTrack track)
    {
        return HazardEvaluator.Evaluate(track, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance);
    }
}
