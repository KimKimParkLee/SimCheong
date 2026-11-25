using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// A-32: 횡단보도 보행 신호(가상 신호 API).
///
/// 전국 통합 실시간 신호 API(행정안전부 한국지역정보개발원, data.go.kr 15157604)는 11/21 기준
/// 서울·제주·울산만 들어 있고 전주는 없다. 그래서 멘토(11/21 최종 미팅) 제안대로
/// 시연할 횡단보도의 신호 주기를 직접 재서 "가상 신호"로 만든다.
///
/// - 계획 파일: Resources/Maps/signals_jeonju.json. 횡단보도마다 주기, 초록불(고정)·깜빡임 길이,
///   초록불이 켜진 한 시각(한국 시간)을 적는다. 그 뒤로는 주기마다 똑같이 반복된다고 본다.
/// - measured=false인 것은 색을 말하지 않는다. 잘못된 "초록불"이 시각장애인에게 가장 위험하다.
/// - 서버(tools/signal/virtual_signal_server.py)는 같은 파일로 전국 API와 같은 모양의 응답을 준다.
///   앱은 서버 없이도 같은 계산을 직접 한다(밖에서 시연할 때 인터넷·서버에 기대지 않게).
/// - 전국 API 응답을 읽는 것은 SignalFeed. 전주가 전국 API에 들어오면 그쪽으로 바꾸면 된다.
/// </summary>
public static class VirtualSignal
{
    public enum PedState { Unknown, Red, Green, Flashing }

    public struct PedSignal
    {
        public PedState State;
        /// <summary>
        /// Red: 초록불까지 남은 초. Green·Flashing: 빨간불까지 남은 초(우리 신호등 숫자처럼 깜빡임까지 포함).
        /// 모르면 음수.
        /// </summary>
        public float RemainingSeconds;
    }

    [Serializable]
    public class Plan
    {
        public string stdgCd;
        public string lclgvNm;
        public Crossing[] crossings;
    }

    [Serializable]
    public class Crossing
    {
        public string crsrdId;
        public string name;
        public double lat;
        public double lon;
        public string drct;          // 전국 API 방향 접두어: nt, et, st, wt, ne, se, sw, nw
        public bool measured;        // 현장에서 잰 값인지. false면 색을 말하지 않는다
        public float cycleSec;       // 한 주기(초)
        public float greenSec;       // 초록불 고정(초)
        public float flashSec;       // 초록불 깜빡임(초)
        public string greenStartKst; // 초록불이 켜진 한 시각, "yyyy-MM-dd HH:mm:ss" (한국 시간)

        // A-36: 실시간 신호 API에서 받는 횡단보도
        public string source;        // "api"면 주기로 계산하지 않고 SignalApiClient가 받은 값을 쓴다. 비면 주기로 계산(A-32)
        public bool verified;        // source=api일 때: API의 이 방향(drct)이 이 횡단보도가 맞는지 현장에서 확인했는지. false면 색을 말하지 않는다
        public string stdgCd;        // source=api일 때: 지자체 코드. 비면 Plan.stdgCd
    }

    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);

    public static Plan Parse(string json)
    {
        if (string.IsNullOrEmpty(json)) return new Plan { crossings = new Crossing[0] };
        Plan plan = JsonUtility.FromJson<Plan>(json);
        if (plan == null) plan = new Plan();
        if (plan.crossings == null) plan.crossings = new Crossing[0];
        return plan;
    }

    /// <summary>초록불이 켜진 시각(UTC). 형식이 틀리면 false.</summary>
    public static bool TryGreenStartUtc(Crossing c, out DateTime utc)
    {
        utc = default;
        if (c == null || string.IsNullOrEmpty(c.greenStartKst)) return false;
        if (!DateTime.TryParseExact(c.greenStartKst.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime local)) return false;
        utc = DateTime.SpecifyKind(local - Kst, DateTimeKind.Utc);
        return true;
    }

    /// <summary>주기 값이 말이 되는지 (주기 &gt; 0, 초록불 &gt; 0, 초록불+깜빡임 &lt; 주기).</summary>
    public static bool IsValid(Crossing c)
    {
        return c != null && c.cycleSec > 0f && c.greenSec > 0f && c.flashSec >= 0f
            && c.greenSec + c.flashSec < c.cycleSec && TryGreenStartUtc(c, out _);
    }

    public const string ApiSource = "api";

    /// <summary>A-36: 실시간 신호 API에서 받는 횡단보도인지.</summary>
    public static bool IsApi(Crossing c) => c != null && c.source == ApiSource;

    /// <summary>
    /// 신호 색을 말해도 되는 횡단보도인지. 주기로 계산하는 것은 현장에서 잰 값(measured)이어야 하고,
    /// API에서 받는 것은 API의 방향이 이 횡단보도가 맞는지 현장에서 확인한 것(verified)이어야 한다.
    /// 방향을 잘못 알면 옆 횡단보도의 초록불을 말하게 되기 때문이다.
    /// </summary>
    public static bool IsUsable(Crossing c)
    {
        if (c == null) return false;
        if (IsApi(c)) return c.verified && !string.IsNullOrEmpty(c.crsrdId) && System.Array.IndexOf(SignalFeed.Directions, c.drct) >= 0;
        return c.measured && IsValid(c);
    }

    /// <summary>utcNow 시각의 보행 신호. 값이 틀리면 Unknown.</summary>
    public static PedSignal StateAt(Crossing c, DateTime utcNow)
    {
        if (!IsValid(c) || !TryGreenStartUtc(c, out DateTime start))
            return new PedSignal { State = PedState.Unknown, RemainingSeconds = -1f };
        double t = (utcNow - start).TotalSeconds % c.cycleSec;
        if (t < 0) t += c.cycleSec;
        float walk = c.greenSec + c.flashSec;
        if (t < c.greenSec) return new PedSignal { State = PedState.Green, RemainingSeconds = (float)(walk - t) };
        if (t < walk) return new PedSignal { State = PedState.Flashing, RemainingSeconds = (float)(walk - t) };
        return new PedSignal { State = PedState.Red, RemainingSeconds = (float)(c.cycleSec - t) };
    }

    /// <summary>
    /// 사용자 근처(maxMeters 안)에서 보는 방향 ±halfAngle 안에 있거나, 아주 가까운(nearMeters 안) 쓸 수 있는(IsUsable) 횡단보도 중 가장 가까운 것.
    /// GPS가 6~12m 틀릴 수 있어서 아주 가까우면 방향은 안 본다.
    /// </summary>
    public static Crossing FindNearest(Plan plan, double lat, double lon, float heading, float maxMeters, float nearMeters, float halfAngle)
    {
        if (plan == null || plan.crossings == null) return null;
        Crossing best = null;
        float bestMeters = float.MaxValue;
        foreach (Crossing c in plan.crossings)
        {
            if (!IsUsable(c)) continue;
            CrosswalkMap.Offset(lat, lon, c.lat, c.lon, out float meters, out float bearing);
            if (meters > maxMeters) continue;
            if (meters > nearMeters && Mathf.Abs(Mathf.DeltaAngle(heading, bearing)) > halfAngle) continue;
            if (meters >= bestMeters) continue;
            best = c;
            bestMeters = meters;
        }
        return best;
    }

    /// <summary>횡단보도 안내 뒤에 붙일 말. 모르면 null. 예: "빨간불, 23초 뒤 초록불"</summary>
    public static string Phrase(PedSignal s)
    {
        int sec = Mathf.Max(1, Mathf.RoundToInt(s.RemainingSeconds));
        switch (s.State)
        {
            case PedState.Red:
                return s.RemainingSeconds >= 0f ? $"빨간불, {sec}초 뒤 초록불" : "빨간불";
            case PedState.Green:
                // 초록불이어도 곧 바뀌면 건너라고 하지 않는다(깜빡임과 같게 본다)
                if (s.RemainingSeconds >= 0f && s.RemainingSeconds < FlashLikeSeconds) return "초록불이 곧 바뀝니다, 다음 신호에 건너세요";
                return s.RemainingSeconds >= 0f ? $"초록불, {sec}초 남음" : "초록불";
            case PedState.Flashing:
                return "초록불이 곧 바뀝니다, 다음 신호에 건너세요";
            default:
                return null;
        }
    }

    /// <summary>이보다 적게 남은 초록불은 건너기 시작하라고 하지 않는다.</summary>
    public const float FlashLikeSeconds = 8f;

    /// <summary>
    /// A-33 간단히 모드: 숫자 없이 색만. 곧 바뀌는 초록불은 짧아도 꼭 기다리라고 말한다.
    /// </summary>
    public static string BriefPhrase(PedSignal s)
    {
        switch (s.State)
        {
            case PedState.Red:
                return "빨간불";
            case PedState.Green:
                if (s.RemainingSeconds >= 0f && s.RemainingSeconds < FlashLikeSeconds) return "곧 빨간불, 기다리세요";
                return "초록불";
            case PedState.Flashing:
                return "곧 빨간불, 기다리세요";
            default:
                return null;
        }
    }

    /// <summary>
    /// A-33: 빨간불에서 초록불로 바뀌었을 때 한 번 하는 말. 건널 시간이 충분할 때만 말하고, 아니면 null.
    /// 자세히: "초록불로 바뀌었습니다, 27초 남음" / 간단히: "초록불"
    /// </summary>
    public static string GreenStartedPhrase(PedSignal s, bool brief)
    {
        if (s.State != PedState.Green || s.RemainingSeconds < FlashLikeSeconds) return null;
        if (brief) return "초록불";
        return $"초록불로 바뀌었습니다, {Mathf.RoundToInt(s.RemainingSeconds)}초 남음";
    }

    /// <summary>
    /// A-33: 초록불로 바뀌었다고 말할지. 아래가 모두 맞을 때만 말한다.
    ///   - 바로 전(1초 전)에 같은 횡단보도가 빨간불이었고 지금 초록불이다
    ///   - 그 횡단보도 신호를 카메라 횡단보도 안내에서 이미 말했고(spokenCrossingId), 그 뒤 maxSinceSpoken초가 안 지났다.
    ///     = 사용자가 그 횡단보도 앞에서 기다리는 중이다. 지도·GPS만으로 아무 횡단보도의 초록불을 말하지 않게 한다.
    /// </summary>
    public static bool ShouldAnnounceGreen(string previousId, PedState previous, string currentId, PedSignal now,
        string spokenCrossingId, float secondsSinceSpoken, float maxSinceSpoken)
    {
        if (string.IsNullOrEmpty(currentId) || currentId != previousId || currentId != spokenCrossingId) return false;
        if (secondsSinceSpoken < 0f || secondsSinceSpoken > maxSinceSpoken) return false;
        if (previous != PedState.Red) return false;
        return GreenStartedPhrase(now, brief: true) != null;
    }

    /// <summary>
    /// A-36: "바로 전 신호"로 기억할 값. API에서 받을 때는 빨간불이 0초가 된 뒤 다음 응답이 올 때까지 잠깐 Unknown이 된다.
    /// 그 사이 빨간불이었다는 것을 잊으면 초록불로 바뀐 것을 알리지 못하므로, holdSeconds 안의 Unknown은 앞의 값을 그대로 둔다.
    /// 다른 횡단보도로 바뀌면 바로 새 값을 쓴다.
    /// </summary>
    public static PedState NextPrevious(string previousId, PedState previous, string currentId, PedState current, float unknownSeconds, float holdSeconds)
    {
        if (currentId == previousId && current == PedState.Unknown && unknownSeconds <= holdSeconds) return previous;
        return current;
    }
}
