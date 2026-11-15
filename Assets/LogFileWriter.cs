using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

/// <summary>
/// 앱 로그(Debug.Log)를 파일로도 남긴다. USB 없이 밖에서 테스트한 뒤 로그를 꺼내 보기 위해서다.
///
/// 폰의 logcat 버퍼는 기기마다 최대 크기가 정해져 있어(Buddy3는 5MB) 다른 앱 로그에 밀려 지워진다.
/// 11/9 실외 테스트에서 10분 중 앞 6분 로그를 잃었다.
///
/// 앱 시작 때 스스로 생성되므로 씬을 수정할 필요가 없다. 저장에 실패하면 파일 기록만 멈춘다.
/// 로그를 쓰다 실패한 것을 다시 Debug.Log로 알리면 같은 콜백이 또 불려 끝없이 돌 수 있어, 콜백 안에서는 조용히 멈춘다.
///
/// 파일 위치: Application.persistentDataPath/logs/log_날짜_시간.txt (최근 KeepFiles개만 남긴다)
/// 안드로이드에서 꺼내기: adb pull /sdcard/Android/data/com.apot.simcheong/files/logs
/// </summary>
public class LogFileWriter : MonoBehaviour
{
    // 테스트 기간에는 켜 둔다. MetricsLogger와 같이 배포 빌드 전에 끈다.
    private static readonly bool LoggingEnabled = true;

    public const int KeepFiles = 10;
    public const long DefaultMaxCharsPerFile = 50L * 1024 * 1024; // 한 번 실행이 폰 저장 공간을 끝없이 쓰지 않게
    public const string FilePrefix = "log_";
    public const string FileExtension = ".txt";

    private const float FlushIntervalSeconds = 2f; // 앱이 강제 종료돼도 이 시간만큼만 잃는다

    private readonly object gate = new object();
    private TextWriter writer;
    private long writtenChars;
    private long maxChars;
    private bool subscribed;
    private float nextFlushTime;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void CreateOnStartup()
    {
        if (!LoggingEnabled) return;

        var host = new GameObject("LogFileWriter");
        DontDestroyOnLoad(host);
        host.AddComponent<LogFileWriter>();
    }

    /// <summary>지금 기록 중인지. 크기 상한에 닿았거나 쓰기에 실패하면 false가 된다.</summary>
    public bool IsWriting
    {
        get { lock (gate) return writer != null; }
    }

    /// <summary>주어진 writer로 기록을 시작한다. 테스트에서 파일 없이 쓰기 위해 공개한다.</summary>
    public void Begin(TextWriter target, long maxCharsPerFile = DefaultMaxCharsPerFile)
    {
        lock (gate)
        {
            writer = target;
            writtenChars = 0;
            maxChars = maxCharsPerFile;
        }
        nextFlushTime = Time.realtimeSinceStartup + FlushIntervalSeconds;

        if (!subscribed)
        {
            // Threaded 이벤트는 다른 스레드의 로그(Sentis, 네이티브 콜백 등)도 받는다. 그래서 쓰기는 모두 lock 안에서 한다.
            Application.logMessageReceivedThreaded += OnLogMessage;
            subscribed = true;
        }
    }

    /// <summary>기록을 끝내고 파일을 닫는다.</summary>
    public void End()
    {
        if (subscribed)
        {
            Application.logMessageReceivedThreaded -= OnLogMessage;
            subscribed = false;
        }
        lock (gate) CloseWriter();
    }

    /// <summary>버퍼에 있는 내용을 파일에 쓴다.</summary>
    public void Flush()
    {
        lock (gate)
        {
            try
            {
                writer?.Flush();
            }
            catch (Exception)
            {
                CloseWriter();
            }
        }
    }

    void Awake()
    {
        try
        {
            string directory = Path.Combine(Application.persistentDataPath, "logs");
            Directory.CreateDirectory(directory);
            PruneOldFiles(directory, KeepFiles - 1); // 이번에 만들 파일까지 KeepFiles개
            string path = Path.Combine(directory, $"{FilePrefix}{DateTime.Now:yyyyMMdd_HHmmss}{FileExtension}");

            var file = new StreamWriter(path, false, new UTF8Encoding(false));
            file.WriteLine($"# started={DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            file.WriteLine($"# device={SystemInfo.deviceModel}, os={SystemInfo.operatingSystem}");
            file.WriteLine($"# app={Application.version}, unity={Application.unityVersion}, debug_build={Debug.isDebugBuild}");
            Begin(file);
            Debug.Log($"[LogFileWriter] 기록 시작: {path}");
        }
        catch (Exception e)
        {
            End();
            Debug.LogWarning($"[LogFileWriter] 로그 파일을 열지 못함: {e.Message}");
        }
    }

    void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextFlushTime) return;
        nextFlushTime = now + FlushIntervalSeconds;
        Flush();
    }

    // 안드로이드는 백그라운드에서 종료 콜백 없이 죽을 수 있어(최근 앱에서 밀어 닫기 등) 멈출 때 저장한다.
    void OnApplicationPause(bool paused)
    {
        if (paused) Flush();
    }

    void OnDestroy()
    {
        End();
    }

    private void OnLogMessage(string message, string stackTrace, LogType type)
    {
        lock (gate)
        {
            if (writer == null) return;

            try
            {
                string text = FormatEntry(DateTime.Now, type, message, stackTrace);
                if (writtenChars + text.Length > maxChars)
                {
                    writer.Write($"# 파일 크기 상한({maxChars}자)에 닿아 기록을 멈춤{Environment.NewLine}");
                    CloseWriter();
                    return;
                }

                writer.Write(text);
                writtenChars += text.Length;

                // 오류 직후 앱이 죽어도 오류 줄은 남도록 바로 쓴다
                if (IsErrorType(type)) writer.Flush();
            }
            catch (Exception)
            {
                CloseWriter();
            }
        }
    }

    // lock 안에서만 부른다
    private void CloseWriter()
    {
        try
        {
            writer?.Dispose();
        }
        catch (Exception)
        {
            // 닫다가 실패해도 더 할 수 있는 일이 없다
        }
        writer = null;
    }

    /// <summary>
    /// 로그 한 건을 파일에 쓸 글자로 만든다. 시간·종류·메시지를 한 줄에 쓴다.
    /// 오류와 예외만 호출 스택을 들여 써서 붙인다. 일반 로그 스택까지 쓰면 파일이 몇 배로 커진다.
    /// </summary>
    public static string FormatEntry(DateTime time, LogType type, string message, string stackTrace)
    {
        var sb = new StringBuilder();
        sb.Append(time.ToString("HH:mm:ss.fff"));
        sb.Append(' ');
        sb.Append(TypeLetter(type));
        sb.Append(' ');
        sb.Append(message);
        sb.Append(Environment.NewLine);

        if (IsErrorType(type) && !string.IsNullOrEmpty(stackTrace))
        {
            foreach (string line in stackTrace.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.Length == 0) continue;
                sb.Append("    ");
                sb.Append(trimmed);
                sb.Append(Environment.NewLine);
            }
        }
        return sb.ToString();
    }

    /// <summary>폴더 안의 로그 파일 중 최근 keep개만 남기고 지운다. 파일 이름에 시간이 들어 있어 이름순이 시간순이다.</summary>
    public static void PruneOldFiles(string directory, int keep)
    {
        if (!Directory.Exists(directory)) return;

        string[] old = Directory.GetFiles(directory, FilePrefix + "*" + FileExtension)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(Math.Max(0, keep))
            .ToArray();

        foreach (string path in old)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception)
            {
                // 지우지 못한 파일은 다음 실행 때 다시 시도한다
            }
        }
    }

    private static bool IsErrorType(LogType type)
    {
        return type == LogType.Error || type == LogType.Exception || type == LogType.Assert;
    }

    private static char TypeLetter(LogType type)
    {
        switch (type)
        {
            case LogType.Warning: return 'W';
            case LogType.Error: return 'E';
            case LogType.Exception: return 'X';
            case LogType.Assert: return 'A';
            default: return 'I';
        }
    }
}
