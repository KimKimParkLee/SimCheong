using UnityEngine;

/// <summary>
/// A-33: 안내 모드. 11/21 최종 미팅에서 멘토가 "처음 쓰는 사람은 자세한 설명, 자주 쓰는 사람은 아주 짧은 신호"로
/// 모드를 나누자고 했다.
///   - 자세히(기본, 지금까지와 같음): "오른쪽 앞 5미터 자동차", 거리 절반·8초마다 다시 안내, "빨간불, 23초 뒤 초록불"
///   - 간단히: "오른쪽 자동차"처럼 방향 세 가지(정면·왼쪽·오른쪽)와 대상만. 거리 숫자는 말하지 않고,
///     처음과 "바로 앞"일 때만 말한다(비프·진동은 그대로라 거리는 소리 간격으로 안다). 신호는 "빨간불"·"초록불"만.
///     곧 바뀌는 초록불은 간단히 모드에서도 "곧 빨간불, 기다리세요"라고 꼭 말한다.
/// 바꾸는 법: 손 동작은 C(규민)의 터치 모드(11/22 공지: 우하단 3번 = 음성 길게↔짧게)가 맡는다.
/// 거기서 GuidanceMode.Toggle()만 부르면 저장·음성 안내·진동까지 한다. 마지막 모드는 앱을 다시 켜도 남는다.
/// </summary>
public static class GuidanceMode
{
    public enum Mode { Detailed, Brief }

    public const string PrefsKey = "SimCheong.GuideMode";

    /// <summary>지금 모드. 앱을 켤 때 저장된 값을 읽는다(LoadOnStartup). 테스트·에디터 기본은 자세히.</summary>
    public static Mode Current { get; set; } = Mode.Detailed;
    public static bool IsBrief => Current == Mode.Brief;

    public static string Name(Mode m) => m == Mode.Brief ? "간단히" : "자세히";

    /// <summary>모드를 바꿨을 때 들려줄 말</summary>
    public static string ChangedPhrase(Mode m) => m == Mode.Brief
        ? "간단히 안내로 바꿨습니다"
        : "자세히 안내로 바꿨습니다";

    /// <summary>방향을 세 가지로: ±15° 정면, 그 밖은 오른쪽·왼쪽 (자세히 모드의 "오른쪽 앞"도 "오른쪽")</summary>
    public static string CoarseDirection(float bearingDegrees)
    {
        float a = Mathf.DeltaAngle(0f, bearingDegrees);
        if (Mathf.Abs(a) <= 15f) return "정면";
        return a > 0f ? "오른쪽" : "왼쪽";
    }

    /// <summary>간단히 모드의 위험 문장. "바로 앞 자동차" / "오른쪽 자동차" / "자동차"</summary>
    public static string BriefPhrase(string target, float? bearingDegrees, bool near)
    {
        if (near) return $"바로 앞 {target}";
        if (bearingDegrees.HasValue) return $"{CoarseDirection(bearingDegrees.Value)} {target}";
        return target;
    }

    /// <summary>
    /// 자세히 ↔ 간단히를 바꾸고 저장한 뒤 소리·진동으로 알린다. C의 터치 모드(우하단 3번)가 부른다.
    /// </summary>
    public static void Toggle()
    {
        Set(IsBrief ? Mode.Detailed : Mode.Brief, announce: true);
    }

    public static void Set(Mode mode, bool announce)
    {
        Current = mode;
        PlayerPrefs.SetInt(PrefsKey, mode == Mode.Brief ? 1 : 0);
        PlayerPrefs.Save();
        Debug.Log($"[A 모드] 안내 모드를 {Name(mode)}로 바꿈");
        if (!announce) return;
        TTSBridge.Speak(ChangedPhrase(mode)); // 사용자가 직접 한 동작이라 바로 말한다
        HapticsBridge.Vibrate(HapticsBridge.Notice);
    }

    // 앱을 켤 때 지난번 모드를 읽는다
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void LoadOnStartup()
    {
        Current = PlayerPrefs.GetInt(PrefsKey, 0) == 1 ? Mode.Brief : Mode.Detailed;
        Debug.Log($"[A 모드] 안내 모드 {Name(Current)}");
    }
}