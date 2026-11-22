using System.IO;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// 화면 모서리 터치로 모드를 바꾸고, 개발자 모드일 때만 디버그용 화면 요소(방향 확정 버튼, 녹화 버튼, YOLO 미리보기,
/// 성능 HUD, 가짜 위험 버튼 등)를 보이게 하는 컴포넌트. 시각장애인은 화면 버튼을 찾기 어려워서 버튼 대신 터치 횟수를 쓴다 (C-39).
///
/// 터치 (손을 떼고 tapGapSeconds 동안 더 안 누르면 그때 횟수를 센다):
///   - 왼쪽 위 정확히 3번: 시각장애인 모드 ↔ 일반 모드 (UserModes.BlindMode, 3D 모형 끄기/켜기)
///   - 오른쪽 아래 정확히 3번: 음성 길게 ↔ 짧게 (UserModes.ShortVoice)
///   - 오른쪽 위 정확히 5번: 개발자 모드 켜기/끄기. 폰 앱 폴더에 c_dev_unlock 파일이 있을 때만 (에디터는 항상)
///   - 왼쪽 아래 정확히 3번: 시연 화면 켜기/끄기 (A-33, DemoSplitView: 위 절반 실제 카메라 + 아래 절반 3D, 시연 영상 찍을 때)
///   - 그 밖의 횟수(4번, 6번 이상), 다른 모서리를 섞은 터치는 무시한다. 모서리 밖 터치는 세지 않고 지나간다(센 횟수는 남는다).
///   - 모서리 칸은 화면 짧은 변의 30%(Flip5 약 2cm), 탭 사이는 0.7초까지 이어서 센다 (C-40, 찬빈 Flip5 손가락 확인).
/// 끝난 뒤에 세는 이유: 바로 세면 5번 누르는 도중 3번째에 다른 동작이 먼저 실행된다.
/// 개발자 모드를 잠금 파일로 막는 이유: 실제 사용자가 실수로 켜면 가짜 위험 버튼이 눌려 가짜 경고가 날 수 있다.
/// 바뀔 때마다 음성으로 알린다 - 화면을 못 보는 사용자가 무엇이 바뀌었는지 알아야 한다.
///
/// 개발자 모드의 마지막 상태는 PlayerPrefs에 저장한다. 저장된 값이 없으면 에디터는 켜진 상태, 폰은 꺼진 상태로 시작한다.
/// 잠금 파일이 없는 폰에서 예전에 켜 둔 상태가 남아 있으면 시작할 때 끈다.
///
/// 이 오브젝트는 항상 켜져 있어야 한다 (씬 최상위에 두기). 대상 오브젝트들을 직접
/// SetActive로 켜고 끄기만 하므로, 대상 스크립트(PerformanceHUD 등)는 수정할 필요가 없다.
/// </summary>
public class DevModeToggle : MonoBehaviour
{
    [SerializeField] private GameObject[] devOnlyObjects; // 개발자 모드에서만 보일 오브젝트들
    [SerializeField] private int tapsToToggle = 5; // 개발자 모드 (오른쪽 위)
    [SerializeField] private int modeTaps = 3; // 시각장애인·일반 모드 (왼쪽 위), 음성 길이 (오른쪽 아래), 시연 화면 (왼쪽 아래)
    [SerializeField] private float tapGapSeconds = 0.7f; // 탭 사이가 이보다 길면 한 묶음이 끝난 것으로 보고 횟수를 센다 (C-40: 손가락은 0.5초면 자주 끊김)
    // 화면 짧은 변 대비 구석 영역 크기. C-40: 15%(Flip5 약 1cm)는 손가락으로 맞히기 어려워 30%(약 2cm)로.
    // 예전 이름(cornerSizeRatio)은 씬에 0.15로 저장돼 있어 새 기본값을 덮으므로 이름을 바꿨다 (씬 파일을 고치지 않으려고)
    [SerializeField] private float cornerAreaRatio = 0.3f;
    [SerializeField] private bool defaultOnInEditor = true;

    public const string DevUnlockFileName = "c_dev_unlock"; // 폰 앱 폴더(Application.persistentDataPath)에 이 파일이 있어야 개발자 모드를 켤 수 있다
    private const string PrefsKey = "SimCheong.DevMode";

    private enum Corner { None, TopLeft, TopRight, BottomRight, BottomLeft }

    public static bool IsOn { get; private set; }

    private bool devUnlocked;
    private Corner tapCorner = Corner.None;
    private int tapCount;
    private float lastTapTime;

    void Awake()
    {
        devUnlocked = IsDevUnlocked();
        bool defaultOn = Application.isEditor && defaultOnInEditor;
        IsOn = PlayerPrefs.GetInt(PrefsKey, defaultOn ? 1 : 0) == 1;
        if (IsOn && !devUnlocked)
        {
            // 잠금 파일 없이 개발자 모드가 남아 있으면 끈다 (실제 사용자 폰에 가짜 버튼이 보이지 않게)
            IsOn = false;
            PlayerPrefs.SetInt(PrefsKey, 0);
            PlayerPrefs.Save();
        }
        Apply();
        Debug.Log($"[DevModeToggle] 개발자 모드 {(IsOn ? "ON" : "OFF")}, 잠금 {(devUnlocked ? "풀림" : $"걸림({DevUnlockFileName} 없음)")}, " +
                  $"시각장애인 모드 {(UserModes.BlindMode ? "ON" : "OFF")}, 짧은 음성 {(UserModes.ShortVoice ? "ON" : "OFF")}");
    }

    void Update()
    {
        // 마지막 탭 뒤 tapGapSeconds 동안 더 안 누르면 한 묶음이 끝났다 → 횟수로 정한다
        if (tapCount > 0 && Time.unscaledTime - lastTapTime > tapGapSeconds) FinishTaps();

        if (!TryGetPressPosition(out Vector2 pos)) return;
        Corner corner = CornerOf(pos);
        // 모서리 밖 탭은 그냥 무시한다. 센 횟수도, 마지막 탭 시각도 그대로 (C-40: 손가락이 칸 밖에 한 번 닿아도 이어서 센다)
        if (corner == Corner.None) return;
        if (tapCount > 0 && corner != tapCorner)
        {
            // 다른 모서리를 누르면 그 묶음은 버리고 새 모서리부터 다시 센다 (모서리를 섞은 터치는 무시)
            Debug.Log($"[DevModeToggle] {tapCorner} {tapCount}번 세던 중 {corner}를 눌러서 처음부터 다시 셈");
            tapCount = 0;
        }

        tapCorner = corner;
        tapCount++;
        lastTapTime = Time.unscaledTime;
    }

    private void FinishTaps()
    {
        Corner corner = tapCorner;
        int count = tapCount;
        tapCount = 0;
        tapCorner = Corner.None;

        if (corner == Corner.TopLeft && count == modeTaps)
        {
            bool blind = !UserModes.BlindMode;
            UserModes.SetBlindMode(blind);
            Announce(blind ? "시각장애인 모드" : "일반 모드, 3D 모형이 보여요");
        }
        else if (corner == Corner.BottomRight && count == modeTaps)
        {
            bool shortVoice = !UserModes.ShortVoice;
            UserModes.SetShortVoice(shortVoice);
            Announce(shortVoice ? "음성 짧게" : "음성 길게");
        }
        else if (corner == Corner.BottomLeft && count == modeTaps)
        {
            bool demo = !DemoSplitView.IsOn;
            DemoSplitView.SetOn(demo);
            Announce(demo ? "시연 화면, 카메라가 보여요" : "시연 화면 꺼짐");
        }
        else if (corner == Corner.TopRight && count == tapsToToggle)
        {
            if (!devUnlocked) devUnlocked = IsDevUnlocked(); // 앱을 켠 뒤 파일을 넣었을 수도 있다
            if (devUnlocked) SetDevMode(!IsOn);
            else Debug.Log($"[DevModeToggle] 개발자 모드 잠김 - {DevUnlockFileName} 파일이 없어 무시");
        }
        else
        {
            Debug.Log($"[DevModeToggle] {corner} {count}번 터치는 정해진 동작이 없어 무시");
        }
    }

    [ContextMenu("개발자 모드 전환")]
    private void ToggleFromInspector() => SetDevMode(!IsOn);

    [ContextMenu("시각장애인 모드 전환")]
    private void ToggleBlindFromInspector() => UserModes.SetBlindMode(!UserModes.BlindMode);

    [ContextMenu("음성 길이 전환")]
    private void ToggleVoiceFromInspector() => UserModes.SetShortVoice(!UserModes.ShortVoice);

    public void SetDevMode(bool on)
    {
        IsOn = on;
        PlayerPrefs.SetInt(PrefsKey, on ? 1 : 0);
        PlayerPrefs.Save();
        Apply();

        Announce(on ? "개발자 모드 켜짐, 가짜 위험 버튼이 보여요" : "개발자 모드 꺼짐");
    }

    // 모드 안내는 사용자가 직접 바꾼 것이라 바로 말한다 (말하던 것을 끊는다)
    private static void Announce(string text)
    {
        TTSBridge.Speak(text, TTSBridge.Priority.Urgent);
        Debug.Log($"[DevModeToggle] {text}");
    }

    private void Apply()
    {
        if (devOnlyObjects == null) return;
        foreach (var obj in devOnlyObjects)
        {
            if (obj != null) obj.SetActive(IsOn);
        }
    }

    // 에디터는 항상 풀림. 폰은 앱 폴더에 잠금 해제 파일이 있어야 한다 (B의 b_ 스위치 파일과 같은 방식)
    private static bool IsDevUnlocked()
    {
        if (Application.isEditor) return true;
        try
        {
            return File.Exists(Path.Combine(Application.persistentDataPath, DevUnlockFileName));
        }
        catch (System.Exception)
        {
            return false;
        }
    }

    // 이번 프레임에 화면을 새로 누른 위치 (터치/마우스 공통). 화면 좌표는 왼쪽 아래가 (0,0)
    private bool TryGetPressPosition(out Vector2 pos)
    {
#if ENABLE_INPUT_SYSTEM
        var pointer = Pointer.current;
        if (pointer != null && pointer.press.wasPressedThisFrame)
        {
            pos = pointer.position.ReadValue();
            return true;
        }
#else
        if (Input.GetMouseButtonDown(0)) // 터치도 기본적으로 마우스 클릭으로 함께 들어온다
        {
            pos = Input.mousePosition;
            return true;
        }
#endif
        pos = Vector2.zero;
        return false;
    }

    // 노치 등을 피하려고 safeArea 기준으로 어느 구석인지 판정
    private Corner CornerOf(Vector2 pos)
    {
        Rect safe = Screen.safeArea;
        float size = Mathf.Min(Screen.width, Screen.height) * cornerAreaRatio;
        bool left = pos.x <= safe.xMin + size;
        bool right = pos.x >= safe.xMax - size;
        bool top = pos.y >= safe.yMax - size;
        bool bottom = pos.y <= safe.yMin + size;
        if (top && left) return Corner.TopLeft;
        if (top && right) return Corner.TopRight;
        if (bottom && right) return Corner.BottomRight;
        if (bottom && left) return Corner.BottomLeft;
        return Corner.None;
    }
}
