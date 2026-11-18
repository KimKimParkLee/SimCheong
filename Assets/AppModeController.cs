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
///   1) 위치 찾기 (S2) - GPS 수집 동안
///   2) 잠깐 멈추기 (S3) - 지도 로딩과 AR 안정화(1초 정지) 동안
///   3) 몇 걸음 걷기 (S4) - 앵커링 후 이동으로 방향을 재확정하는 동안 (안 걸으면 GeoAnchorController가 최대 25초 뒤 그냥 진행)
///   4) 안내 시작 (S5)
/// S2·S3 중 어느 단계인지는 GeoAnchorController.AnchorPhase가 알려준다 (C-17).
/// 권한이 거부되면(E1), GPS를 못 잡으면(E2, 위치 서비스가 꺼져 있으면 켜 달라고) 로딩 문구 대신 오류 문구를 보여주고 주기적으로 다시 안내한다.
/// 허용되거나 GPS를 잡으면 이어서 진행한다.
/// 안내 중 AR 추적이 끊기거나(E3, ArTrackingMonitor) 탐지 입력이 끊기면(OnDeviceDetector.GetInputAgeSeconds) 알리고,
/// 돌아오면 "다시 안내합니다"로 이어간다 (C-19, C-20).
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
    [SerializeField] private float errorRepeatSeconds = 30f; // 권한 거부·GPS 실패 안내를 다시 말하는 간격
    [SerializeField] private float holdRepeatSeconds = 5f; // 멈추기(S3)를 이만큼 넘게 통과 못 하면 한 번 더 안내
    // 에디터에서 권한 거부 화면을 확인할 때만 켠다 (재생 중 끄면 이어서 진행). 폰 빌드에서는 무시된다.
    // #if UNITY_EDITOR로 감싸면 빌드와 직렬화 구조가 달라져 경고가 나므로, 필드는 두고 쓰는 곳에서만 막는다.
    [SerializeField] private bool editorSimulatePermissionDenied = false;
    [SerializeField] private float outageRepeatSeconds = 5f; // 추적·탐지 끊김 안내를 다시 말하는 간격
    [SerializeField] private int outageMaxSpeeches = 3; // 끊김이 길어져도 이만큼만 말한다 (계속 말하면 주변 소리를 가린다)
    [SerializeField] private float detectionLostAfterSeconds = 3f; // 탐지 입력이 이만큼은 끊겨야 말한다 (B 기준이 더 길면 그쪽을 따른다). 추론 한두 번 실패로는 말하지 않는다
    // 에디터에서 끊김 안내를 확인할 때만 켠다 (재생 중 켜고 끄기). 에디터에는 AR 추적·카메라가 없어서 실제로는 끊기지 않는다.
    [SerializeField] private bool editorSimulateTrackingLost = false;
    [SerializeField] private bool editorSimulateDetectionLost = false;

    // 음성 문구 (C-1 설계서 7.5). 화면 문구는 같은 내용을 줄을 나눠 크게 보여준다.
    private const string StartSpeech = "심청을 시작합니다.";
    private const string LocatingSpeech = "위치를 찾고 있어요. 잠시 기다려 주세요.";
    private const string LocatingAgainSpeech = "아직 위치를 찾고 있어요. 잠시 기다려 주세요.";
    private const string HoldingSpeech = "휴대폰을 앞으로 들고, 잠깐 멈춰 주세요.";
    private const string GpsFailedSpeech = "위치를 찾지 못했어요. 하늘이 트인 곳으로 이동해 주세요.";
    private const string LocationServiceOffSpeech = "위치 서비스가 꺼져 있어요. 설정에서 위치를 켜 주세요.";
    private const string WalkingSpeech = "앞으로 네 걸음 정도 천천히 걸어 주세요.";
    private const string ReadySpeech = "안내를 시작합니다.";
    private const string TrackingLostSpeech = "주변 인식이 끊겼어요. 휴대폰을 앞으로 들어 주세요.";
    private const string DetectionLostSpeech = "장애물 탐지가 잠시 멈췄어요. 주의해서 걸어 주세요.";
    private const string RecoveredSpeech = "다시 안내합니다.";
    private const string CameraDeniedSpeech = "카메라 권한이 없어서 안내할 수 없어요. 설정에서 카메라를 허용해 주세요.";
    private const string LocationDeniedSpeech = "위치 권한이 없어서 안내할 수 없어요. 설정에서 위치를 허용해 주세요.";

    private const string PermissionScreen = "카메라와 위치 권한을\n허용해 주세요";
    private const string LocatingScreen = "위치를 찾고 있어요\n잠시 기다려 주세요";
    private const string HoldingScreen = "휴대폰을 앞으로 들고\n잠깐 멈춰 주세요";
    private const string GpsFailedScreen = "위치를 찾지 못했어요\n하늘이 트인 곳으로\n이동해 주세요";
    private const string LocationServiceOffScreen = "위치 서비스가 꺼져 있어요\n설정에서 위치를\n켜 주세요";
    private const string WalkingScreen = "앞으로 네 걸음 정도\n천천히 걸어 주세요";
    private const string ReadyScreen = "안내를 시작합니다";
    private const string CameraDeniedScreen = "카메라 권한이 없어요\n설정에서 카메라를\n허용해 주세요";
    private const string LocationDeniedScreen = "위치 권한이 없어요\n설정에서 위치를\n허용해 주세요";

    private const int LoadingStepCount = 3; // 화면에 보여주는 단계 수: 1 위치 찾기, 2 멈추기, 3 걷기

    public AppPhase CurrentPhase { get; private set; } = AppPhase.Starting;
    public event Action<AppPhase> PhaseChanged;

    /// <summary>로딩이 끝나 탐지를 시작했으면 true. 추적이 끊긴 동안(TrackingLost)에도 true다.</summary>
    public bool IsLoadingDone { get; private set; }

    /// <summary>안내 중 AR 추적이 끊겼는지. 에디터에서는 시뮬레이션 값을 쓴다.</summary>
    public bool IsTrackingLost => SimulatingTrackingLost || ArTrackingMonitor.IsTrackingLost;

    private double detectionWatchStart; // 이 시각부터 탐지 입력 끊김을 센다 (안내 시작, 추적 복구 때 다시 잰다)
    private LoadingScreenView loadingView; // 로딩 화면 꾸미기 (C-33). 로딩 캔버스에 붙여 쓴다

    void Start()
    {
        if (loadingScreenUI != null)
        {
            loadingScreenUI.SetActive(true);
            loadingView = loadingScreenUI.GetComponent<LoadingScreenView>();
            if (loadingView == null) loadingView = loadingScreenUI.AddComponent<LoadingScreenView>();
            loadingView.Init(loadingText);
        }
        if (mainARUI != null) mainARUI.SetActive(false);

        detector.enabled = false; // 로딩이 끝나기 전까지 확실히 꺼둔다
        // 실험(A-13): bench_no_anchor 파일이 있으면 로딩 중에도 탐지기를 켜서 추론 시간만 잰다(OnDeviceDetector가 결과는 버린다).
        try
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, "bench_no_anchor")))
                detector.enabled = true;
        }
        catch (System.Exception) { }

        // 로딩 중에도 화면이 자동으로 꺼지지 않게 한다 (C-23). 꺼지면 앱이 일시정지되어 위치 찾기·걷기 안내가 끊기는데,
        // 사용자는 화면을 보지 않아 꺼진 줄 모른다. 로딩이 끝나면 OnDeviceDetector가 탐지 동안 이어서 켜 둔다(#136).
        // 위에서 탐지기를 끌 때 OnDeviceDetector.OnDisable이 시스템 설정으로 돌려놓으므로, 그 뒤에 정한다.
        Screen.sleepTimeout = SleepTimeout.NeverSleep;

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

        // S2·S3·E2: 위치 찾기 → 잠깐 멈추기. GPS를 못 잡으면 E2 안내를 하고, 잡으면 멈추기로 이어간다.
        // E2 중 위치 서비스가 꺼져 있으면 "설정에서 켜 주세요"로 바꿔 말한다 (C-21). 켜고 끌 때마다 바로 다시 안내한다.
        // 처음 안내는 앞 음성(시작·권한 안내)을 끊지 않고, 단계가 바뀔 때는 예전 안내를 끊는다.
        AppPhase shown = AppPhase.Starting;
        bool shownServiceOff = false;
        float nextGuide = 0f;
        bool holdRepeated = false;
        while (!geoAnchorController.IsAnchored)
        {
            AppPhase phase = ToLoadingPhase(geoAnchorController.AnchorPhase);
            bool serviceOff = phase == AppPhase.GpsFailed && geoAnchorController.IsLocationServiceOff;
            if (phase != shown || serviceOff != shownServiceOff)
            {
                ShowAnchorPhase(phase, serviceOff, interruptPrevious: shown != AppPhase.Starting);
                shown = phase;
                shownServiceOff = serviceOff;
                holdRepeated = false;
                nextGuide = Time.time + RepeatSecondsFor(phase);
            }
            else if (Time.time >= nextGuide && !holdRepeated)
            {
                Say(RepeatSpeechFor(phase, serviceOff), interruptPrevious: false);
                holdRepeated = phase == AppPhase.HoldingStill; // 멈추기는 한 번만 더 말한다
                nextGuide = Time.time + RepeatSecondsFor(phase);
            }
            yield return null;
        }

        // S4: 몇 걸음 걸어서 방향 맞추기. 앞 단계 안내가 아직 나오고 있으면 끊고 새 안내를 한다.
        SetPhase(AppPhase.WalkingToAlign);
        ShowText(WalkingScreen, step: 3);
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
        IsLoadingDone = true;
        detectionWatchStart = Time.realtimeSinceStartupAsDouble;
        Debug.Log("[AppModeController] 로딩 완료, 탐지 시작");

        yield return WatchGuidance();
    }

    // E3: 안내 중 AR 추적이나 탐지 입력이 끊기면 알리고, 돌아오면 이어서 안내한다.
    // 끊긴 동안 위험은 Stale로 오거나(B #88) 아예 오지 않아서 비프·음성이 멈추므로, 사용자가 "안전하다"로 오해하지 않게 이유를 말해준다.
    // 추적 끊김과 탐지 끊김 사이를 오갈 때는 "다시 안내합니다"를 말하지 않는다 - 둘 다 끝나야 안내가 돌아온 것이다.
    private IEnumerator WatchGuidance()
    {
        AppPhase shown = AppPhase.Guiding;
        int spoken = 0;
        float nextSpeech = 0f;
        while (true)
        {
            AppPhase outage = GetOutage();
            if (outage != shown)
            {
                SetPhase(outage);
                if (outage == AppPhase.Guiding)
                {
                    Say(RecoveredSpeech, interruptPrevious: true);
                    HapticsBridge.Vibrate(HapticsBridge.Notice);
                }
                shown = outage;
                spoken = 0;
                nextSpeech = 0f;
            }

            if (shown != AppPhase.Guiding && spoken < outageMaxSpeeches && Time.time >= nextSpeech)
            {
                Say(shown == AppPhase.TrackingLost ? TrackingLostSpeech : DetectionLostSpeech, interruptPrevious: spoken == 0);
                HapticsBridge.Vibrate(HapticsBridge.Error);
                spoken++;
                nextSpeech = Time.time + outageRepeatSeconds;
            }
            yield return null;
        }
    }

    // 추적 끊김이 먼저다. 추적이 끊긴 동안은 B가 프레임을 버려서(#96) 입력도 같이 끊긴 것으로 보이기 때문이다.
    private AppPhase GetOutage()
    {
        if (IsTrackingLost)
        {
            detectionWatchStart = Time.realtimeSinceStartupAsDouble; // 추적이 돌아온 직후 첫 프레임이 오기 전에는 입력 끊김으로 치지 않는다
            return AppPhase.TrackingLost;
        }
        return IsDetectionLost() ? AppPhase.DetectionUnavailable : AppPhase.Guiding;
    }

    // 탐지 입력이 끊겼는지. 기준은 detectionLostAfterSeconds와 B의 끊김 기준(최근 탐지 간격의 1.5배, #111) 중 긴 쪽이다 (C-22).
    // 탐지가 느려도 결과가 계속 오면 B는 끊김으로 보지 않으므로, C가 먼저 "멈췄어요"라고 말하지 않게 한다.
    // 에디터에는 카메라가 없어 실제 입력 나이는 보지 않는다.
    private bool IsDetectionLost()
    {
        if (Application.isEditor) return editorSimulateDetectionLost;
        if (detector == null) return false;

        double now = Time.realtimeSinceStartupAsDouble;
        double threshold = System.Math.Max(detectionLostAfterSeconds, detector.GetInputStaleAfterSeconds());
        if (now - detectionWatchStart < threshold) return false;
        return detector.GetInputAgeSeconds(now) > threshold;
    }

    // 앵커링 전 단계는 위치 찾기·멈추기·GPS 실패 셋으로만 안내한다. 권한 대기 같은 그 밖의 값은 위치 찾기로 본다.
    private static AppPhase ToLoadingPhase(AppPhase anchorPhase)
    {
        if (anchorPhase == AppPhase.HoldingStill || anchorPhase == AppPhase.GpsFailed) return anchorPhase;
        return AppPhase.LocatingGps;
    }

    // serviceOff: GPS 실패 중 폰의 위치 서비스가 꺼져 있음. 하늘이 트인 곳으로 가도 해결되지 않아 다른 문구로 안내한다.
    private void ShowAnchorPhase(AppPhase phase, bool serviceOff, bool interruptPrevious)
    {
        SetPhase(phase);
        switch (phase)
        {
            case AppPhase.GpsFailed:
                ShowText(serviceOff ? LocationServiceOffScreen : GpsFailedScreen);
                Say(serviceOff ? LocationServiceOffSpeech : GpsFailedSpeech, interruptPrevious);
                HapticsBridge.Vibrate(HapticsBridge.Error);
                break;
            case AppPhase.HoldingStill:
                ShowText(HoldingScreen, step: 2);
                Say(HoldingSpeech, interruptPrevious);
                break;
            default:
                ShowText(LocatingScreen, step: 1);
                Say(LocatingSpeech, interruptPrevious);
                break;
        }
    }

    private float RepeatSecondsFor(AppPhase phase)
    {
        switch (phase)
        {
            case AppPhase.GpsFailed: return errorRepeatSeconds;
            case AppPhase.HoldingStill: return holdRepeatSeconds;
            default: return guideRepeatSeconds;
        }
    }

    private static string RepeatSpeechFor(AppPhase phase, bool serviceOff)
    {
        switch (phase)
        {
            case AppPhase.GpsFailed: return serviceOff ? LocationServiceOffSpeech : GpsFailedSpeech;
            case AppPhase.HoldingStill: return HoldingSpeech;
            default: return LocatingAgainSpeech;
        }
    }

    private void SetPhase(AppPhase phase)
    {
        if (CurrentPhase == phase) return;
        CurrentPhase = phase;
        Debug.Log($"[AppModeController] 단계: {phase}");
        PhaseChanged?.Invoke(phase);
    }

    // 큰 글씨 안내. 단계는 로딩 화면 아래 막대(LoadingScreenView, C-33)로 보여준다. 꾸미기가 없으면 예전처럼 "n / 3 단계"를 붙인다.
    // 아이콘은 지금 단계(CurrentPhase)로 정하므로 SetPhase 뒤에 부른다.
    private void ShowText(string text, int step = 0)
    {
        if (loadingView != null) loadingView.Show(IconFor(CurrentPhase), step);
        if (loadingText == null) return;
        loadingText.text = step > 0 && loadingView == null ? $"{text}\n\n<size=60%>{step} / {LoadingStepCount} 단계</size>" : text;
    }

    private static LoadingScreenView.Icon IconFor(AppPhase phase)
    {
        switch (phase)
        {
            case AppPhase.CheckingPermission: return LoadingScreenView.Icon.Permission;
            case AppPhase.PermissionDenied:
            case AppPhase.GpsFailed: return LoadingScreenView.Icon.Warning;
            case AppPhase.HoldingStill: return LoadingScreenView.Icon.Holding;
            case AppPhase.WalkingToAlign: return LoadingScreenView.Icon.Walking;
            case AppPhase.Guiding: return LoadingScreenView.Icon.Ready;
            default: return LoadingScreenView.Icon.Locating;
        }
    }

    // 로딩 안내는 위험 경고가 아니므로 Info로 말한다. 단계가 바뀌면 예전 안내를 끊고 새 안내를 말한다.
    private static void Say(string text, bool interruptPrevious)
    {
        if (interruptPrevious) TTSBridge.Stop();
        TTSBridge.Speak(text, TTSBridge.Priority.Info);
    }

    private bool SimulatingDenied => Application.isEditor && editorSimulatePermissionDenied;

    private bool SimulatingTrackingLost => Application.isEditor && editorSimulateTrackingLost;

    private bool IsPermissionResolved() => SimulatingDenied || PermissionGate.IsResolved;

    private bool IsPermissionGranted() => !SimulatingDenied && PermissionGate.IsGranted;

    private bool IsCameraDenied() => SimulatingDenied || PermissionGate.State == PermissionGate.Result.CameraDenied;
}
