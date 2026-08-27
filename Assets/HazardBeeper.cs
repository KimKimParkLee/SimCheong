using UnityEngine;

/// <summary>
/// 경고 대상 오브젝트(원기둥) 하나에 붙어서, 그 물체와의 거리/긴박도에 따라
/// 비프음을 재생하는 컴포넌트. HazardWarningManager가 매 프레임 UpdateBeeping을
/// 호출해서 상태를 알려준다.
///
/// 두 가지 사운드 성격:
///   - 긴박(inHallway=true): 자동차 후진 비프음 철학 - 가까울수록 간격이 촘촘해짐
///   - 낮은 톤(inHallway=false): 거리와 무관한 느긋한 고정 간격, 존재감만 전달
///
/// 클립(sharedHighPitchBeep/sharedLowPitchBeep)은 static으로 앱 전체에서 공유한다 -
/// 원기둥이 스폰될 때마다 오디오 클립을 새로 생성하면(44100 샘플 계산) 그 순간 프레임이
/// 버벅이는 문제가 있었고, 한 번만 만들어서 공유하는 것으로 해결했다.
/// </summary>
[RequireComponent(typeof(AudioSource))]
public class HazardBeeper : MonoBehaviour
{
    private static AudioClip sharedHighPitchBeep;
    private static AudioClip sharedLowPitchBeep;
    private static bool isWarmedUp = false;

    private AudioSource audioSource;
    private float nextBeepTime = 0f;

    /// <summary>
    /// 클립 생성과 오디오 세션 예열을 미리 끝내둔다. 로딩 화면이 떠 있는 동안
    /// (AppModeController에서) 호출해서, 실제 경고가 처음 발생하는 시점에 무거운
    /// 초기화가 겹치지 않게 한다.
    ///
    /// 예열용으로 아주 작은 볼륨(0.01f)의 실제 재생까지 한 번 실행하는 이유: iOS는
    /// 클립만 만들어두는 것으로는 부족하고, 실제로 재생을 한 번 시도해야 오디오
    /// 하드웨어 세션이 완전히 활성화된다 (안 그러면 처음 몇 초간 소리가 안 나거나
    /// 늦게 들리는 현상이 있었음).
    /// </summary>
    public static void WarmUp()
    {
        if (isWarmedUp) return;

        sharedHighPitchBeep = BeepGenerator.GeneratePulseLoop(700f, 1f, 0.08f, 1);
        sharedLowPitchBeep = BeepGenerator.GeneratePulseLoop(300f, 1f, 0.12f, 1);
        isWarmedUp = true;

        GameObject warmupObj = new GameObject("AudioWarmup");
        AudioSource warmupSource = warmupObj.AddComponent<AudioSource>();
        warmupSource.spatialBlend = 0f;
        warmupSource.volume = 0.01f;
        warmupSource.PlayOneShot(sharedLowPitchBeep);
        Object.Destroy(warmupObj, 2f);
    }

    void Awake()
    {
        audioSource = GetComponent<AudioSource>();
        audioSource.spatialBlend = 1f; // 완전 3D - 물체의 실제 3D 위치에서 나는 소리로 들림
        audioSource.playOnAwake = false;
        audioSource.loop = false;
        audioSource.rolloffMode = AudioRolloffMode.Linear;
        audioSource.minDistance = 1f;
        audioSource.maxDistance = 20f;

        if (!isWarmedUp) WarmUp(); // 혹시 로딩 화면에서 예열이 안 됐으면, 여기서라도 (안전망)
    }

    /// <summary>
    /// 매 프레임 호출됨. 다음 삐 소리 재생 시각(nextBeepTime)이 아직 안 됐으면 아무것도
    /// 안 한다 - 이렇게 해야 재생 중간에 거리 값이 바뀌어도 간격이 흔들리지 않는다.
    /// (매 프레임 새로 interval을 계산하면, 리듬이 불규칙하게 들리는 문제가 있었음)
    /// </summary>
    public void UpdateBeeping(float distance, bool inHallway)
    {
        if (Time.time < nextBeepTime) return;

        // 긴박 상태: 후진 비프음처럼, 가까울수록(0.5m) 빠르게(0.08초), 멀수록(8m) 느리게(0.6초)
        float interval = inHallway
            ? Mathf.Clamp(Mathf.Lerp(0.08f, 0.6f, Mathf.InverseLerp(0.5f, 8f, distance)), 0.08f, 0.6f)
            : 1.2f; // 낮은 톤: 거리 무관, 항상 느긋한 고정 간격

        AudioClip clip = inHallway ? sharedHighPitchBeep : sharedLowPitchBeep;
        if (clip != null) audioSource.PlayOneShot(clip);

        nextBeepTime = Time.time + interval;
    }

    public void StopBeeping()
    {
        nextBeepTime = 0f; // 다음에 다시 시작할 때, 대기 없이 바로 삐 소리가 나도록 리셋
    }
}