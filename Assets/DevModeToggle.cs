using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// 디버그용 화면 요소(방향 확정 버튼, 녹화 버튼, YOLO 미리보기, 성능 HUD 등)를
/// 개발자 모드일 때만 보이게 하는 컴포넌트. 실제 사용자(시각장애인)에게는 필요 없는
/// 버튼이 화면에 남아 있으면, 손으로 더듬다가 잘못 눌릴 수 있어서 기본으로 숨긴다.
///
/// 켜고 끄는 방법: 화면 왼쪽 위 구석을 짧은 시간 안에 여러 번 탭 (기본 2초 안에 5번).
/// 일부러 숨은 동작으로 만든 이유는, 사용자가 우연히 켜게 되는 일을 막기 위해서다.
/// (UI 버튼 대신 입력을 직접 읽는 방식이라, 씬에 투명 버튼을 따로 만들 필요가 없다)
///
/// 마지막 상태는 PlayerPrefs에 저장해서 앱을 다시 켜도 유지된다. 저장된 값이 없으면
/// 에디터에서는 켜진 상태, 폰 빌드에서는 꺼진 상태로 시작한다.
///
/// 이 오브젝트는 항상 켜져 있어야 한다 (씬 최상위에 두기). 대상 오브젝트들을 직접
/// SetActive로 켜고 끄기만 하므로, 대상 스크립트(PerformanceHUD 등)는 수정할 필요가 없다.
/// </summary>
public class DevModeToggle : MonoBehaviour
{
    [SerializeField] private GameObject[] devOnlyObjects; // 개발자 모드에서만 보일 오브젝트들
    [SerializeField] private int tapsToToggle = 5;
    [SerializeField] private float tapWindowSeconds = 2f; // 이 시간 안에 tapsToToggle번 탭해야 전환
    [SerializeField] private float cornerSizeRatio = 0.15f; // 화면 짧은 변 대비 구석 영역 크기
    [SerializeField] private bool defaultOnInEditor = true;

    private const string PrefsKey = "SimCheong.DevMode";

    public static bool IsOn { get; private set; }

    private int tapCount = 0;
    private float firstTapTime = 0f;

    void Awake()
    {
        bool defaultOn = Application.isEditor && defaultOnInEditor;
        IsOn = PlayerPrefs.GetInt(PrefsKey, defaultOn ? 1 : 0) == 1;
        Apply();
    }

    void Update()
    {
        if (!TryGetPressPosition(out Vector2 pos)) return;
        if (!IsInCorner(pos)) return;

        // 첫 탭 이후 제한 시간이 지났으면 처음부터 다시 센다
        if (tapCount == 0 || Time.unscaledTime - firstTapTime > tapWindowSeconds)
        {
            tapCount = 0;
            firstTapTime = Time.unscaledTime;
        }

        tapCount++;
        if (tapCount >= tapsToToggle)
        {
            tapCount = 0;
            SetDevMode(!IsOn);
        }
    }

    [ContextMenu("개발자 모드 전환")]
    private void ToggleFromInspector() => SetDevMode(!IsOn);

    public void SetDevMode(bool on)
    {
        IsOn = on;
        PlayerPrefs.SetInt(PrefsKey, on ? 1 : 0);
        PlayerPrefs.Save();
        Apply();

        TTSBridge.Speak(on ? "개발자 모드 켜짐" : "개발자 모드 꺼짐");
        Debug.Log($"[DevModeToggle] 개발자 모드 {(on ? "ON" : "OFF")}");
    }

    private void Apply()
    {
        if (devOnlyObjects == null) return;
        foreach (var obj in devOnlyObjects)
        {
            if (obj != null) obj.SetActive(IsOn);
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

    // 노치 등을 피하려고 safeArea 기준으로 왼쪽 위 구석인지 판정
    private bool IsInCorner(Vector2 pos)
    {
        Rect safe = Screen.safeArea;
        float size = Mathf.Min(Screen.width, Screen.height) * cornerSizeRatio;
        return pos.x <= safe.xMin + size && pos.y >= safe.yMax - size;
    }
}
