using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.XR.ARCore;
#endif

/// <summary>
/// A-19: AR 카메라 설정(해상도·프레임·깊이 센서)을 로그로 남기고, 실험 스위치로 더 가벼운 설정을 고른다(찬빈 11/16 (1)).
///
/// 찬빈 측정(#174)에서 탐지를 꺼도 15분 뒤 39.6°C였다. 열의 대부분이 AR 추적·카메라·화면 쪽이라는 뜻이다.
/// 안드로이드 CPU 영상은 이미 640x480이고 화면도 30fps라, 남은 것은 카메라 설정 자체(텍스처 해상도, 60fps, 깊이 센서)다.
///
/// - 앱 시작 때 스스로 생성된다(GroundPlaneHeight와 같은 방식). 씬은 안 고친다.
/// - 세션이 돌기 시작하면 고를 수 있는 설정 목록과 지금 설정을 [A 카메라] 로그로 한 번 남긴다.
/// - 실험 스위치: 앱 저장 폴더(files/)에 bench_cam_config 파일이 있으면 그 내용대로 설정을 바꾼다.
///   "light"면 가장 가벼운 설정, 숫자면 그 번호의 설정, "nofocus"가 있으면 자동 초점을 끈다(여러 개는 공백으로).
///   파일이 없으면 아무것도 안 바꾼다. 배포 전에 지운다(#129).
/// </summary>
public class ArCameraConfigProbe : MonoBehaviour
{
    public const string SwitchFileName = "bench_cam_config";
    private const float RetrySeconds = 1f;
    private const int MaxTries = 60; // 1분 안에 세션이 안 돌면 포기한다(에디터·리플레이)

    private static ArCameraConfigProbe instance;

    private ARCameraManager cameraManager;
    private ARSession arSession;
    private float nextTryTime;
    private int tries;
    private bool done;
    private float verifyTime = -1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateOnStartup()
    {
        if (instance != null) return;
        var host = new GameObject("ArCameraConfigProbe");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<ArCameraConfigProbe>();
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    void Update()
    {
        float now = Time.realtimeSinceStartup;

        // 바꾼 설정이 실제로 들어갔는지 3초 뒤 한 번 확인한다.
        if (verifyTime > 0f && now >= verifyTime)
        {
            verifyTime = -1f;
            var current = cameraManager != null ? cameraManager.currentConfiguration : null;
            Debug.Log("[A 카메라] 바꾼 뒤 지금 설정: " + (current.HasValue ? Describe(current.Value) : "없음"));
        }

        if (done || now < nextTryTime) return;
        nextTryTime = now + RetrySeconds;
        if (++tries > MaxTries) { done = true; return; }

        if (cameraManager == null) cameraManager = FindFirstObjectByType<ARCameraManager>(FindObjectsInactive.Include);
        if (arSession == null) arSession = FindFirstObjectByType<ARSession>(FindObjectsInactive.Include);
        if (cameraManager == null || cameraManager.subsystem == null || !cameraManager.subsystem.running) return;

        var options = new List<CameraConfigPicker.Option>();
        var configs = new List<XRCameraConfiguration>();
        using (NativeArray<XRCameraConfiguration> all = cameraManager.GetConfigurations(Allocator.Temp))
        {
            if (all.Length == 0) return; // 세션이 막 시작했으면 목록이 비어 있다. 다음에 다시 본다
            for (int i = 0; i < all.Length; i++)
            {
                configs.Add(all[i]);
                options.Add(ToOption(i, all[i]));
            }
        }
        done = true;

        XRCameraConfiguration? currentConfig = cameraManager.currentConfiguration;
        int currentIndex = currentConfig.HasValue ? IndexOfSame(configs, currentConfig.Value) : -1;
        string currentText = currentIndex >= 0 ? $"지금 #{currentIndex}" : (currentConfig.HasValue ? "지금 설정이 목록에 없음" : "지금 설정 모름");
        Debug.Log($"[A 카메라] 고를 수 있는 설정 {options.Count}개({currentText}), 자동 초점 {(cameraManager.autoFocusRequested ? "켬" : "끔")}");
        foreach (var o in options) Debug.Log(CameraConfigPicker.Format(o, o.Index == currentIndex));

        ApplySwitch(configs, options, currentIndex);
    }

    private void ApplySwitch(List<XRCameraConfiguration> configs, List<CameraConfigPicker.Option> options, int currentIndex)
    {
        string text;
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath, SwitchFileName);
            if (!System.IO.File.Exists(path)) return;
            text = System.IO.File.ReadAllText(path);
        }
        catch (System.Exception) { return; }

        CameraConfigPicker.Request request = CameraConfigPicker.ParseSwitch(text);
        Debug.Log($"[A 카메라] 실험 스위치({SwitchFileName}): \"{text.Trim()}\"");

        if (request.NoAutoFocus)
        {
            cameraManager.autoFocusRequested = false;
            Debug.Log("[A 카메라] 실험: 자동 초점 끔");
        }

        // A-23: 11/18 밤 Buddy3 걷기에서 앱이 받은 화면 밝기 중간값이 255 중 2.3이었다(거의 검은색). 횡단보도·차가 안 보여서 못 잡았다.
        // 카메라 설정은 모두 30fps 고정이라 노출을 더 늘릴 수 없다. 손전등으로 발밑 몇 m를 비추면 보이는지 본다.
        if (request.Torch)
        {
            bool supported = cameraManager.DoesCurrentCameraSupportTorch();
            if (supported) cameraManager.requestedCameraTorchMode = XRCameraTorchMode.On;
            Debug.Log($"[A 카메라] 실험: 손전등 {(supported ? "켬" : "이 카메라는 지원 안 함")}");
        }

        int target = -1;
        if (request.Lightest) target = CameraConfigPicker.PickLightest(options, currentIndex);
        else if (request.Index.HasValue && request.Index.Value >= 0 && request.Index.Value < configs.Count) target = request.Index.Value;
        else if (request.Index.HasValue) Debug.LogWarning($"[A 카메라] 실험: 번호 {request.Index.Value}인 설정이 없음");

        if (target < 0 || target == currentIndex)
        {
            if (request.Lightest || request.Index.HasValue) Debug.Log("[A 카메라] 실험: 지금 설정 그대로 둠");
            return;
        }

        try
        {
            cameraManager.currentConfiguration = configs[target];
            verifyTime = Time.realtimeSinceStartup + 3f;
            Debug.Log("[A 카메라] 실험: 설정 바꿈 → " + CameraConfigPicker.Describe(options[target]));
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[A 카메라] 실험: 설정 #{target} 바꾸기 실패: {e.Message}");
        }
    }

    private CameraConfigPicker.Option ToOption(int index, XRCameraConfiguration config)
    {
        var option = new CameraConfigPicker.Option
        {
            Index = index,
            Cpu = config.resolution,
            Fps = config.framerate ?? 0,
            DepthSensor = config.depthSensorSupported == Supported.Supported,
        };
#if UNITY_ANDROID && !UNITY_EDITOR
        // ARCore만 화면에 그리는 텍스처 크기와 fps 범위를 따로 알려 준다. 실패하면 모르는 값(0)으로 둔다.
        try
        {
            if (arSession != null && arSession.subsystem is ARCoreSessionSubsystem coreSession)
            {
                ArSession session = coreSession.session;
                ArCameraConfig native = config.AsArCameraConfig();
                var (tw, th) = native.GetTextureDimensions(session);
                var (minFps, maxFps) = native.GetFpsRange(session);
                option.Texture = new Vector2Int(tw, th);
                option.MinFps = minFps;
                option.MaxFps = maxFps;
                option.DepthSensor = native.GetDepthSensorUsage(session) == ArCameraConfigDepthSensorUsage.RequireAndUse;
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[A 카메라] ARCore 설정 상세 읽기 실패: " + e.Message);
        }
#endif
        return option;
    }

    private string Describe(XRCameraConfiguration config)
    {
        var list = new List<XRCameraConfiguration>();
        using (NativeArray<XRCameraConfiguration> all = cameraManager.GetConfigurations(Allocator.Temp))
        {
            for (int i = 0; i < all.Length; i++) list.Add(all[i]);
        }
        return CameraConfigPicker.Describe(ToOption(IndexOfSame(list, config), config));
    }

    // Equals는 네이티브 핸들까지 비교해서, 목록을 다시 받으면 같은 설정도 다르다고 나온다(Buddy3 확인).
    // 그래서 CPU 영상 크기·fps·깊이 센서가 같으면 같은 설정으로 본다.
    private static int IndexOfSame(List<XRCameraConfiguration> configs, XRCameraConfiguration target)
    {
        for (int i = 0; i < configs.Count; i++)
        {
            XRCameraConfiguration c = configs[i];
            if (c.resolution == target.resolution && c.framerate == target.framerate
                && c.depthSensorSupported == target.depthSensorSupported) return i;
        }
        return -1;
    }
}

/// <summary>카메라 설정 고르기와 스위치 읽기. AR 없이 테스트할 수 있게 분리했다.</summary>
public static class CameraConfigPicker
{
    /// <summary>화면은 30fps로 그린다(ARSession Match Frame Rate). 이보다 빠르게 찍는 설정은 열만 더 낸다.</summary>
    public const int ScreenFps = 30;

    public struct Option
    {
        public int Index;
        public Vector2Int Cpu;       // 탐지에 쓰는 CPU 영상 크기
        public Vector2Int Texture;   // 화면에 그리는 텍스처 크기. 모르면 0
        public int Fps;              // AR Foundation이 알려 주는 fps. 모르면 0
        public int MinFps, MaxFps;   // ARCore fps 범위. 모르면 0
        public bool DepthSensor;     // 깊이 센서를 쓰는 설정인지
    }

    public struct Request
    {
        public bool Lightest;
        public int? Index;
        public bool NoAutoFocus;
        public bool Torch;
    }

    /// <summary>
    /// 스위치 파일 내용을 읽는다. "light"는 가장 가벼운 설정, 숫자는 그 번호, "nofocus"는 자동 초점 끄기, "torch"는 손전등 켜기다.
    /// 공백·줄바꿈·쉼표로 여러 개를 쓸 수 있다. 모르는 낱말은 무시한다.
    /// </summary>
    public static Request ParseSwitch(string text)
    {
        var request = new Request();
        if (string.IsNullOrWhiteSpace(text)) return request;
        foreach (string raw in text.Split(new[] { ' ', '\t', '\r', '\n', ',' }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            string word = raw.Trim().ToLowerInvariant();
            if (word == "light") request.Lightest = true;
            else if (word == "nofocus") request.NoAutoFocus = true;
            else if (word == "torch") request.Torch = true;
            else if (int.TryParse(word, out int n)) request.Index = n;
        }
        return request;
    }

    /// <summary>
    /// 가장 가벼운 설정의 번호. 탐지 입력이 바뀌지 않게 지금과 같은 CPU 영상 크기 중에서 먼저 고른다.
    /// 순서: 깊이 센서 안 씀 → 최대 fps가 화면(30)을 넘지 않음 → 텍스처가 작음 → 최대 fps가 낮음 → 번호가 작음.
    /// 목록이 비면 -1이다.
    /// </summary>
    public static int PickLightest(IReadOnlyList<Option> options, int currentIndex)
    {
        if (options == null || options.Count == 0) return -1;

        Vector2Int? currentCpu = null;
        for (int i = 0; i < options.Count; i++) if (options[i].Index == currentIndex) currentCpu = options[i].Cpu;

        bool anySameCpu = false;
        if (currentCpu.HasValue)
            for (int i = 0; i < options.Count; i++) if (options[i].Cpu == currentCpu.Value) anySameCpu = true;

        int best = -1;
        for (int i = 0; i < options.Count; i++)
        {
            if (anySameCpu && options[i].Cpu != currentCpu.Value) continue;
            if (best < 0 || IsLighter(options[i], options[best])) best = i;
        }
        return best < 0 ? -1 : options[best].Index;
    }

    private static bool IsLighter(Option a, Option b)
    {
        if (a.DepthSensor != b.DepthSensor) return !a.DepthSensor;
        bool aOver = TopFps(a) > ScreenFps, bOver = TopFps(b) > ScreenFps;
        if (aOver != bOver) return !aOver;
        long aTex = Area(a), bTex = Area(b);
        if (aTex != bTex) return aTex < bTex;
        if (TopFps(a) != TopFps(b)) return TopFps(a) < TopFps(b);
        return a.Index < b.Index;
    }

    private static int TopFps(Option o) => o.MaxFps > 0 ? o.MaxFps : o.Fps;

    // 텍스처 크기를 모르면 CPU 영상 크기로 비교한다(iOS·에디터).
    private static long Area(Option o) => o.Texture.x > 0 && o.Texture.y > 0
        ? (long)o.Texture.x * o.Texture.y
        : (long)o.Cpu.x * o.Cpu.y;

    /// <summary>
    /// 로그 한 줄. 예: [A 카메라] * #0 CPU 640x480 텍스처 1920x1080 30fps(15~30) 깊이 센서 안 씀
    /// </summary>
    public static string Format(Option o, bool isCurrent) => $"[A 카메라] {(isCurrent ? "*" : " ")} {Describe(o)}";

    /// <summary>설정 하나의 설명. 예: #0 CPU 640x480 텍스처 1920x1080 30fps(15~30) 깊이 센서 안 씀</summary>
    public static string Describe(Option o)
    {
        string texture = o.Texture.x > 0 ? $" 텍스처 {o.Texture.x}x{o.Texture.y}" : "";
        string fps = o.MaxFps > 0 ? $" {TopFps(o)}fps({o.MinFps}~{o.MaxFps})" : (o.Fps > 0 ? $" {o.Fps}fps" : "");
        return $"#{o.Index} CPU {o.Cpu.x}x{o.Cpu.y}{texture}{fps} 깊이 센서 {(o.DepthSensor ? "씀" : "안 씀")}";
    }
}
