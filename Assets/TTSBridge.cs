using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// 플랫폼 시스템 TTS를 호출하는 브릿지. iOS는 AVSpeechSynthesizer(Assets/Plugins/iOS/TTSBridge.mm),
/// 안드로이드는 android.speech.tts.TextToSpeech를 쓴다. 에디터에서는 콘솔 로그로 대신한다.
///
/// 우선순위 규칙 (C-1 설계서 5장):
///   - Urgent: 지금 말하고 있는 안내를 끊고 바로 말한다 (위험 경고)
///   - 그 외: 앞의 안내가 끝난 뒤에 이어서 말한다 (로딩·상태 안내)
///
/// 공간 음향(3D 위치 기반)까지는 적용하지 않는다 - 시스템 TTS는 항상 기본 스피커로
/// 바로 나가서, Unity의 AudioSource/3D 사운드 파이프라인에 태우기 어렵다. 방향 정보는
/// 함께 울리는 HazardBeeper(3D 사운드)와 문구("왼쪽 앞 3미터")가 대신 전달한다.
/// </summary>
public static class TTSBridge
{
    public enum Priority { Info, Warning, Urgent }

#if UNITY_IOS && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void _TTS_SpeakWithMode(string text, bool interrupt);

    [DllImport("__Internal")]
    private static extern void _TTS_Stop();

    [DllImport("__Internal")]
    private static extern bool _TTS_IsSpeaking();
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
    const int QueueFlush = 0; // TextToSpeech.QUEUE_FLUSH
    const int QueueAdd = 1;   // TextToSpeech.QUEUE_ADD
    static AndroidJavaObject tts;
    static bool ttsReady;
    static int utteranceCounter;

    // TextToSpeech 생성자는 엔진 준비가 끝나면 onInit을 비동기로 불러준다.
    // 준비 전에 들어온 Speak는 버리지 않고, 준비되는 즉시 마지막 한 건만 말한다.
    static string pendingText;
    static Priority pendingPriority;

    class InitListener : AndroidJavaProxy
    {
        public InitListener() : base("android.speech.tts.TextToSpeech$OnInitListener") { }

        void onInit(int status)
        {
            if (status != 0) // TextToSpeech.SUCCESS
            {
                Debug.LogError($"[TTS] 안드로이드 TTS 초기화 실패 (status={status})");
                return;
            }
            using (var locale = new AndroidJavaObject("java.util.Locale", "ko", "KR"))
            {
                int result = tts.Call<int>("setLanguage", locale);
                // LANG_MISSING_DATA(-1) / LANG_NOT_SUPPORTED(-2): 한국어 음성 데이터가 기기에 없음
                if (result < 0) Debug.LogWarning($"[TTS] 한국어 음성이 기기에 없음 (code={result}) - 기본 음성으로 읽음");
            }
            // 속도(setSpeechRate)는 일부러 지정하지 않는다 - 시스템 설정의 말하기 속도를 그대로 따른다.
            // 시각장애인 사용자는 빠른 속도로 바꿔 쓰는 경우가 많아서 (C-1 설계서 10장).
            ttsReady = true;
            if (pendingText != null)
            {
                string text = pendingText;
                pendingText = null;
                Speak(text, pendingPriority);
            }
        }
    }

    static void EnsureAndroidTts()
    {
        if (tts != null) return;
        using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
        {
            var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
            tts = new AndroidJavaObject("android.speech.tts.TextToSpeech", activity, new InitListener());
        }
    }
#endif

    /// <summary>기존 호출부 호환용: 위험 경고처럼 바로 끊고 말한다.</summary>
    public static void Speak(string text)
    {
        Speak(text, Priority.Urgent);
    }

    public static void Speak(string text, Priority priority)
    {
        bool interrupt = priority == Priority.Urgent;
#if UNITY_IOS && !UNITY_EDITOR
        _TTS_SpeakWithMode(text, interrupt);
#elif UNITY_ANDROID && !UNITY_EDITOR
        EnsureAndroidTts();
        if (!ttsReady)
        {
            pendingText = text;
            pendingPriority = priority;
            return;
        }
        using (var bundle = new AndroidJavaObject("android.os.Bundle"))
        {
            string utteranceId = $"simcheong-{++utteranceCounter}";
            tts.Call<int>("speak", text, interrupt ? QueueFlush : QueueAdd, bundle, utteranceId);
        }
#else
        // 에디터에서는 네이티브 코드 자체가 없으므로, 콘솔 로그로 호출 타이밍/내용을 확인한다.
        Debug.Log($"[TTS] (에디터 시뮬레이션, {priority}) {text}");
#endif
    }

    public static void Stop()
    {
#if UNITY_IOS && !UNITY_EDITOR
        _TTS_Stop();
#elif UNITY_ANDROID && !UNITY_EDITOR
        pendingText = null;
        if (tts != null) tts.Call<int>("stop");
#endif
    }

    public static bool IsSpeaking
    {
        get
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _TTS_IsSpeaking();
#elif UNITY_ANDROID && !UNITY_EDITOR
            return pendingText != null || (tts != null && tts.Call<bool>("isSpeaking"));
#else
            return false;
#endif
        }
    }

    // 시스템 TTS는 처음 호출될 때 초기화 지연이 있다. 로딩 화면이 떠 있는 동안 미리
    // 엔진을 깨워둬서, 실제 첫 경고 시점에 그 지연이 겹치지 않게 한다
    // (HazardBeeper.WarmUp과 같은 목적의 예열 패턴).
    public static void WarmUp()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        EnsureAndroidTts();
#else
        Speak(" ", Priority.Info);
#endif
    }
}
