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
/// 바꾸는 법: 화면 아무 곳이나 2초 동안 누르고 있기. 바뀐 모드를 소리로 알려 준다. 마지막 모드는 앱을 다시 켜도 남는다.
/// 버튼을 찾을 필요 없이 화면 전체가 스위치라서, 화면을 볼 수 없는 사용자도 바꿀 수 있다.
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

/// <summary>A-33: 화면을 2초 동안 누르고 있으면 안내 모드를 바꾼다. 앱 시작 때 스스로 만든다.</summary>
public class GuidanceModeToggle : MonoBehaviour
{
    public const float HoldSeconds = 2f;
    private const float MaxMoveRatio = 0.06f; // 화면 짧은 변 대비. 이보다 많이 움직이면(밀기) 누르고 있기가 아니다

    private static GuidanceModeToggle instance;

    private bool holding;
    private bool fired;
    private float holdStart;
    private Vector2 holdStartPos;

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
        if (!TryGetPointer(out bool pressed, out Vector2 pos))
        {
            holding = false;
            return;
        }
        if (!pressed)
        {
            holding = false;
            fired = false;
            return;
        }
        if (!holding)
        {
            holding = true;
            fired = false;
            holdStart = Time.unscaledTime;
            holdStartPos = pos;
            return;
        }
        if (fired) return;
        float maxMove = Mathf.Min(Screen.width, Screen.height) * MaxMoveRatio;
        if ((pos - holdStartPos).sqrMagnitude > maxMove * maxMove)
        {
            // 밀었으면 처음부터 다시 잰다
            holdStart = Time.unscaledTime;
            holdStartPos = pos;
            return;
        }
        if (Time.unscaledTime - holdStart < HoldSeconds) return;

        fired = true; // 손을 뗄 때까지 다시 바꾸지 않는다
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

    // 지금 화면을 누르고 있는지와 위치 (터치·마우스 공통). 손가락이 둘 이상이면 누르고 있기로 보지 않는다
    private static bool TryGetPointer(out bool pressed, out Vector2 pos)
    {
#if ENABLE_INPUT_SYSTEM
        var touch = Touchscreen.current;
        if (touch != null)
        {
            int down = 0;
            Vector2 p = Vector2.zero;
            foreach (var t in touch.touches)
            {
                if (!t.press.isPressed) continue;
                down++;
                p = t.position.ReadValue();
            }
            pressed = down == 1;
            pos = p;
            return true;
        }
        var pointer = Pointer.current;
        if (pointer != null)
        {
            pressed = pointer.press.isPressed;
            pos = pointer.position.ReadValue();
            return true;
        }
#else
        pressed = Input.touchCount == 1 || (Input.touchCount == 0 && Input.GetMouseButton(0));
        pos = Input.touchCount > 0 ? Input.GetTouch(0).position : (Vector2)Input.mousePosition;
        return true;
#endif
        pressed = false;
        pos = Vector2.zero;
        return false;
    }
}
