using System;
using UnityEngine;

/// <summary>
/// 사용자가 터치로 바꾸는 모드 상태 (C-39). 바꾸는 동작은 DevModeToggle이 화면 모서리 터치로 받는다.
///   - 시각장애인 모드: 3D 모형을 끄고 바닥 원·라벨·소리·진동만 쓴다. 폰에서는 기본으로 켜져 있다
///     (실제 사용자는 화면을 못 보므로 모형이 필요 없고, 그리기도 가벼워진다). 끄면 일반 모드(3D 모형 보임).
///   - 짧은 음성: 위험 음성을 "정면 5미터 자동차" 대신 "정면 자동차"로 짧게 말한다. 거리는 비프 빠르기로 알 수 있다.
///     1.5m 안은 그대로 "바로 앞 자동차"다.
/// 마지막 상태는 PlayerPrefs에 저장해서 앱을 다시 켜도 유지된다. 에디터는 화면 확인을 위해 일반 모드로 시작한다.
/// </summary>
public static class UserModes
{
    private const string BlindModeKey = "SimCheong.BlindMode";
    private const string ShortVoiceKey = "SimCheong.ShortVoice";

    private static bool loaded;
    private static bool blindMode;
    private static bool shortVoice;

    /// <summary>모드가 바뀌면 불린다.</summary>
    public static event Action Changed;

    /// <summary>시각장애인 모드면 true (3D 모형 끔).</summary>
    public static bool BlindMode { get { Load(); return blindMode; } }

    /// <summary>짧은 음성이면 true (위험 음성에서 거리를 뺀다).</summary>
    public static bool ShortVoice { get { Load(); return shortVoice; } }

    public static void SetBlindMode(bool on)
    {
        Load();
        blindMode = on;
        PlayerPrefs.SetInt(BlindModeKey, on ? 1 : 0);
        PlayerPrefs.Save();
        Changed?.Invoke();
    }

    public static void SetShortVoice(bool on)
    {
        Load();
        shortVoice = on;
        PlayerPrefs.SetInt(ShortVoiceKey, on ? 1 : 0);
        PlayerPrefs.Save();
        Changed?.Invoke();
    }

    private static void Load()
    {
        if (loaded) return;
        loaded = true;
        blindMode = PlayerPrefs.GetInt(BlindModeKey, Application.isEditor ? 0 : 1) == 1;
        shortVoice = PlayerPrefs.GetInt(ShortVoiceKey, 0) == 1;
    }
}
