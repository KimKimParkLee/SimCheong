using System;
using System.Collections;
using UnityEngine;
using TMPro;

/// <summary>
/// 앱 시작 시 로딩 화면을 보여주고, GeoAnchorController의 앵커링(GPS 정렬)과
/// 방향 재확정이 모두 끝날 때까지 대기한 뒤, 실제 탐지 기능을 켜는 진입점 역할.
///
/// 로딩 중에는 사용자가 지금 해야 할 일을 음성과 큰 글씨로 같이 알려준다 (C-1 설계서 3장, C-2 와이어프레임 ①).
/// 실제 사용자는 화면을 볼 수 없으므로, 특히 "걸어야 하는 단계"는 음성이 없으면 알 방법이 없다.
///   1) 위치 찾기·멈추기 (S2·S3) - GPS 수집과 AR 안정화(1초 정지) 동안. GeoAnchorController가 두 단계를
///      구분해 알려주지 않아서 지금은 한 문구로 묶는다
///   2) 몇 걸음 걷기 (S4) - 앵커링 후 이동으로 방향을 재확정하는 동안 (안 걸으면 GeoAnchorController가 최대 25초 뒤 그냥 진행)
///   3) 안내 시작 (S5)
/// 권한이 거부되면(E1) 로딩 문구 대신 오류 문구를 보여주고 주기적으로 다시 안내한다. 허용되면 이어서 진행한다.
///
/// B-1 계약의 IAppStatusSource를 구현해서, 다른 쪽이 지금 앱 단계(AppPhase)를 알 수 있게 한다.
/// </summary>
public class AppModeController : MonoBehaviour, IAppStatusSource
{
    [SerializeField] private OnDeviceDetector detector;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private GameObject loadingScreenUI; // 로딩 중 보여줄 화면(Canvas 등)
    [SerializeField] private GameObject mainARUI; // RawImage, 디버깅 패널 등 평소 UI
    [SerializeField] private TextMeshProUGUI loadingText; // 한글이 나오는 폰트(AppleGothic SDF 등)여야 한다
    [SerializeField] private float guideRepeatSeconds = 10f; // 로딩 안내를 다시 말하는 간격
    [SerializeField] private float errorRepeatSeconds = 30f; // 권한 거부 안내를 다시 말하는 간격
    // 에디터에서 권한 거부 화면을 확인할 때만 켠다 (재생 중 끄면 이어서 진행). 폰 빌드에서는 무시된다.
    // #if UNITY_EDITOR로 감싸면 빌드와 직렬화 구조가 달라져 경고가 나므로, 필드는 두고 쓰는 곳에서만 막는다.
    [SerializeField] private bool editorSimulatePermissionDenied = false;

    // 음성 문구 (C-1 설계서 7.5). 화면 문구는 같은 내용을 줄을 나눠 크게 보여준다.
    private const string StartSpeech = "심청을 시작합니다.";
    private const string LocatingSpeech = "위치를 찾고 있어요. 휴대폰을 앞으로 들고 잠깐 멈춰 주세요.";
    private const string LocatingAgainSpeech = "아직 위치를 찾고 있어요. 휴대폰을 앞으로 들고 잠깐 멈춰 주세요.";
    private const string WalkingSpeech = "앞으로 네 걸음 정도 천천히 걸어 주세요.";
    private const string ReadySpeech = "안내를 시작합니다.";
    private const string CameraDeniedSpeech = "카메라 권한이 없어서 안내할 수 없어요. 설정에서 카메라를 허용해 주세요.";
    private const string LocationDeniedSpeech = "위치 권한이 없어서 안내할 수 없어요. 설정에서 위치를 허용해 주세요.";

    private const string PermissionScreen = "카메라와 위치 권한을\n허용해 주세요";
    private const string LocatingScreen = "위치를 찾고 있어요\n휴대폰을 앞으로 들고\n잠깐 멈춰 주세요";
    private const string WalkingScreen = "앞으로 네 걸음 정도\n천천히 걸어 주세요";
    private const string ReadyScreen = "안내를 시작합니다";
    private const string CameraDeniedScreen = "카메라 권한이 없어요\n설정에서 카메라를\n허용해 주세요";
    private const string LocationDeniedScreen = "위치 권한이 없어요\n설정에서 위치를\n허용해 주세요";

    private const int LoadingStepCount = 2; // 화면에 보여주는 단계 수: 1 위치 찾기·멈추기, 2 걷기

    public AppPhase CurrentPhase { get; private set; } = AppPhase.Starting;
    public event Action<AppPhase> PhaseChanged;

    void Start()
    {
        if (loadingScreenUI != null) loadingScreenUI.SetActive(true);
        if (mainARUI != null) mainARUI.SetActive(false);

        detector.enabled = false; // 로딩이 끝나기 전까지 확실히 꺼둔다

        StartCoroutine(WaitForAnchorThenStart());
    }

    private IEnumerator WaitForAnchorThenStart()
    {
        // 로딩 화면이 떠 있는 이 시간을 활용해, 오디오 클립 생성/오디오 세션 활성화 같은
        // 무거운 일회성 초기화를 미리 끝내둔다 (실제 경고가 처음 발생하는 시점에
        // 이 초기화가 겹쳐서 버벅이는 문제를 막기 위함)
        HazardBeeper.WarmUp();
        TTSBridge.WarmUp();

        // S0: 이미 권한이 있으면(두 번째 실행부터) 시작 안내. 첫 실행에는 PermissionGate가 권한 요청 안내를 먼저 하므로 생략
        SetPhase(AppPhase.Starting);
        if (IsPermissionResolved() && IsPermissionGranted()) Say(StartSpeech, interruptPrevious: false);

        // S1: 권한 창이 떠 있는 동안. 권한 요청 음성은 PermissionGate가 이미 낸다.
        if (!IsPermissionResolved())
        {
            SetPhase(AppPhase.CheckingPermission);
            ShowText(PermissionScreen);
            while (!IsPermissionResolved()) yield return null;
        }

        // E1: 거부되면 오류 문구를 띄우고 주기적으로 다시 안내한다. 설정에서 허용하고 돌아오면(PermissionGate 재확인) 빠져나간다.
        if (!IsPermissionGranted())
        {
            SetPhase(AppPhase.PermissionDenied);
            bool cameraDenied = IsCameraDenied();
            ShowText(cameraDenied ? CameraDeniedScreen : LocationDeniedScreen);

            // 실제 거부는 PermissionGate가 첫 안내·진동을 이미 했으므로, 반복 안내만 한다
            float nextRepeat = Time.time + errorRepeatSeconds;
            if (SimulatingDenied)
            {
                Say(CameraDeniedSpeech, interruptPrevious: false);
                HapticsBridge.Vibrate(HapticsBridge.Error);
            }
            while (!IsPermissionGranted())
            {
                if (Time.time >= nextRepeat)
                {
                    Say(cameraDenied ? CameraDeniedSpeech : LocationDeniedSpeech, interruptPrevious: false);
                    nextRepeat = Time.time + errorRepeatSeconds;
                }
                yield return null;
            }
        }

        // S2·S3: 위치 찾기와 AR 안정화(잠깐 멈추기)
        SetPhase(AppPhase.LocatingGps);
        ShowText(LocatingScreen, step: 1);
        Say(LocatingSpeech, interruptPrevious: false);
        float nextGuide = Time.time + guideRepeatSeconds;
        while (!geoAnchorController.IsAnchored)
        {
            if (Time.time >= nextGuide)
            {
                Say(LocatingAgainSpeech, interruptPrevious: false);
                nextGuide = Time.time + guideRepeatSeconds;
            }
            yield return null;
        }

        // S4: 몇 걸음 걸어서 방향 맞추기. 앞 단계 안내가 아직 나오고 있으면 끊고 새 안내를 한다.
        SetPhase(AppPhase.WalkingToAlign);
        ShowText(WalkingScreen, step: 2);
        Say(WalkingSpeech, interruptPrevious: true);
        nextGuide = Time.time + guideRepeatSeconds;
        while (!geoAnchorController.IsFullyReady)
        {
            if (Time.time >= nextGuide)
            {
                Say(WalkingSpeech, interruptPrevious: false);
                nextGuide = Time.time + guideRepeatSeconds;
            }
            yield return null;
        }

        // S5: 안내 시작
        SetPhase(AppPhase.Guiding);
        ShowText(ReadyScreen);
        Say(ReadySpeech, interruptPrevious: true);
        HapticsBridge.Vibrate(HapticsBridge.Notice);

        yield return new WaitForSeconds(0.5f);

        if (loadingScreenUI != null) loadingScreenUI.SetActive(false);
        if (mainARUI != null) mainARUI.SetActive(true);

        detector.enabled = true;
        Debug.Log("[AppModeController] 로딩 완료, 탐지 시작");
    }

    private void SetPhase(AppPhase phase)
    {
        if (CurrentPhase == phase) return;
        CurrentPhase = phase;
        Debug.Log($"[AppModeController] 단계: {phase}");
        PhaseChanged?.Invoke(phase);
    }

    // 큰 글씨 안내. 로딩 단계에는 아래에 작게 "n / 2 단계"를 붙인다.
    private void ShowText(string text, int step = 0)
    {
        if (loadingText == null) return;
        loadingText.text = step > 0 ? $"{text}\n\n<size=60%>{step} / {LoadingStepCount} 단계</size>" : text;
    }

    // 로딩 안내는 위험 경고가 아니므로 Info로 말한다. 단계가 바뀌면 예전 안내를 끊고 새 안내를 말한다.
    private static void Say(string text, bool interruptPrevious)
    {
        if (interruptPrevious) TTSBridge.Stop();
        TTSBridge.Speak(text, TTSBridge.Priority.Info);
    }

    private bool SimulatingDenied => Application.isEditor && editorSimulatePermissionDenied;

    private bool IsPermissionResolved() => SimulatingDenied || PermissionGate.IsResolved;

    private bool IsPermissionGranted() => !SimulatingDenied && PermissionGate.IsGranted;

    private bool IsCameraDenied() => SimulatingDenied || PermissionGate.State == PermissionGate.Result.CameraDenied;
}
