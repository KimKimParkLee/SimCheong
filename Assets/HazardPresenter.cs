using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// B의 위험 이벤트(IHazardEventSource)를 받아 비프·음성·깜빡임으로 표현한다. 판정은 B, 표현은 C.
/// 규칙은 C-1 설계서 4~6장을 따른다.
///   - 비프는 한 번에 하나: 가장 위험한 대상만 울린다 (단계 → 거리 → 다가오는 속도 순으로 고름).
///     물체마다 따로 울리면 여러 개일 때 소리가 겹쳐서 어느 쪽이 위험한지 구분이 안 된다.
///   - 음성은 1등 대상이 위험(Imminent)일 때만 "정면 5미터 자동차"처럼 방향·거리·대상으로 말한다 (C-1 7장).
///     같은 대상 이름의 첫 안내는 4초 동안 다시 하지 않는다 - 사람 여러 명이 서 있어도 계속 말하지 않게 하기 위함.
///     위험이 계속되면 8초마다(멈춘 대상은 빼고, C-25), 또는 거리가 마지막 안내의 절반 이하로 줄면 다시 말하고, 1.5m 안으로 들어오면
///     "바로 앞 자동차"라고 한 번 더 말한다. 문장 사이는 최소 1.5초를 둔다 (C-1 5·6장).
///   - 진동: 위험을 처음 안내할 때 짧게 3번(Danger), 1.5m 안에 있는 동안 0.5초마다 톡(Near) (C-1 9장).
///   - 비프의 좌우는 스테레오(panStereo)로 직접 정한다 (C-1 8장). 3D 소리는 각도가 작으면 좌우 차이가 거의 없어서,
///     정면(±5°)만 가운데로 두고, 조금이라도 옆이면 확실히 한쪽으로 치우치게 한다 (25° 이상이면 거의 끝). 거리 볼륨도 직접 정하고,
///     멀어도 일정 크기 아래로는 줄이지 않는다. useStereoPan을 끄면 예전 3D 방식으로 돌아간다 (C-13 비교용).
///   - Lost/Predicted는 안 보일 뿐 안전하다는 뜻이 아니라서 경고를 유지하고, Stale(입력 자체가 오래됨)은 비프에서 뺀다.
///   - Cleared는 이유와 상관없이 비프·깜빡임만 멈춘다. "지나갔어요" 같은 안내는 하지 않는다.
///   - 횡단보도(crosswalk)는 위험이 아니라 안내다 (C-30). 위험 목록과 따로 받아서 비프·깜빡임·배너·바닥 원·복도 색에 넣지 않고,
///     track마다 한 번 "정면 5미터 횡단보도"라고 말하고(다른 경고를 끊지 않는 Info) 가벼운 진동(Notice)을 한 번 준다.
///   - 짧은 음성(C-39, UserModes.ShortVoice)이면 거리를 빼고(BuildDangerPhrase), A-33으로 처음과 "바로 앞"일 때만 말한다(거리 절반·8초 반복 없음).
///   - 다른 기능의 안내 한 문장(A-33, RequestInfo: "초록불로 바뀌었습니다")도 횡단보도 안내와 같은 규칙으로 여기서 말한다.
///   - 옆 안내 (C-42, 11/22 깔때기 복도): 깔때기 밖·예전 네모 안이면 B가 '주의' + PathSide(Left/Right, 걷는 방향 기준)로 보낸다.
///     그중 움직이며 다가오는 것만 "오른쪽 옆 자동차"처럼 거리 없이 한 번 말한다. 진동은 없고 위험 음성을 끊지 않는다(Info).
///     서 있는 차·옆 볼라드는 비프만 낸다(주차 줄을 지날 때 계속 말하지 않게). 같은 쪽·같은 대상은 sideCooldownSeconds 안에 다시 말하지 않는다.
///     C-45(11/23 걷기: 옆 안내 10번이 거의 다 주차 차): 다가옴 2.0m/s 이상이고, 같은 대상이 sideConfirmSeconds 넘게
///     새 관측 2번 이상에서 연속으로 만족해야 말한다. 흔들림(0.6~1.4m/s)과 한 번 튄 위치(2~17m/s)를 거른다.
///     "옆"을 넣는 이유: 위험 경고도 45°를 넘으면 "오른쪽 자동차"라서 소리만으로 구분이 안 된다.
///     좌우를 bearing이 아니라 PathSide로 정하는 이유: bearing은 폰 기준이고, 5~8m 앞 옆 1m는 8~12°라 "정면"이 된다.
///     안내끼리 같은 때 기다리면 옆 안내(다가오는 대상)를 횡단보도 안내·RequestInfo보다 먼저 말한다.
///   - 계단 5초 (C-43, 11/23 찬빈 걷기): 계단은 멈춘 고정물 + 네모 복도라 오르내리는 동안 다음 칸이 늘 1~3m 앞에 있어 계속 '위험'이고,
///     트래커가 계단을 새 대상으로 다시 잡을 때마다 "바로 앞 계단"이 다시 나왔다(+ 빠른 비프·0.5초 진동).
///     그래서 "바로 앞 계단"을 말하면 stairsQuietSeconds 동안 계단을 조용히 둔다(비프·진동·음성 없음, 1등·복도 주황에서도 뺀다).
///     끝나면 계단이 아직 있으면 다시 한 번 알린다 → 오르내리는 동안 5초에 한 번. 멀리서 처음 알리는 "정면 4미터 계단"은 그대로다.
///     계단 이름은 B의 StairsDirection(#277)으로 "위쪽 계단"·"아래쪽 계단", 모르면 "계단"이다(GetSpokenTarget, C-44).
///     C-44: 조용히는 시작한 방향과 같은 계단만이다. 위쪽 계단 끝에서 바로 아래쪽 계단이 이어지면(육교) 조용한 중이어도 바로 알린다.
///     같은 이름 4초 대기도 계단은 방향별로 따로 세고, 같은 계단 트랙의 방향이 바뀌면 한 번 다시 알린다.
///     조용한 동안에도 다른 위험(계단에서 내려오는 사람 등)은 평소처럼 알린다. 판정(B)은 그대로이고 표현만 바꾼다.
///
/// 이벤트 소스는 두 칸이다 (C-14).
///   - Event Source: 실제 위험 경고(HazardWarningManager). 비우거나 IHazardEventSource가 아니면 씬에서 다른 소스를 찾는다.
///   - Test Event Source: 개발자 모드의 가짜 시나리오 버튼(FakeHazardEventSource). 실제 경고와 같이 받는다.
/// 복도 색(위험이면 빨강)도 여기서 바꾼다. B-2 뒤로 HazardWarningManager는 판정만 하고 표현은 하지 않는다 (C-16).
/// </summary>
public class HazardPresenter : MonoBehaviour
{
    [SerializeField] private MonoBehaviour eventSource; // 실제 위험 경고 (HazardWarningManager). 비우면 씬에서 찾는다
    [SerializeField] private MonoBehaviour testEventSource; // 가짜 시나리오 버튼 (FakeHazardEventSource). 버튼은 개발자 모드에서만 보인다
    [SerializeField] private Transform listener; // 비프 위치 계산 기준(사용자). 비우면 GeoAnchorController.PlayerTransform, 없으면 메인 카메라
    [SerializeField] private HallwayVisualizer hallwayVisualizer; // 위험(Imminent)이 하나라도 있으면 복도를 빨갛게
    [SerializeField] private float cautionVolume = 0.5f; // 주의 비프는 위험보다 작게 (C-1 4장)
    [SerializeField] private float speechCooldownSeconds = 4f;
    [SerializeField] private float nearDistance = 1.5f; // 이보다 가까우면 "바로 앞" - 비프를 가장 짧은 간격으로 낸다
    [SerializeField] private float tieDistance = 0.5f; // 거리 차이가 이 안이면 더 빨리 다가오는 쪽을 1등으로 본다
    [SerializeField] private float repeatSeconds = 8f; // 움직이는 위험이 계속되면 이 간격으로 다시 안내 (멈춘 대상은 반복하지 않음)
    [SerializeField] private float minSpeechGapSeconds = 1.5f; // 문장 사이 최소 간격. 연달아 말하면 알아듣기 어렵다
    [SerializeField] private bool useStereoPan = true; // 끄면 예전처럼 물체 위치에서 나는 3D 소리 (비교 테스트용)
    [SerializeField] private float centerDeadZone = 5f; // 이 각도 안이면 가운데 (정말 정면인 것만)
    [SerializeField] private float minSidePan = 0.5f; // 가운데를 벗어나면 바로 이만큼은 치우친다 - 조금 옆인데 가운데처럼 들리지 않게
    [SerializeField] private float panFullAngle = 25f; // 이 각도 이상이면 한쪽 끝까지
    [SerializeField] private float maxPan = 0.9f; // 한쪽 이어폰만 쓰는 사용자도 있어서, 반대쪽 소리를 완전히 없애지 않는다
    [SerializeField] private float farVolume = 0.5f; // 멀리 있어도 이 비율 아래로는 줄이지 않는다 (위험 비프는 잘 들려야 함)
    [SerializeField] private float guideCooldownSeconds = 30f; // 횡단보도 안내를 말한 뒤 이 시간 안에는 다시 말하지 않는다 (track이 끊겼다 다시 생겨도)
    [SerializeField] private float guideMaxWaitSeconds = 3f; // 다른 음성 때문에 이보다 오래 못 말하면 버린다 (늦은 안내는 위치가 틀린다)
    [SerializeField] private float sideCooldownSeconds = 8f; // 같은 쪽·같은 대상 옆 안내는 이 시간 안에 다시 말하지 않는다 (C-42, 차가 줄지어 올 때)
    // 이보다 빨리 다가와야 옆 안내 (m/s). 서 있거나 멀어지는 대상은 비프만.
    // C-45: 0.5 → 2.0. 11/23 걷기에서 0.6~1.4m/s 옆 안내는 주차 차 위치 흔들림이었다(다가옴은 물체 속도라 사용자 걸음은 안 들어간다)
    [SerializeField] private float sideMinClosingSpeed = 2.0f;
    // C-45: 같은 대상이 이 시간 넘게 연속으로(갱신 2번 이상) 옆에서 다가와야 말한다. 11/23 걷기에서 2.3~17m/s로 찍힌 옆 안내도
    // 주차 차였다(상자가 잘려 트랙 위치가 한 번 튄 값). 한 번 튄 값은 다음 갱신에서 이어지지 않는다
    [SerializeField] private float sideConfirmSeconds = 0.4f;
    [SerializeField] private float stairsQuietSeconds = 5f; // "바로 앞 계단"을 말한 뒤 계단을 이만큼 조용히 둔다 (C-43, 오르내리는 동안 계속 울리지 않게)

    // 트랙별 마지막 안내. 다시 안내할지(시간·거리) 판단하는 데 쓴다.
    private struct Announcement
    {
        public float time;
        public float distance;
        public bool near;
        public StairsDirection stairs; // 계단이면 말할 때의 위쪽·아래쪽 (C-44: 같은 계단 방향이 바뀌면 다시 알린다)
    }

    private readonly List<IHazardEventSource> sources = new List<IHazardEventSource>();
    private readonly Dictionary<int, HazardEvent> active = new Dictionary<int, HazardEvent>();
    private readonly Dictionary<string, float> lastSpokenTimeByLabel = new Dictionary<string, float>();
    private readonly Dictionary<int, Announcement> announced = new Dictionary<int, Announcement>();
    private float lastSpeechTime = -999f;
    private bool nearVibrating = false;

    // 횡단보도 안내 (C-30)
    private readonly HashSet<int> guideAnnounced = new HashSet<int>();
    private HazardEvent? pendingGuide;
    private float pendingGuideSince;
    private float lastGuideSpokenTime = -999f;

    // 옆 안내 (C-42). 기다리는 대상은 track id만 두고, 말할 때 active의 최신 값으로 다시 확인한다
    private readonly HashSet<int> sideAnnounced = new HashSet<int>();
    private readonly Dictionary<string, float> lastSideSpokenTime = new Dictionary<string, float>();
    private int? pendingSideTrackId;
    private float pendingSideSince;
    // C-45: 옆 안내 조건을 처음 만족한 시각과 그때의 관측 시각. B는 0.2초마다 같은 관측 값을 다시 보내기도 해서,
    // 시간만 재지 않고 관측 시각(ObservedAtSeconds)이 새로 바뀐 관측(= 다른 탐지)에서도 조건을 만족해야 연속으로 본다
    private struct SideCandidate { public float since; public double observedAt; }
    private readonly Dictionary<int, SideCandidate> sideCandidateSince = new Dictionary<int, SideCandidate>();

    // 계단 5초 조용히 (C-43). 0보다 크면 이 시각까지 계단은 비프·진동·음성을 내지 않는다
    // C-44: 방향마다 따로 둔다([Unknown, Up, Down]). 위쪽 계단이 조용한 중에 아래쪽 계단을 알려도 위쪽은 계속 조용하다
    private readonly float[] stairsQuietUntil = { -1f, -1f, -1f };
    private readonly List<int> stairsIdsScratch = new List<int>(); // 조용히가 끝날 때 계단 track을 모으는 칸 (매번 새로 만들지 않게)

    private HazardBeeper beeper;
    private AudioSource beeperAudio;
    private int beepingTrackId = -1;

    private GeoAnchorController geoAnchor;
    private bool geoSearched = false;

    // 디버그 표시용 (FakeHazardEventSource 화면에 보여준다)
    public HazardEvent? CurrentTop { get; private set; }
    public string LastSpoken { get; private set; } = "";
    public float CurrentPan => beeperAudio != null ? beeperAudio.panStereo : 0f; // -1 왼쪽 ~ 1 오른쪽
    public float NearDistance => nearDistance; // 상태 배너(HazardBanner)가 "바로 앞" 기준을 같게 쓰도록
    public IReadOnlyCollection<HazardEvent> ActiveHazards => active.Values; // 바닥 위험 원(HazardFloorView)이 대상마다 그릴 때 쓴다
    // A-28: 지금 보이는 안내 대상(횡단보도). 위험 목록과 따로 둔다. HazardFloorView가 바닥에 줄무늬·화살표로 그릴 때만 쓴다
    public IReadOnlyCollection<HazardEvent> ActiveGuides => activeGuides.Values;
    private readonly Dictionary<int, HazardEvent> activeGuides = new Dictionary<int, HazardEvent>();

    void Awake()
    {
        // 비프는 대상마다 따로 두지 않고 이 하나를 1등 대상 위치로 옮겨가며 울린다
        var beeperObj = new GameObject("PresenterBeeper");
        beeperObj.transform.SetParent(transform, false);
        beeper = beeperObj.AddComponent<HazardBeeper>();
        beeperAudio = beeperObj.GetComponent<AudioSource>();
    }

    void OnEnable()
    {
        ResolveSources();
        if (sources.Count == 0)
        {
            Debug.LogWarning("[HazardPresenter] 위험 이벤트 소스(IHazardEventSource)를 찾지 못함");
            return;
        }

        foreach (var source in sources)
        {
            source.HazardChanged += Apply;

            // 늦게 켜졌으면 지금 활성인 위험부터 받는다. 음성·진동은 Update에서 1등 대상 기준으로 정한다.
            if (source.ActiveHazards != null)
            {
                foreach (var e in source.ActiveHazards) Apply(e);
            }
        }
    }

    void OnDisable()
    {
        foreach (var source in sources) source.HazardChanged -= Apply;
        sources.Clear();

        foreach (var id in active.Keys) HazardView.Show(id, HazardLevel.None);
        active.Clear();
        announced.Clear();
        guideAnnounced.Clear();
        activeGuides.Clear();
        pendingGuide = null;
        pendingInfo = null;
        sideAnnounced.Clear();
        lastSideSpokenTime.Clear();
        sideCandidateSince.Clear();
        pendingSideTrackId = null;
        for (int i = 0; i < stairsQuietUntil.Length; i++) stairsQuietUntil[i] = -1f;
        StopBeeper();
        StopNearVibration();
        CurrentTop = null;
    }

    private void Apply(HazardEvent e)
    {
        if (IsGuide(e.Label))
        {
            ApplyGuide(e);
            return;
        }

        if (e.Change == HazardChange.Cleared || e.Level == HazardLevel.None)
        {
            active.Remove(e.TrackId);
            announced.Remove(e.TrackId);
            sideAnnounced.Remove(e.TrackId);
            sideCandidateSince.Remove(e.TrackId);
            if (pendingSideTrackId == e.TrackId)
            {
                pendingSideTrackId = null;
                Debug.Log($"[C 음성] (안 함) 옆 안내 | track {e.TrackId} | 이유=말하기 전에 해제됨({e.ClearReason})");
            }
            HazardView.Show(e.TrackId, HazardLevel.None);
            if (beepingTrackId == e.TrackId) StopBeeper();
            return;
        }

        active[e.TrackId] = e;
        HazardView.Show(e.TrackId, e.Level);
        ConsiderSide(e);
    }

    void Update()
    {
        UpdateStairsQuiet();
        CurrentTop = PickTop();

        if (hallwayVisualizer != null)
        {
            bool anyImminent = false;
            foreach (var e in active.Values)
            {
                if (IsQuietStairs(e)) continue; // 조용한 계단은 복도 주황에서도 뺀다 (C-43)
                if (e.Level == HazardLevel.Imminent) { anyImminent = true; break; }
            }
            hallwayVisualizer.SetWarningState(anyImminent);
        }

        if (!CurrentTop.HasValue)
        {
            StopBeeper();
            StopNearVibration();
            TryAnnounceSide(); // 안내끼리는 옆 안내(다가오는 대상)가 먼저
            TryAnnounceGuide();
            TryAnnounceInfo();
            return;
        }

        HazardEvent top = CurrentTop.Value;
        Transform origin = ResolveListener();

        // 1등이 바뀌면 리듬을 처음부터 다시 시작한다 (바로 한 번 울리도록)
        if (beepingTrackId != top.TrackId)
        {
            beeper.StopBeeping();
            beepingTrackId = top.TrackId;
        }

        Vector3 position = EstimatePosition(top, origin);
        beeper.transform.position = position;

        // 거리를 모르면(거리도 바닥 위치도 없음) 음성에는 숫자를 넣지 않고, 비프는 느린 간격으로 낸다
        float? knownDistance = top.DistanceMeters;
        if (!knownDistance.HasValue && top.GroundPositionWorld.HasValue && origin != null)
            knownDistance = Vector3.Distance(position, origin.position);
        float distance = knownDistance ?? 8f;
        float beepDistance = distance < nearDistance ? 0f : distance; // HazardBeeper는 0.5m 이하에서 가장 짧은 간격

        bool imminent = top.Level == HazardLevel.Imminent;
        float baseVolume = imminent ? 1f : cautionVolume;
        if (useStereoPan)
        {
            beeperAudio.spatialBlend = 0f; // 2D 소리: 좌우와 크기를 아래에서 직접 정한다
            beeperAudio.panStereo = GetStereoPan(top, origin, position);
            beeperAudio.volume = baseVolume * Mathf.Lerp(1f, farVolume, Mathf.InverseLerp(2f, 15f, distance));
        }
        else
        {
            beeperAudio.spatialBlend = 1f; // 3D 소리: 물체 위치와 AudioListener 방향으로 정해진다 (HazardBeeper 기본)
            beeperAudio.panStereo = 0f;
            beeperAudio.volume = baseVolume;
        }
        beeper.UpdateBeeping(beepDistance, inHallway: imminent);

        UpdateVoiceAndHaptics(top, knownDistance);
        TryAnnounceSide(); // 안내끼리는 옆 안내(다가오는 대상)가 먼저
        TryAnnounceGuide();
        TryAnnounceInfo();
    }

    // 1등 대상 기준으로 음성·진동을 정한다. 주의 단계는 비프만 낸다.
    private void UpdateVoiceAndHaptics(HazardEvent top, float? distance)
    {
        bool imminent = top.Level == HazardLevel.Imminent;
        bool near = imminent && distance.HasValue && distance.Value < nearDistance;

        // 바로 앞에 있는 동안 0.5초마다 톡. 멀어지거나 1등이 위험이 아니게 되면 멈춘다.
        if (near && !nearVibrating)
        {
            HapticsBridge.Vibrate(HapticsBridge.Near, repeat: true);
            nearVibrating = true;
        }
        else if (!near)
        {
            StopNearVibration();
        }

        if (!imminent) return;
        if (Time.time - lastSpeechTime < minSpeechGapSeconds) return;

        if (!announced.TryGetValue(top.TrackId, out Announcement last))
        {
            // 처음 안내. 같은 대상 이름을 방금 말했으면(쿨다운) 기다린다. 계단은 위쪽·아래쪽을 따로 센다 (C-44)
            string label = SpeechCooldownKey(top);
            if (lastSpokenTimeByLabel.TryGetValue(label, out float t) && Time.time - t < speechCooldownSeconds) return;

            Speak(top, distance, "처음");
            if (!near) HapticsBridge.Vibrate(HapticsBridge.Danger); // 바로 앞이면 Near 반복이 이미 울리고 있다
            return;
        }

        // 다시 안내: 바로 앞에 처음 들어왔을 때, 또는 실제로 보이는 대상이 8초 지났거나 거리가 절반 이하로 줄었을 때.
        // Lost/Predicted는 마지막으로 본 거리라서 새 숫자를 말하지 않는다.
        // 멈춘 대상(주차 차·볼라드·서 있는 사람)은 8초 반복을 하지 않는다 (C-25). 좁은 통로에서 같은 말을 계속 들으면
        // 피곤해서 경고를 흘려듣게 된다. 다가가서 거리가 절반이 되거나 바로 앞이 되면 다시 말하고, 비프는 계속 울린다.
        bool becameNear = near && !last.near;
        bool observed = top.Evidence == HazardEvidence.Observed;
        bool timeToRepeat = !top.IsStatic && Time.time - last.time >= repeatSeconds;
        bool halved = distance.HasValue && distance.Value <= last.distance * 0.5f;
        // C-44: 같은 계단 트랙의 위쪽·아래쪽이 바뀌면(B는 연속 3번 봐야 바꾼다) 한 번 다시 알린다. 모름(Unknown)으로 바뀐 것은 세지 않는다
        bool stairsTurned = IsStairs(top.Label) && top.StairsDirection != StairsDirection.Unknown && top.StairsDirection != last.stairs;
        if (becameNear) Speak(top, distance, "바로 앞");
        else if (stairsTurned) Speak(top, distance, "계단 방향 바뀜");
        else if (UserModes.ShortVoice) return; // A-33: 짧은 음성은 처음과 바로 앞만 말한다. 거리가 없어 "거리 절반" 반복은 같은 말만 되풀이한다
        else if (observed && halved) Speak(top, distance, "거리 절반");
        else if (observed && timeToRepeat) Speak(top, distance, "8초");
    }

    // reason은 걷기 로그에서 음성이 왜 나왔는지 세는 데 쓴다 (C-26).
    private void Speak(HazardEvent e, float? distance, string reason)
    {
        string text = BuildDangerPhrase(e, distance);
        TTSBridge.Speak(text, TTSBridge.Priority.Urgent); // 위험 경고는 다른 안내를 끊고 바로 말한다
        // [TTS] 로그는 에디터에서만 찍혀서, 폰 걷기 테스트에서도 음성 개수와 이유를 셀 수 있게 따로 남긴다
        Debug.Log($"[C 음성] {text} | track {e.TrackId} | 멈춤={e.IsStatic} | 이유={reason}");

        lastSpeechTime = Time.time;
        lastSpokenTimeByLabel[SpeechCooldownKey(e)] = Time.time;
        bool spokeNear = distance.HasValue && distance.Value < nearDistance;
        announced[e.TrackId] = new Announcement
        {
            time = Time.time,
            distance = distance ?? float.MaxValue,
            near = spokeNear,
            stairs = e.StairsDirection
        };
        LastSpoken = text;

        // "바로 앞 계단"을 말했으면 그 방향 계단을 잠시 조용히 둔다 (C-43, C-44: 같은 방향만)
        if (spokeNear && IsStairs(e.Label))
        {
            stairsQuietUntil[(int)e.StairsDirection] = Time.time + stairsQuietSeconds;
            Debug.Log($"[C 음성] 계단 {stairsQuietSeconds:F0}초 조용히 시작 | {GetSpokenTarget(e)} | track {e.TrackId}");
        }
    }

    public static bool IsStairs(string label)
    {
        return string.Equals(label, DetectionLabels.Stairs, System.StringComparison.OrdinalIgnoreCase);
    }

    // 같은 이름 대기(speechCooldownSeconds) 열쇠. 계단은 위쪽·아래쪽을 따로 둔다 (C-44: 위쪽 계단을 말한 직후 아래쪽 계단이 막히지 않게)
    private static string SpeechCooldownKey(HazardEvent e)
    {
        string label = e.Label ?? "";
        if (!IsStairs(label)) return label;
        switch (e.StairsDirection)
        {
            case StairsDirection.Up: return "stairs/up";
            case StairsDirection.Down: return "stairs/down";
            default: return "stairs";
        }
    }

    // 지금 조용히 둘 계단인지 (C-43). C-44: 그 방향의 계단을 "바로 앞"으로 말했을 때만 조용히 둔다.
    // 다른 방향(예: 위쪽 계단 끝에서 바로 이어지는 아래쪽 계단, 육교)은 조용한 중이어도 바로 알린다.
    // 방향을 모르는 계단(Unknown)은 어느 방향이든 조용한 중이면 같은 계단으로 보고 조용히 둔다(애매한 관측으로 다시 울리지 않게).
    private bool IsQuietStairs(HazardEvent e)
    {
        if (!IsStairs(e.Label)) return false;
        if (e.StairsDirection != StairsDirection.Unknown) return IsQuietDirection(e.StairsDirection);
        return IsQuietDirection(StairsDirection.Unknown) || IsQuietDirection(StairsDirection.Up) || IsQuietDirection(StairsDirection.Down);
    }

    private bool IsQuietDirection(StairsDirection d)
    {
        float until = stairsQuietUntil[(int)d];
        return until > 0f && Time.time < until;
    }

    // 조용히가 끝나면, 아직 있는 계단을 "말하지 않은 대상"으로 되돌려서 다음 Update에서 한 번 다시 알리게 한다.
    // 계단이 그대로 1.5m 안이면 다시 "바로 앞 계단" → 또 조용히. 그래서 오르내리는 동안 5초에 한 번 알린다.
    // C-44: 방향마다 따로 끝난다. 끝난 방향의 계단만 되돌린다(방향을 모르는 계단은 Unknown 조용히가 끝날 때).
    private void UpdateStairsQuiet()
    {
        for (int i = 0; i < stairsQuietUntil.Length; i++)
        {
            if (stairsQuietUntil[i] <= 0f || Time.time < stairsQuietUntil[i]) continue;
            stairsQuietUntil[i] = -1f;
            var direction = (StairsDirection)i;

            stairsIdsScratch.Clear();
            foreach (var e in active.Values)
            {
                if (IsStairs(e.Label) && e.StairsDirection == direction) stairsIdsScratch.Add(e.TrackId);
            }
            foreach (int id in stairsIdsScratch) announced.Remove(id);
            Debug.Log($"[C 음성] 계단 조용히 끝 | {GetSpokenTarget(DetectionLabels.Stairs, direction)} {stairsIdsScratch.Count}개" +
                      $"{(stairsIdsScratch.Count > 0 ? " → 다시 한 번 알림" : "")}");
        }
    }

    // 위험이 아니라 안내로 다루는 라벨. 지금은 횡단보도 하나 (C-30).
    public static bool IsGuide(string label)
    {
        return string.Equals(label, DetectionLabels.Crosswalk, System.StringComparison.OrdinalIgnoreCase);
    }

    // 횡단보도는 track마다 한 번만 말한다. 이미 하나를 기다리는 중이면 새 track은 버린다 (같은 횡단보도일 가능성이 높다).
    private void ApplyGuide(HazardEvent e)
    {
        if (e.Change == HazardChange.Cleared || e.Level == HazardLevel.None)
        {
            // 기다리던 안내는 남겨 둔다 - B가 한 번만 보내고 바로 지울 수도 있어서. 오래 기다리면 TryAnnounceGuide가 버린다.
            guideAnnounced.Remove(e.TrackId);
            activeGuides.Remove(e.TrackId);
            return;
        }
        activeGuides[e.TrackId] = e; // 화면 표시용 최신 위치 (음성은 아래 규칙대로 한 번만)
        if (guideAnnounced.Contains(e.TrackId)) return;
        if (pendingGuide.HasValue)
        {
            if (pendingGuide.Value.TrackId == e.TrackId) pendingGuide = e; // 같은 track이면 최신 거리·방향으로
            return;
        }
        pendingGuide = e;
        pendingGuideSince = Time.time;
    }

    // 위험 음성이 먼저다. 말하는 중이거나, 아직 안내하지 않은 위험이 1등이면 기다린다.
    private void TryAnnounceGuide()
    {
        if (!pendingGuide.HasValue) return;

        HazardEvent e = pendingGuide.Value;
        if (Time.time - pendingGuideSince > guideMaxWaitSeconds)
        {
            pendingGuide = null;
            guideAnnounced.Add(e.TrackId);
            Debug.Log($"[C 음성] (안 함) 횡단보도 | track {e.TrackId} | 이유=다른 음성 때문에 {guideMaxWaitSeconds:F0}초 넘게 기다림");
            return;
        }
        if (Time.time - lastSpeechTime < minSpeechGapSeconds || TTSBridge.IsSpeaking) return;
        if (CurrentTop.HasValue && CurrentTop.Value.Level == HazardLevel.Imminent && !announced.ContainsKey(CurrentTop.Value.TrackId)) return;

        pendingGuide = null;
        guideAnnounced.Add(e.TrackId);
        if (Time.time - lastGuideSpokenTime < guideCooldownSeconds)
        {
            Debug.Log($"[C 음성] (안 함) 횡단보도 | track {e.TrackId} | 이유={guideCooldownSeconds:F0}초 안에 이미 말함");
            return;
        }

        float? distance = e.DistanceMeters;
        Transform origin = ResolveListener();
        if (!distance.HasValue && e.GroundPositionWorld.HasValue && origin != null)
            distance = Vector3.Distance(e.GroundPositionWorld.Value, origin.position);

        string text = BuildDangerPhrase(e, distance); // "정면 5미터 횡단보도" - 문장 모양은 위험 경고와 같다
        // A-32: 측정한 가상 신호가 있으면 한 문장으로 붙인다. "정면 5미터 횡단보도, 빨간불, 23초 뒤 초록불"
        // A-33: 받은 횡단보도를 기억해 두었다가 초록불로 바뀌면 RequestInfo로 한 번 더 알린다
        string signal = CrosswalkSignalGuide.TakePhrase(UserModes.ShortVoice);
        if (!string.IsNullOrEmpty(signal)) text += ", " + signal;
        TTSBridge.Speak(text, TTSBridge.Priority.Info); // 안내라서 다른 음성을 끊지 않는다
        if (!nearVibrating) HapticsBridge.Vibrate(HapticsBridge.Notice); // 바로 앞 진동(Near 반복)을 끊지 않게
        Debug.Log($"[C 음성] {text} | track {e.TrackId} | 멈춤={e.IsStatic} | 이유=횡단보도 안내");

        lastSpeechTime = Time.time;
        lastGuideSpokenTime = Time.time;
        LastSpoken = text;
    }

    /// <summary>
    /// A-33: 다른 기능이 안내 한 문장을 말하고 싶을 때(예: "초록불로 바뀌었습니다"). 횡단보도 안내와 같은 규칙을 따른다.
    /// 위험 경고를 끊지 않고(Info), 문장 사이 간격을 지키고, 아직 말하지 않은 위험이나 횡단보도 안내가 있으면 기다린다.
    /// guideMaxWaitSeconds 넘게 못 말하면 버린다(늦은 신호 안내는 남은 시간이 틀린다). 새로 오면 앞의 것을 바꾼다.
    /// </summary>
    public void RequestInfo(string text, string reason)
    {
        if (string.IsNullOrEmpty(text)) return;
        pendingInfo = text;
        pendingInfoReason = reason;
        pendingInfoSince = Time.time;
    }

    private string pendingInfo;
    private string pendingInfoReason;
    private float pendingInfoSince;

    private void TryAnnounceInfo()
    {
        if (pendingInfo == null) return;
        if (Time.time - pendingInfoSince > guideMaxWaitSeconds)
        {
            Debug.Log($"[C 음성] (안 함) {pendingInfo} | 이유=다른 음성 때문에 {guideMaxWaitSeconds:F0}초 넘게 기다림 ({pendingInfoReason})");
            pendingInfo = null;
            return;
        }
        if (pendingGuide.HasValue) return; // 횡단보도 안내가 먼저
        if (Time.time - lastSpeechTime < minSpeechGapSeconds || TTSBridge.IsSpeaking) return;
        if (CurrentTop.HasValue && CurrentTop.Value.Level == HazardLevel.Imminent && !announced.ContainsKey(CurrentTop.Value.TrackId)) return;

        string text = pendingInfo;
        pendingInfo = null;
        TTSBridge.Speak(text, TTSBridge.Priority.Info);
        if (!nearVibrating) HapticsBridge.Vibrate(HapticsBridge.Notice);
        Debug.Log($"[C 음성] {text} | 이유={pendingInfoReason}");
        lastSpeechTime = Time.time;
        LastSpoken = text;
    }

    /// <summary>
    /// 옆 안내 대상인지 (C-42): '주의' + 걷는 길 왼쪽·오른쪽 옆(PathSide) + 움직임 + 지금 보임 + minClosingSpeed 이상으로 다가옴.
    /// 서 있는 차·옆 볼라드(멈춤)나 멀어지는 대상은 비프만 낸다. Lost·Predicted는 마지막 값이라 늦은 안내가 되므로 뺀다.
    /// </summary>
    public static bool IsSideApproach(HazardEvent e, float minClosingSpeed)
    {
        return e.Level == HazardLevel.Caution
            && (e.PathSide == PathSide.Left || e.PathSide == PathSide.Right)
            && !e.IsStatic
            && e.Evidence == HazardEvidence.Observed
            && e.ClosingSpeedMetersPerSecond.HasValue
            && e.ClosingSpeedMetersPerSecond.Value >= minClosingSpeed;
    }

    /// <summary>옆 안내 문장: "오른쪽 옆 자동차" / "왼쪽 옆 사람". 거리는 말하지 않는다(비프 빠르기로 안다).</summary>
    public static string BuildSidePhrase(HazardEvent e)
    {
        return $"{(e.PathSide == PathSide.Left ? "왼쪽" : "오른쪽")} 옆 {GetSpokenTarget(e)}";
    }

    // 옆 안내 후보를 하나 기다리게 둔다. 한 대상에 한 번. 이미 위험으로 말한 대상은 빼고, 기다리는 것보다 가까우면 바꾼다.
    // C-45: 같은 대상이 sideConfirmSeconds 넘게 연속으로 조건을 만족해야 후보가 된다. 중간에 한 번이라도 빠지면 처음부터 다시 잰다.
    private void ConsiderSide(HazardEvent e)
    {
        if (!IsSideApproach(e, sideMinClosingSpeed))
        {
            if (sideCandidateSince.Remove(e.TrackId) && !sideAnnounced.Contains(e.TrackId) && !announced.ContainsKey(e.TrackId)
                && pendingSideTrackId != e.TrackId) // 이미 기다리는 중이면 TryAnnounceSide가 따로 남긴다
                Debug.Log($"[C 음성] (안 함) 옆 안내 | track {e.TrackId} | 이유={sideConfirmSeconds:F1}초 연속 안 됨");
            return;
        }
        if (sideAnnounced.Contains(e.TrackId) || announced.ContainsKey(e.TrackId)) return;
        if (!sideCandidateSince.TryGetValue(e.TrackId, out SideCandidate first))
        {
            // 처음 본 갱신. 다음 관측까지 이어지는지 본다
            sideCandidateSince[e.TrackId] = new SideCandidate { since = Time.time, observedAt = e.ObservedAtSeconds };
            return;
        }
        if (Time.time - first.since < sideConfirmSeconds || e.ObservedAtSeconds <= first.observedAt) return;
        if (pendingSideTrackId.HasValue && pendingSideTrackId.Value != e.TrackId
            && active.TryGetValue(pendingSideTrackId.Value, out HazardEvent waiting)
            && (waiting.DistanceMeters ?? float.MaxValue) <= (e.DistanceMeters ?? float.MaxValue)) return;

        if (pendingSideTrackId != e.TrackId) pendingSideSince = Time.time;
        pendingSideTrackId = e.TrackId;
    }

    // 횡단보도 안내와 같은 규칙: 위험 음성이 먼저, 문장 사이 간격, 말하는 중이면 기다리고, guideMaxWaitSeconds 넘으면 버린다.
    private void TryAnnounceSide()
    {
        if (!pendingSideTrackId.HasValue) return;

        int id = pendingSideTrackId.Value;
        // 기다리는 동안 깔때기로 들어왔거나(위험) 멈췄거나 멀어졌으면 옆 안내는 하지 않는다 (위험이면 위험 음성이 따로 나온다)
        if (!active.TryGetValue(id, out HazardEvent e) || !IsSideApproach(e, sideMinClosingSpeed) || announced.ContainsKey(id))
        {
            pendingSideTrackId = null;
            Debug.Log($"[C 음성] (안 함) 옆 안내 | track {id} | 이유=말하기 전에 옆에서 다가오는 주의가 아니게 됨");
            return;
        }
        if (Time.time - pendingSideSince > guideMaxWaitSeconds)
        {
            pendingSideTrackId = null;
            sideAnnounced.Add(id);
            Debug.Log($"[C 음성] (안 함) {BuildSidePhrase(e)} | track {id} | 이유=다른 음성 때문에 {guideMaxWaitSeconds:F0}초 넘게 기다림");
            return;
        }
        if (Time.time - lastSpeechTime < minSpeechGapSeconds || TTSBridge.IsSpeaking) return;
        if (CurrentTop.HasValue && CurrentTop.Value.Level == HazardLevel.Imminent && !announced.ContainsKey(CurrentTop.Value.TrackId)) return;

        pendingSideTrackId = null;
        sideAnnounced.Add(id);
        string text = BuildSidePhrase(e); // 같은 문장 = 같은 쪽·같은 대상
        if (lastSideSpokenTime.TryGetValue(text, out float last) && Time.time - last < sideCooldownSeconds)
        {
            Debug.Log($"[C 음성] (안 함) {text} | track {id} | 이유={sideCooldownSeconds:F0}초 안에 같은 옆 안내를 말함");
            return;
        }

        TTSBridge.Speak(text, TTSBridge.Priority.Info); // 안내라서 위험 음성을 끊지 않는다. 진동도 없다
        Debug.Log($"[C 음성] {text} | track {id} | 멈춤={e.IsStatic} | 거리 {(e.DistanceMeters ?? -1f):F1}m 다가옴 {e.ClosingSpeedMetersPerSecond.Value:F1}m/s | 이유=옆 안내");
        lastSpeechTime = Time.time;
        lastSideSpokenTime[text] = Time.time;
        LastSpoken = text;
    }

    private void StopNearVibration()
    {
        if (!nearVibrating) return;
        HapticsBridge.CancelVibration();
        nearVibrating = false;
        Debug.Log("[HazardPresenter] 바로 앞 진동 멈춤");
    }

    // 정면 기준 각도를 좌우 비율로. 각도가 없으면 위치에서 계산하고, 그것도 없으면 가운데.
    private float GetStereoPan(HazardEvent e, Transform origin, Vector3 position)
    {
        float? bearing = e.BearingDegrees;
        if (!bearing.HasValue && origin != null)
        {
            Vector3 forward = origin.forward;
            forward.y = 0f;
            Vector3 toTarget = position - origin.position;
            toTarget.y = 0f;
            if (forward.sqrMagnitude > 0.0001f && toTarget.sqrMagnitude > 0.0001f)
                bearing = Vector3.SignedAngle(forward, toTarget, Vector3.up); // 오른쪽이 +
        }
        if (!bearing.HasValue) return 0f;

        // 가운데 영역(±5°)만 가운데로 두고, 벗어나면 바로 0.5만큼 치우친 뒤 25°에서 0.9까지 늘린다.
        // 각도에 그냥 비례시키면 10~25°처럼 "조금 옆"인 대상이 가운데와 잘 구분되지 않았다.
        float angle = Mathf.DeltaAngle(0f, bearing.Value);
        float abs = Mathf.Abs(angle);
        if (abs <= centerDeadZone) return 0f;

        float t = Mathf.InverseLerp(centerDeadZone, Mathf.Max(panFullAngle, centerDeadZone + 1f), abs);
        return Mathf.Sign(angle) * Mathf.Lerp(minSidePan, maxPan, t);
    }

    // 가장 위험한 대상 하나. Stale은 입력 자체가 오래된 값이라 고르지 않는다.
    private HazardEvent? PickTop()
    {
        HazardEvent? best = null;
        foreach (var e in active.Values)
        {
            if (e.Evidence == HazardEvidence.Stale) continue;
            if (IsQuietStairs(e)) continue; // "바로 앞 계단" 뒤 5초는 계단 비프·진동·음성을 내지 않는다 (C-43). 다른 위험은 그대로
            if (!best.HasValue || IsMoreUrgent(e, best.Value)) best = e;
        }
        return best;
    }

    // 1) 단계가 높은 쪽 2) 더 가까운 쪽 3) 거리가 비슷하면 더 빨리 다가오는 쪽 (C-1 5장)
    private bool IsMoreUrgent(HazardEvent a, HazardEvent b)
    {
        if (a.Level != b.Level) return a.Level > b.Level;

        float da = a.DistanceMeters ?? float.MaxValue;
        float db = b.DistanceMeters ?? float.MaxValue;
        if (Mathf.Abs(da - db) > tieDistance) return da < db;

        float sa = a.ClosingSpeedMetersPerSecond ?? float.MinValue;
        float sb = b.ClosingSpeedMetersPerSecond ?? float.MinValue;
        return sa > sb;
    }

    // "{방향} {거리} {대상}" (C-1 7.1). 1.5m 안이면 "바로 앞 {대상}", 방향·거리를 모르면 "{대상} 주의".
    // 짧은 음성이면 "{방향} {대상}" (C-39).
    public string BuildDangerPhrase(HazardEvent e, float? distance)
    {
        string target = GetSpokenTarget(e); // 계단은 "위쪽 계단"·"아래쪽 계단" (C-44)
        if (distance.HasValue && distance.Value < nearDistance) return $"바로 앞 {target}";

        var parts = new List<string>();
        if (e.BearingDegrees.HasValue) parts.Add(GetDirectionWord(e.BearingDegrees.Value));
        // 짧은 음성(C-39, 오른쪽 아래 3번 터치)은 거리를 뺀다: "정면 자동차". 거리는 비프 빠르기로 알 수 있다
        if (distance.HasValue && !UserModes.ShortVoice) parts.Add(GetDistanceWord(distance.Value));
        if (parts.Count == 0) return $"{target} 주의";

        parts.Add(target);
        return string.Join(" ", parts);
    }

    // 사용자 정면 기준 수평 각도(오른쪽 +)를 말로 (C-1 7.2). 복도 판정상 뒤쪽 물체는 오지 않는다.
    public static string GetDirectionWord(float bearingDegrees)
    {
        float a = Mathf.DeltaAngle(0f, bearingDegrees); // -180~180으로 맞춘다
        if (Mathf.Abs(a) <= 15f) return "정면";
        if (a > 0f) return a <= 45f ? "오른쪽 앞" : "오른쪽";
        return a >= -45f ? "왼쪽 앞" : "왼쪽";
    }

    // 10m까지는 1m 단위, 그보다 멀면 5m 단위로 반올림한다 (C-1 7.3). 1.5m 미만은 "바로 앞"으로 따로 처리한다.
    public static string GetDistanceWord(float meters)
    {
        int rounded = meters <= 10f ? Mathf.RoundToInt(meters) : Mathf.RoundToInt(meters / 5f) * 5;
        return $"{rounded}미터";
    }

    // 탐지 라벨(계약상 소문자)을 한국어로. 지금 코드에 남아 있는 대문자 라벨도 같이 받는다. (C-1 7.4)
    public static string GetSpokenLabel(string label)
    {
        switch ((label ?? "").ToLowerInvariant())
        {
            case "car": return "자동차";
            case "truck": return "트럭";
            case "bus": return "버스";
            case "person": return "사람";
            case "bicycle": case "bike": return "자전거";
            case "motorcycle": return "오토바이";
            case "bollard": return "볼라드";
            // 라벨만으로는 위쪽·아래쪽을 모른다. 위험 이벤트는 GetSpokenTarget(e)로 "위쪽 계단"·"아래쪽 계단"을 정한다 (C-44)
            case "stairs": return "계단";
            case "kickboard": return "킥보드";
            case "pillar": return "기둥";
            case "hole": return "구멍";
            case "curb": return "턱";
            case "crosswalk": return "횡단보도";
            default: return "장애물";
        }
    }

    /// <summary>
    /// 위험 이벤트 대상의 이름 (C-44). 계단은 B가 보낸 위쪽·아래쪽(StairsDirection, #277)으로 "위쪽 계단"·"아래쪽 계단"이라고 하고,
    /// 모르면 그냥 "계단"이다(방향을 모를 때 "위쪽"이라고 단정하지 않는다). 계단이 아니면 GetSpokenLabel과 같다.
    /// 음성·위쪽 배너(HazardBanner)·바닥 라벨(HazardFloorView)이 모두 이것을 써서 같은 이름이 된다.
    /// </summary>
    public static string GetSpokenTarget(HazardEvent e) => GetSpokenTarget(e.Label, e.StairsDirection);

    public static string GetSpokenTarget(string label, StairsDirection stairs)
    {
        if (!IsStairs(label)) return GetSpokenLabel(label);
        switch (stairs)
        {
            case StairsDirection.Up: return "위쪽 계단";
            case StairsDirection.Down: return "아래쪽 계단";
            default: return "계단";
        }
    }

    // 비프를 낼 위치. 확인된 바닥 위치가 있으면 그곳, 없으면 거리·방향으로 사용자 기준 위치를 만든다.
    private Vector3 EstimatePosition(HazardEvent e, Transform origin)
    {
        if (e.GroundPositionWorld.HasValue) return e.GroundPositionWorld.Value;
        if (origin == null) return transform.position;
        if (!e.DistanceMeters.HasValue || !e.BearingDegrees.HasValue) return origin.position;

        Vector3 forward = origin.forward;
        forward.y = 0f;
        forward.Normalize();
        Vector3 dir = Quaternion.Euler(0f, e.BearingDegrees.Value, 0f) * forward;
        return origin.position + dir * e.DistanceMeters.Value;
    }

    private void StopBeeper()
    {
        if (beeper != null) beeper.StopBeeping();
        beepingTrackId = -1;
    }

    // 실제 소스 하나 + 가짜 버튼 소스. 둘이 같은 컴포넌트면 한 번만 구독한다 (이벤트가 두 번 들어오지 않게).
    private void ResolveSources()
    {
        sources.Clear();
        var test = testEventSource as IHazardEventSource;

        IHazardEventSource main = eventSource as IHazardEventSource;
        if (main == null)
        {
            // 실제 소스 칸이 비었거나 아직 소스가 아니면(B-2 전 HazardWarningManager) 가짜 버튼이 아닌 다른 소스를 찾는다
            foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
            {
                if (behaviour is IHazardEventSource found && !ReferenceEquals(found, test)) { main = found; break; }
            }
        }

        if (main != null) sources.Add(main);
        if (test != null && !ReferenceEquals(test, main)) sources.Add(test);
    }

    private Transform ResolveListener()
    {
        if (listener != null) return listener;

        // 매 프레임 씬 전체를 찾지 않도록 한 번만 찾아둔다
        if (!geoSearched)
        {
            geoAnchor = FindAnyObjectByType<GeoAnchorController>();
            geoSearched = true;
        }
        if (geoAnchor != null && geoAnchor.IsAnchored) return geoAnchor.PlayerTransform;
        return Camera.main != null ? Camera.main.transform : null;
    }
}
