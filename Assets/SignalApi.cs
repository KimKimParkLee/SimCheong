using System;
using System.Globalization;
using System.IO;
using UnityEngine;

/// <summary>
/// A-36: 실시간 신호 API 설정. 앱 폴더(persistentDataPath)의 a_signal_api.json에서 읽는다.
/// 인증키는 깃과 앱 안에 넣지 않는다. 파일이 없으면 API를 부르지 않는다(꺼짐).
///   {"baseUrl":"https://apis.data.go.kr/B551982/rti","serviceKey":"...","pollSeconds":2}
/// </summary>
[Serializable]
public class SignalApiConfig
{
    public const string FileName = "a_signal_api.json";
    public const string NationalBaseUrl = "https://apis.data.go.kr/B551982/rti";

    public string baseUrl;
    public string serviceKey;
    public float pollSeconds;

    /// <summary>JSON을 읽는다. 비었거나 틀리면 null(꺼짐). baseUrl이 비면 전국 API 주소를 쓴다.</summary>
    public static SignalApiConfig Parse(string json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        SignalApiConfig c;
        try { c = JsonUtility.FromJson<SignalApiConfig>(json); }
        catch (ArgumentException) { return null; }
        if (c == null) return null;
        c.baseUrl = (string.IsNullOrEmpty(c.baseUrl) ? NationalBaseUrl : c.baseUrl.Trim()).TrimEnd('/');
        c.serviceKey = (c.serviceKey ?? "").Trim();
        if (!c.baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !c.baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return null;
        // 전국 API는 키가 있어야 한다. 가상 서버는 키를 보지 않는다
        if (c.baseUrl.Equals(NationalBaseUrl, StringComparison.OrdinalIgnoreCase) && c.serviceKey.Length == 0) return null;
        // 너무 자주 부르지 않는다(하루 호출 수 제한). 너무 드물면 값이 오래돼서 쓰지 못한다
        c.pollSeconds = c.pollSeconds <= 0f ? 2f : Mathf.Clamp(c.pollSeconds, 1f, 4f);
        return c;
    }

    public static SignalApiConfig Load()
    {
        try
        {
            string path = Path.Combine(Application.persistentDataPath, FileName);
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[A 신호 API] {FileName} 읽기 실패: {e.GetType().Name}");
            return null;
        }
    }
}

/// <summary>
/// A-36: 실시간 신호 API 응답을 안전하게 쓰는 계산(네트워크 없음, EditMode에서 시험한다).
/// 원칙: 조금이라도 의심스러우면 Unknown(말하지 않음). 잘못된 "초록불"이 시각장애인에게 가장 위험하다.
/// </summary>
public static class SignalApi
{
    /// <summary>모은 지 이보다 오래된 값은 버린다(서버 시각 기준).</summary>
    public const float MaxAgeSeconds = 5f;
    /// <summary>totDt와 Date가 1초 단위라 나이를 최대 1초 적게 셀 수 있다. 초록불·깜빡임 남은 시간에서 이만큼 더 뺀다.</summary>
    public const float RoundingSeconds = 1f;
    /// <summary>받은 뒤 이보다 오래 다음 응답이 없으면 버린다.</summary>
    public const float MaxHoldSeconds = 5f;
    /// <summary>교차로를 처음 찾을 때 한 번에 받는 줄 수(한 줄 약 2KB).</summary>
    public const int ScanRows = 100;
    /// <summary>이 쪽수까지 찾아도 없으면 없는 것으로 본다.</summary>
    public const int MaxScanPages = 30;

    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);

    /// <summary>받은 신호 하나. RemainingSeconds는 ReceivedAt(앱 시계) 때의 값이다.</summary>
    public struct Reading
    {
        public VirtualSignal.PedSignal Signal;
        public float ReceivedAt;
    }

    /// <summary>
    /// 전국 API는 교차로 번호로 거를 수 없다(11/25에 crsrdId를 넣어 확인, 무시됨). 지자체 코드와 쪽 번호로만 받는다.
    /// 처음 한 번 100줄씩 찾아 몇 번째 줄인지 알아낸 뒤, 그 뒤로는 한 줄(numOfRows=1)만 받는다.
    /// </summary>
    public static string BuildUrl(SignalApiConfig config, string region, int pageNo, int rows)
    {
        string url = $"{config.baseUrl}/tl_drct_info?pageNo={pageNo.ToString(CultureInfo.InvariantCulture)}&numOfRows={rows.ToString(CultureInfo.InvariantCulture)}&type=json";
        if (!string.IsNullOrEmpty(region)) url += "&stdgCd=" + Uri.EscapeDataString(region);
        if (!string.IsNullOrEmpty(config.serviceKey)) url += "&serviceKey=" + Uri.EscapeDataString(config.serviceKey);
        return url;
    }

    /// <summary>totDt("yyyyMMddHHmmss", 한국 시간)를 UTC로.</summary>
    public static bool TryCollectedUtc(string totDt, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrEmpty(totDt)) return false;
        if (!DateTime.TryParseExact(totDt.Trim(), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local)) return false;
        utc = DateTime.SpecifyKind(local - Kst, DateTimeKind.Utc);
        return true;
    }

    /// <summary>응답의 Date 머리글(서버 시각)을 UTC로. 폰 시계가 틀려도 값이 얼마나 오래됐는지 알 수 있다.</summary>
    public static bool TryServerUtc(string dateHeader, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrEmpty(dateHeader)) return false;
        if (!DateTime.TryParse(dateHeader, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime d)) return false;
        utc = d;
        return true;
    }

    /// <summary>
    /// 교차로 응답에서 한 방향의 신호를 꺼낸다. 아래 중 하나라도 걸리면 Unknown이다.
    ///   - 그 방향에 보행 신호가 없음, 모르는 상태 이름
    ///   - 모은 시각(totDt)이나 서버 시각(Date)을 모름, 모은 지 MaxAgeSeconds 넘음, 서버 시각보다 앞섬
    ///   - 초록불·깜빡임인데 남은 시간을 모름
    ///   - 늦은 만큼 빼고 나니 남은 시간이 없음(이미 바뀌었을 수 있다)
    /// </summary>
    public static VirtualSignal.PedSignal Extract(SignalFeed.Intersection x, string drct, string dateHeader)
    {
        var unknown = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Unknown, RemainingSeconds = -1f };
        if (x == null || string.IsNullOrEmpty(drct) || !x.Pedestrian.TryGetValue(drct, out VirtualSignal.PedSignal s)) return unknown;
        if (s.State == VirtualSignal.PedState.Unknown) return unknown;
        if (!TryCollectedUtc(x.CollectedAt, out DateTime collected) || !TryServerUtc(dateHeader, out DateTime server)) return unknown;
        double age = (server - collected).TotalSeconds;
        if (age > MaxAgeSeconds || age < -MaxAgeSeconds) return unknown;
        if (s.RemainingSeconds < 0f)
            return s.State == VirtualSignal.PedState.Red ? s : unknown; // 빨간불은 남은 시간을 몰라도 "빨간불"이라고 말할 수 있다
        s.RemainingSeconds -= Mathf.Max(0f, (float)age);
        if (s.State != VirtualSignal.PedState.Red) s.RemainingSeconds -= RoundingSeconds;
        return s.RemainingSeconds > 0f ? s : unknown;
    }

    /// <summary>받은 값을 now(앱 시계) 때의 신호로. 남은 시간이 다 되면 다음 색을 짐작하지 않고 Unknown으로 둔다.</summary>
    public static VirtualSignal.PedSignal SignalAt(Reading r, float now)
    {
        var unknown = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Unknown, RemainingSeconds = -1f };
        float elapsed = now - r.ReceivedAt;
        if (r.Signal.State == VirtualSignal.PedState.Unknown || elapsed < 0f || elapsed > MaxHoldSeconds) return unknown;
        if (r.Signal.RemainingSeconds < 0f) return r.Signal; // 남은 시간을 모르는 빨간불
        float left = r.Signal.RemainingSeconds - elapsed;
        if (left <= 0f) return unknown;
        return new VirtualSignal.PedSignal { State = r.Signal.State, RemainingSeconds = left };
    }

    /// <summary>실패가 이어질 때 다음에 부를 때까지 기다릴 시간(초): 2, 4, 8, 16, 30…</summary>
    public static float BackoffSeconds(int failures) => failures <= 0 ? 0f : Mathf.Min(30f, Mathf.Pow(2f, Mathf.Min(failures, 5)));
}
