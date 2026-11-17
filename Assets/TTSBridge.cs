using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
/// 안내 한 건이 끝나면(다 읽었거나 끊겼거나) OnSpeechFinished가 메인 스레드에서 불린다.
///
/// 공간 음향(3D 위치 기반)까지는 적용하지 않는다 - 시스템 TTS는 항상 기본 스피커로
/// 바로 나가서, Unity의 AudioSource/3D 사운드 파이프라인에 태우기 어렵다. 방향 정보는
/// 함께 울리는 HazardBeeper(3D 사운드)와 문구("왼쪽 앞 3미터")가 대신 전달한다.
/// </summary>
public static class TTSBridge
{
    public enum Priority { Info, Warning, Urgent }

    /// <summary>
    /// 안내 한 건이 끝났을 때 불린다. 인자는 그 안내 문구. 끝까지 읽었을 때뿐 아니라
    /// Urgent 안내나 Stop()에 끊겼을 때도 불린다. 항상 메인 스레드에서 불린다.
    /// </summary>
    public static event Action<string> OnSpeechFinished;

    // 네이티브 콜백은 메인 스레드가 아닌 곳에서 오기 때문에, 큐에 넣어두고 Pump가 메인 스레드에서 꺼낸다
    static readonly ConcurrentQueue<string> finishedQueue = new ConcurrentQueue<string>();
    static Pump pump;

#if UNITY_IOS && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void _TTS_SpeakWithMode(string text, bool interrupt);

    [DllImport("__Internal")]
    private static extern void _TTS_Stop();

    [DllImport("__Internal")]
    private static extern bool _TTS_IsSpeaking();

    delegate void FinishedCallback(string text);

    [DllImport("__Internal")]
    private static extern void _TTS_SetFinishedCallback(FinishedCallback callback);

    static bool callbackRegistered;

    [AOT.MonoPInvokeCallback(typeof(FinishedCallback))]
    static void OnNativeFinished(string text)
    {
        finishedQueue.Enqueue(text);
    }
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
    const int QueueFlush = 0; // TextToSpeech.QUEUE_FLUSH
    const int QueueAdd = 1;   // TextToSpeech.QUEUE_ADD
    static AndroidJavaObject tts;
    static bool ttsReady;
    static int utteranceCounter;
    // 끝남 콜백은 utteranceId만 알려주므로, 어떤 문구였는지 따로 기억해둔다
    static readonly ConcurrentDictionary<string, string> textByUtteranceId = new ConcurrentDictionary<string, string>();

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

            // UtteranceProgressListener는 인터페이스가 아니라 추상 클래스라 AndroidJavaProxy로 만들 수 없다.
            // 그래서 인터페이스인 OnUtteranceCompletedListener를 쓴다 (안드로이드가 내부에서 같은 리스너로 바꿔
            // 연결해주고, 끝까지 읽었을 때·오류·끊겼을 때 모두 불러준다).
            tts.Call<int>("setOnUtteranceCompletedListener", new CompletedListener());

            ttsReady = true;
            if (pendingText != null)
            {
                string text = pendingText;
                pendingText = null;
                Speak(text, pendingPriority);
            }
        }
    }

    class CompletedListener : AndroidJavaProxy
    {
        public CompletedListener() : base("android.speech.tts.TextToSpeech$OnUtteranceCompletedListener") { }

        void onUtteranceCompleted(string utteranceId)
        {
            if (textByUtteranceId.TryRemove(utteranceId, out string text))
                finishedQueue.Enqueue(text);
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

#if UNITY_EDITOR || !(UNITY_IOS || UNITY_ANDROID)
    // 에디터에는 실제 음성이 없어서, 문구 길이로 읽는 시간을 어림잡아 IsSpeaking과 OnSpeechFinished를 흉내 낸다.
    // 그래야 C-3 같은 작업에서 끼어들기·대기열 규칙을 에디터에서 확인할 수 있다.
    const float SimSecondsPerChar = 0.12f;
    static readonly Queue<string> simQueue = new Queue<string>();
    static float simCurrentEndTime;
    static string simCurrent;
#endif

    /// <summary>기존 호출부 호환용: 위험 경고처럼 바로 끊고 말한다.</summary>
    public static void Speak(string text)
    {
        Speak(text, Priority.Urgent);
    }

    public static void Speak(string text, Priority priority)
    {
        EnsurePump();
        bool interrupt = priority == Priority.Urgent;
#if !UNITY_EDITOR && (UNITY_IOS || UNITY_ANDROID)
        // 걷기 로그로 안내 음성 개수를 세려고 폰에서도 말할 때마다 한 줄 남긴다(찬빈 11/17 (3), 규민 부탁).
        // 형식: [TTS] (Urgent) 문구. 에디터는 아래 "에디터 시뮬레이션" 줄이 같은 역할을 한다.
        Debug.Log($"[TTS] ({priority}) {text}");
#endif
#if UNITY_IOS && !UNITY_EDITOR
        if (!callbackRegistered)
        {
            _TTS_SetFinishedCallback(OnNativeFinished);
            callbackRegistered = true;
        }
        _TTS_SpeakWithMode(text, interrupt);
#elif UNITY_ANDROID && !UNITY_EDITOR
        EnsureAndroidTts();
        if (!ttsReady)
        {
            // 준비 전에 덮어써지는 안내는 말해지지 않으므로 끝난 것으로 알린다
            if (pendingText != null) finishedQueue.Enqueue(pendingText);
            pendingText = text;
            pendingPriority = priority;
            return;
        }
        using (var bundle = new AndroidJavaObject("android.os.Bundle"))
        {
            string utteranceId = $"simcheong-{++utteranceCounter}";
            textByUtteranceId[utteranceId] = text;
            tts.Call<int>("speak", text, interrupt ? QueueFlush : QueueAdd, bundle, utteranceId);
        }
#else
        // 에디터에서는 네이티브 코드 자체가 없으므로, 콘솔 로그로 호출 타이밍/내용을 확인한다.
        Debug.Log($"[TTS] (에디터 시뮬레이션, {priority}) {text}");
        if (interrupt) SimStopAll();
        simQueue.Enqueue(text);
#endif
    }

    public static void Stop()
    {
#if UNITY_IOS && !UNITY_EDITOR
        _TTS_Stop();
#elif UNITY_ANDROID && !UNITY_EDITOR
        if (pendingText != null)
        {
            finishedQueue.Enqueue(pendingText);
            pendingText = null;
        }
        if (tts != null) tts.Call<int>("stop");
#else
        SimStopAll();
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
            return simCurrent != null || simQueue.Count > 0;
#endif
        }
    }

    // 시스템 TTS는 처음 호출될 때 초기화 지연이 있다. 로딩 화면이 떠 있는 동안 미리
    // 엔진을 깨워둬서, 실제 첫 경고 시점에 그 지연이 겹치지 않게 한다
    // (HazardBeeper.WarmUp과 같은 목적의 예열 패턴).
    public static void WarmUp()
    {
        EnsurePump();
#if UNITY_ANDROID && !UNITY_EDITOR
        EnsureAndroidTts();
#elif UNITY_IOS && !UNITY_EDITOR
        Speak(" ", Priority.Info);
#endif
    }

#if UNITY_EDITOR || !(UNITY_IOS || UNITY_ANDROID)
    static void SimStopAll()
    {
        if (simCurrent != null) finishedQueue.Enqueue(simCurrent);
        simCurrent = null;
        while (simQueue.Count > 0) finishedQueue.Enqueue(simQueue.Dequeue());
    }

    static void SimTick()
    {
        if (simCurrent != null && Time.unscaledTime >= simCurrentEndTime)
        {
            finishedQueue.Enqueue(simCurrent);
            simCurrent = null;
        }
        if (simCurrent == null && simQueue.Count > 0)
        {
            simCurrent = simQueue.Dequeue();
            simCurrentEndTime = Time.unscaledTime + simCurrent.Length * SimSecondsPerChar;
        }
    }
#endif

    // 메인 스레드에서만 불러야 한다 (Speak/WarmUp은 게임 코드에서 불리므로 항상 메인 스레드)
    static void EnsurePump()
    {
        if (pump != null || !Application.isPlaying) return;
        // HideAndDontSave는 에디터에서 플레이를 멈춰도 남아버려서, 계층 창에서만 숨긴다
        var go = new GameObject("TTSBridge") { hideFlags = HideFlags.HideInHierarchy };
        UnityEngine.Object.DontDestroyOnLoad(go);
        pump = go.AddComponent<Pump>();
    }

    class Pump : MonoBehaviour
    {
        void Update()
        {
#if UNITY_EDITOR || !(UNITY_IOS || UNITY_ANDROID)
            SimTick();
#endif
            while (finishedQueue.TryDequeue(out string text))
                OnSpeechFinished?.Invoke(text);
        }
    }
}
