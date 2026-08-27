using UnityEngine;

/// <summary>
/// 순수 사인파 기반 비프음을, 오디오 파일 없이 코드로 즉석 생성하는 유틸리티.
/// 44100Hz 샘플레이트로 파형을 직접 계산해서 AudioClip을 만든다.
/// HazardBeeper.WarmUp()에서 앱 시작 시 한 번 호출되어, 그 결과가 static으로 공유된다.
/// </summary>
public static class BeepGenerator
{
    private const int SampleRate = 44100;
    /// <summary>
    /// "삐 ... 삐 ... 삐" 패턴이 통째로 미리 구워진 루프 클립을 생성한다.
    /// HazardBeeper가 실제로 재생을 반복 트리거하는 게 아니라, 패턴 하나가 통으로 담긴
    /// 이 클립을 매번 짧게 잘라 쓰는 방식이라, 재생 타이밍이 훨씬 안정적.
    ///
    /// period: 한 삐 소리 시작부터 다음 삐 소리 시작까지 걸리는 시간
    /// beepDuration: 삐 소리 하나 자체의 길이
    /// beepCountInLoop: 이 클립 하나에 삐 소리를 몇 번 넣을지 (루프 길이 = period * beepCountInLoop)
    ///
    /// fadeSamples로 각 삐 소리의 시작/끝에 짧은 페이드(약 8ms)를 넣는데, 이게 없으면
    /// 파형이 0이 아닌 값에서 갑자기 시작/종료되면서 "딱딱" 하는 클릭 노이즈가 들린다.
    /// </summary>
    public static AudioClip GeneratePulseLoop(float frequency, float period, float beepDuration, int beepCountInLoop)
    {
        float loopDuration = period * beepCountInLoop;
        int totalSamples = Mathf.RoundToInt(SampleRate * loopDuration);
        float[] samples = new float[totalSamples];
        int beepSamples = Mathf.RoundToInt(SampleRate * beepDuration);
        int fadeSamples = Mathf.Min(beepSamples / 4, Mathf.RoundToInt(SampleRate * 0.008f));

        for (int b = 0; b < beepCountInLoop; b++)
        {
            int startSample = Mathf.RoundToInt(SampleRate * period * b);
            for (int i = 0; i < beepSamples && startSample + i < totalSamples; i++)
            {
                float value = Mathf.Sin(2 * Mathf.PI * frequency * i / SampleRate);
                if (i < fadeSamples)
                    value *= (float)i / fadeSamples; // 페이드 인
                else if (i > beepSamples - fadeSamples)
                    value *= (float)(beepSamples - i) / fadeSamples; // 페이드 아웃
                samples[startSample + i] = value;
            }
            // 삐 소리 사이 구간은 배열 기본값 0f로 이미 무음 상태
        }

        AudioClip clip = AudioClip.Create("PulseLoop", totalSamples, 1, SampleRate, false);
        clip.SetData(samples, 0);
        return clip;
    }
}