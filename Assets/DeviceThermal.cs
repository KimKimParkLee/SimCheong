using System;
using System.Globalization;
using UnityEngine;

/// <summary>
/// A-18: 폰 온도를 10초마다 로그로 남긴다(찬빈 11/13 (1) 걷기: 탐지 시간이 8~9분째 73 → 205ms로 늘었다 돌아왔는데 온도 기록이 없어 발열인지 확정 못 함).
///
/// 안드로이드에서 세 가지를 읽는다.
///   - 배터리 온도(°C): ACTION_BATTERY_CHANGED의 temperature(0.1°C 단위). 모든 기기에서 된다.
///   - 발열 단계: PowerManager.getCurrentThermalStatus (API 29+). 0 없음, 1 약함, 2 보통, 3 심함, 4 위험, 5 비상, 6 종료.
///     기기가 성능을 줄이기 시작하는 시점을 보여 줘서 배터리 온도보다 직접적이다.
///   - 발열 여유: PowerManager.getThermalHeadroom(10초 뒤) (API 30+). 1.0이면 심한 발열 단계에 닿는다. 기기가 지원 안 하면 NaN.
/// iOS·에디터는 읽지 않는다(값 없음으로 남긴다).
///
/// 지표 CSV(MetricsLogger, B)는 열을 바꾸면 분석 스크립트가 깨질 수 있어 건드리지 않았다. 대신 로그에 앱 시간(t=, Time.realtimeSinceStartup)을
/// 같이 남겨서 CSV의 time_s와 바로 맞춰 볼 수 있다. 로그 파일(LogFileWriter)에도 그대로 들어간다.
/// 예: [A 온도] t=532.1s 배터리 38.4°C 발열 단계 1(약함) 여유 0.62
/// </summary>
public class DeviceThermal : MonoBehaviour
{
    private const float LogIntervalSeconds = 10f;

    private static DeviceThermal instance;

    /// <summary>마지막으로 읽은 값. 아직 안 읽었거나 지원하지 않으면 각 값이 비어 있다.</summary>
    public static ThermalReading Latest { get; private set; } = ThermalReading.Empty;

    private float nextReadTime;
    private bool failed; // 준비(안드로이드 객체 얻기)부터 실패하면 아무것도 읽지 않는다
    // 값마다 따로 끈다(#166 찬빈 리뷰). 발열 여유만 예외가 나는 기기에서도 배터리 온도·발열 단계는 계속 남긴다.
    private bool batteryOff;
    private bool statusOff;
    private bool headroomOff;

#if UNITY_ANDROID && !UNITY_EDITOR
    private AndroidJavaObject activity;
    private AndroidJavaObject powerManager;
    private AndroidJavaObject batteryFilter;
    private int sdkInt;
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateOnStartup()
    {
        if (instance != null) return;
        var host = new GameObject("DeviceThermal");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<DeviceThermal>();
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
#if UNITY_ANDROID && !UNITY_EDITOR
        powerManager?.Dispose();
        batteryFilter?.Dispose();
        activity?.Dispose();
#endif
    }

    void Update()
    {
        if (failed) return;
        float now = Time.realtimeSinceStartup;
        if (now < nextReadTime) return;
        nextReadTime = now + LogIntervalSeconds;

        try
        {
            Latest = Read();
            Debug.Log(FormatLog(now, Latest));
        }
        catch (Exception e)
        {
            // 값마다 따로 잡으니 여기 오는 건 준비(안드로이드 객체 얻기)가 실패한 경우다. 앱은 계속 돌아야 하니 한 번만 알리고 그만 읽는다.
            failed = true;
            Debug.LogWarning($"[A 온도] 준비 실패, 더 읽지 않음: {e.Message}");
        }
    }

    private ThermalReading Read()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (activity == null)
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                sdkInt = version.GetStatic<int>("SDK_INT");
            batteryFilter = new AndroidJavaObject("android.content.IntentFilter", "android.intent.action.BATTERY_CHANGED");
            powerManager = activity.Call<AndroidJavaObject>("getSystemService", "power");
        }

        float? batteryC = ReadOnce<float>(ref batteryOff, ReadBatteryCelsius, "배터리 온도");
        int? status = ReadOnce<int>(ref statusOff, () => powerManager != null && sdkInt >= 29
            ? powerManager.Call<int>("getCurrentThermalStatus")
            : (int?)null, "발열 단계");
        float? headroom = ReadOnce<float>(ref headroomOff, () =>
        {
            if (powerManager == null || sdkInt < 30) return null;
            float value = powerManager.Call<float>("getThermalHeadroom", 10);
            return float.IsNaN(value) ? (float?)null : value; // 너무 자주 부르면 NaN이다. 10초 간격이라 거의 없다
        }, "발열 여유");
        return new ThermalReading(batteryC, status, headroom);
#else
        return ThermalReading.Empty;
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    // 리시버 없이(null) 등록하면 마지막(고정) 배터리 정보를 바로 돌려주고 등록은 남지 않는다.
    // AndroidJavaObject.Call은 null 인자의 자바 타입을 몰라 메서드를 못 찾으므로 시그니처를 직접 준다.
    private float? ReadBatteryCelsius()
    {
        IntPtr contextClass = AndroidJNI.GetObjectClass(activity.GetRawObject());
        try
        {
            IntPtr method = AndroidJNI.GetMethodID(contextClass, "registerReceiver",
                "(Landroid/content/BroadcastReceiver;Landroid/content/IntentFilter;)Landroid/content/Intent;");
            var args = new jvalue[2];
            args[0].l = IntPtr.Zero;
            args[1].l = batteryFilter.GetRawObject();
            IntPtr intentRef = AndroidJNI.CallObjectMethod(activity.GetRawObject(), method, args);
            IntPtr javaError = AndroidJNI.ExceptionOccurred();
            if (javaError != IntPtr.Zero)
            {
                AndroidJNI.ExceptionClear();
                AndroidJNI.DeleteLocalRef(javaError);
                throw new InvalidOperationException("registerReceiver(BATTERY_CHANGED) 실패");
            }
            if (intentRef == IntPtr.Zero) return null;

            using (var intent = new AndroidJavaObject(intentRef))
            {
                AndroidJNI.DeleteLocalRef(intentRef);
                int tenths = intent.Call<int>("getIntExtra", "temperature", int.MinValue);
                return tenths == int.MinValue ? (float?)null : tenths / 10f;
            }
        }
        finally
        {
            AndroidJNI.DeleteLocalRef(contextClass);
        }
    }
#endif

    /// <summary>
    /// 값 하나를 읽는다. 예외가 나면 그 값만 끄고(disabled = true) 경고를 한 번 남긴 뒤 null을 돌려준다.
    /// 꺼진 값은 다시 읽지 않는다. 다른 값은 계속 읽는다(#166 찬빈 리뷰).
    /// </summary>
    public static T? ReadOnce<T>(ref bool disabled, Func<T?> read, string name) where T : struct
    {
        if (disabled) return null;
        try
        {
            return read();
        }
        catch (Exception e)
        {
            disabled = true;
            Debug.LogWarning($"[A 온도] {name} 읽기 실패, 이 값은 더 읽지 않음: {e.Message}");
            return null;
        }
    }

    /// <summary>로그 한 줄. 값이 없으면 "없음"으로 쓴다.</summary>
    public static string FormatLog(float appTimeSeconds, ThermalReading reading)
    {
        var c = CultureInfo.InvariantCulture;
        string battery = reading.BatteryCelsius.HasValue ? reading.BatteryCelsius.Value.ToString("F1", c) + "°C" : "없음";
        string status = reading.ThermalStatus.HasValue ? $"{reading.ThermalStatus.Value}({StatusName(reading.ThermalStatus.Value)})" : "없음";
        string headroom = reading.Headroom.HasValue ? reading.Headroom.Value.ToString("F2", c) : "없음";
        return $"[A 온도] t={appTimeSeconds.ToString("F1", c)}s 배터리 {battery} 발열 단계 {status} 여유 {headroom}";
    }

    /// <summary>PowerManager.THERMAL_STATUS_* 이름.</summary>
    public static string StatusName(int status)
    {
        switch (status)
        {
            case 0: return "없음";
            case 1: return "약함";
            case 2: return "보통";
            case 3: return "심함";
            case 4: return "위험";
            case 5: return "비상";
            case 6: return "종료";
            default: return "알 수 없음";
        }
    }
}

/// <summary>한 번 읽은 온도 값. 지원하지 않는 값은 null이다.</summary>
public readonly struct ThermalReading
{
    public static readonly ThermalReading Empty = new ThermalReading(null, null, null);

    public readonly float? BatteryCelsius;
    public readonly int? ThermalStatus;
    public readonly float? Headroom;

    public ThermalReading(float? batteryCelsius, int? thermalStatus, float? headroom)
    {
        BatteryCelsius = batteryCelsius;
        ThermalStatus = thermalStatus;
        Headroom = headroom;
    }
}
