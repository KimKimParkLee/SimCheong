using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// #229: 폰을 빨리 돌릴 때 주차 차가 "다가오는 차" 위험이 되지 않는지.
// 11/19 12:58 캠퍼스 테스트(Flip5)에서 안내가 시작되자마자 제자리에서 몸을 돌리는 동안 서 있는 차로 위험이 4번 시작됐다(car#7~#10).
public class TurningParkedCarTests
{
    private const float HallwayLength = 15f;
    private const float HallwayHalfWidth = 1.25f;
    private const float StaticImminentDistance = 5f;

    private GameObject playerObject;
    private Transform player;

    [SetUp]
    public void SetUp()
    {
        playerObject = new GameObject("#229 Player");
        player = playerObject.transform;
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    // ---------- CameraTurnMeter ----------

    [Test]
    public void StillCameraHasNoTurn()
    {
        var meter = new CameraTurnMeter();
        for (int i = 0; i < 10; i++)
            Assert.That(meter.Record(i * 0.3, Quaternion.Euler(5f, 40f, 0f)), Is.EqualTo(0f).Within(0.01f));
    }

    [Test]
    public void TurningAt33DegreesPerSecondIsFast()
    {
        var meter = new CameraTurnMeter();
        float last = 0f;
        for (int i = 0; i < 6; i++) last = meter.Record(i * 0.3, Quaternion.Euler(0f, -33f * i * 0.3f, 0f));
        // 0.6초 전 프레임과 약 20° 차이
        Assert.That(last, Is.GreaterThan(WorldTracker.FastTurnDegrees));
    }

    // 걸을 때 폰이 좌우 ±5°·위아래 ±3°로 1초에 한 번 흔들리는 정도는 빠른 회전이 아니다.
    [Test]
    public void WalkingSwayIsNotFastTurn()
    {
        var meter = new CameraTurnMeter();
        float max = 0f;
        for (int i = 0; i < 40; i++)
        {
            float t = i * 0.3f;
            float yaw = 5f * Mathf.Sin(2f * Mathf.PI * t);
            float pitch = 10f + 3f * Mathf.Sin(2f * Mathf.PI * 2f * t);
            max = Mathf.Max(max, meter.Record(t, Quaternion.Euler(pitch, yaw, 0f)));
        }
        Assert.That(max, Is.LessThanOrEqualTo(WorldTracker.FastTurnDegrees));
    }

    // 창(0.7초)보다 오래된 프레임은 보지 않는다. 돌기를 멈추면 곧 0이 된다.
    [Test]
    public void OldTurnIsForgotten()
    {
        var meter = new CameraTurnMeter();
        meter.Record(0.0, Quaternion.Euler(0f, 0f, 0f));
        meter.Record(0.3, Quaternion.Euler(0f, 60f, 0f));
        Assert.That(meter.Record(1.1, Quaternion.Euler(0f, 60f, 0f)), Is.EqualTo(0f).Within(0.01f));
    }

    // ---------- 11/19 car#7~#10 그대로 ----------

    // 관측 위치(x,z)·상자·바닥 광선 거리는 [B 위험 시작] 로그 그대로다. 사용자는 제자리에 서 있었다
    // (관측 11개의 거리로 역산한 위치 (-6.94, -3.51), 잔차 0.5m 이하).
    // 카메라 방향은 위험 시작 때 로그의 "방향"(사용자 정면 기준)과 트랙 위치로 역산했다(GeoPlayer는 매 프레임 AR 카메라 방향을 따른다):
    // 51.6초 -53°, 52.2초 -73°, 52.5초 -76°, 53.1초 -69°. 그 앞은 같은 빠르기(초당 약 33°)로 돌던 중으로 본다.
    // 저장된 화면(51.2 → 52.4초)도 길 건너 건물 → 길을 따라 보는 쪽으로 크게 돌았다.
    private static readonly Vector3 LoggedPlayer = new Vector3(-6.94f, 1.36f, -3.51f);

    private struct LoggedObservation
    {
        public float time;
        public string track;
        public Vector2 xz;
        public Rect box;
        public float range;
    }

    private static LoggedObservation Obs(float time, string track, float x, float z, float x0, float x1, float y0, float y1, float range)
    {
        return new LoggedObservation { time = time, track = track, xz = new Vector2(x, z), box = Rect.MinMaxRect(x0, y0, x1, y1), range = range };
    }

    // (프레임 시각, 카메라 방향) — 관측이 없는 프레임도 회전 기록에 넣는다.
    // 시각은 위험 시작 시각에서 관측의 "몇 초 전"을 뺀 값이다(car#7 51.596, car#8 52.192, car#9 52.464, car#10 53.098).
    // 방향은 위 네 시각의 값 사이를 고르게 잇고, 51.596 앞은 초당 33°로 돌던 중으로 본다.
    private static readonly (float time, float yaw)[] LoggedFrames =
    {
        (51.00f, -33f), (51.30f, -43f), (51.59f, -53f), (51.88f, -62.5f), (52.18f, -72.6f), (52.43f, -75.6f), (52.76f, -72.5f), (53.10f, -69f),
    };

    // 로그의 상자는 소수 둘째 자리로 반올림돼 있다. car#8의 첫 두 상자(y0.52~0.61, y0.53~0.60)는 반올림한 값 그대로면
    // "상자 높이 × 거리"(#220)가 0.62배라 이어지지 않는데, 실제로는 이어졌다. 그래서 반올림 범위 안에서 이어지는 값(0.525~0.610, 0.525~0.600)으로 둔다.
    // 한 프레임 안에서 결과가 들어온 순서는 로그에 없다. 로그의 트랙 번호대로 이어지는 순서(새로 생긴 트랙이 마지막)로 둔다.
    private static readonly LoggedObservation[] LoggedObservations =
    {
        Obs(51.30f, "car#7", -15.3f, 5.3f, 0.00f, 0.18f, 0.54f, 0.63f, 12.0f),
        Obs(51.59f, "car#7", -14.2f, 1.4f, 0.00f, 0.21f, 0.52f, 0.65f, 9.0f),
        Obs(51.59f, "car#8", -17.9f, 4.2f, 0.22f, 0.43f, 0.525f, 0.610f, 13.6f),
        Obs(51.88f, "car#8", -16.3f, 1.9f, 0.43f, 0.64f, 0.525f, 0.600f, 10.9f),
        Obs(51.88f, "car#9", -19.7f, 4.1f, 0.60f, 0.76f, 0.52f, 0.58f, 14.9f),
        Obs(52.18f, "car#8", -13.8f, -0.6f, 0.38f, 0.57f, 0.53f, 0.65f, 7.8f),
        Obs(52.18f, "car#9", -15.8f, 0.5f, 0.58f, 0.80f, 0.55f, 0.62f, 9.9f),
        Obs(52.18f, "car#10", -18.1f, 2.0f, 0.76f, 0.92f, 0.54f, 0.60f, 12.5f),
        Obs(52.43f, "car#10", -17.4f, 0.3f, 0.64f, 0.87f, 0.56f, 0.65f, 11.2f),
        Obs(52.43f, "car#9", -14.7f, -1.2f, 0.43f, 0.63f, 0.57f, 0.69f, 8.3f),
        Obs(53.10f, "car#10", -14.5f, -1.1f, 0.38f, 0.58f, 0.56f, 0.69f, 7.6f),
    };

    // 회전을 모르면(예전) 네 트랙 모두 위험이 됐다(로그). 트랙 이어짐은 ReplayLoggedTurn이 로그와 같은지 확인한다.
    // 11/20부터는 회전을 몰라도 넷 다 위험이 아니다. car#7~9는 7m/s(HazardEvaluator.MaxCarApproachSpeed)보다 빠르게(약 10~17m/s) 보였고,
    // car#10은 12.5 → 7.6m 동안 상자 높이 × 거리가 1.32배로 바뀌어 같은 차의 움직임이 아니다(HazardEvaluator.MaxSpanSizeChange).
    [Test]
    public void LoggedTurnWithoutTurnInfoIsBlockedBySpeedAndSize()
    {
        HashSet<string> imminent = ReplayLoggedTurn(useTurn: false);
        Assert.That(imminent, Is.Empty);
    }

    [Test]
    public void LoggedTurnDoesNotStartImminent()
    {
        HashSet<string> imminent = ReplayLoggedTurn(useTurn: true);
        Assert.That(imminent, Is.Empty);
    }

    private HashSet<string> ReplayLoggedTurn(bool useTurn)
    {
        float now = 0f;
        var tracker = new WorldTracker(() => now);
        tracker.SetDetectionInterval(0.3f);
        var meter = new CameraTurnMeter();
        var trackOf = new Dictionary<string, WorldTrack>();
        var imminent = new HashSet<string>();
        player.position = LoggedPlayer;

        foreach (var (time, yaw) in LoggedFrames)
        {
            now = time;
            player.rotation = Quaternion.Euler(0f, yaw, 0f);
            float turn = meter.Record(time, player.rotation);
            foreach (LoggedObservation o in LoggedObservations)
            {
                if (!Mathf.Approximately(o.time, time)) continue;
                var (track, _) = tracker.Update(DetectionLabels.Car, new Vector3(o.xz.x, 0f, o.xz.y), false, player.position, 0f,
                    o.box, o.range, 0.8f, useTurn ? turn : 0f);
                // 로그의 트랙 이름과 같은 트랙으로 이어졌는지 본다(재현이 맞는지).
                foreach (var pair in trackOf)
                {
                    if (pair.Key == o.track) Assert.That(track, Is.SameAs(pair.Value), $"{o.track} {time}초 관측이 다른 트랙으로 갔다");
                    else Assert.That(track, Is.Not.SameAs(pair.Value), $"{o.track} {time}초 관측이 {pair.Key}에 붙었다");
                }
                trackOf[o.track] = track;
            }

            foreach (var pair in trackOf)
            {
                if (Evaluate(pair.Value) == HazardDecision.Imminent) imminent.Add(pair.Key);
            }
        }

        return imminent;
    }

    // ---------- 시뮬레이션: 주차 차 앞에서 제자리로 돌기 ----------

    private const float InferInterval = 0.3f;
    private const int FramesPerCycle = 9;
    private const float FrameTime = InferInterval / FramesPerCycle;
    private const float MaxVisibleDistance = 15f;
    private const float MinVisibleDistance = 2f;
    private const float HalfFovDegrees = 28f;
    private const float DetectProbability = 0.75f;
    private const float RadialNoiseRatio = 0.08f;
    private const float LateralNoise = 0.15f;
    private const int Seeds = 20;

    private float simNow;
    private WorldTracker simTracker;
    private CameraTurnMeter simMeter;
    private System.Random random;

    private void ResetSim(int seed)
    {
        simNow = 10f;
        random = new System.Random(seed);
        simTracker = new WorldTracker(() => simNow);
        simTracker.SetDetectionInterval(InferInterval);
        simMeter = new CameraTurnMeter();
        player.position = new Vector3(0f, 1.5f, 0f);
        player.rotation = Quaternion.identity;
    }

    // 길가에 세로로 댄 차(사용자 왼쪽 5m, 5.5m 간격)와 길 건너 주차장(16m, 2.6m 간격).
    private static List<Vector3> ParkedScene()
    {
        var cars = new List<Vector3>();
        for (float z = -40f; z <= 40f; z += 5.5f) cars.Add(new Vector3(-5f, 0f, z));
        for (float z = -40f; z <= 40f; z += 2.6f) cars.Add(new Vector3(-16f, 0f, z));
        return cars;
    }

    // 뒤(-z)를 1초 보고 서 있다가 오른쪽으로 180° 돌아 앞(+z)을 본 뒤 3초 서 있는 동안, 5m 밖에서 "다가오는 차"로 위험이 된 트랙 수(시드 평균).
    // 돌 때(돌기를 끝내고 1초까지)와 그 뒤 서 있을 때를 나눠 센다. 돌지 않고 처음부터 앞을 보고 서 있을 때도 같이 남긴다.
    // 2026-11-19 결과(시드 고정이라 매번 같다):
    //   초당 60°: 돌 때 0.45 → 0.10번, 초당 35°: 0.35 → 0.10번, 그 뒤 3초는 둘 다 0 → 0번
    // 남은 0.10번(20번 중 2번)은 돌기 전 서 있을 때 두 번 본 12m 차가 거리 흔들림으로 2.4m 뛰어 "혼자 빠른 차"(#169)가 된 것이다.
    // 돌기 시작하며 복도가 그 차 쪽으로 가서 위험이 됐다. 돌 때 찍은 관측 때문이 아니다(먼 거리 흔들림은 따로 다룬다).
    // 11/20 MaxCarApproachSpeed(7m/s) 뒤: 초당 60° 0.10 → 0.00번, 35° 0.15 → 0.05번. 회전 정보가 없을 때의 오탐도 그만큼 줄었다.
    [TestCase(60f)]
    [TestCase(35f)]
    public void TurningInPlaceRarelyStartsImminent(float degreesPerSecond)
    {
        var (turnBefore, standBefore) = TurningFalseApproaches(degreesPerSecond, useTurn: false);
        var (turnAfter, standAfter) = TurningFalseApproaches(degreesPerSecond, useTurn: true);
        var (standOnlyFirst, standOnlyLater) = TurningFalseApproaches(-degreesPerSecond, useTurn: true);
        Debug.Log($"[#229 시뮬] 초당 {degreesPerSecond:F0}°로 제자리 180° 회전, 주차 차 5m 밖 다가옴 위험 평균: " +
            $"돌 때(+1초) {turnBefore:F2} → {turnAfter:F2}번, 그 뒤 3초 {standBefore:F2} → {standAfter:F2}번 " +
            $"| 돌지 않고 처음부터 앞을 보고 서 있으면 같은 시간 동안 {standOnlyFirst:F2}번, 그 뒤 3초 {standOnlyLater:F2}번");
        Assert.That(turnAfter, Is.LessThan(turnBefore));
        Assert.That(turnAfter, Is.LessThanOrEqualTo(0.1f));
        Assert.That(standAfter, Is.LessThanOrEqualTo(standBefore + 0.05f));
    }

    // degreesPerSecond가 음수면 돌지 않고 처음부터 앞(+z)을 보고 서 있는다. 시간 나누기는 그 크기로 돌았을 때와 같다.
    private (float duringTurn, float standing) TurningFalseApproaches(float degreesPerSecond, bool useTurn)
    {
        List<Vector3> parked = ParkedScene();
        int turning = 0, standing = 0;
        bool turns = degreesPerSecond > 0f;
        degreesPerSecond = Mathf.Abs(degreesPerSecond);
        for (int seed = 0; seed < Seeds; seed++)
        {
            ResetSim(seed);
            var turnTracks = new HashSet<int>();
            var standTracks = new HashSet<int>();
            float yaw = turns ? 180f : 360f;
            player.rotation = Quaternion.Euler(0f, yaw, 0f);
            // 돌기 전 1초는 그 방향을 보고 서 있었다(앱에서는 돌기 직전 프레임도 회전 기록에 있다). 이때 위험은 세지 않는다.
            float turnStart = simNow + 1f;
            while (simNow < turnStart) SimCycle(parked, useTurn);

            float turnEnd = simNow + 180f / degreesPerSecond;
            float end = turnEnd + 3f;
            while (simNow < end)
            {
                if (turns) yaw = Mathf.Min(360f, yaw + degreesPerSecond * InferInterval);
                player.rotation = Quaternion.Euler(0f, yaw, 0f);
                SimCycle(parked, useTurn);
                foreach (WorldTrack t in simTracker.GetAllTracks())
                {
                    if (Evaluate(t) != HazardDecision.Imminent || Flat(t.position - player.position).magnitude <= StaticImminentDistance) continue;
                    if (turnTracks.Contains(t.id) || standTracks.Contains(t.id)) continue;
                    if (simNow <= turnEnd + 1f) turnTracks.Add(t.id);
                    else standTracks.Add(t.id);
                }
            }
            turning += turnTracks.Count;
            standing += standTracks.Count;
        }
        return (turning / (float)Seeds, standing / (float)Seeds);
    }

    // #229: 위험 시작 로그에 관측마다 폰 회전 각도와, 돌 때 관측이 있으면 돌지 않을 때 관측 수를 남긴다.
    [Test]
    public void VehicleLineShowsPhoneTurn()
    {
        var track = new WorldTrack { id = 7, label = "car", state = WorldTrackState.Confirmed, lastUpdateTime = 9.7f, hitCount = 2 };
        track.measuredHistory.Add(new Vector3(-15.3f, 0f, 5.3f));
        track.measuredHistoryTimes.Add(9.4f);
        track.measuredHistoryTurns.Add(20f);
        track.measuredHistory.Add(new Vector3(-14.2f, 0f, 1.4f));
        track.measuredHistoryTimes.Add(9.7f);
        track.measuredHistoryTurns.Add(3f);
        var hazard = new HazardEvent(7, HazardChange.Raised, HazardLevel.Imminent, HazardLevel.None, HazardEvidence.Observed, HazardClearReason.None, "car", false,
            9.8f, 0f, 8.7f, Vector3.zero, 10.0, 10.0);

        string line = HazardWarningManager.FormatImminentStart(hazard, track, 10f);

        StringAssert.Contains("안 돌 때 관측 1번 관측 (-15.3,5.3,0.6초전 폰 회전 20°) (-14.2,1.4,0.3초전 폰 회전 3°)", line);
    }

    // 사용자가 뒤를 보다 돌아서는 동안 앞(+z)에서 차가 다가온다. 돌기를 끝낸 뒤 첫 위험 거리가 얼마나 줄어드는지 잰다.
    // 돌 때 관측은 다가옴 근거로 쓰지 않으므로, 멈춘 뒤 관측 3번(빠르고 혼자면 2번)이 필요하다. 그동안 복도 안이면 주의다.
    // 2026-11-19 결과: 초당 60°·35° 모두 5m/s 9.7·9.8m, 10m/s 7.4·7.8m로 그대로다(놓침 1/20도 그대로).
    // 차가 화면에 들어오는 건 돌기 끝 무렵이고, 멈춘 뒤 0.3초면 0.7초 창 안의 회전이 15° 아래로 내려간다.
    // 11/20: 7m/s(HazardEvaluator.MaxCarApproachSpeed)보다 빠르게 보이면 주의로만 알려서 5m/s 7.7m(놓침 3)다.
    //   위치 흔들림(8%)으로 5m/s 차가 빠르게 찍힐 때가 있어서 5m/s도 조금 늦어졌다. 10m/s는 위험이 아니라서 뺐다.
    [TestCase(5f, 60f, 6f)]
    [TestCase(5f, 35f, 6f)]
    public void OncomingCarAfterTurnIsStillImminent(float speed, float degreesPerSecond, float minDistance)
    {
        var (before, missedBefore) = OncomingAfterTurn(speed, degreesPerSecond, useTurn: false);
        var (after, missedAfter) = OncomingAfterTurn(speed, degreesPerSecond, useTurn: true);
        Debug.Log($"[#229 시뮬] 초당 {degreesPerSecond:F0}°로 돌아서는 동안 {speed:F0}m/s로 다가오는 차: 첫 위험 평균 {before:F1}m(놓침 {missedBefore}) → {after:F1}m(놓침 {missedAfter})/{Seeds}");
        Assert.That(after, Is.GreaterThanOrEqualTo(minDistance));
        Assert.That(missedAfter, Is.LessThanOrEqualTo(missedBefore + 1));
    }

    private (float distance, int missed) OncomingAfterTurn(float speed, float degreesPerSecond, bool useTurn)
    {
        float sum = 0f;
        int missed = 0;
        for (int seed = 0; seed < Seeds; seed++)
        {
            ResetSim(3000 + seed);
            float yaw = 180f;
            player.rotation = Quaternion.Euler(0f, yaw, 0f);
            // 돌기 전 1초는 뒤를 보고 서 있었다. 차는 아직 화면 밖이다.
            for (int i = 0; i < 3; i++) SimCycle(new List<Vector3>(), useTurn);
            // 돌기를 끝낼 때 차가 약 15m 앞에 있도록 출발시킨다.
            Vector3 car = new Vector3(0.3f, 0f, 15f + speed * 180f / degreesPerSecond);
            float firstDistance = -1f;
            while (car.z - player.position.z > 1f)
            {
                yaw = Mathf.Min(360f, yaw + degreesPerSecond * InferInterval);
                player.rotation = Quaternion.Euler(0f, yaw, 0f);
                SimCycle(new List<Vector3> { car }, useTurn);
                foreach (WorldTrack t in simTracker.GetAllTracks())
                {
                    if (Evaluate(t) == HazardDecision.Imminent) { firstDistance = car.z - player.position.z; break; }
                }
                if (firstDistance >= 0f) break;
                car += Vector3.back * (speed * InferInterval);
            }
            if (firstDistance < 0f) missed++;
            else sum += firstDistance;
        }
        return (sum / Mathf.Max(1, Seeds - missed), missed);
    }

    // 탐지 한 번: 화면(가로 ±28°, 2~15m)에 보이는 차를 확률적으로 관측하고 거리 흔들림을 넣는다. ParkedRowSimulationTests와 같은 방식이다.
    private void SimCycle(List<Vector3> cars, bool useTurn)
    {
        for (int i = 0; i < FramesPerCycle; i++)
        {
            simNow += FrameTime;
            simTracker.ExtrapolateMovingTracks(FrameTime);
        }

        float turn = simMeter.Record(simNow, player.rotation);
        Vector3 forward = Flat(player.forward).normalized;
        var observations = new List<Vector3>();
        Vector3 eye = player.position;
        foreach (Vector3 car in cars)
        {
            Vector3 flat = new Vector3(car.x - eye.x, 0f, car.z - eye.z);
            float distance = flat.magnitude;
            if (distance < MinVisibleDistance || distance > MaxVisibleDistance) continue;
            if (Vector3.Angle(forward, flat) > HalfFovDegrees) continue;
            if (random.NextDouble() > DetectProbability) continue;

            Vector3 radial = flat / distance;
            Vector3 lateral = new Vector3(radial.z, 0f, -radial.x);
            observations.Add(new Vector3(eye.x, 0f, eye.z)
                + radial * (distance * (1f + RadialNoiseRatio * Gaussian()))
                + lateral * (LateralNoise * Gaussian()));
        }

        for (int i = observations.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (observations[i], observations[j]) = (observations[j], observations[i]);
        }

        foreach (Vector3 observation in observations)
        {
            simTracker.Update(DetectionLabels.Car, observation, false, player.position, 0f, default, 0f, 0f, useTurn ? turn : 0f);
        }
        simTracker.UpdateStatesAndRemove(30f, player.position, null);
    }

    private float Gaussian()
    {
        double u1 = 1.0 - random.NextDouble();
        double u2 = random.NextDouble();
        return (float)(System.Math.Sqrt(-2.0 * System.Math.Log(u1)) * System.Math.Cos(2.0 * System.Math.PI * u2));
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private HazardDecision Evaluate(WorldTrack track)
    {
        return HazardEvaluator.Evaluate(track, player, HallwayLength, HallwayHalfWidth, StaticImminentDistance);
    }
}
