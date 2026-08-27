using System.Runtime.InteropServices;

/// <summary>
/// iOS 네이티브 TTS(AVSpeechSynthesizer)를 호출하는 최소한의 브릿지.
/// Unity에는 TTS가 내장되어 있지 않아서, Assets/Plugins/iOS의 네이티브 코드
/// (Objective-C++, _TTS_Speak 함수)를 통해 실제 iOS 시스템 음성을 재생한다.
///
/// 공간 음향(3D 위치 기반)까지는 적용하지 않는다 - iOS 시스템 TTS는 항상 기본 스피커로
/// 바로 나가서, Unity의 AudioSource/3D 사운드 파이프라인에 태우기 어렵다. 대신 "그 순간
/// 위험 대상의 라벨을 한 번 읽어주는" 수준으로 범위를 좁혔고, 방향 정보는 함께 울리는
/// HazardBeeper(3D 사운드)가 대신 전달한다.
/// </summary>
public static class TTSBridge
{
#if UNITY_IOS && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void _TTS_Speak(string text);
#endif

    // 에디터에서는 네이티브 코드 자체가 없으므로, 대신 콘솔 로그로 대체해서
    // 에디터에서도 TTS 호출 타이밍/내용을 확인할 수 있게 한다.
    public static void Speak(string text)
    {
#if UNITY_IOS && !UNITY_EDITOR
        _TTS_Speak(text);
#else
        UnityEngine.Debug.Log($"[TTS] (에디터 시뮬레이션) {text}");
#endif
    }

    // AVSpeechSynthesizer는 처음 호출될 때 초기화 지연이 있다. 로딩 화면이 떠 있는
    // 동안 미리 한 번(내용 없는 공백) 호출해둬서, 실제 첫 경고 시점에 그 지연이
    // 겹치지 않게 한다 (HazardBeeper.WarmUp과 같은 목적의 예열 패턴).
    public static void WarmUp()
    {
        Speak(" ");
    }
}