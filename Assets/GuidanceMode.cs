using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// A-33: 안내 모드. 11/21 최종 미팅에서 멘토가 "처음 쓰는 사람은 자세한 설명, 자주 쓰는 사람은 아주 짧은 신호"로
/// 모드를 나누자고 했다.
///   - 자세히(기본, 지금까지와 같음): "오른쪽 앞 5미터 자동차", 거리 절반·8초마다 다시 안내, "빨간불, 23초 뒤 초록불"
///   - 간단히: "오른쪽 자동차"처럼 방향 세 가지(정면·왼쪽·오른쪽)와 대상만. 거리 숫자는 말하지 않고,
///     처음과 "바로 앞"일 때만 말한다(비프·진동은 그대로라 거리는 소리 간격으로 안다). 신호는 "빨간불"·"초록불"만.
///     곧 바뀌는 초록불은 간단히 모드에서도 "곧 빨간불, 기다리세요"라고 꼭 말한다.
/// 바꾸는 법: 화면 오른쪽 아래 구석을 1초 안에 3번 탭 (11/21 팀 단톡 제안 "음성은 우하단 세 번"). 바뀐 모드를 소리로 알려 준다.
/// 버튼을 찾지 않아도 화면 구석만 찾으면 돼서 보지 않고도 바꿀 수 있다. 마지막 모드는 앱을 다시 켜도 남는다.
/// 손 동작은 C(규민)가 최종으로 정하기로 해서, 바꾸기 쉽게 GuidanceModeToggle의 상수에만 두었다.
/// </summary>
public static class GuidanceMode
{
    public enum Mode { Detailed, Brief }

    public const string PrefsKey = "SimCheong.GuideMode";

    /// <summary>지금 모드. 앱에서는 GuidanceModeToggle이 저장된 값을 읽어 정한다. 테스트·에디터 기본은 자세히.</summary>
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
}

/// <summary>A-33: 화면 오른쪽 아래 구석을 1초 안에 3번 탭하면 안내 모드를 바꾼다. 앱 시작 때 스스로 만든다.</summary>
public class GuidanceModeToggle : MonoBehaviour
{
    public const int TapsToToggle = 3;
    public const float TapWindowSeconds = 1f;
    private const float CornerSizeRatio = 0.2f; // 화면 짧은 변 대비 구석 크기. 보지 않고 누르므로 개발자 모드 구석(0.15)보다 조금 크게

    private static GuidanceModeToggle instance;

    private int tapCount;
    private float firstTapTime;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateOnStartup()
    {
        if (instance != null) return;
        var host = new GameObject("GuidanceModeToggle");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<GuidanceModeToggle>();
    }

    void Awake()
    {
        GuidanceMode.Current = PlayerPrefs.GetInt(GuidanceMode.PrefsKey, 0) == 1 ? GuidanceMode.Mode.Brief : GuidanceMode.Mode.Detailed;
        Debug.Log($"[A 모드] 안내 모드 {GuidanceMode.Name(GuidanceMode.Current)}");
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    void Update()
    {
        if (!TryGetPressPosition(out Vector2 pos) || !IsInBottomRightCorner(pos)) return;

        if (tapCount == 0 || Time.unscaledTime - firstTapTime > TapWindowSeconds)
        {
            tapCount = 0;
            firstTapTime = Time.unscaledTime;
        }
        tapCount++;
        if (tapCount < TapsToToggle) return;
        tapCount = 0;
        Toggle();
    }

    public static void Toggle()
    {
        GuidanceMode.Current = GuidanceMode.IsBrief ? GuidanceMode.Mode.Detailed : GuidanceMode.Mode.Brief;
        PlayerPrefs.SetInt(GuidanceMode.PrefsKey, GuidanceMode.IsBrief ? 1 : 0);
        PlayerPrefs.Save();
        TTSBridge.Speak(GuidanceMode.ChangedPhrase(GuidanceMode.Current)); // 사용자가 직접 한 동작이라 바로 말한다
        HapticsBridge.Vibrate(HapticsBridge.Notice);
        Debug.Log($"[A 모드] 안내 모드를 {GuidanceMode.Name(GuidanceMode.Current)}로 바꿈");
    }

    // 이번 프레임에 화면을 새로 누른 위치 (터치/마우스 공통). 화면 좌표는 왼쪽 아래가 (0,0). DevModeToggle과 같은 방식
    private static bool TryGetPressPosition(out Vector2 pos)
    {
#if ENABLE_INPUT_SYSTEM
        var pointer = Pointer.current;
        if (pointer != null && pointer.press.wasPressedThisFrame)
        {
            pos = pointer.position.ReadValue();
            return true;
        }
#else
        if (Input.GetMouseButtonDown(0))
        {
            pos = Input.mousePosition;
            return true;
        }
#endif
        pos = Vector2.zero;
        return false;
    }

    private static bool IsInBottomRightCorner(Vector2 pos)
    {
        Rect safe = Screen.safeArea;
        float size = Mathf.Min(Screen.width, Screen.height) * CornerSizeRatio;
        return pos.x >= safe.xMax - size && pos.y <= safe.yMin + size;
    }
}
