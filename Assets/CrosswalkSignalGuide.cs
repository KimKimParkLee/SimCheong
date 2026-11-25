using UnityEngine;

/// <summary>
/// A-32: 측정한 가상 신호로 "앞 횡단보도 신호가 지금 무엇인지"를 1초마다 정한다.
/// 신호 색은 직접 말하지 않는다. C의 횡단보도 안내(HazardPresenter)가 TakePhrase()로 받아 문장 뒤에 붙인다.
/// 그래서 카메라가 횡단보도를 봤을 때만 신호를 말하고(지도·GPS만으로 엉뚱한 횡단보도 신호를 말하지 않게),
/// 안내 문장도 하나로 끝난다. 예: "정면 5미터 횡단보도, 빨간불, 23초 뒤 초록불"
///
/// A-33: 그렇게 신호를 말한 횡단보도 앞에서 기다리다 빨간불이 초록불로 바뀌면 한 번 더 알린다.
/// "초록불로 바뀌었습니다, 27초 남음". 신호를 말한 뒤 GreenAlertWindowSeconds 안이고, 같은 횡단보도가 계속 앞에 있을 때만.
/// 말은 HazardPresenter.RequestInfo로 넘겨서 위험 경고를 끊지 않고 문장 사이 간격도 지킨다.
///
/// CrosswalkMapProbe가 앱 시작 때 같이 만든다. 위치는 CrosswalkMapProbe가 1초마다 읽은 값을 쓴다.
/// 로그: [A 신호] 예선-1 앞 12m 빨간불 23초 (가상, 측정값)
/// </summary>
public class CrosswalkSignalGuide : MonoBehaviour
{
    public const string ResourcePath = "Maps/signals_jeonju";
    public const float MaxMeters = 30f;   // GPS 오차(6~12m) + 카메라가 횡단보도를 보는 거리(5m 안팎)
    public const float NearMeters = 12f;  // 이 안이면 보는 방향은 안 본다
    public const float HalfAngle = 60f;
    public const float GreenAlertWindowSeconds = 150f; // 신호를 말한 뒤 이 안에 초록불이 되면 알린다(빨간불 대기는 보통 2분 안)
    private const float CheckSeconds = 1f;

    /// <summary>지금 앞 횡단보도 신호를 말로(자세히). 모르거나 측정된 횡단보도가 근처에 없으면 null.</summary>
    public static string CurrentPhrase { get; private set; }
    /// <summary>같은 신호를 간단히 모드 말로. 예: "빨간불"</summary>
    public static string CurrentBriefPhrase { get; private set; }

    private static string currentId;
    private static string spokenId;
    private static float spokenTime = -999f;

    private VirtualSignal.Plan plan;
    private float nextCheck;
    private string lastLogKey;
    private string previousId;
    private VirtualSignal.PedState previousState;
    private float unknownSince = -1f;
    private SignalApiClient api;
    private HazardPresenter presenter;
    // A-36: API 응답을 기다리는 잠깐(Unknown) 동안 앞의 빨간불을 기억하는 시간
    private const float UnknownHoldSeconds = 5f;
    // A-36: 앱 폴더에 이 파일이 있으면 앱에 든 계획 대신 쓴다. 현장에서 잰 값을 다시 빌드하지 않고 넣어 볼 때, 시험할 때 쓴다.
    public const string PlanOverrideFileName = "a_signals.json";

    /// <summary>
    /// 횡단보도 안내에 붙일 신호 말. 받은 횡단보도를 기억해 두었다가, 초록불로 바뀌면 한 번 더 알린다.
    /// </summary>
    public static string TakePhrase(bool brief)
    {
        string phrase = brief ? CurrentBriefPhrase : CurrentPhrase;
        if (!string.IsNullOrEmpty(phrase) && !string.IsNullOrEmpty(currentId))
        {
            spokenId = currentId;
            spokenTime = Time.realtimeSinceStartup;
        }
        return phrase;
    }

    void Start()
    {
        plan = LoadPlan();
        int measured = 0, viaApi = 0;
        foreach (var c in plan.crossings)
        {
            if (!VirtualSignal.IsUsable(c)) continue;
            if (VirtualSignal.IsApi(c)) viaApi++; else measured++;
        }
        Debug.Log($"[A 신호] 가상 신호 횡단보도 {plan.crossings.Length}개 읽음, 측정값 {measured}개, 실시간 API {viaApi}개");
        if (viaApi > 0) api = SignalApiClient.Create(gameObject);
        if (measured == 0 && viaApi == 0) enabled = false; // 쓸 수 있는 횡단보도가 없으면 아무 말도 붙이지 않는다
    }

    private static VirtualSignal.Plan LoadPlan()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath, PlanOverrideFileName);
            if (System.IO.File.Exists(path))
            {
                VirtualSignal.Plan own = VirtualSignal.Parse(System.IO.File.ReadAllText(path));
                Debug.Log($"[A 신호] 앱 폴더의 {PlanOverrideFileName}을 씀 (앱에 든 계획 대신)");
                return own;
            }
        }
        catch (System.Exception e) { Debug.LogWarning($"[A 신호] {PlanOverrideFileName} 읽기 실패: {e.Message}"); }
        var asset = Resources.Load<TextAsset>(ResourcePath);
        return VirtualSignal.Parse(asset != null ? asset.text : null);
    }

    void OnDisable()
    {
        CurrentPhrase = null;
        CurrentBriefPhrase = null;
        currentId = null;
        spokenId = null;
    }

    void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextCheck) return;
        nextCheck = now + CheckSeconds;

        if (!CrosswalkMapProbe.HasUserPosition) { Set(null, 0f, default); return; }
        double lat = CrosswalkMapProbe.UserLat, lon = CrosswalkMapProbe.UserLon;
        VirtualSignal.Crossing c = VirtualSignal.FindNearest(plan, lat, lon, CrosswalkMapProbe.UserHeading, MaxMeters, NearMeters, HalfAngle);
        if (c == null) { Set(null, 0f, default); return; }
        CrosswalkMap.Offset(lat, lon, c.lat, c.lon, out float meters, out _);
        VirtualSignal.PedSignal s;
        if (VirtualSignal.IsApi(c))
        {
            // A-36: API에서 받는 횡단보도는 받은 값만 쓴다. 못 받으면 Unknown(말하지 않음)이고 주기 계산으로 대신하지 않는다.
            string region = string.IsNullOrEmpty(c.stdgCd) ? plan.stdgCd : c.stdgCd;
            s = api != null ? api.Watch(region, c.crsrdId, c.drct, now) : new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Unknown, RemainingSeconds = -1f };
        }
        else s = VirtualSignal.StateAt(c, System.DateTime.UtcNow);
        Set(c, meters, s);
    }

    private void Set(VirtualSignal.Crossing c, float meters, VirtualSignal.PedSignal s)
    {
        string id = c?.crsrdId;
        if (VirtualSignal.ShouldAnnounceGreen(previousId, previousState, id, s, spokenId, Time.realtimeSinceStartup - spokenTime, GreenAlertWindowSeconds))
            AnnounceGreen(c, s);
        VirtualSignal.PedState state = c == null ? VirtualSignal.PedState.Unknown : s.State;
        if (state != VirtualSignal.PedState.Unknown) unknownSince = -1f;
        else if (unknownSince < 0f) unknownSince = Time.realtimeSinceStartup;
        float unknownSeconds = unknownSince < 0f ? 0f : Time.realtimeSinceStartup - unknownSince;
        previousState = VirtualSignal.NextPrevious(previousId, previousState, id, state, unknownSeconds, UnknownHoldSeconds);
        previousId = id;

        currentId = id;
        CurrentPhrase = c == null ? null : VirtualSignal.Phrase(s);
        CurrentBriefPhrase = c == null ? null : VirtualSignal.BriefPhrase(s);
        // 상태가 바뀔 때만 한 줄 남긴다(1초마다 남기면 로그가 너무 많다)
        string key = c == null ? null : c.crsrdId + "/" + s.State;
        if (key == lastLogKey) return;
        lastLogKey = key;
        if (c == null) return;
        Debug.Log($"[A 신호] {c.name} 앞 {meters:F0}m {CurrentPhrase ?? s.State.ToString()} ({(VirtualSignal.IsApi(c) ? "실시간 API" : "가상, 측정값")})");
    }

    private void AnnounceGreen(VirtualSignal.Crossing c, VirtualSignal.PedSignal s)
    {
        string text = VirtualSignal.GreenStartedPhrase(s, UserModes.ShortVoice);
        if (text == null) return;
        spokenId = null; // 한 번만
        if (presenter == null) presenter = FindAnyObjectByType<HazardPresenter>();
        if (presenter == null || !presenter.isActiveAndEnabled)
        {
            Debug.Log($"[A 신호] (안 함) {c.name} {text} | 이유=음성 안내(HazardPresenter)가 없음");
            return;
        }
        presenter.RequestInfo(text, "초록불로 바뀜");
        Debug.Log($"[A 신호] {c.name} 초록불로 바뀜, 알림 요청: {text}");
    }
}
