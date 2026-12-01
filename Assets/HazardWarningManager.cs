using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// 매 프레임, 스폰된 모든 트랙의 위험을 판정해서 위험 이벤트(IHazardEventSource)로 내보낸다.
/// 소리·깜빡임·음성·복도 색은 이 이벤트를 받는 HazardPresenter가 맡는다.
/// 판정 기준은 HazardEvaluator, 이벤트를 보내는 규칙은 HazardEventPublisher를 본다.
/// </summary>
public class HazardWarningManager : MonoBehaviour, IHazardEventSource
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private OnDeviceDetector onDeviceDetector;

    // "복도" - 사용자 정면 기준, 앞으로 hallwayLength만큼, 좌우로 hallwayHalfWidth씩의 직사각형 영역.
    // 이 안에 들어온 물체만 "충돌 가능성이 있다"고 간주한다.
    [SerializeField] private float hallwayLength = 15f;
    [SerializeField] private float hallwayHalfWidth = 2f;

    [SerializeField] private float staticImminentDistance = 5f; // 정적 물체는 복도 안 + 이 거리 이내여야 긴박 판정
    [SerializeField] private float imminentReleaseHoldSeconds = 1f; // 긴박 판정이 풀릴 때 이 시간만큼 유지 (HazardEvaluator.ApplyImminentHold)

    // 탐지 → 지면 → 트랙 → 배치 → 위험 중 어디서 빠지는지 logcat에 남긴다(#114). 몇 초에 한 줄이라 부담은 거의 없다.
    [SerializeField] private bool logDiagnostics = true;
    [SerializeField] private float diagnosticsIntervalSeconds = 5f;
    private double nextDiagnosticsTime;
    private readonly StringBuilder diagnosticsText = new StringBuilder();

    // #132: 서 있는 사람의 거리와 멈춤·이동 판정이 흔들리는지 1초마다 본다. [B 진단]은 5초마다 배치된 트랙 3개만 보여서
    // 11/17 줄자로 2·4·6m에 사람을 세운 실측에서 위치마다 1~2줄밖에 안 남았다. 사용자에게 가장 가까운 사람 트랙 하나만 남긴다.
    [SerializeField] private float personLogIntervalSeconds = 1f;
    [SerializeField] private float personLogMaxDistance = 8f;
    private double nextPersonLogTime;

    // HazardPresenter가 이 컴포넌트의 Awake보다 먼저 구독할 수 있어서 처음부터 만들어 둔다.
    private readonly HazardEventPublisher publisher = new HazardEventPublisher();
    private WorldTracker worldTracker;
    private GeoAnchorController geoAnchor;

    public event Action<HazardEvent> HazardChanged
    {
        add => publisher.HazardChanged += value;
        remove => publisher.HazardChanged -= value;
    }

    public IReadOnlyCollection<HazardEvent> ActiveHazards => publisher.ActiveHazards;

    /// <summary>
    /// 11/20: 마지막 프레임 판정에 쓴 복도 방향(수평 단위 벡터). 걷고 있으면 걷는 방향, 아니면 폰 방향이다(WalkingDirection).
    /// 화면의 복도 표시도 이 방향을 써야 판정과 맞는다. 0 벡터면(아직 판정 전, 폰이 바로 위·아래를 봄) 폰 방향을 쓰면 된다.
    /// </summary>
    public Vector3 HallwayForward => publisher.HallwayForward;

    // 11/20: 이 파일이 persistentDataPath에 있으면 복도를 예전처럼 항상 폰 방향으로 둔다(걷는 방향 복도를 끔).
    // 걷기에서 걷는 방향 복도가 문제를 일으키면 시연 때 끄려고 둔다. 배포 전에 지운다(#129).
    public const string PhoneHallwaySwitchFileName = "b_phone_hallway";
    public const string CarKeepSwitchFileName = "b_car_keep";
    // 11/23: 가까운 차 트랙 유지를 앱 기본으로 켠다. 이 파일이 있으면 끈다(비교·문제 생길 때).
    public const string CarKeepOffSwitchFileName = "b_car_keep_off";

    void Start()
    {
        worldTracker = onDeviceDetector.GetWorldTracker();
        publisher.HazardChanged += LogHazardStart;
        // 11/24: GPS 보정으로 사용자를 옮긴 만큼 걷는 방향 기록도 옮긴다. 안 옮기면 옮긴 양이 걸음으로 잡혀 복도 방향이 틀어진다.
        // 11/25: 방향을 고치면 걷는 방향 기록도 사용자 위치 중심으로 같이 돌린다(폰 방향도 같이 돌기 때문).
        geoAnchor = onDeviceDetector.GeoAnchor;
        if (geoAnchor != null)
        {
            geoAnchor.WorldShifted += publisher.Walking.Shift;
            geoAnchor.WorldRotated += publisher.Walking.Rotate;
        }
        try
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, PhoneHallwaySwitchFileName)))
                publisher.UseWalkingDirection = false;
        }
        catch (System.Exception) { }
        Debug.Log(publisher.UseWalkingDirection
            ? "[B 복도] 걷고 있으면 걷는 방향, 서 있으면 폰 방향"
            : $"[B 복도] 항상 폰 방향(스위치 {PhoneHallwaySwitchFileName})");

        // #240 가까운 차 트랙 유지(WorldTracker.KeepCloseCars). 11/23부터 앱 기본은 켬이다(성운): 가까운 차는 상자가 잘려 바닥 지점이
        // 1~3m 튀어 새 트랙(분신)이 계속 생겼고, 시뮬레이션에서 켜면 트랙 27.9 → 6.6개·화면 동시 5.6 → 3.2개로 줄었다.
        // b_car_keep_off 파일이 있으면 끈다. 예전 켜기 파일(b_car_keep)도 그대로 받는다. 테스트의 기본값(WorldTracker)은 그대로 끔이다.
        bool keep = true;
        try
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, CarKeepOffSwitchFileName)))
                keep = false;
        }
        catch (System.Exception) { }
        WorldTracker.KeepCloseCars = keep;
        Debug.Log(WorldTracker.KeepCloseCars
            ? "[B 차 유지] 켜짐(기본): 6m 안 차 관측이 3m 안 차 트랙을 유지(새 트랙 안 만듦)"
            : $"[B 차 유지] 꺼짐(스위치 {CarKeepOffSwitchFileName})");
    }

    /// <summary>
    /// #123: [B 진단]의 "가까움" 부분. 버린 관측이 있으면 그중 사람 수와 가장 짧은 광선 길이·수평 거리를 붙인다.
    /// 예: "가까움 0", "가까움 3(사람 2, 가장 가까운 광선 1.2m·수평 0.6m)". 앞의 "가까움 N"은 예전과 같다.
    /// </summary>
    public static string FormatTooNear(in DetectionFrameProcessor.StageCounts s)
    {
        if (s.TooNear == 0) return "가까움 0";
        return $"가까움 {s.TooNear}(사람 {s.TooNearPerson}, 가장 가까운 광선 {s.TooNearMinRange:F1}m·수평 {s.TooNearMinHorizontal:F1}m)";
    }

    /// <summary>
    /// 위험 시작 로그 끝에 붙이는 복도 방향. 예: "복도 걷는 방향(폰 +12°) 대상 복도 기준 -3°", "복도 폰 방향(서 있음)".
    /// 11/20 규민: 이벤트 방향(BearingDegrees, 줄 앞쪽 "방향 N°")은 폰 기준이라 걷는 방향 복도와 최대 30° 다를 수 있다.
    /// C는 ±15°만 "정면"이라 걷는 방향 정면의 차를 "왼쪽 앞"으로 말할 수 있다. 그래서 대상의 복도 기준 각도도 남긴다(오른쪽 +).
    /// Bearing을 복도 기준으로 맞출지는 걷기 로그를 보고 발표 뒤에 정한다.
    /// </summary>
    public static string FormatHallway(bool useWalkingDirection, bool followsWalking, float? phoneAngle, float? hallwayBearing = null)
    {
        string text;
        if (!useWalkingDirection) text = "복도 폰 방향(스위치)";
        else if (followsWalking) text = $"복도 걷는 방향(폰 {(phoneAngle ?? 0f):+0;-0;0}°)";
        else text = phoneAngle.HasValue ? $"복도 폰 방향(걷는 방향과 {phoneAngle.Value:+0;-0;0}°)" : "복도 폰 방향(서 있음)";
        return hallwayBearing.HasValue ? $"{text} 대상 복도 기준 {hallwayBearing.Value:+0;-0;0}°" : text;
    }

    /// <summary>대상이 복도 방향에서 몇 도 옆인지(수평, 오른쪽 +). 복도 방향이나 대상 방향을 모르면 null.</summary>
    public static float? HallwayBearing(Vector3 hallwayForward, Vector3 playerPosition, Vector3 targetPosition)
    {
        hallwayForward.y = 0f;
        Vector3 offset = targetPosition - playerPosition;
        offset.y = 0f;
        if (hallwayForward.sqrMagnitude < 0.0001f || offset.sqrMagnitude < 0.0001f) return null;
        return Vector3.SignedAngle(hallwayForward, offset, Vector3.up);
    }

    void OnDestroy()
    {
        publisher.HazardChanged -= LogHazardStart;
        if (geoAnchor != null)
        {
            geoAnchor.WorldShifted -= publisher.Walking.Shift;
            geoAnchor.WorldRotated -= publisher.Walking.Rotate;
        }
    }

    // #145: 위험이 시작되는 순간마다 근거를 한 줄 남긴다. 5초마다 남기는 진단 줄은 배치된 트랙 3개만 보여서
    // 헛경고 순간을 놓쳤다(11/11 실외 "바로 앞" 13번 중 10번). 주차된 차를 움직이는 차로 보는 기준을 이 줄로 정한다.
    // #202: 횡단보도 주의가 시작되는 순간도 남긴다. 몇 m에서 알렸는지, 같은 횡단보도를 또 알렸는지 걷기 로그로 본다.
    private void LogHazardStart(HazardEvent e)
    {
        if (!logDiagnostics || worldTracker == null) return;
        if (IsSideGuidanceStart(e) && loggedSideTracks.Add(e.TrackId))
        {
            Debug.Log(FormatSideGuidance(e));
            return;
        }
        bool crosswalk = IsCrosswalkStart(e);
        if (!crosswalk && !IsImminentStart(e)) return;

        WorldTrack track = null;
        foreach (WorldTrack t in worldTracker.GetAllTracks())
        {
            if (t.id == e.TrackId) { track = t; break; }
        }
        float now = Time.realtimeSinceStartup;
        if (crosswalk)
        {
            Debug.Log(FormatCrosswalkStart(e, track, now));
            return;
        }
        Transform player = geoAnchorController != null ? geoAnchorController.PlayerTransform : null;
        float? hallwayBearing = track != null && player != null ? HallwayBearing(publisher.HallwayForward, player.position, track.position) : null;
        string stairs = e.StairsDirection == StairsDirection.Down ? " | 아래쪽 계단" : e.StairsDirection == StairsDirection.Up ? " | 위쪽 계단" : "";
        Debug.Log(FormatImminentStart(e, track, now) + " | "
            + FormatHallway(publisher.UseWalkingDirection, publisher.Walking.FollowsWalking, publisher.Walking.PhoneAngle, hallwayBearing) + stairs);
    }

    // 11/22 깔때기 복도: 옆 안내(움직이며 다가오는 옆 대상)를 트랙마다 한 번 남긴다. C가 "오른쪽 옆 자동차"를 말하는 대상과 같은 조건이다.
    private readonly HashSet<int> loggedSideTracks = new HashSet<int>();

    /// <summary>11/22: 깔때기 밖 옆에서 움직이며 다가오는 대상의 주의인지(PathSide Left·Right, 서 있지 않음, 다가오는 속도 양수).</summary>
    public static bool IsSideGuidanceStart(in HazardEvent e)
    {
        return e.Change != HazardChange.Cleared && e.Level == HazardLevel.Caution && e.PathSide != PathSide.OnPath
            && !e.IsStatic && e.ClosingSpeedMetersPerSecond.HasValue && e.ClosingSpeedMetersPerSecond.Value > 0f;
    }

    /// <summary>예: "[B 옆 안내] car#251 오른쪽 옆 거리 7.3m 방향 6° 다가옴 3.1m/s".</summary>
    public static string FormatSideGuidance(in HazardEvent e)
    {
        string side = e.PathSide == PathSide.Left ? "왼쪽 옆" : "오른쪽 옆";
        string distance = e.DistanceMeters.HasValue ? $"{e.DistanceMeters.Value:F1}m" : "?";
        string bearing = e.BearingDegrees.HasValue ? $"{e.BearingDegrees.Value:F0}°" : "?";
        return $"[B 옆 안내] {e.Label}#{e.TrackId} {side} 거리 {distance} 방향 {bearing} 다가옴 {e.ClosingSpeedMetersPerSecond.Value:F1}m/s 근거 {e.Evidence}";
    }

    /// <summary>위험(Imminent)이 새로 시작된 이벤트인지. 위험이 이어지는 동안의 값 갱신은 아니다.</summary>
    public static bool IsImminentStart(in HazardEvent e)
    {
        return e.Level == HazardLevel.Imminent && (e.Change == HazardChange.Raised || e.PreviousLevel != HazardLevel.Imminent);
    }

    /// <summary>횡단보도 주의가 새로 시작된 이벤트인지(#202). 같은 트랙이 복도를 나갔다가 다시 들어와도 시작으로 센다.</summary>
    public static bool IsCrosswalkStart(in HazardEvent e)
    {
        return e.Label == DetectionLabels.Crosswalk && e.Change == HazardChange.Raised;
    }

    // 예: [B 횡단보도] crosswalk#41 주의 시작 거리 4.8m 방향 3° 근거 Observed | 관측 4번 위치 확정 아님 마지막 관측 0.6초 전
    /// <summary>횡단보도 주의 시작 한 줄(#202). track이 없으면 이벤트 값만 남긴다. now는 트래커와 같은 실제 시간(초)이다.</summary>
    public static string FormatCrosswalkStart(in HazardEvent e, WorldTrack track, float now)
    {
        var sb = new StringBuilder();
        sb.Append($"[B 횡단보도] {e.Label}#{e.TrackId} 주의 시작");
        sb.Append(e.DistanceMeters.HasValue ? $" 거리 {e.DistanceMeters.Value:F1}m" : " 거리 ?");
        sb.Append(e.BearingDegrees.HasValue ? $" 방향 {e.BearingDegrees.Value:F0}°" : " 방향 ?");
        sb.Append($" 근거 {e.Evidence}");
        if (track == null)
        {
            sb.Append(" | 트랙 없음");
            return sb.ToString();
        }
        sb.Append($" | 관측 {track.hitCount}번 위치 {(track.positionConfirmed ? "확정" : "확정 아님")} 마지막 관측 {now - track.lastUpdateTime:F1}초 전");
        return sb.ToString();
    }

    // 예: [B 위험 시작] car#57 근거 Observed 거리 2.1m 방향 -12° 다가옴 0.8m/s | 트랙 Confirmed 속도 1.8m/s 멈춤 0회(정지 아님) 관측 4번 이력 5개 이동 2.3m 위치-측정 0.4m 마지막 관측 0.3초 전
    // 속도·이동은 수평 거리다. "이동"은 이력의 처음과 끝 사이 거리이고, 판정의 "다가옴"(HazardEvaluator.IsApproaching)이 이 이력을 쓴다.
    /// <summary>위험 시작 한 줄. track이 없으면 이벤트 값만 남긴다. now는 트래커와 같은 실제 시간(초)이다.</summary>
    public static string FormatImminentStart(in HazardEvent e, WorldTrack track, float now)
    {
        var sb = new StringBuilder();
        sb.Append($"[B 위험 시작] {e.Label}#{e.TrackId} 근거 {e.Evidence}");
        sb.Append(e.DistanceMeters.HasValue ? $" 거리 {e.DistanceMeters.Value:F1}m" : " 거리 ?");
        sb.Append(e.BearingDegrees.HasValue ? $" 방향 {e.BearingDegrees.Value:F0}°" : " 방향 ?");
        sb.Append(e.ClosingSpeedMetersPerSecond.HasValue ? $" 다가옴 {e.ClosingSpeedMetersPerSecond.Value:F1}m/s" : " 다가옴 ?");

        if (track == null)
        {
            sb.Append(" | 트랙 없음");
            return sb.ToString();
        }

        Vector3 velocity = track.velocity;
        velocity.y = 0f;
        float historyMove = track.positionHistory.Count >= 2
            ? HorizontalDistance(track.positionHistory[0], track.positionHistory[track.positionHistory.Count - 1])
            : 0f;
        sb.Append($" | 트랙 {track.state} 속도 {velocity.magnitude:F1}m/s 멈춤 {track.stillFrameCount}회({(track.BehavesStatic ? "정지" : "정지 아님")})");
        sb.Append($" 관측 {track.hitCount}번 이력 {track.positionHistory.Count}개 이동 {historyMove:F1}m");
        sb.Append($" 위치-측정 {HorizontalDistance(track.position, track.lastMeasuredPosition):F1}m 마지막 관측 {now - track.lastUpdateTime:F1}초 전");
        if (WorldTracker.IsFastVehicle(track.label)) AppendVehicleEvidence(sb, track, now);
        sb.Append(FormatLastDetection(track));
        return sb.ToString();
    }

    // 예: " | 마지막 탐지 conf 0.52 상자 x0.31~0.74 y0.40~0.62 광선 3.1m"
    /// <summary>
    /// 트랙의 마지막 관측 탐지 값(#205). 11/18 걷기에서 그 자리에 없는 사람·난간 기둥이 위험이 됐는데, 로그에 프레임 최고 신뢰도만 있어서
    /// 위험이 된 탐지가 낮은 신뢰도였는지 몰랐다. 상자를 모르는 트랙(테스트·가짜 이벤트)은 빈 문자열이다.
    /// </summary>
    public static string FormatLastDetection(WorldTrack track)
    {
        if (track == null || track.lastBox.width <= 0f || track.lastBox.height <= 0f) return "";
        Rect b = track.lastBox;
        return $" | 마지막 탐지 conf {track.lastConfidence:F2} 상자 x{b.xMin:F2}~{b.xMax:F2} y{b.yMin:F2}~{b.yMax:F2} 광선 {track.lastRange:F1}m";
    }

    // #145: 차가 왜 "다가옴"이 됐는지 보려고 판정에 쓰인 값을 남긴다(11/15 걷기에서 주차장 오탐 7번이 남았는데 관측별 기록이 없었다).
    // 예: | 차 속도 직전 5.1·그전 4.8m/s 방향차 12° 의심 없음 주차자리 없음 시작 혼자 관측 (-255.1,362.5,1.2초전) (-255.3,360.1,0.9초전) …
    // 관측은 스무딩 전 월드 위치(x,z)다. [B 진단]의 사용자 위치와 맞춰 보면 옆 주차 차로 옮겨 붙었는지 보인다.
    // 관측마다 탐지 상자(화면 비율, 위가 0)와 바닥 광선 거리도 남긴다(#145, 11/17 걷기).
    // 예: (-109.8,-8.7,0.7초전 상자 x0.31~0.74 y0.40~0.62 거리 12.5m)
    // - 거리가 줄어든 만큼 상자 너비가 안 커졌으면: 상자 아래가 가려졌다가 보인 것
    // - 상자 위치가 한 번에 크게 옮겨졌으면: 겹친 옆 차로 넘어간 것
    // - 상자 높이는 그대로인데 위아래로만 움직였으면: 걸을 때 폰 기울기
    private static void AppendVehicleEvidence(StringBuilder sb, WorldTrack track, float now)
    {
        Vector3 last = track.lastRawVelocity;
        Vector3 previous = track.previousRawVelocity;
        last.y = 0f;
        previous.y = 0f;
        string turn = last.magnitude > 0.01f && previous.magnitude > 0.01f ? $"{Vector3.Angle(last, previous):F0}°" : "?";
        string doubt = !track.motionContradicted ? "없음" : track.contradictionConfirmed ? "확정" : "의심";
        sb.Append($" | 차 속도 직전 {last.magnitude:F1}·그전 {previous.magnitude:F1}m/s 방향차 {turn} 의심 {doubt}");
        sb.Append(WorldTracker.IsNearParkedSpot(track) ? " 주차자리 근처" : track.parkedSpot.HasValue ? " 주차자리 벗어남" : " 주차자리 없음");
        // #170: 두 번째 관측 때 주변에 다른 차가 있었는지. "혼자"면 관측 2번 예외(빠른 차)로 위험이 됐을 수 있다.
        sb.Append(track.startedNearOtherVehicle ? " 시작 주변 차 있음" : " 시작 혼자");
        // #229: 최근 관측 중 폰이 빨리 돌 때 찍은 것이 있으면, 돌지 않을 때 찍은 마지막 관측 수. 다가옴은 이 관측들로만 판정한다.
        if (WorldTracker.HasFastTurnObservation(track)) sb.Append($" 안 돌 때 관측 {WorldTracker.SteadyObservationCount(track)}번");
        sb.Append(" 관측");
        for (int k = 0; k < track.measuredHistory.Count; k++)
        {
            Vector3 p = track.measuredHistory[k];
            sb.Append($" ({p.x:F1},{p.z:F1},{now - track.measuredHistoryTimes[k]:F1}초전");
            Rect box = k < track.measuredHistoryBoxes.Count ? track.measuredHistoryBoxes[k] : default;
            if (box.width > 0f && box.height > 0f)
                sb.Append($" 상자 x{box.xMin:F2}~{box.xMax:F2} y{box.yMin:F2}~{box.yMax:F2}");
            float range = k < track.measuredHistoryRanges.Count ? track.measuredHistoryRanges[k] : 0f;
            if (range > 0f) sb.Append($" 거리 {range:F1}m");
            // #229: 이 관측을 찍기 전 0.7초 동안 폰이 돈 각도.
            float phoneTurn = k < track.measuredHistoryTurns.Count ? track.measuredHistoryTurns[k] : 0f;
            if (phoneTurn > 0f) sb.Append($" 폰 회전 {phoneTurn:F0}°");
            sb.Append(')');
        }
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    void Update()
    {
        double realtimeNow = Time.realtimeSinceStartupAsDouble;
        if (logDiagnostics && realtimeNow >= nextDiagnosticsTime)
        {
            nextDiagnosticsTime = realtimeNow + diagnosticsIntervalSeconds;
            LogDiagnostics();
        }

        if (!geoAnchorController.IsAnchored) return;

        publisher.ObservedMaxAgeSeconds = worldTracker.StillLostTimeoutSeconds;
        publisher.CustomObservedMaxAgeSeconds = worldTracker.CustomStillLostTimeoutSeconds;
        publisher.CrosswalkObservedMaxAgeSeconds = worldTracker.CrosswalkStillLostTimeoutSeconds;
        publisher.Tick(
            worldTracker.GetAllTracks(),
            geoAnchorController.PlayerTransform,
            hallwayLength,
            hallwayHalfWidth,
            staticImminentDistance,
            imminentReleaseHoldSeconds,
            (float)realtimeNow, // 트래커와 같은 실제 시간
            realtimeNow,
            onDeviceDetector.IsInputStale(realtimeNow),
            ArTrackingMonitor.IsTrackingLost);

        if (logDiagnostics && realtimeNow >= nextPersonLogTime)
        {
            nextPersonLogTime = realtimeNow + personLogIntervalSeconds;
            LogNearestPerson((float)realtimeNow);
        }
    }

    // #132: 가장 가까운 사람 트랙 하나를 [B 사람] 한 줄로 남긴다. 판정이 끝난 뒤라 경고 단계도 같이 적는다.
    private void LogNearestPerson(float now)
    {
        Transform player = geoAnchorController.PlayerTransform;
        if (player == null || worldTracker == null) return;

        WorldTrack nearest = FindNearestPerson(worldTracker.GetAllTracks(), player.position, personLogMaxDistance);
        if (nearest == null) return;

        HazardLevel level = HazardLevel.None;
        foreach (HazardEvent e in publisher.ActiveHazards)
        {
            if (e.TrackId == nearest.id) { level = e.Level; break; }
        }
        Debug.Log(FormatNearestPerson(nearest, player.position, player.forward, level, now));
    }

    /// <summary>사용자에게서 maxDistance 안에 있는 사람 트랙 중 가장 가까운 것. 없으면 null이다(#132).</summary>
    public static WorldTrack FindNearestPerson(IEnumerable<WorldTrack> tracks, Vector3 playerPosition, float maxDistance)
    {
        WorldTrack nearest = null;
        float best = maxDistance;
        foreach (WorldTrack t in tracks)
        {
            if (t.label != DetectionLabels.Person) continue;
            float distance = HorizontalDistance(t.position, playerPosition);
            if (distance > best) continue;
            best = distance;
            nearest = t;
        }
        return nearest;
    }

    // 예: [B 사람] person#110 거리 4.3m(측정 4.5m) 앞 4.3 옆 -0.1m 측정 위치 (4.9, -12.2) 상태 Confirmed 멈춤 3회(정지) 속도 0.2m/s 마지막 관측 0.3초 전 경고 Caution
    // 거리는 스무딩된 트랙 위치, 측정은 스무딩 전 마지막 관측까지다. 측정 위치가 제자리에서 얼마나 흔들리는지, 멈춤·이동이 오가는지 본다.
    public static string FormatNearestPerson(WorldTrack t, Vector3 playerPosition, Vector3 playerForward, HazardLevel level, float now)
    {
        Vector3 forward = playerForward;
        forward.y = 0f;
        forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
        Vector3 right = new Vector3(forward.z, 0f, -forward.x);
        Vector3 offset = t.position - playerPosition;
        offset.y = 0f;
        Vector3 velocity = t.velocity;
        velocity.y = 0f;

        var sb = new StringBuilder();
        sb.Append($"[B 사람] {t.label}#{t.id} 거리 {offset.magnitude:F1}m(측정 {HorizontalDistance(t.lastMeasuredPosition, playerPosition):F1}m)");
        sb.Append($" 앞 {Vector3.Dot(offset, forward):F1} 옆 {Vector3.Dot(offset, right):F1}m 측정 위치 ({t.lastMeasuredPosition.x:F1}, {t.lastMeasuredPosition.z:F1})");
        sb.Append($" 상태 {t.state} 멈춤 {t.stillFrameCount}회({(t.BehavesStatic ? "정지" : "정지 아님")}) 속도 {velocity.magnitude:F1}m/s");
        sb.Append($" 마지막 관측 {now - t.lastUpdateTime:F1}초 전 경고 {level}");
        return sb.ToString();
    }

    // 예: [B 진단] 프레임 3(실패 0, 트래킹 끊김 0) 탐지 5 → 대상 2 → 크기 0, 아래 잘림 0, 지면 없음 2(샘플 벽 6·허공 2(가파름 1·평면 0)·광선 0), 엇갈림 0, 멂 0, 가까움 0 → 추적 0 | 트랙 임시 0·확정 0·Lost 0·배치 0 | 위험 0·주의 0·Stale 0
    // 배치된 트랙은 앞·옆 거리를 같이 남긴다. 복도는 앞 0~hallwayLength, 옆 ±hallwayHalfWidth다.
    private void LogDiagnostics()
    {
        if (onDeviceDetector == null || worldTracker == null) return;

        OnDeviceDetector.PipelineDiagnostics d = onDeviceDetector.TakeDiagnostics();
        DetectionFrameProcessor.StageCounts s = d.Stages;

        int tentative = 0, confirmed = 0, lost = 0, spawned = 0;
        foreach (WorldTrack t in worldTracker.GetAllTracks())
        {
            if (t.state == WorldTrackState.Tentative) tentative++;
            else if (t.state == WorldTrackState.Confirmed) confirmed++;
            else if (t.state == WorldTrackState.Lost) lost++;
            if (t.visualsSpawned) spawned++;
        }

        int imminent = 0, caution = 0, stale = 0;
        foreach (HazardEvent e in publisher.ActiveHazards)
        {
            if (e.Evidence == HazardEvidence.Stale) stale++;
            else if (e.Level == HazardLevel.Imminent) imminent++;
            else caution++;
        }

        StringBuilder sb = diagnosticsText;
        sb.Clear();
        sb.Append("[B 진단] ");
        if (!geoAnchorController.IsAnchored) sb.Append("위치 정렬 전이라 탐지 안 함 | ");
        sb.Append($"프레임 {d.Frames}(실패 {d.FailedFrames}, 트래킹 끊김 {d.TrackingLostFrames}) 탐지 {d.Results} → 대상 {s.Relevant}");
        // #155: 허공 중 "가파름"은 아래를 충분히 봤는데도 안 맞은 샘플이다. 많으면 지도 지형이 실제 땅과 어긋났다.
        // #155 2단계: 허공 중 "평면"은 지형 대신 바닥 높이 평면으로 위치를 찾은 샘플이다.
        sb.Append($" → 크기 {s.BoxSize}, 아래 잘림 {s.EdgeHidden}, 지면 없음 {s.NoGround}(샘플 벽 {d.WallSamples}·허공 {d.MissSamples}(가파름 {d.SteepMissSamples}·평면 {d.PlaneSamples})·광선 {d.NoRaySamples})");
        sb.Append($", 엇갈림 {s.Spread}, 멂 {s.TooFar}, {FormatTooNear(s)} → 추적 {s.Accepted}");
        if (s.StairsRightAhead > 0 || s.CrosswalkOnStairs > 0) sb.Append($"(계단 바로 앞 {s.StairsRightAhead}, 계단 위 횡단보도 버림 {s.CrosswalkOnStairs})");
        if (s.Accepted > 0) sb.Append($"(마지막 {s.LastAcceptedDistance:F1}m)");
        // #229: 이 구간에서 폰이 가장 많이 돈 각도(0.7초 안)와, 빨리 돈 것으로 본 프레임 수. 걸을 때 흔들림이 기준(15°)에 걸리는지 본다.
        sb.Append($" | 폰 회전 최대 {s.MaxCameraTurn:F0}°(빠름 {s.FastTurnFrames}프레임)");
        sb.Append($" | 트랙 임시 {tentative}·확정 {confirmed}·Lost {lost}·배치 {spawned}");
        sb.Append($" | 위험 {imminent}·주의 {caution}·Stale {stale}");
        sb.Append($" | Observed 기준 {worldTracker.StillLostTimeoutSeconds:F1}초·custom {worldTracker.CustomStillLostTimeoutSeconds:F1}초"); // #139

        Transform player = geoAnchorController.IsAnchored ? geoAnchorController.PlayerTransform : null;
        if (player != null)
        {
            // #155: 바닥 광선이 나가는 곳(Camera.main = GeoPlayer)에서 지도 지형까지 높이. 평평한 지형이면 늘 eyeHeight(약 1.5m)이고,
            // "없음"이면 발밑 지형이 비었다(범위 밖·타일 로딩). AR 카메라는 AR 세션 좌표라 지형과 높이를 비교할 수 없다(11/15 확인).
            // 실제 폰 높이는 AR 평면이 있을 때 "폰 높이(AR)"로 따로 남긴다. eyeHeight와 차이가 크면 그만큼 거리가 비율로 틀린다.
            float? terrainHeight = onDeviceDetector.HeightAboveTerrain(player.position);
            sb.Append(terrainHeight.HasValue ? $" | 발밑 지형 {terrainHeight.Value:F1}m" : " | 발밑 지형 없음");
            float? phoneHeight = onDeviceDetector.ArEyeHeight();
            sb.Append(phoneHeight.HasValue ? $" | 폰 높이(AR) {phoneHeight.Value:F2}m" : " | 폰 높이(AR) 없음");

            Vector3 forward = player.forward;
            forward.y = 0f;
            forward.Normalize();
            Vector3 right = player.right;
            right.y = 0f;
            right.Normalize();

            // 앞·옆은 폰 방향 기준이라 폰을 돌리면 바뀐다. 위험물이 제자리에 있는지는 월드 위치(x, z)로 본다(#72).
            // 위치는 스무딩된 트랙 위치이고, 측정은 스무딩 전 마지막 관측 위치다. 흔들림 크기는 측정으로 본다.
            sb.Append($" | 사용자 ({player.position.x:F1}, {player.position.z:F1}) 방향 {player.eulerAngles.y:F0}°");

            int listed = 0;
            foreach (WorldTrack t in worldTracker.GetAllTracks())
            {
                if (!t.visualsSpawned) continue;
                if (++listed > 3) break;
                Vector3 offset = t.position - player.position;
                sb.Append($" / {t.label}#{t.id} 앞 {Vector3.Dot(offset, forward):F1} 옆 {Vector3.Dot(offset, right):F1}m 위치 ({t.position.x:F1}, {t.position.z:F1}) 측정 ({t.lastMeasuredPosition.x:F1}, {t.lastMeasuredPosition.z:F1}) {(t.BehavesStatic ? "멈춤" : "이동")} 이력 {t.positionHistory.Count}");
            }
        }

        Debug.Log(sb.ToString());
    }

    void OnDisable()
    {
        publisher.ClearAll(HazardClearReason.SessionReset, Time.realtimeSinceStartupAsDouble);
    }
}
