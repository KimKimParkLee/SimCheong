using System;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Profiling;

/// <summary>
/// B-4: 처리 시간, FPS, 메모리를 CSV로 남긴다. 최적화 전 기준값(B-9)과 전후 비교(B-13)에 쓴다.
///
/// 앱 시작 때 스스로 생성되므로 씬을 수정할 필요가 없다. PerformanceHUD는 개발 모드에서 꺼질 수 있어 의존하지 않는다.
/// 저장에 실패하면 로깅만 멈춘다. 측정 때문에 탐지와 경고가 멈추면 안 되기 때문이다.
///
/// 파일 위치: Application.persistentDataPath/metrics/metrics_날짜_시간.csv
/// 안드로이드에서 꺼내기: adb pull /sdcard/Android/data/com.apot.simcheong/files/metrics
/// </summary>
public class MetricsLogger : MonoBehaviour
{
    // 측정 기간에는 켜 둔다. Tools 메뉴의 폰 빌드는 일반 빌드라 개발 빌드 여부로 나누지 않는다. 배포 빌드 전에 끈다.
    private static readonly bool LoggingEnabled = true;

    private const float FlushIntervalSeconds = 5f; // 앱이 강제 종료돼도 이 시간만큼만 잃는다

    private static MetricsLogger instance;

    private TextWriter writer;
    private MetricsRecorder recorder;
    private float nextFlushTime;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void CreateOnStartup()
    {
        if (!LoggingEnabled) return;

        var host = new GameObject("MetricsLogger");
        DontDestroyOnLoad(host);
        host.AddComponent<MetricsLogger>();
    }

    /// <summary>OnDeviceDetector가 탐지 한 주기를 마칠 때 호출한다. 단위는 ms이고 순서는 PerformanceHUD.ReportTiming과 같다.</summary>
    public static void ReportDetection(float preprocess, float stockInfer, float customInfer, float postprocess, float total)
    {
        if (instance == null || instance.recorder == null) return;

        try
        {
            instance.recorder.AddDetection(Time.realtimeSinceStartup, preprocess, stockInfer, customInfer, postprocess, total);
        }
        catch (Exception e)
        {
            instance.Fail(e);
        }
    }

    /// <summary>주어진 writer로 기록을 시작한다. 테스트에서 파일 없이 쓰기 위해 공개한다.</summary>
    public void Begin(TextWriter target, Func<MetricsMemory> readMemory, float now)
    {
        writer = target;
        recorder = new MetricsRecorder(target, readMemory, now);
        nextFlushTime = now + FlushIntervalSeconds;
        instance = this;
    }

    /// <summary>기록을 끝내고 파일을 닫는다.</summary>
    public void End()
    {
        recorder = null;
        if (instance == this) instance = null;

        try
        {
            writer?.Dispose();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[MetricsLogger] 파일 닫기 실패: {e.Message}");
        }
        writer = null;
    }

    void Awake()
    {
        try
        {
            string directory = Path.Combine(Application.persistentDataPath, "metrics");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"metrics_{DateTime.Now:yyyyMMdd_HHmmss}.csv");

            var file = new StreamWriter(path);
            WriteConditions(file);
            Begin(file, ReadMemory, Time.realtimeSinceStartup);
            Debug.Log($"[MetricsLogger] 기록 시작: {path}");
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    void Update()
    {
        if (recorder == null) return;

        try
        {
            float now = Time.realtimeSinceStartup;
            recorder.AddFrame(now, Time.unscaledDeltaTime);

            if (now >= nextFlushTime)
            {
                writer.Flush();
                nextFlushTime = now + FlushIntervalSeconds;
            }
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    // 안드로이드는 백그라운드에서 종료 콜백 없이 죽을 수 있어 멈출 때 저장한다.
    // 멈춰 있던 시간이 FPS에 섞이지 않도록 돌아올 때 집계 구간을 새로 시작한다.
    void OnApplicationPause(bool paused)
    {
        if (recorder == null) return;

        try
        {
            if (paused) writer.Flush();
            else recorder.ResetWindow(Time.realtimeSinceStartup);
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    void OnDestroy()
    {
        End();
    }

    private void Fail(Exception e)
    {
        Debug.LogWarning($"[MetricsLogger] 기록을 중단한다: {e.Message}");
        End();
    }

    private static MetricsMemory ReadMemory()
    {
        return new MetricsMemory(Profiler.GetTotalAllocatedMemoryLong(), Profiler.GetTotalReservedMemoryLong(), GC.GetTotalMemory(false));
    }

    // 나중에 같은 조건으로 다시 잴 수 있도록 측정 환경을 파일 맨 위에 남긴다.
    private static void WriteConditions(TextWriter target)
    {
        target.WriteLine($"# started={DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        target.WriteLine($"# device={SystemInfo.deviceModel}");
        target.WriteLine($"# os={SystemInfo.operatingSystem}");
        target.WriteLine($"# cpu={SystemInfo.processorType}, cores={SystemInfo.processorCount}");
        target.WriteLine($"# memory_mb={SystemInfo.systemMemorySize}");
        target.WriteLine($"# gpu={SystemInfo.graphicsDeviceName}, api={SystemInfo.graphicsDeviceType}");
        target.WriteLine($"# screen={Screen.width}x{Screen.height}");
        target.WriteLine($"# app={Application.version}, unity={Application.unityVersion}, debug_build={Debug.isDebugBuild}");
    }
}

public readonly struct MetricsMemory
{
    public readonly long AllocatedBytes;
    public readonly long ReservedBytes;
    public readonly long ManagedBytes;

    public MetricsMemory(long allocatedBytes, long reservedBytes, long managedBytes)
    {
        AllocatedBytes = allocatedBytes;
        ReservedBytes = reservedBytes;
        ManagedBytes = managedBytes;
    }
}

/// <summary>
/// 측정값을 모아 CSV 줄로 쓴다. 시간과 메모리를 밖에서 받으므로 폰 없이 테스트할 수 있다.
///   - frame 줄: 집계 구간(기본 1초)마다 평균 FPS, 가장 느린 프레임, 구간 안의 탐지 횟수, 메모리
///   - detect 줄: 탐지 한 주기의 단계별 시간
/// detections가 0인 frame 줄은 탐지가 돌지 않은 구간(로딩 등)이므로 기준값에서 뺄 수 있다.
/// </summary>
public class MetricsRecorder
{
    public const string ColumnHeader = "kind,time_s,fps,worst_frame_ms,detections,total_ms,preprocess_ms,stock_ms,custom_ms,postprocess_ms,allocated_mb,reserved_mb,managed_mb";

    private const float BytesPerMb = 1024f * 1024f;

    private readonly TextWriter writer;
    private readonly Func<MetricsMemory> readMemory;
    private readonly float sampleInterval;

    private float windowStart;
    private int frames;
    private float worstFrameSeconds;
    private int detections;

    public MetricsRecorder(TextWriter writer, Func<MetricsMemory> readMemory, float now, float sampleInterval = 1f)
    {
        this.writer = writer;
        this.readMemory = readMemory;
        this.sampleInterval = sampleInterval;
        writer.WriteLine(ColumnHeader);
        ResetWindow(now);
    }

    public void AddFrame(float now, float deltaTime)
    {
        frames++;
        if (deltaTime > worstFrameSeconds) worstFrameSeconds = deltaTime;

        float elapsed = now - windowStart;
        if (elapsed < sampleInterval) return;

        MetricsMemory memory = readMemory();
        writer.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "frame,{0:F3},{1:F1},{2:F1},{3},,,,,,{4:F1},{5:F1},{6:F1}",
            now, frames / elapsed, worstFrameSeconds * 1000f, detections,
            memory.AllocatedBytes / BytesPerMb, memory.ReservedBytes / BytesPerMb, memory.ManagedBytes / BytesPerMb));
        ResetWindow(now);
    }

    public void AddDetection(float now, float preprocess, float stockInfer, float customInfer, float postprocess, float total)
    {
        detections++;
        writer.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "detect,{0:F3},,,,{1:F1},{2:F1},{3:F1},{4:F1},{5:F1},,,",
            now, total, preprocess, stockInfer, customInfer, postprocess));
    }

    public void ResetWindow(float now)
    {
        windowStart = now;
        frames = 0;
        worstFrameSeconds = 0f;
        detections = 0;
    }
}
