using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// B의 위험 이벤트(IHazardEventSource)를 받아 비프·음성·깜빡임으로 표현한다. 판정은 B, 표현은 C.
/// 규칙은 C-1 설계서 4~6장을 따른다.
///   - 비프는 한 번에 하나: 가장 위험한 대상만 울린다 (단계 → 거리 → 다가오는 속도 순으로 고름).
///     물체마다 따로 울리면 여러 개일 때 소리가 겹쳐서 어느 쪽이 위험한지 구분이 안 된다.
///   - 음성은 위험(Imminent)에 새로 들어간 대상이 1등일 때만 말하고, 같은 대상 이름은 4초 동안 다시 말하지 않는다.
///     사람 여러 명이 서 있어도 "사람 주의"가 계속 나오지 않게 하기 위함.
///   - Lost/Predicted는 안 보일 뿐 안전하다는 뜻이 아니라서 경고를 유지하고, Stale(입력 자체가 오래됨)은 비프에서 뺀다.
///   - Cleared는 이유와 상관없이 비프·깜빡임만 멈춘다. "지나갔어요" 같은 안내는 하지 않는다.
///
/// 이벤트 소스는 Inspector에 넣거나, 비워두면 씬에서 IHazardEventSource를 구현한 컴포넌트를 찾는다.
/// B-2 전까지는 HazardWarningManager가 실제 탐지 경고를 직접 내므로, 이 컴포넌트는 가짜 이벤트(FakeHazardEventSource)로만 쓴다.
/// </summary>
public class HazardPresenter : MonoBehaviour
{
    [SerializeField] private MonoBehaviour eventSource; // IHazardEventSource를 구현한 컴포넌트. 비우면 씬에서 찾는다
    [SerializeField] private Transform listener; // 비프 위치 계산 기준(사용자). 비우면 GeoAnchorController.PlayerTransform, 없으면 메인 카메라
    [SerializeField] private HallwayVisualizer hallwayVisualizer; // B-2 전에는 비워둔다 - HazardWarningManager도 매 프레임 복도 색을 바꾸기 때문
    [SerializeField] private float cautionVolume = 0.5f; // 주의 비프는 위험보다 작게 (C-1 4장)
    [SerializeField] private float speechCooldownSeconds = 4f;
    [SerializeField] private float nearDistance = 1.5f; // 이보다 가까우면 "바로 앞" - 비프를 가장 짧은 간격으로 낸다
    [SerializeField] private float tieDistance = 0.5f; // 거리 차이가 이 안이면 더 빨리 다가오는 쪽을 1등으로 본다

    private IHazardEventSource source;
    private readonly Dictionary<int, HazardEvent> active = new Dictionary<int, HazardEvent>();
    private readonly Dictionary<string, float> lastSpokenTimeByLabel = new Dictionary<string, float>();

    private HazardBeeper beeper;
    private AudioSource beeperAudio;
    private int beepingTrackId = -1;

    private GeoAnchorController geoAnchor;
    private bool geoSearched = false;

    // 디버그 표시용 (FakeHazardEventSource 화면에 보여준다)
    public HazardEvent? CurrentTop { get; private set; }
    public string LastSpoken { get; private set; } = "";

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
        source = ResolveSource();
        if (source == null)
        {
            Debug.LogWarning("[HazardPresenter] 위험 이벤트 소스(IHazardEventSource)를 찾지 못함");
            return;
        }

        source.HazardChanged += OnHazardChanged;

        // 늦게 켜졌으면 지금 활성인 위험부터 받는다. 이미 진행 중인 위험이라 음성은 내지 않고 비프·깜빡임만 맞춘다.
        if (source.ActiveHazards != null)
        {
            foreach (var e in source.ActiveHazards) Apply(e, allowSpeech: false);
        }
    }

    void OnDisable()
    {
        if (source != null) source.HazardChanged -= OnHazardChanged;

        foreach (var id in active.Keys) HazardView.Show(id, HazardLevel.None);
        active.Clear();
        StopBeeper();
        CurrentTop = null;
    }

    private void OnHazardChanged(HazardEvent e) => Apply(e, allowSpeech: true);

    private void Apply(HazardEvent e, bool allowSpeech)
    {
        if (e.Change == HazardChange.Cleared || e.Level == HazardLevel.None)
        {
            active.Remove(e.TrackId);
            HazardView.Show(e.TrackId, HazardLevel.None);
            if (beepingTrackId == e.TrackId) StopBeeper();
            return;
        }

        bool enteredImminent = e.Level == HazardLevel.Imminent &&
                               (e.Change == HazardChange.Raised || e.PreviousLevel != HazardLevel.Imminent);

        active[e.TrackId] = e;
        HazardView.Show(e.TrackId, e.Level);

        if (allowSpeech && enteredImminent)
        {
            HazardEvent? top = PickTop();
            if (top.HasValue && top.Value.TrackId == e.TrackId) TrySpeak(e);
        }
    }

    void Update()
    {
        CurrentTop = PickTop();

        if (hallwayVisualizer != null)
        {
            bool anyImminent = false;
            foreach (var e in active.Values)
            {
                if (e.Level == HazardLevel.Imminent) { anyImminent = true; break; }
            }
            hallwayVisualizer.SetWarningState(anyImminent);
        }

        if (!CurrentTop.HasValue)
        {
            StopBeeper();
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

        float distance = top.DistanceMeters ?? (origin != null ? Vector3.Distance(position, origin.position) : 8f);
        float beepDistance = distance < nearDistance ? 0f : distance; // HazardBeeper는 0.5m 이하에서 가장 짧은 간격

        bool imminent = top.Level == HazardLevel.Imminent;
        beeperAudio.volume = imminent ? 1f : cautionVolume;
        beeper.UpdateBeeping(beepDistance, inHallway: imminent);
    }

    // 가장 위험한 대상 하나. Stale은 입력 자체가 오래된 값이라 고르지 않는다.
    private HazardEvent? PickTop()
    {
        HazardEvent? best = null;
        foreach (var e in active.Values)
        {
            if (e.Evidence == HazardEvidence.Stale) continue;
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

    private void TrySpeak(HazardEvent e)
    {
        string label = e.Label ?? "";
        if (lastSpokenTimeByLabel.TryGetValue(label, out float last) && Time.time - last < speechCooldownSeconds) return;

        string text = BuildDangerPhrase(e);
        TTSBridge.Speak(text, TTSBridge.Priority.Urgent); // 위험 경고는 다른 안내를 끊고 바로 말한다
        lastSpokenTimeByLabel[label] = Time.time;
        LastSpoken = text;
    }

    // C-7에서 "정면 5미터 자동차" 형식으로 바꿀 자리. 지금은 기존 문구를 그대로 쓴다.
    private string BuildDangerPhrase(HazardEvent e)
    {
        return $"{GetSpokenLabel(e.Label)} 주의";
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
            case "stairs": return "계단";
            case "kickboard": return "킥보드";
            case "pillar": return "기둥";
            case "hole": return "구멍";
            case "curb": return "턱";
            default: return "장애물";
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

    private IHazardEventSource ResolveSource()
    {
        if (eventSource is IHazardEventSource assigned) return assigned;

        foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
        {
            if (behaviour is IHazardEventSource found) return found;
        }
        return null;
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
