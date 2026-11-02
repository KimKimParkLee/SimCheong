using UnityEngine;

/// <summary>
/// 진동 패턴 브릿지. 안드로이드는 VibrationEffect.createWaveform으로 길이·횟수가 다른 패턴을 내고,
/// iOS는 Unity 기본 기능(Handheld.Vibrate)이 패턴을 지원하지 않아 한 번 진동으로 대신한다.
///
/// 패턴은 C-1 설계서 9장 기준. 세기 조절이 안 되는 기기도 있어서 세기가 아니라
/// 길이와 횟수로 구분되게 만들었다.
/// </summary>
public static class HapticsBridge
{
    // timings 형식: [쉼, 진동, 쉼, 진동, ...] (ms)
    public static readonly long[] Danger = { 0, 120, 80, 120, 80, 120 }; // 짧게 3번 - 위험에 처음 들어갈 때
    public static readonly long[] Near = { 0, 60, 440 };                 // 0.5초마다 톡 - 1.5m 이내 (repeat로 사용)
    public static readonly long[] Notice = { 0, 40, 100, 40 };           // 약하게 2번 - 시작, 안내 시작, 복구
    public static readonly long[] Error = { 0, 400, 150, 400 };          // 길게 2번 - 권한 거부, GPS 실패, 추적 끊김

#if UNITY_ANDROID && !UNITY_EDITOR
    static AndroidJavaObject vibrator;

    static AndroidJavaObject GetVibrator()
    {
        if (vibrator != null) return vibrator;
        using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
        {
            var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
            vibrator = activity.Call<AndroidJavaObject>("getSystemService", "vibrator");
        }
        return vibrator;
    }
#endif

    /// <param name="timings">[쉼, 진동, 쉼, 진동, ...] (ms)</param>
    /// <param name="repeat">true면 CancelVibration을 부를 때까지 처음부터 반복</param>
    public static void Vibrate(long[] timings, bool repeat = false)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        var v = GetVibrator();
        if (v == null || !v.Call<bool>("hasVibrator")) return;
        using (var effectClass = new AndroidJavaClass("android.os.VibrationEffect"))
        using (var effect = effectClass.CallStatic<AndroidJavaObject>("createWaveform", timings, repeat ? 0 : -1))
        {
            v.Call("vibrate", effect);
        }
#elif UNITY_IOS && !UNITY_EDITOR
        Handheld.Vibrate();
#else
        Debug.Log($"[Haptics] (에디터 시뮬레이션) [{string.Join(", ", timings)}]{(repeat ? " 반복" : "")}");
#endif
    }

    public static void CancelVibration()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        GetVibrator()?.Call("cancel");
#endif
    }

    // Unity는 스크립트에서 Handheld.Vibrate 사용을 찾았을 때만 안드로이드 매니페스트에
    // VIBRATE 권한을 넣는다. 안드로이드에서는 위의 VibrationEffect를 쓰지만 권한은 필요하므로,
    // 실제로는 호출되지 않는 이 참조를 남겨둔다.
    static void KeepVibratePermission()
    {
        Handheld.Vibrate();
    }
}
