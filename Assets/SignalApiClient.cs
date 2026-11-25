using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// A-36: 실시간 신호 API(tl_drct_info)를 부른다. 전국 API와 가상 신호 서버(tools/signal/virtual_signal_server.py)가 같은 모양이다.
///
/// - CrosswalkSignalGuide가 API 횡단보도 앞에 있을 때만 Watch를 부르고, 그때만 pollSeconds마다 한 번 받는다.
///   근처에 없으면 부르지 않는다(데이터·배터리·하루 호출 수).
/// - 설정(a_signal_api.json)이 없으면 아무것도 부르지 않는다.
/// - 실패하면 간격을 2, 4, 8…30초로 늘린다. 그동안 신호는 Unknown이라 앱이 색을 말하지 않는다.
/// - 로그에 주소와 인증키를 남기지 않는다.
/// 로그: [A 신호 API] 켬 / 교차로 10을 38번째 줄에서 찾음 / 실패(…) 4초 뒤 다시
/// </summary>
public class SignalApiClient : MonoBehaviour
{
    private const int TimeoutSeconds = 3;
    private const float WatchKeepSeconds = 3f; // 마지막 Watch 뒤 이 시간이 지나면 그만 부른다

    private SignalApiConfig config;
    private string region, crossingId, direction;
    private float lastWatch = -999f;
    private float nextPoll;
    private int failures;
    private bool busy;
    private int rowIndex = -1; // 이 교차로가 몇 번째 줄인지(0부터). 모르면 -1
    private int rescans; // 줄이 밀려 이어서 다시 찾은 횟수. 하루 호출 수를 넘지 않게 간격을 늘린다
    private SignalApi.Reading reading;
    private string lastProblem;

    public static SignalApiClient Create(GameObject host)
    {
        SignalApiConfig config = SignalApiConfig.Load();
        if (config == null)
        {
            Debug.Log($"[A 신호 API] 설정({SignalApiConfig.FileName})이 없거나 틀려서 부르지 않음");
            return null;
        }
        // http는 Unity 설정(개발 빌드만 허용)에 막힌다. 부르면 예외가 나므로 여기서 끈다
        if (!config.baseUrl.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase) && !Application.isEditor && !Debug.isDebugBuild)
        {
            Debug.Log("[A 신호 API] http 주소는 개발 빌드에서만 쓸 수 있어서 부르지 않음");
            return null;
        }
        var client = host.AddComponent<SignalApiClient>();
        client.config = config;
        Debug.Log($"[A 신호 API] 켬, {config.pollSeconds:F0}초마다 ({(config.baseUrl == SignalApiConfig.NationalBaseUrl ? "전국 API" : "다른 서버")})");
        return client;
    }

    /// <summary>이 횡단보도의 신호를 계속 받아 달라고 하고, 지금 아는 신호를 돌려준다(모르면 Unknown).</summary>
    public VirtualSignal.PedSignal Watch(string stdgCd, string crsrdId, string drct, float now)
    {
        if (region != stdgCd || crossingId != crsrdId || direction != drct)
        {
            bool sameRow = region == stdgCd && crossingId == crsrdId;
            region = stdgCd;
            crossingId = crsrdId;
            direction = drct;
            reading = default; // 다른 횡단보도 값을 쓰지 않는다
            if (!sameRow) rowIndex = -1;
            nextPoll = 0f;
            failures = 0;
            rescans = 0;
        }
        lastWatch = now;
        return SignalApi.SignalAt(reading, now);
    }

    void OnDisable()
    {
        StopAllCoroutines(); // 컴포넌트만 끄면 코루틴은 저절로 멈추지 않는다
        busy = false;
        reading = default;
    }

    void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (busy || config == null || string.IsNullOrEmpty(crossingId)) return;
        if (now - lastWatch > WatchKeepSeconds || now < nextPoll) return;
        StartCoroutine(Poll());
    }

    private IEnumerator Poll()
    {
        busy = true;
        string wantedRegion = region, wantedId = crossingId, wantedDirection = direction;
        SignalFeed.Intersection found = null;
        string dateHeader = null, problem = null;
        float askedAt = 0f;
        bool rowMoved = false;

        if (rowIndex >= 0)
        {
            // 몇 번째 줄인지 알면 한 줄만 받는다. 줄이 밀렸으면 다시 찾는다
            askedAt = Time.realtimeSinceStartup;
            using (UnityWebRequest req = Get(wantedRegion, rowIndex + 1, 1))
            {
                yield return req.SendWebRequest();
                problem = ProblemOf(req);
                if (problem == null)
                {
                    List<SignalFeed.Intersection> list = SignalFeed.Parse(req.downloadHandler.text);
                    if (list.Count == 1 && list[0].Id == wantedId) { found = list[0]; dateHeader = req.GetResponseHeader("Date"); }
                    else { rowIndex = -1; rowMoved = true; }
                }
            }
        }

        for (int page = 1; problem == null && found == null && page <= SignalApi.MaxScanPages && wantedId == crossingId && wantedRegion == region; page++)
        {
            askedAt = Time.realtimeSinceStartup;
            using (UnityWebRequest req = Get(wantedRegion, page, SignalApi.ScanRows))
            {
                yield return req.SendWebRequest();
                problem = ProblemOf(req);
                if (problem != null) break;
                List<SignalFeed.Intersection> list = SignalFeed.Parse(req.downloadHandler.text);
                int at = list.FindIndex(x => x.Id == wantedId);
                if (at >= 0)
                {
                    found = list[at];
                    dateHeader = req.GetResponseHeader("Date");
                    rowIndex = (page - 1) * SignalApi.ScanRows + at;
                    Debug.Log($"[A 신호 API] 교차로 {wantedId}를 {rowIndex + 1}번째 줄에서 찾음");
                }
                else if (list.Count < SignalApi.ScanRows) break; // 마지막 쪽
            }
        }
        if (problem == null && found == null) problem = $"교차로 {wantedId}가 응답에 없음";

        float now = Time.realtimeSinceStartup;
        // 받는 사이 다른 횡단보도로 바뀌었으면 버린다
        if (wantedId == crossingId && wantedDirection == direction && wantedRegion == region)
        {
            if (problem == null)
            {
                failures = 0;
                rescans = rowMoved ? rescans + 1 : 0;
                nextPoll = now + Mathf.Max(config.pollSeconds, SignalApi.BackoffSeconds(rescans));
                // 보낸 때를 받은 때로 친다. 오가는 시간만큼 초록불 남은 초를 적게 잡아서 안전하다
                reading = new SignalApi.Reading { Signal = SignalApi.Extract(found, wantedDirection, dateHeader), ReceivedAt = askedAt };
                // 남은 시간이 다 되면 다음 색을 짐작하지 않고 바로 다시 묻는다
                if (rescans == 0 && reading.Signal.State != VirtualSignal.PedState.Unknown && reading.Signal.RemainingSeconds >= 0f)
                    nextPoll = Mathf.Min(nextPoll, Mathf.Max(now + 0.5f, askedAt + reading.Signal.RemainingSeconds + 0.3f));
                if (reading.Signal.State == VirtualSignal.PedState.Unknown) problem = $"교차로 {wantedId} {wantedDirection} 방향 보행 신호를 쓸 수 없음(없음·오래됨·남은 시간 모름)";
            }
            else
            {
                failures++;
                nextPoll = now + SignalApi.BackoffSeconds(failures);
            }
            if (problem != lastProblem)
            {
                if (problem != null) Debug.Log($"[A 신호 API] {problem}{(failures > 0 ? $", {SignalApi.BackoffSeconds(failures):F0}초 뒤 다시" : "")}");
                else Debug.Log($"[A 신호 API] 교차로 {wantedId} {wantedDirection} 신호 받는 중");
                lastProblem = problem;
            }
        }
        busy = false;
    }

    private UnityWebRequest Get(string stdgCd, int page, int rows)
    {
        UnityWebRequest req = UnityWebRequest.Get(SignalApi.BuildUrl(config, stdgCd, page, rows));
        req.timeout = TimeoutSeconds;
        return req;
    }

    // 주소(인증키가 들어 있음)는 남기지 않는다
    private static string ProblemOf(UnityWebRequest req)
    {
        if (req.result == UnityWebRequest.Result.Success) return null;
        return req.responseCode > 0 ? $"실패(HTTP {req.responseCode})" : $"실패({req.result})";
    }
}
