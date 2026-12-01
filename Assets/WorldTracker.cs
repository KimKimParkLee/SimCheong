using UnityEngine;
using System.Collections.Generic;
using System.Linq;

// 트랙 하나가 거쳐가는 생명주기.
// Tentative(막 발견) -> Confirmed(화면에 배치할 만큼 확신) -> Lost(한동안 안 보임) -> 삭제
public enum WorldTrackState { Tentative, Confirmed, Lost, Deleted }

/// <summary>
/// 실제 3D 월드에 배치된(또는 배치 후보인) 장애물 하나를 나타내는 데이터.
/// 이 클래스는 상태만 들고 있고, 판단/갱신 로직은 전부 WorldTracker가 담당한다.
/// </summary>
public class WorldTrack
{
    public int id;
    public string label;
    public Vector3 position;
    public float lastUpdateTime;

    // 라벨 자체로 "절대 안 움직임"이 보장된 것만 true (볼라드, 계단 등).
    // 실제로 움직이는 물체(차 등)가 잠깐 멈춰있는 경우는 이걸로 안 잡고, 아래 BehavesStatic이 대신 잡는다.
    public bool isStatic;

    // 정적 물체가 한 번 확정된 위치를 가지면, 그 이후로는 관측이 흔들려도 위치를 갱신하지 않는다.
    public bool positionConfirmed;

    public int hitCount;

    // 11/23: 계단이면 위쪽·아래쪽(DetectionFrameProcessor.UpdateStairsDirection). 계단이 아니거나 모르면 Unknown.
    // 다른 방향이 연속으로 보인 수(stairsSwitchCount)가 기준을 넘어야 바뀐다(#277 규민 리뷰: 폰을 숙이면 위·아래가 바뀌어 헷갈린다).
    public StairsDirection stairsDirection;
    public StairsDirection stairsSwitchTo;
    public int stairsSwitchCount;

    // 11/22: 바퀴 넷 탈것(car·truck·bus)으로 잡힌 횟수. 같은 차가 프레임마다 car·truck·bus로 바뀌어 잡혀도 한 트랙으로 묶고,
    // label은 가장 많이 잡힌 이름으로 둔다(WorldTracker.VoteLabel).
    public readonly Dictionary<string, int> labelVotes = new Dictionary<string, int>();

    // 화면에 실제로 스폰된 원기둥/라벨 오브젝트들 (스폰 전엔 전부 null)
    public GameObject instance;
    public GameObject labelObj;
    public TextMesh labelText;
    public TextMesh shadowLabelText; // 라벨 뒤에 살짝 겹쳐 그리는 그림자 텍스트 (가독성용)

    public WorldTrackState state = WorldTrackState.Tentative;
    public float lostSince = -1f;

    // "확신 후 배치" 조건(거리 등)을 통과해서, 실제로 화면에 원기둥이 생성됐는지.
    // 이게 true가 되기 전까지는, 트랙은 내부적으로만 존재하고 화면엔 안 보인다(스폰되지 않아도 내부 추적이 이루어짐).
    public bool visualsSpawned = false;

    // 정적 물체 위치 스무딩용: 최근 3개 관측치의 중앙값을 씀 (노이즈 튐 방지)
    public List<Vector3> recentPositions = new List<Vector3>();

    // 동적 물체 전용: 최근 위치 이력. HazardWarningManager가 "이 물체가 나에게 다가오는지",
    // "복도 쪽으로 다가오는 궤적인지"를 판단할 때 이 이력을 사용함.
    public List<Vector3> positionHistory = new List<Vector3>();

    // 관측된 위치가 몇 프레임 연속으로 거의 안 움직였는지 세는 카운터.
    // 라벨과 무관하게, "실제 관측 결과"로 정적 여부를 판단하기 위한 것.
    public int stillFrameCount = 0;

    // 라벨상 정적이거나, 혹은 충분히 오래 안 움직였으면 "정적처럼 행동한다"고 간주.
    // 예: 원래는 동적 라벨(차)인데 계속 정차해있으면, 이 시점부터 정적 취급(위치 고정, 삭제 유예)된다.
    public bool BehavesStatic => isStatic || stillFrameCount >= 3;
    // 최근 관측 기반으로 추정한 속도(m/s). 탐지가 끊겼을 때(Lost), 이 속도로
    // 계속 이동한다고 가정하고 위치를 예측하는 데 쓰인다.
    public Vector3 velocity = Vector3.zero;

    // 스무딩이나 예측이 섞이지 않은 직전 관측 위치. 차량의 속도 추정과 다음 위치 예측에 쓴다.
    public Vector3 lastMeasuredPosition;

    // #145: 차량의 관측 사이 속도(스무딩 전) 최근 두 개와 그 개수. 움직임이 일관된지 볼 때 쓴다(HazardEvaluator).
    public Vector3 lastRawVelocity;
    public Vector3 previousRawVelocity;
    public int rawVelocityCount;

    // #145: 차량의 최근 관측 위치와 시각(스무딩 전). 이 트랙이 떠났다는 자리에서 다른 관측이 나오면
    // 그 자리에 차가 그대로 있다는 뜻이라 움직임을 믿지 않는다(motionContradicted).
    public readonly List<Vector3> measuredHistory = new List<Vector3>();
    public readonly List<float> measuredHistoryTimes = new List<float>();
    // #145: 위 관측마다의 탐지 상자(화면 비율, 위가 0)와 바닥 광선 거리. 모르면 상자 크기 0·거리 0이다.
    // 11/17 걷기에서 주차된 차가 0.7초에 7.6m 다가온다고 잡혔는데, 상자 아래가 가려졌는지·옆 차로 넘어갔는지·폰 기울기 때문인지
    // 위치만으로는 가를 수 없었다. [B 위험 시작]에 같이 남긴다(판정에는 아직 안 쓴다).
    public readonly List<Rect> measuredHistoryBoxes = new List<Rect>();
    public readonly List<float> measuredHistoryRanges = new List<float>();
    // #229: 위 관측마다, 그 프레임을 찍기 전 잠깐 동안 폰이 돈 각도(도, CameraTurnMeter). 모르면 0이다.
    public readonly List<float> measuredHistoryTurns = new List<float>();

    // #205: 마지막 관측의 탐지 신뢰도·상자(화면 비율)·바닥 광선 거리(m). 모든 라벨에 남긴다.
    // 11/18 걷기에서 사람·볼라드 오탐이 많았는데, 로그는 프레임 최고 신뢰도만 있어서 위험이 된 탐지의 신뢰도를 몰랐다.
    public float lastConfidence;
    public Rect lastBox;
    public float lastRange;
    public bool motionContradicted;
    // 처음 본 관측 하나로 의심만 한 상태면, 그 관측의 트랙(contradictedBy)이 다음에 같은 자리(contradictedAt)에 또 보이면 확정하고,
    // 다른 곳에서 보이면(뒤따라오던 차) 푼다(#158 리뷰).
    public WorldTrack contradictedBy;
    public Vector3 contradictedAt;
    public bool contradictionConfirmed;
    // #169: 두 번째 관측 때 주변(WorldTracker.NeighborVehicleRadius)에 다른 차 트랙이 있었는지.
    // 있으면 한 번만 본 트랙에 옆 차 관측이 붙었을 수 있어서, 관측 2번으로 "다가옴"을 판정하지 않는다(HazardEvaluator).
    public bool startedNearOtherVehicle;

    // #145: 차가 멈춘 것으로 판정된 자리. 주차 차 옆을 지나가면 보이는 바닥 지점이 미끄러져 멈춤이 풀리고,
    // 놓쳤을 때 그 속도로 예측돼 "위험"이 났다(11/13 car#277·#436). 이 자리에서 충분히 벗어나기 전까지는 움직임을 믿지 않는다.
    public Vector3? parkedSpot;

    // 사람의 멈춤 판정 기준점(#121). 관측 위치를 시간(약 1초)으로 평균낸 값이다.
    // 서 있는 사람은 위치가 흔들려도 이 점 근처에 머물고, 걷는 사람은 이 점보다 (속도 × 약 1초) 앞서 간다.
    public Vector3 stillAnchor;
    public float stillSince; // 지금 이어지는 "멈춤" 관측이 시작된 시각

    // 마지막으로 긴박 판정을 받은 시각. 긴박이 풀릴 때 잠깐 유지하는 데 쓴다 (HazardEvaluator.ApplyImminentHold).
    public float lastImminentTime = float.NegativeInfinity;
}

/// <summary>
/// 매 프레임 들어오는 원시 탐지 결과(라벨 + 3D 위치)를, 시간에 걸쳐 안정된 "트랙" 목록으로
/// 관리하는 클래스. 핵심 책임은 세 가지:
///   1. 같은 물체의 반복 관측을 하나의 트랙으로 병합 (게이팅)
///   2. 노이즈를 스무딩해서 위치를 안정시킴
///   3. 충분히 안 보인 트랙을 정리(삭제)함
/// "이 트랙을 화면에 그릴지 말지"는 이 클래스의 책임이 아니고 ObstaclePlacer가 담당한다.
/// </summary>
public class WorldTracker
{
    private readonly List<WorldTrack> tracks = new List<WorldTrack>();
    private int nextId = 1;
    private readonly System.Func<float> clock; // 테스트에서 시간을 직접 넣을 수 있게 분리. 기본값은 실제 시간

    public WorldTracker(System.Func<float> clock = null)
    {
        // Time.time은 한 프레임에 최대 0.333초만 늘어난다(Maximum Allowed Timestep). 폰에서 추론 프레임이 1.77초 걸리면
        // 실제 2초가 0.5초로 줄어 속도가 약 4배로 계산된다(B-9). 그래서 실제 시간으로 잰다.
        this.clock = clock ?? (() => Time.realtimeSinceStartup);
    }

    // 같은 라벨의 새 관측이 기존 트랙과 이 거리 이내면 "같은 물체"로 병합한다.
    // 동적 물체는 조금 더 좁게 잡아도 되는데(빠르게 갱신되니까), 정적 물체는
    // 관측 위치가 미세하게 흔들려도 같은 물체로 계속 인식되어야 해서 더 넓게 잡는다.
    private const float staticGating = 1.5f;

    /// <summary>
    /// 11/24: 모든 트랙과 그 기록, 화면 오브젝트를 수평으로 delta만큼 옮긴다. GPS 보정으로 사용자를 옮길 때 같이 불러서
    /// 사용자와 물체 사이 거리·속도를 그대로 둔다(GeoAnchorController.WorldShifted). 속도는 차이라 바꾸지 않는다.
    /// </summary>
    public void Shift(Vector3 delta)
    {
        delta.y = 0f;
        if (delta == Vector3.zero) return;
        foreach (WorldTrack t in tracks)
        {
            t.position += delta;
            t.lastMeasuredPosition += delta;
            t.contradictedAt += delta;
            t.stillAnchor += delta;
            if (t.parkedSpot.HasValue) t.parkedSpot = t.parkedSpot.Value + delta;
            ShiftAll(t.recentPositions, delta);
            ShiftAll(t.positionHistory, delta);
            ShiftAll(t.measuredHistory, delta);
            if (t.instance != null) t.instance.transform.position += delta;
            if (t.labelObj != null) t.labelObj.transform.position += delta;
        }
    }

    private static void ShiftAll(List<Vector3> list, Vector3 delta)
    {
        for (int i = 0; i < list.Count; i++) list[i] += delta;
    }

    /// <summary>
    /// 11/25: 모든 트랙과 그 기록, 화면 오브젝트를 pivot(사용자 위치)을 중심으로 수평으로 degrees만큼(위에서 봐서 시계 방향 +) 돌린다.
    /// 걷는 동안 방향(yaw)을 고칠 때 같이 불러서 사용자 기준 물체의 거리·방향·속도를 그대로 둔다(GeoAnchorController.WorldRotated).
    /// 속도는 방향이 있으므로 같이 돌린다. 높이는 그대로다.
    /// </summary>
    public void Rotate(Vector3 pivot, float degrees)
    {
        if (Mathf.Approximately(degrees, 0f)) return;
        Quaternion turn = Quaternion.Euler(0f, degrees, 0f);
        pivot.y = 0f;
        Vector3 Point(Vector3 p) => RotatePoint(p, pivot, turn);
        foreach (WorldTrack t in tracks)
        {
            t.position = Point(t.position);
            t.lastMeasuredPosition = Point(t.lastMeasuredPosition);
            t.contradictedAt = Point(t.contradictedAt);
            t.stillAnchor = Point(t.stillAnchor);
            if (t.parkedSpot.HasValue) t.parkedSpot = Point(t.parkedSpot.Value);
            RotateAll(t.recentPositions, pivot, turn);
            RotateAll(t.positionHistory, pivot, turn);
            RotateAll(t.measuredHistory, pivot, turn);
            t.velocity = turn * t.velocity;
            t.lastRawVelocity = turn * t.lastRawVelocity;
            t.previousRawVelocity = turn * t.previousRawVelocity;
            if (t.instance != null) t.instance.transform.position = Point(t.instance.transform.position);
            if (t.labelObj != null) t.labelObj.transform.position = Point(t.labelObj.transform.position);
        }
    }

    // 높이(y)는 그대로 두고 수평 위치만 pivot(y 0) 중심으로 돌린다.
    private static Vector3 RotatePoint(Vector3 p, Vector3 pivot, Quaternion turn)
    {
        Vector3 flat = turn * new Vector3(p.x - pivot.x, 0f, p.z - pivot.z);
        return new Vector3(pivot.x + flat.x, p.y, pivot.z + flat.z);
    }

    private static void RotateAll(List<Vector3> list, Vector3 pivot, Quaternion turn)
    {
        for (int i = 0; i < list.Count; i++) list[i] = RotatePoint(list[i], pivot, turn);
    }

    /// <summary>11/23: 아직 임시(Tentative)인 트랙을 바로 확정한다. 발밑 아래쪽 계단처럼 한 번 보고 바로 알려야 하는 관측에만 쓴다(DetectionFrameProcessor).</summary>
    public void ConfirmNow(WorldTrack track)
    {
        if (track != null && track.state == WorldTrackState.Tentative) track.state = WorldTrackState.Confirmed;
    }

    /// <summary>
    /// 11/23: seconds초 안에 관측된 믿을 만한 계단 트랙(확정됐거나 마지막 신뢰도 minConfidence 이상)이 pos에서 수평 radius m 안에 있는지.
    /// 계단 줄무늬를 횡단보도로 잡은 관측을 거를 때 쓴다. custom 모델은 줄무늬 보도블록도 계단으로 잡아서, 횡단보도 줄무늬가 한 번 계단으로
    /// 잡힌 것(임시·낮은 신뢰도)으로 진짜 횡단보도 안내를 지우지 않는다(#277 성운 리뷰).
    /// </summary>
    public bool HasRecentStairsNear(Vector3 pos, float radius, float seconds, float minConfidence)
    {
        float now = clock();
        foreach (WorldTrack t in tracks)
        {
            if (t.label != DetectionLabels.Stairs || now - t.lastUpdateTime > seconds) continue;
            if (t.state != WorldTrackState.Confirmed && t.lastConfidence < minConfidence) continue;
            if (HorizontalDistance(t.position, pos) <= radius) return true;
        }
        return false;
    }

    /// <summary>11/23: seconds초 안에 관측된 계단 트랙 중 pos에서 수평 radius m 안이면서 가장 최근에 본 것(except 제외). 없으면 null.</summary>
    public WorldTrack FindRecentStairsNear(Vector3 pos, float radius, float seconds, WorldTrack except)
    {
        float now = clock();
        WorldTrack found = null;
        foreach (WorldTrack t in tracks)
        {
            if (t == except || t.label != DetectionLabels.Stairs || now - t.lastUpdateTime > seconds) continue;
            if (HorizontalDistance(t.position, pos) > radius) continue;
            if (found == null || t.lastUpdateTime > found.lastUpdateTime) found = t;
        }
        return found;
    }
    private const float dynamicGating = 1.2f;
    // #202: 횡단보도는 길 폭만큼 넓어서, 상자 아래 끝의 바닥 지점(샘플 거리 중앙값)이 탐지마다 옆으로 몇 m씩 옮겨 간다.
    // 1.5m로 묶으면 같은 횡단보도가 여러 트랙으로 갈라지고, C는 트랙마다 한 번씩 말해서 같은 횡단보도를 또 안내한다.
    private const float crosswalkGating = 4f;

    private const int confirmHitCount = 2; // 몇 번 연속 관측돼야 Confirmed로 승격할지 (탈것류는 예외, 아래 참고)
    private const float stillThreshold = 0.3f; // 이 거리 이하로 움직이면 "가만히 있었다"로 판정

    // 탐지 위치의 흔들림(#121). 폰(Z Flip5, 실내)에서 3.5m 앞에 서 있는 사람이 탐지마다 약 0.7m 범위로 흔들렸다.
    // 멀수록 커지므로 거리의 20%로 보되, 걷는 사람과 구분이 안 될 만큼 커지지 않게 0.8m에서 멈춘다.
    private const float positionNoiseRatio = 0.2f;
    private const float maxPositionNoise = 0.8f;
    private const float stillAnchorTimeConstant = 1f; // 사람의 멈춤 기준점이 관측을 따라가는 시간(초)
    private const float stillBreakFactor = 1.25f; // 멈춘 뒤에는 기준의 이 배수를 넘어야 다시 움직인다고 본다. 한 번 튄 관측에 풀리지 않게 한다
    private const float slowWalkSpeed = 0.8f; // 이 속도로 걷는 사람도 흔들림 크기만큼 움직일 시간이 지나야 멈춘 것으로 본다(m/s)

    // 아래 시간 기준값은 탐지 간격 0.5초에 맞춰 정했다. 폰처럼 탐지가 느리면(B-9: 약 2초) 그 비율만큼 늘린다.
    // 줄이지는 않는다. 그보다 느리면 입력 끊김으로 처리되므로 6배(3초 간격)까지만 늘린다.
    // 멈춘 물체만은 비율 대신 놓친 탐지 횟수로 정한다(아래 stillMissedDetections).
    private const float referenceDetectionInterval = 0.5f;
    private const float maxIntervalScale = 6f;
    private float intervalScale = 1f;
    private float detectionInterval = referenceDetectionInterval;
    private float customDetectionInterval = referenceDetectionInterval; // custom 모델이 실제로 돈 결과 사이 간격(#139)

    // #202: 횡단보도 모델이 실제로 돈 결과 사이 간격. 4주기에 한 번 돌아서 Flip5 약 1.2초, Buddy3 약 2초다(#200).
    // 재기 전에는 느린 폰 값을 쓴다. 탐지 간격 상한(3초)의 4배까지 받는다.
    private const float defaultCrosswalkInterval = 2f;
    private const float maxCrosswalkInterval = referenceDetectionInterval * maxIntervalScale * 4f;
    private float crosswalkDetectionInterval = defaultCrosswalkInterval;
    // 두 번째 관측이 다음 횡단보도 주기 안에 와야 "연속"이다. 한 주기를 건너뛰면(간격 2배) 처음부터 다시 센다.
    private const float crosswalkConsecutiveFactor = 1.5f;

    private const float movingLostTimeout = 0.3f; // 움직이는 물체는 한 번만 놓쳐도 Lost로 바꿔 위치 예측을 시작한다
    private const float movingDeleteTimeout = 1.5f; // Lost 뒤 예측하며 버티는 시간 (기존 0.6 → 1.5)
    private const float stillLostTimeout = 3f; // 정적이거나 멈춘 물체는 여유 있게 기다린다
    private const float stillDeleteTimeout = 5f;
    // 탐지가 느리면 멈춘 물체는 이 횟수만큼 놓칠 때까지 기다린다. 비율로 늘리면 2초 간격에 12초 + 20초가 되어,
    // 서 있던 사람이 떠난 자리에 경고가 30초 넘게 남는다(#113 리뷰). 2초 간격이면 6초 + 6초다.
    private const float stillMissedDetections = 3f;

    private const float maxPedestrianSpeed = 2.5f; // 사람 등 차량이 아닌 동적 물체의 최고 속도(m/s, 빠른 걸음~가벼운 달리기)

    // 탐지 지연을 이보다 길게 보정하지 않는다. 입력 끊김 기준과 같은 3초(기준 간격 × 6배)다(#143).
    private const float MaxObservationAge = referenceDetectionInterval * maxIntervalScale;

    // 차량은 추론 한 주기에도 고정 게이팅(1.2m)보다 멀리 움직이므로 속도를 반영해 판단한다.
    private const float maxVehicleSpeed = 17f; // 물리적으로 같은 차로 볼 수 있는 최고 속도(m/s, 약 60km/h)
    private const float vehicleGateSpeedMargin = 0.5f; // 감속·회전으로 예측이 빗나가는 만큼 속도에 비례해 허용
    private const float gateMaxElapsed = 0.6f; // 오래 놓친 트랙의 게이트가 끝없이 넓어지지 않게 하는 상한(초)
    private const float vehicleSingleSightingMaxAge = 1f; // 한 번만 본 차량을 같은 차 후보로 넓게 보는 시간(초). 한두 주기를 놓쳐도 이어지게 한다

    // #145: 11/13 실외 15분 걷기에서 차 "위험" 51번 중 약 31번이 주차 차를 다가오는 차로 본 것이었다(대부분 주차장 통로).
    // 한 번만 본 차는 다음 관측을 6~11m 안에서 같은 차로 받아서(위 maxVehicleSpeed), 탐지가 빠진 사이 옆 주차 차 관측이 붙는다.
    // 주차 칸 간격이 일정해서 옮겨 붙을 때마다 비슷한 속도가 나와 위치만으로는 진짜 달리는 차와 구별되지 않는다.
    // 대신 주차 차는 그 자리에 계속 있으므로, 트랙이 떠났다는 자리에서 곧 다시 탐지된다.
    private const int measuredHistoryLength = 5;
    private const float leftBehindRadius = 0.8f; // 이보다 가까우면 같은 자리. 통로 가운데로 달리는 차와 양옆 주차 차(약 1.5m)는 구별된다
    private const float leftBehindSeconds = 2f; // 이만큼 지난 자리는 보지 않는다. 차가 떠난 뒤 다른 차가 서는 경우와 섞이지 않게 한다

    // 차 길이(약 4.5m)의 절반보다 조금 크게 잡는다. 지나가며 보이는 바닥 지점이 차 앞뒤로 미끄러지는 만큼은 움직임이 아니다.
    // 대신 주차 자리에서 출발한 차는 3m를 벗어날 때까지 "다가옴"이 아니라 주의로 알린다.
    public const float ParkedSpotRadius = 3f;

    /// <summary>멈췄던 차가 다시 움직이는 것처럼 보이지만 아직 주차 자리 근처인지(#145). 이 동안은 움직임을 믿지 않고 예측하지 않는다.</summary>
    public static bool IsNearParkedSpot(WorldTrack t)
    {
        return t.parkedSpot.HasValue && !t.BehavesStatic && IsFastVehicle(t.label)
            && HorizontalDistance(t.lastMeasuredPosition, t.parkedSpot.Value) < ParkedSpotRadius;
    }

    /// <summary>이 거리(m)에서 탐지 위치가 흔들리는 정도(m). 차량이 아닌 동적 물체의 멈춤·다가옴 판정에 쓴다.</summary>
    public static float PositionNoise(float distance) => Mathf.Min(positionNoiseRatio * distance, maxPositionNoise);

    /// <summary>최근 탐지 간격(초)을 알려 준다. OnDeviceDetector가 결과가 올 때마다 부른다.</summary>
    public void SetDetectionInterval(float seconds)
    {
        detectionInterval = Mathf.Clamp(seconds, referenceDetectionInterval, referenceDetectionInterval * maxIntervalScale);
        intervalScale = detectionInterval / referenceDetectionInterval;
    }

    public float IntervalScale => intervalScale;

    /// <summary>멈춘 물체를 Lost로 바꾸는 기준(초). HazardEventPublisher가 고정물을 Observed로 보는 최대 시간으로 쓴다.</summary>
    public float StillLostTimeoutSeconds => Mathf.Max(stillLostTimeout, stillMissedDetections * detectionInterval);

    private float StillDeleteTimeoutSeconds => Mathf.Max(stillDeleteTimeout, stillMissedDetections * detectionInterval);

    /// <summary>
    /// custom 모델이 실제로 돈 결과 사이 간격(초)을 알려 준다. OnDeviceDetector가 custom이 성공한 결과마다 부른다.
    /// custom을 번갈아 돌리면(B-11) 탐지 간격보다 길다(#139). 탐지 간격과 같은 범위로 자른다.
    /// </summary>
    public void SetCustomDetectionInterval(float seconds)
    {
        customDetectionInterval = Mathf.Clamp(seconds, referenceDetectionInterval, referenceDetectionInterval * maxIntervalScale);
    }

    /// <summary>
    /// custom 라벨(볼라드·계단)을 Observed로 보는 최대 시간(초). custom 결과를 3번 놓칠 때까지 기다린다(#139).
    /// 탐지 간격 기준(StillLostTimeoutSeconds)보다 짧아지지 않는다.
    /// </summary>
    public float CustomStillLostTimeoutSeconds => Mathf.Max(StillLostTimeoutSeconds, stillMissedDetections * customDetectionInterval);

    /// <summary>
    /// 횡단보도 모델이 실제로 돈 결과 사이 간격(초)을 알려 준다(#202). OnDeviceDetector가 횡단보도 모델이 성공한 결과마다 부른다.
    /// </summary>
    public void SetCrosswalkDetectionInterval(float seconds)
    {
        crosswalkDetectionInterval = Mathf.Clamp(seconds, referenceDetectionInterval, maxCrosswalkInterval);
    }

    /// <summary>횡단보도 트랙을 확정하려면 두 번째 관측이 첫 관측 뒤 이 시간(초) 안에 와야 한다(#202, 두 번 연속).</summary>
    public float CrosswalkConsecutiveWindowSeconds => crosswalkConsecutiveFactor * crosswalkDetectionInterval;

    /// <summary>횡단보도를 Observed로 보는 최대 시간(초). 횡단보도 결과를 3번 놓칠 때까지 기다린다(custom과 같은 방식, #202).</summary>
    public float CrosswalkStillLostTimeoutSeconds => Mathf.Max(StillLostTimeoutSeconds, stillMissedDetections * crosswalkDetectionInterval);

    /// <summary>
    /// 이번 프레임 관측 하나를 반영한다. 기존 트랙과 매칭되면 그 트랙을 갱신하고,
    /// 매칭 안 되면 새 트랙을 만든다.
    /// </summary>
    /// <param name="observationAge">관측(캡처)부터 지금까지 걸린 시간(초). 움직이는 물체는 그만큼 앞당겨 지금 위치와 섞는다(#143).</param>
    /// <param name="box">탐지 상자(화면 비율). 차량 관측 기록에만 남긴다(#145).</param>
    /// <param name="range">바닥 광선 거리(m). 차량 관측 기록에만 남긴다(#145).</param>
    /// <param name="confidence">탐지 신뢰도. 마지막 관측 값으로만 남긴다(#205).</param>
    /// <param name="cameraTurn">이 프레임을 찍기 전 잠깐 동안 폰이 돈 각도(도, CameraTurnMeter). 차량 관측 기록에 남겨 다가옴 판정에 쓴다(#229).</param>
    public (WorldTrack track, bool isNew) Update(string label, Vector3 measuredPos, bool isStatic, Vector3 playerPos, float observationAge = 0f, Rect box = default, float range = 0f, float confidence = 0f, float cameraTurn = 0f)
    {
        float now = clock();
        bool isCrosswalk = label == DetectionLabels.Crosswalk;
        float gate = isCrosswalk ? crosswalkGating : isStatic ? staticGating : dynamicGating;
        bool isFastVehicle = IsFastVehicle(label);

        // 같은 라벨의 트랙들 중, 게이팅 거리 안에서 가장 가까운 걸 찾는다
        WorldTrack best = null;
        float bestDist = float.MaxValue;
        foreach (var t in tracks)
        {
            if (!SameObjectLabel(t.label, label)) continue;
            Vector3 expected = t.position;
            float trackGate = gate;
            if (isFastVehicle)
            {
                // #220 크기 검사는 다른 차로 "옮겨 붙는" 먼 관측만 막는다. 가까운 관측까지 막으면 가려지거나 상자가 흔들릴 때
                // 같은 자리에 새 트랙이 생겨 차가 두 대로 보인다(11/19 찬빈 걷기 영상, 11/22 성운 걷기 car#6·#7·#8이 1~2m 간격).
                // 옮겨 붙음은 2.9~4.9m 뛴 경우였고(#220 설명), 같은 차의 흔들림은 1~2m라 그 사이(SizeCheckMinJump)부터만 본다.
                if (HorizontalDistance(t.lastMeasuredPosition, measuredPos) > SizeCheckMinJump
                    && !HasConsistentApparentSize(t, box, range)) continue;
                GetVehicleGate(t, now, out expected, out trackGate);
            }
            else if (!isStatic) GetPedestrianGate(t, now, playerPos, out expected, out trackGate);
            float dist = isFastVehicle && t.BehavesStatic
                ? ParkedVehicleDistance(expected, measuredPos, playerPos)
                : Vector3.Distance(expected, measuredPos);
            if (dist < trackGate && dist < bestDist) { bestDist = dist; best = t; }
        }

        // 차/오토바이 등은 관측 빈도 자체가 낮을 수 있어서(빠르게 지나가니까),
        // 여러 번 확인할 여유 없이 1번만 봐도 바로 확정시킨다.
        int requiredHits = isFastVehicle ? 1 : confirmHitCount;

        if (best != null)
        {
            // #202: 횡단보도는 횡단보도 주기로 두 번 연속 봐야 확정한다(#200 성운 제안). 과속방지턱 흰 삼각형처럼
            // 한 번 잘못 잡힌 것이 몇 초 뒤 또 한 번 잡혀 확정되지 않게, 늦게 온 두 번째 관측은 첫 관측으로 다시 센다.
            if (isCrosswalk && best.state == WorldTrackState.Tentative && now - best.lastUpdateTime > CrosswalkConsecutiveWindowSeconds)
            {
                best.hitCount = 0;
                best.recentPositions.Clear();
            }

            CheckLeftBehind(label, measuredPos, best, now);
            if (isFastVehicle && best.hitCount == 1) best.startedNearOtherVehicle = HasNeighborVehicle(best, measuredPos);
            RecordMeasurement(best, measuredPos, now, box, range, confidence, cameraTurn);

            // 관측이 최근에도 거의 같은 자리였는지 체크 -> "행동 기반 정적 판정"에 씀.
            // 움직이는 차량은 직전 관측과 비교한다. 예측으로 옮겨진 position과 비교하면
            // 예측이 정확할수록 "가만히 있었다"로 잘못 판정된다.
            // 사람은 위치 흔들림을 견디는 별도 판정을 쓴다(#121).
            bool wasBehavingStatic = best.BehavesStatic;
            if (!isFastVehicle && !isStatic)
            {
                UpdatePedestrianStillness(best, measuredPos, playerPos, now);
            }
            else
            {
                Vector3 stillReference = isFastVehicle && !best.BehavesStatic ? best.lastMeasuredPosition : best.position;
                float movedSinceLastUpdate = Vector3.Distance(stillReference, measuredPos);
                if (movedSinceLastUpdate < stillThreshold)
                    best.stillFrameCount++;
                else
                    best.stillFrameCount = 0;
                if (isFastVehicle && best.BehavesStatic) best.parkedSpot = best.position;
            }

            // 위치가 이미 확정(정적+confirmed, 또는 동적인데 행동상 정적)됐으면 더 이상 흔들지 않는다.
            // 그 외에는 라벨 성격에 맞게 스무딩해서 위치를 갱신한다.
            // 정적 라벨은 BehavesStatic이 항상 true라, 확정 전까지는 중앙값으로 첫 관측 오차를 보정한다.
            bool positionLocked = best.isStatic ? best.positionConfirmed : best.BehavesStatic;
            if (!positionLocked)
            {
                if (isStatic)
                {
                    // 정적 물체: 최근 3개 관측의 중앙값으로 - 순간 튐에 강함
                    best.recentPositions.Add(measuredPos);
                    if (best.recentPositions.Count > 3) best.recentPositions.RemoveAt(0);
                    best.position = new Vector3(
                        MedianOf(best.recentPositions, v => v.x),
                        measuredPos.y,
                        MedianOf(best.recentPositions, v => v.z)
                    );
                }
                else
                {
                    float dt = now - best.lastUpdateTime;
                    if (dt > 0.001f && isFastVehicle)
                    {
                        // 차량은 관측끼리 비교한다. 스무딩이나 Lost 예측으로 옮겨진 position과 비교하면 속도가 틀어진다.
                        Vector3 rawVelocity = Vector3.ClampMagnitude((measuredPos - best.lastMeasuredPosition) / dt, maxVehicleSpeed);
                        // 첫 매칭에는 이전 속도가 없으므로 측정값을 그대로 쓴다.
                        best.velocity = best.hitCount == 1 ? rawVelocity : Vector3.Lerp(best.velocity, rawVelocity, 0.5f);
                        best.previousRawVelocity = best.lastRawVelocity;
                        best.lastRawVelocity = rawVelocity;
                        best.rawVelocityCount++;
                    }
                    else if (dt > 0.001f)
                    {
                        // 직전 관측과 비교한다. 스무딩된 position은 걷는 동안 한 걸음만큼 뒤처져서 속도가 약 2배로 나온다.
                        Vector3 rawVelocity = (measuredPos - best.lastMeasuredPosition) / dt;
                        // 순간 노이즈로 속도가 크게 튀는 걸 막기 위해 부드럽게 갱신
                        // #143 리뷰: 보이는 중에도 매 프레임 이 속도로 옮기므로 사람의 최고 속도로 잘라 저장한다.
                        // 바닥 지점이 0.5m만 튀어도 순간 속도가 커지고, 탐지 간격이 짧을수록(CPU, #149) 더 커진다.
                        best.velocity = Vector3.ClampMagnitude(Vector3.Lerp(best.velocity, rawVelocity, 0.5f), maxPedestrianSpeed);
                    }

                    // #143: position은 ExtrapolateMovingTracks가 매 프레임 속도로 옮겨 둔 지금 위치다.
                    // 관측은 캡처 시점 위치라, 탐지에 걸린 시간만큼 앞당겨서 섞는다. 그대로 섞으면 걷는 사람이 1~2m 뒤처져서
                    // 앞서 걷는 사람은 "바로 앞"으로, 다가오는 사람·차는 실제보다 멀게 계산됐다.
                    // 사람 속도는 위에서 최고 속도로 잘라 두었다. 차는 앞당기지 않는다(PredictsCurrentPosition).
                    Vector3 current = measuredPos;
                    if (PredictsCurrentPosition(label))
                        current += best.velocity * Mathf.Clamp(observationAge, 0f, MaxObservationAge);
                    float lerpFactor = isFastVehicle ? 0.8f : 0.5f;
                    best.position = Vector3.Lerp(best.position, current, lerpFactor);
                }
            }
            else if (!isStatic && !wasBehavingStatic && PredictsCurrentPosition(label))
            {
                // #143: 방금 멈춘 것으로 판정됐다. 서서히 멈추면 속도 추정이 늦게 줄어서, 매 프레임 남은 속도로 옮긴 위치가
                // 실제보다 앞서 있을 수 있다. 그대로 고정하면 다음 관측과 어긋나므로 흔들림을 평균 낸 기준점으로 맞춘다.
                best.position = best.stillAnchor;
            }

            // 동적 물체만 이동 이력을 쌓는다 (정적은 안 움직이니 의미 없음).
            // HazardWarningManager가 "다가오는 방향인지" 판단할 때 이 이력을 사용.
            if (!isStatic)
            {
                best.positionHistory.Add(best.position);
                if (best.positionHistory.Count > 5) best.positionHistory.RemoveAt(0);
            }

            best.lastUpdateTime = now;
            best.lastMeasuredPosition = measuredPos;
            best.hitCount++;
            VoteLabel(best, label);

            if (best.state == WorldTrackState.Tentative && best.hitCount >= requiredHits)
                best.state = WorldTrackState.Confirmed;

            // 한동안 안 보이다가 다시 관측되면, Lost 상태에서 복귀
            if (best.state == WorldTrackState.Lost)
            {
                best.state = WorldTrackState.Confirmed;
                best.lostSince = -1f;
            }

            return (best, false);
        }

        // #240: 가까운 차 관측이 범위 밖으로 튀었으면 새 트랙을 만들지 않고 근처 차 트랙을 유지만 한다(KeepCloseCarAlive).
        WorldTrack kept = KeepCloseCarAlive(label, measuredPos, range, now);
        if (kept != null) return (kept, false);

        // 매칭되는 기존 트랙이 없으면 새로 생성
        var newTrack = new WorldTrack
        {
            id = nextId++,
            label = label,
            position = measuredPos,
            lastMeasuredPosition = measuredPos,
            stillAnchor = measuredPos,
            lastUpdateTime = now,
            isStatic = isStatic,
            hitCount = 1,
            state = requiredHits <= 1 ? WorldTrackState.Confirmed : WorldTrackState.Tentative
        };
        // 차량과, 탐지가 느릴 때의 동적 물체는 두 번째 관측부터 "다가오는지" 판단할 수 있게 첫 위치도 이력에 남긴다.
        // 폰에서는 관측 한 번이 1~2초라 한 번 늦어지는 만큼 크다. 탐지가 빠르면 기다려도 늦지 않으니,
        // 사람은 스무딩된 위치끼리 비교해 위치 흔들림을 다가옴으로 볼 가능성을 줄인다(#113 리뷰).
        if (isFastVehicle || (!isStatic && intervalScale > 1f)) newTrack.positionHistory.Add(measuredPos);
        VoteLabel(newTrack, label);
        CheckLeftBehind(label, measuredPos, newTrack, now);
        RecordMeasurement(newTrack, measuredPos, now, box, range, confidence, cameraTurn);
        tracks.Add(newTrack);
        return (newTrack, true);
    }

    // #145: 이 관측이 다른 차 트랙이 최근 떠났다는 자리에서 나왔으면 그 트랙의 움직임을 믿지 않는다.
    // 지금 그 트랙이 있는 자리(마지막 관측) 근처면 그냥 같은 자리에 있는 것이라 보지 않는다.
    // #158 리뷰: 같은 차선으로 뒤따라오는 차의 관측도 앞차가 지나간 자리에 찍힌다. 그걸로 앞차를 계속 막으면 더 가까운 앞차가 주의로만 나온다.
    // 주차 차는 그 자리에 계속 있고 뒤차는 지나간다. 그래서
    //   - 처음 본 관측이면 의심만 한다. 그 관측의 트랙이 다음에 같은 자리에 또 보이면 확정, 다른 곳에서 보이면 푼다.
    //   - 이미 움직이는 것으로 보인 트랙(이전 관측이 다른 자리)의 관측은 근거로 쓰지 않는다.
    // 두 번 보일 때까지 기다리기만 하면 주차 차를 거르는 효과가 절반쯤 줄었다(ParkedRowSimulationTests).
    private void CheckLeftBehind(string label, Vector3 measuredPos, WorldTrack owner, float now)
    {
        if (!IsFastVehicle(label)) return;

        foreach (WorldTrack t in tracks)
        {
            if (t.contradictedBy != owner || t.contradictionConfirmed) continue;
            if (HorizontalDistance(t.contradictedAt, measuredPos) < leftBehindRadius)
            {
                t.contradictionConfirmed = true;
            }
            else
            {
                t.motionContradicted = false;
                t.contradictedBy = null;
            }
        }

        bool firstSighting = owner.measuredHistory.Count == 0;
        bool stayed = !firstSighting && StayedHere(owner, measuredPos, now);

        foreach (WorldTrack t in tracks)
        {
            if (t == owner || !SameObjectLabel(t.label, label) || t.motionContradicted || t.measuredHistory.Count < 2) continue;
            if (!firstSighting && !stayed && IsFollowing(owner, t)) continue;
            if (HorizontalDistance(t.measuredHistory[t.measuredHistory.Count - 1], measuredPos) < leftBehindRadius) continue;
            for (int k = 0; k < t.measuredHistory.Count - 1; k++)
            {
                if (now - t.measuredHistoryTimes[k] > leftBehindSeconds) continue;
                if (HorizontalDistance(t.measuredHistory[k], measuredPos) < leftBehindRadius)
                {
                    t.motionContradicted = true;
                    t.contradictedBy = owner;
                    t.contradictedAt = measuredPos;
                    t.contradictionConfirmed = !firstSighting;
                    break;
                }
            }
        }
    }

    // owner가 t와 같은 방향으로 꾸준히 달리는 차인지(뒤따라오는 차). 최근 두 관측 사이 속도가 둘 다 t의 진행 방향과 45° 안이다.
    private static bool IsFollowing(WorldTrack owner, WorldTrack t)
    {
        if (owner.rawVelocityCount < 1) return false;
        Vector3 ownerVelocity = owner.lastRawVelocity;
        Vector3 leaderVelocity = t.velocity;
        ownerVelocity.y = 0f;
        leaderVelocity.y = 0f;
        if (ownerVelocity.magnitude < 1f || leaderVelocity.magnitude < 1f) return false;
        return Vector3.Angle(ownerVelocity, leaderVelocity) <= 45f;
    }

    // 이 트랙이 최근(leftBehindSeconds) 이 자리 근처(leftBehindRadius)에서 관측된 적이 있는지. 이번 관측은 아직 기록 전이다.
    private static bool StayedHere(WorldTrack owner, Vector3 measuredPos, float now)
    {
        for (int k = 0; k < owner.measuredHistory.Count; k++)
        {
            if (now - owner.measuredHistoryTimes[k] <= leftBehindSeconds && HorizontalDistance(owner.measuredHistory[k], measuredPos) < leftBehindRadius)
                return true;
        }
        return false;
    }

    // #220: 같은 차라면 "상자 높이 × 바닥 광선 거리"가 거의 일정하다(가까워지면 상자가 그만큼 커진다).
    // 11/18 밤 걷기에서 한 번 본 먼 차(9~13m) 트랙에, 다음 관측의 5~8m 앞 다른 차가 붙어 3~5m를 뛰고 "다가오는 차" 위험이 됐다(car#6·#80).
    // 한 번만 본 차는 다음 관측을 최고 속도만큼 넓게 받아서(GetVehicleGate) 위치만으로는 막을 수 없다.
    // 11/18 낮·밤 로그의 연속 관측 38쌍(가장자리 상자 빼고)은 이 값의 비가 중앙값 0.98이었다. 1.45배를 넘은 6쌍 중 4쌍은
    // 위치가 2.9~4.9m 뛴 것(다른 차로 옮겨 붙음)이고, 나머지 2쌍은 1.1m였다.
    // 화면 가장자리에 걸린 상자는 잘려서 높이가 줄어드므로 보지 않는다. 상자나 거리를 모르면(테스트·옛 호출) 막지 않는다.
    public const float MaxApparentSizeChange = 1.45f;
    private const float BoxEdgeMargin = 0.01f;

    /// <summary>
    /// 11/22: 마지막 관측에서 이만큼(m, 수평) 넘게 뛴 관측에만 #220 크기 검사를 쓴다.
    /// 다른 차로 옮겨 붙은 경우는 2.9~4.9m 뛰었고(#220 설명), 같은 차의 흔들림·가려짐은 1~2m였다(11/22 성운 걷기 car#6·#7·#8).
    /// 예전(11/19)에는 기본 거리 1.2m부터 막아서 1~2m 흔들린 같은 차가 새 트랙이 되어 모형이 하나 더 그려졌다.
    /// </summary>
    public const float SizeCheckMinJump = 2.5f;

    /// <summary>
    /// 11/22: 서 있는 차 트랙은 시선 방향(사용자 → 차)으로 거리의 이 비율까지(최대 ParkedDepthGateMax) 같은 차로 받는다.
    /// 바닥 광선 거리는 멀수록 앞뒤로 많이 튄다(8m 앞 차가 1~2m). 범위가 기본 1.2m 고정일 때는 그만큼 튄 같은 차가
    /// 새 트랙이 되어 1~2m 간격으로 모형이 늘어섰다(11/22 성운 걷기 car#6·#7·#8). 옆으로는 기본 1.2m 그대로 둬서
    /// 옆 칸 주차 차(약 2.5m)와 합쳐지지 않게 한다. 앞뒤로 줄지은 차(차 길이 약 4.5m 간격)보다 작게 3m로 자른다.
    /// </summary>
    public const float ParkedDepthGateFraction = 0.25f;
    public const float ParkedDepthGateMax = 3f;

    /// <summary>
    /// 서 있는 차와 새 관측 사이 거리(게이트 비교용). 시선 방향 성분은 거리에 비례한 앞뒤 범위로 줄여서 잰다.
    /// 결과를 기본 범위(1.2m)와 비교하면 옆으로는 1.2m, 앞뒤로는 max(1.2m, 거리×0.25)(최대 3m) 타원 안이 같은 차다.
    /// </summary>
    public static float ParkedVehicleDistance(Vector3 trackPos, Vector3 measuredPos, Vector3 playerPos)
    {
        Vector3 diff = measuredPos - trackPos;
        diff.y = 0f;
        Vector3 ray = trackPos - playerPos;
        ray.y = 0f;
        float range = ray.magnitude;
        if (range < 0.01f) return diff.magnitude;
        Vector3 along = ray / range;
        float depth = Vector3.Dot(diff, along);
        Vector3 lateral = diff - along * depth;
        float depthGate = Mathf.Clamp(range * ParkedDepthGateFraction, dynamicGating, ParkedDepthGateMax);
        float scaledDepth = depth * dynamicGating / depthGate;
        return Mathf.Sqrt(scaledDepth * scaledDepth + lateral.sqrMagnitude);
    }

    /// <summary>
    /// 같은 물체로 이을 수 있는 라벨인지. 같은 라벨이거나, 둘 다 바퀴 넷 탈것(car·truck·bus)이면 같다고 본다(11/22).
    /// 기본 모델은 같은 차를 프레임마다 car·truck·bus로 바꿔 부르는 일이 잦아서, 라벨이 정확히 같아야 잇던 때는
    /// 같은 자리에 차 트랙과 버스 트랙이 따로 생겨 모형 두 개가 겹쳐 그려졌다(11/22 성운 걷기 bus#4 (0.8, 7.0)·car#9 (0.8, 7.4)).
    /// 오토바이·자전거는 크기와 움직임이 달라서 묶지 않는다. HazardEvaluator는 car·truck·bus를 똑같이 다룬다(IsCar).
    /// </summary>
    public static bool SameObjectLabel(string trackLabel, string label) =>
        trackLabel == label || (IsFourWheeler(trackLabel) && IsFourWheeler(label));

    public static bool IsFourWheeler(string label) =>
        label == DetectionLabels.Car || label == DetectionLabels.Truck || label == DetectionLabels.Bus;

    /// <summary>
    /// 관측 라벨을 한 표로 세고, 바퀴 넷 탈것이면 트랙 이름을 가장 많이 잡힌 라벨로 둔다(11/22). 같은 표면 지금 이름을 유지한다.
    /// 그래서 음성·라벨이 "자동차"·"트럭"으로 왔다 갔다 하지 않는다.
    /// </summary>
    public static void VoteLabel(WorldTrack track, string label)
    {
        if (track == null || string.IsNullOrEmpty(label)) return;
        track.labelVotes.TryGetValue(label, out int count);
        track.labelVotes[label] = count + 1;
        if (!IsFourWheeler(track.label) || !IsFourWheeler(label)) return;
        track.labelVotes.TryGetValue(track.label, out int current);
        if (count + 1 > current) track.label = label;
    }

    /// <summary>이 관측이 크기로 보아 차 트랙 t와 같은 차일 수 있는지(#220).</summary>
    public static bool HasConsistentApparentSize(WorldTrack t, Rect box, float range)
    {
        if (!IsUncutBox(t.lastBox) || !IsUncutBox(box) || t.lastRange <= 0f || range <= 0f) return true;
        float ratio = box.height * range / (t.lastBox.height * t.lastRange);
        return ratio <= MaxApparentSizeChange && ratio >= 1f / MaxApparentSizeChange;
    }

    /// <summary>
    /// #240(11/21 필로티 주차장, 차 3대가 1~3m 앞): 가까운 차는 상자가 화면 끝에 잘리거나 크게 잡혀서, 폰을 돌릴 때마다 보이는 부분이 바뀌고
    /// 바닥 지점이 1~3m씩 튄다. 같은 차로 잇는 범위(멈춘 차 1.2m)를 넘으면 새 트랙이 되어 3분에 차 트랙이 #90까지 갔고,
    /// 같은 차들에 위험이 29번 다시 시작됐고, 화면 모형이 8개까지 떴다.
    /// 그래서 CloseCarRange 안의 자동차·트럭·버스 관측이 어느 트랙에도 안 붙으면, CloseCarKeepRadius 안의 가장 가까운 같은 라벨 트랙을
    /// "아직 보인다"로 유지하고 새 트랙을 만들지 않는다. 속도·관측 기록은 바꾸지 않고(튄 지점으로 속도가 생기면 움직이는 차로 보인다) 위치만 반 옮긴다.
    /// SideParkedCarSimulationTests: 차 3대 앞에서 폰을 돌릴 때 30초에 트랙 27.9 → 6.6개, 위험 시작 10.3 → 6.1번, 화면 동시 5.6 → 3.2개.
    /// 대신 길에 끝만 걸친 멈춘 차를 폰이 ±10° 돌아 있을 때 20번 중 1번 놓쳤고(예전 0번), 옆 주차 줄 헛경고가 40m에 0.2~0.4번 늘었다.
    /// 그래서 기본은 끄고, 걷기에서 켜서(b_car_keep 스위치) 실제로 좋아지는지 본 뒤 정한다.
    /// 반경 4m는 옆 차와 합쳐져(트랙 2.6개) 3m로 둔다. 잘린 상자만 유지하면 트랙 15.1개로 덜 줄었다.
    /// 짝짓기(한 탐지의 관측을 거리순으로)는 트랙 27.2개로 효과가 없었고 위험 시작이 오히려 늘었다.
    /// </summary>
    private WorldTrack KeepCloseCarAlive(string label, Vector3 measuredPos, float range, float now)
    {
        if (!KeepCloseCars) return null;
        if (label != DetectionLabels.Car && label != DetectionLabels.Truck && label != DetectionLabels.Bus) return null;
        if (range <= 0f || range >= CloseCarRange) return null;
        WorldTrack nearest = null;
        float nearestDist = CloseCarKeepRadius;
        foreach (var t in tracks)
        {
            if (!SameObjectLabel(t.label, label)) continue;
            float d = Mathf.Min(HorizontalDistance(t.position, measuredPos), HorizontalDistance(t.lastMeasuredPosition, measuredPos));
            if (d < nearestDist) { nearestDist = d; nearest = t; }
        }
        if (nearest == null) return null;
        // 위치만 새 관측 쪽으로 반 옮긴다. 다가가면 보이는 부분이 바뀌어 실제 위치도 바뀌는데, 그대로 두면 길에 걸친 차를 더 놓쳤다.
        nearest.position = Vector3.Lerp(nearest.position, measuredPos, 0.5f);
        nearest.lastUpdateTime = now;
        if (nearest.state == WorldTrackState.Lost)
        {
            nearest.state = WorldTrackState.Confirmed;
            nearest.lostSince = -1f;
        }
        return nearest;
    }

    public const float CloseCarRange = 6f; // 바닥 광선 거리(m)
    public const float CloseCarKeepRadius = 3f;
    // 여기 기본은 꺼 둔다(테스트·시뮬레이션 기준). 앱에서는 11/23부터 HazardWarningManager가 기본으로 켜고, b_car_keep_off 파일이 있으면 끈다.
    public static bool KeepCloseCars = false;

    private static bool IsUncutBox(Rect box)
    {
        return box.width > 0f && box.height > 0f
            && box.xMin > BoxEdgeMargin && box.xMax < 1f - BoxEdgeMargin
            && box.yMin > BoxEdgeMargin && box.yMax < 1f - BoxEdgeMargin;
    }

    // 줄지어 선 주차 차 간격(옆 칸 약 2.5m, 통로 건너편 약 3.6m)보다 조금 크게 잡는다.
    public const float NeighborVehicleRadius = 3.5f;

    // 이 차 트랙의 첫 관측 자리나 이번 관측 자리 근처에 다른 차 트랙이 있는지(#169).
    private bool HasNeighborVehicle(WorldTrack owner, Vector3 measuredPos)
    {
        foreach (WorldTrack t in tracks)
        {
            // 11/22: car·truck·bus는 한 트랙으로 묶으므로 옆 차도 라벨이 달라도 본다(#262 찬빈 리뷰). 다른 이름의 옆 차를 놓치면
            // "시작 주변 차 없음"이 되어 관측 2번 빠른 차 예외(#169)가 옆 차가 붙은 트랙에도 적용될 수 있다.
            if (t == owner || !SameObjectLabel(t.label, owner.label)) continue;
            if (HorizontalDistance(t.lastMeasuredPosition, measuredPos) < NeighborVehicleRadius
                || HorizontalDistance(t.lastMeasuredPosition, owner.lastMeasuredPosition) < NeighborVehicleRadius)
                return true;
        }
        return false;
    }

    private static void RecordMeasurement(WorldTrack t, Vector3 measuredPos, float now, Rect box, float range, float confidence, float cameraTurn)
    {
        t.lastConfidence = confidence;
        t.lastBox = box;
        t.lastRange = range;
        if (!IsFastVehicle(t.label)) return;
        t.measuredHistory.Add(measuredPos);
        t.measuredHistoryTimes.Add(now);
        t.measuredHistoryBoxes.Add(box);
        t.measuredHistoryRanges.Add(range);
        t.measuredHistoryTurns.Add(cameraTurn);
        if (t.measuredHistory.Count > measuredHistoryLength)
        {
            t.measuredHistory.RemoveAt(0);
            t.measuredHistoryTimes.RemoveAt(0);
            t.measuredHistoryBoxes.RemoveAt(0);
            t.measuredHistoryRanges.RemoveAt(0);
            t.measuredHistoryTurns.RemoveAt(0);
        }
    }

    // #229: 폰이 CameraTurnMeter.WindowSeconds(0.7초) 안에 이보다 많이 돌았을 때 찍은 차 관측은 움직임 근거로 쓰지 않는다.
    // 돌 때는 탐지마다 다른 주차 차가 한 트랙에 이어지고, 먼 차는 거리가 몇 m씩 바뀐다(CameraTurnMeter 참고).
    public const float FastTurnDegrees = 15f;

    /// <summary>
    /// 이 차 트랙의 최근 관측(최대 5개) 중, 폰이 빨리 돌지 않을 때 찍은 관측이 끝에서부터 몇 개 이어지는지(#229).
    /// 다가옴은 이 관측들만으로 판정한다(HazardEvaluator). 돌다가 멈추면 멈춘 뒤 관측부터 다시 센다.
    /// 최근 관측에 돌 때 찍은 것이 없으면 관측 전체(hitCount)를 센다. 예전 판정과 같다.
    /// </summary>
    public static int SteadyObservationCount(WorldTrack t)
    {
        int steady = 0;
        for (int k = t.measuredHistory.Count - 1; k >= 0; k--)
        {
            if (TurnAt(t, k) > FastTurnDegrees) return steady;
            steady++;
        }
        return Mathf.Max(steady, t.hitCount);
    }

    /// <summary>이 차 트랙의 최근 관측(최대 5개) 중 폰이 빨리 돌 때 찍은 것이 있는지(#229).</summary>
    public static bool HasFastTurnObservation(WorldTrack t)
    {
        for (int k = 0; k < t.measuredHistory.Count; k++)
        {
            if (TurnAt(t, k) > FastTurnDegrees) return true;
        }
        return false;
    }

    private static float TurnAt(WorldTrack t, int k) => k < t.measuredHistoryTurns.Count ? t.measuredHistoryTurns[k] : 0f;

    // 차량 트랙 하나가 이번 관측 시점에 있을 법한 위치와, 같은 차로 인정할 거리를 계산한다.
    // 같은 프레임에 이미 갱신된 트랙은 경과 시간이 0이라 게이트가 기본값으로 좁아지므로,
    // 나란히 있는 다른 차의 관측이 같은 트랙으로 합쳐지지 않는다.
    private void GetVehicleGate(WorldTrack t, float now, out Vector3 expected, out float trackGate)
    {
        // 정차 중인 차는 위치가 고정돼 있으니 근처 관측만 같은 차로 본다.
        if (t.BehavesStatic)
        {
            expected = t.position;
            trackGate = dynamicGating;
            return;
        }

        float elapsed = now - t.lastUpdateTime;
        float cappedElapsed = Mathf.Min(elapsed, gateMaxElapsed * intervalScale);
        expected = t.lastMeasuredPosition + t.velocity * elapsed;

        if (t.hitCount < 2)
        {
            // 한 번만 본 트랙은 속도를 모르니 최고 속도 기준으로 넓게 보되, 오래된 관측은 같은 차로 보지 않는다.
            trackGate = elapsed > vehicleSingleSightingMaxAge * intervalScale ? dynamicGating : dynamicGating + maxVehicleSpeed * cappedElapsed;
            return;
        }

        trackGate = dynamicGating + t.velocity.magnitude * vehicleGateSpeedMargin * cappedElapsed;
    }

    // 사람처럼 차량이 아닌 동적 물체. 기본 거리(1.2m)는 기준 간격(0.5초) 동안의 움직임까지 덮는다.
    // 그보다 오래 못 봤으면 늘어난 시간 동안 최고 속도로 갈 수 있는 만큼 넓힌다. 폰에서는 2초 사이에 걷는 사람이 약 2.8m를 간다(B-9).
    // 스무딩된 position은 걷는 동안 한 걸음만큼 뒤처지므로 직전 관측과 비교한다.
    // 같은 프레임에 이미 갱신된 트랙은 경과 시간이 0이라 기본 거리로 좁아져, 나란히 걷는 두 사람이 합쳐지지 않는다.
    private void GetPedestrianGate(WorldTrack t, float now, Vector3 playerPos, out Vector3 expected, out float trackGate)
    {
        // 서 있는 사람은 위치가 고정돼 있으니 근처 관측만 같은 사람으로 본다.
        // 다시 걷기 시작하면 멈춤이 풀리기 전에 고정된 위치에서 멀어지므로, 풀리는 거리만큼 더 넓혀 같은 사람으로 잇는다(#121).
        if (t.BehavesStatic)
        {
            expected = t.position;
            trackGate = dynamicGating + stillBreakFactor * StillTolerance(HorizontalDistance(t.position, playerPos));
            return;
        }

        float cappedElapsed = Mathf.Min(now - t.lastUpdateTime, gateMaxElapsed * intervalScale);
        expected = t.lastMeasuredPosition;
        trackGate = dynamicGating + maxPedestrianSpeed * Mathf.Max(0f, cappedElapsed - referenceDetectionInterval);
    }

    // 사람의 멈춤 판정(#121). 직전 위치와 0.3m로 비교하면 위치 흔들림(3.5m에서 약 0.7m)이 기준을 넘어서,
    // 서 있는 사람이 멈춘 것으로 판정되지 않았다. 그러면 '이동'으로 남아 흔들림이 '다가옴'으로 잡히고 위험·주의를 오갔다.
    // 그래서 관측 위치의 시간 평균(기준점)과 비교하고, 기준을 흔들림 크기만큼 키운다.
    // 탐지가 빠르면 몇 번의 관측 동안 느린 걸음도 흔들림 안에 머물 수 있어서, 멈춤이 이어진 시간도 본다.
    private static void UpdatePedestrianStillness(WorldTrack t, Vector3 measuredPos, Vector3 playerPos, float now)
    {
        float tolerance = StillTolerance(HorizontalDistance(measuredPos, playerPos));
        float limit = t.BehavesStatic ? tolerance * stillBreakFactor : tolerance;

        if (HorizontalDistance(measuredPos, t.stillAnchor) < limit)
        {
            if (t.stillFrameCount == 0) t.stillSince = t.lastUpdateTime;
            int next = t.stillFrameCount + 1;
            if (next >= 3 && now - t.stillSince < tolerance / slowWalkSpeed) next = 2;
            t.stillFrameCount = next;
        }
        else
        {
            t.stillFrameCount = 0;
        }

        float follow = 1f - Mathf.Exp(-Mathf.Max(0f, now - t.lastUpdateTime) / stillAnchorTimeConstant);
        t.stillAnchor += (measuredPos - t.stillAnchor) * follow;
    }

    private static float StillTolerance(float distance) => Mathf.Max(stillThreshold, PositionNoise(distance));

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    // 위험도가 높아 짧은 관측만으로도 신뢰하고, 위치도 빠르게 따라가야 하는 라벨들.
    public static bool IsFastVehicle(string label)
    {
        switch (label)
        {
            case "car": case "truck": case "bus":
            case "motorcycle": case "bicycle":
                return true;
            default:
                return false;
        }
    }

    private float MedianOf(List<Vector3> list, System.Func<Vector3, float> selector)
    {
        var sorted = list.Select(selector).OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2f : sorted[mid];
    }

    /// <summary>
    /// 매 프레임 호출: 한동안 안 보인 트랙을 Lost로 전환하고, 그보다 더 오래 안 보이거나
    /// 너무 멀어진 트랙은 완전히 삭제한다.
    /// 정적 물체(라벨상 확정 정적)는 시간으로는 지우지 않는다. - 한 번 확정되면 계속 존재한다고 가정.
    /// </summary>
    public void UpdateStatesAndRemove(float removalDistance, Vector3 playerPos, System.Action<WorldTrack> onRemove)
    {
        float now = clock();

        foreach (var t in tracks)
        {
            if (t.isStatic) continue;

            float sinceLastSeen = now - t.lastUpdateTime;
            if (t.state == WorldTrackState.Confirmed && sinceLastSeen > LostTimeout(t))
            {
                t.state = WorldTrackState.Lost;
                t.lostSince = now;
            }
        }

        for (int i = tracks.Count - 1; i >= 0; i--)
        {
            var t = tracks[i];
            bool tooFar = Vector3.Distance(t.position, playerPos) > removalDistance;
            bool timedOut = !t.isStatic && t.state == WorldTrackState.Lost && now - t.lostSince > DeleteTimeout(t);

            // 확정되지 않은 트랙은 Lost를 거치지 않는다. 확정된 트랙이 지워질 만큼 안 보였으면 지운다.
            // 남겨 두면 나중 관측이 오래된 자리의 트랙에 붙어 엉뚱한 위치에서 확정된다.
            bool tentativeExpired = t.state == WorldTrackState.Tentative && now - t.lastUpdateTime > LostTimeout(t) + DeleteTimeout(t);

            if (timedOut || tooFar || tentativeExpired)
            {
                onRemove?.Invoke(t);
                tracks.RemoveAt(i);
            }
        }
    }

    // 행동상 정적으로 판정된 트랙(예: 정차한 차)은 여유 있게, 진짜 움직이는 건 빠르게 포기한다.
    // "동적 물체는 눈에 안 보이면 바로 정리한다" - 스폰 목적이 '경고 한 번'이지 화면에 오래 남겨두는 게 아니기 때문.
    private float LostTimeout(WorldTrack t) => KeepsLikeStill(t) ? StillLostTimeoutSeconds : movingLostTimeout * intervalScale;
    private float DeleteTimeout(WorldTrack t) => KeepsLikeStill(t) ? StillDeleteTimeoutSeconds : movingDeleteTimeout * intervalScale;

    /// <summary>
    /// 11/23: 바퀴 넷 탈것(car·truck·bus)이 이보다 느리면(m/s) 아직 "멈춤"으로 확정되기 전이라도 서 있는 물체처럼 오래 기억한다.
    /// </summary>
    public const float SlowVehicleKeepSpeed = 0.8f;

    /// <summary>
    /// 놓쳤을 때 서 있는 물체처럼 오래(Lost 3초 + 삭제 5초) 기억할 트랙인지.
    /// 11/23(11/22 밤 성운 걷기): 차 앞에 서서 폰을 돌리는 25초 동안 0.8m 안의 같은 차가 car#5 → #6 → #7 → #9로 번호를 바꿔 다시 생겼다.
    /// 그 차는 관측이 띄엄띄엄이라 "멈춤"으로 확정되기 전(멈춤 2회)이어서 움직이는 물체처럼 0.3초에 Lost, 1.5초 뒤 삭제됐고,
    /// 다시 보이면 새 트랙(새 모형·새 음성)이 됐다. 거의 안 움직이는 차는 멈춘 차처럼 기억해 다시 보이면 같은 트랙에 잇는다.
    /// 진짜 달리는 차(SlowVehicleKeepSpeed 이상)는 예전처럼 빨리 정리한다.
    /// </summary>
    public static bool KeepsLikeStill(WorldTrack t)
    {
        if (t.BehavesStatic) return true;
        // 한 번만 본 차는 잘못 잡힌 것일 수 있어서 예전처럼 빨리 정리한다(속도도 아직 모른다).
        if (!IsFourWheeler(t.label) || t.hitCount < 2) return false;
        Vector3 v = t.velocity;
        v.y = 0f;
        return v.magnitude < SlowVehicleKeepSpeed;
    }

    public List<WorldTrack> GetAllTracks() => tracks;

    public void RemoveTrack(WorldTrack track)
    {
        tracks.Remove(track);
    }

    /// <summary>
    /// 매 프레임 호출: 움직이는 동적 트랙을 마지막으로 추정된 속도로 계속 이동시킨다.
    /// "이 사람/차는 하던 대로 계속 움직이고 있을 것"이라는 가정 - 다음 관측까지 그 자리에 얼려두는 대신,
    /// 지금 있을 법한 위치를 추정해서 판정과 화면에 반영한다.
    /// 예전에는 Lost 트랙만 옮겨서, 매번 탐지되는 걷는 사람은 다음 관측까지 위치가 멈춰 있었다(#143).
    /// 탐지가 끊겨 Lost가 된 뒤에도 같은 방식으로 옮기므로, 다시 잡혔을 때 예측 위치가 실제 위치와 가까워
    /// 자연스럽게 같은 트랙으로 이어진다.
    /// </summary>
    public void ExtrapolateMovingTracks(float deltaTime)
    {
        foreach (var t in tracks)
        {
            // 멈춘 차·사람은 제자리에 있다고 본다. 정차 직전에 남은 속도로 옮기면 복도 밖으로 나가 경고가 사라진다.
            // 한 번만 본 트랙은 속도가 0이라 움직이지 않는다.
            // 11/23: 거의 안 움직이는 차(KeepsLikeStill)도 오래 기억하는 동안 남은 속도로 미끄러지지 않게 제자리에 둔다.
            if (KeepsLikeStill(t)) continue;
            // 주차 자리 근처의 차는 미끄러진 바닥 지점에서 나온 속도라 예측하지 않는다(#145).
            if (IsNearParkedSpot(t)) continue;
            // 탐지가 끊긴(Lost) 트랙은 예전처럼 항상 예측한다(#112). 보이는 중인 차는 옮기지 않는다(PredictsCurrentPosition).
            if (t.state != WorldTrackState.Lost && !PredictsCurrentPosition(t.label)) continue;
            t.position += t.velocity * deltaTime;
        }
    }

    // 보이는 중인 트랙의 지금 위치를 속도로 예측하고 탐지 지연을 보정할지(#143). 사람만 한다.
    // 11/10 실외에서 걸으면서 주차된 차 옆을 지나가면, 보이는 차 바닥 지점이 차 앞뒤로 미끄러져 차가 움직이는 것처럼 보였다.
    // 그 속도로 예측하면 주차된 차가 사용자 쪽으로 1.5~3.7m 끌려와 "바로 앞 자동차"가 났다. 3번 이상 보고 3m/s 이상일 때만
    // 예측하게 해도 6번 중 2번 끌려왔다. 주차된 차와 다가오는 차를 가르는 기준을 정하기 전까지 차는 예전처럼 관측 위치를 쓴다.
    private static bool PredictsCurrentPosition(string label) => !IsFastVehicle(label);
}