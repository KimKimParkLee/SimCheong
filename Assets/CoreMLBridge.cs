using System;
using System.Collections;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// iOS 네이티브 CoreML 추론(Objective-C++ 브릿지)을 호출하는 C# 래퍼.
///
/// Unity 기본 추론 엔진(Sentis)이 Apple Neural Engine(ANE)에 접근하지 못해
/// CPU로만 돌아가던 문제를, 이 네이티브 브릿지로 우회해서 해결했다 - CoreML+ANE
/// 전환으로 전체 파이프라인 처리 시간이 약 125ms에서 77ms로 단축됨을 실측으로 확인.
///
/// Stock/Custom 두 모델을 각각의 .mlmodelc(사전 컴파일된 CoreML 모델)로 로드해서,
/// 매 추론 호출 시 isCustom 플래그로 어느 모델을 쓸지 지정한다.
/// </summary>
public static class CoreMLBridge
{
#if UNITY_IOS && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern bool _YoloCoreML_LoadModels(string stockPath, string customPath);

    [DllImport("__Internal")]
    private static extern int _YoloCoreML_RunInference(byte[] pixelData, int width, int height, bool isCustom, float[] resultOut, int resultCapacity);
#else
    // CoreML 네이티브 코드는 iOS에만 있다. 다른 플랫폼(안드로이드, 에디터)에서는 같은 입출력 형식의
    // Sentis 추론기(SentisDetector)로 넘긴다. 호출하는 쪽(CameraObjectDetector)은 플랫폼을 몰라도 된다.
    private static bool _YoloCoreML_LoadModels(string stockPath, string customPath) => SentisDetector.LoadModels();

    private static int _YoloCoreML_RunInference(byte[] pixelData, int width, int height, bool isCustom, float[] resultOut, int resultCapacity)
    {
        float[] result = SentisDetector.RunInference(pixelData, isCustom);
        if (result == null) return 0;
        int count = Math.Min(result.Length, resultCapacity);
        Array.Copy(result, resultOut, count);
        return count;
    }
#endif

    private static bool modelsLoaded = false;

    /// <summary>
    /// 모델 입력 한 변(픽셀). 탐지기는 이 크기로 레터박스한다.
    /// 안드로이드·에디터는 Sentis 모델에서 읽고(B-11, 640/416/320 등), iOS CoreML 모델은 640으로 내보냈다.
    /// </summary>
    public static int InputSize
    {
        get
        {
#if UNITY_IOS && !UNITY_EDITOR
            return 640;
#else
            return SentisDetector.InputSize;
#endif
        }
    }

    /// <summary>
    /// 두 모델을 StreamingAssets에서 로드한다. 앱 생애주기 중 한 번만 실행되면 되므로,
    /// 이미 로드됐으면 즉시 반환한다 (OnDeviceDetector.Start()가 매번 호출해도 안전).
    /// </summary>
    public static bool EnsureModelsLoaded()
    {
        if (modelsLoaded) return true;

        string stockPath = Path.Combine(Application.streamingAssetsPath, "Models/yolo26n.mlmodelc");
        string customPath = Path.Combine(Application.streamingAssetsPath, "Models/yolo26n_custom.mlmodelc");
        modelsLoaded = _YoloCoreML_LoadModels(stockPath, customPath);

        if (!modelsLoaded)
        {
            Debug.LogError("[CoreMLBridge] 모델 로드 실패");
        }
        return modelsLoaded;
    }

    /// <summary>
    /// 첫 탐지가 느리지 않게 로딩 중에 모델을 미리 돌린다. Sentis에서 첫 추론이 느려서 필요하다.
    /// iOS는 첫 추론 시간을 재 보지 못해서 동작을 바꾸지 않는다.
    /// </summary>
    public static IEnumerator WarmUp()
    {
#if UNITY_IOS && !UNITY_EDITOR
        yield break;
#else
        return SentisDetector.WarmUp();
#endif
    }

    /// <summary>
    /// 전처리된 이미지(RGBA32 바이트, width*height*4 길이)를 네이티브 쪽에 넘겨 추론을 실행한다.
    /// 결과는 (N, 6) 형태(각 행: x1,y1,x2,y2,conf,classId)를 1차원으로 펼친 배열로 받는다.
    ///
    /// 최대 300개 탐지까지 담을 수 있는 고정 버퍼(300*6)를 미리 준비해두고, 실제
    /// 반환된 개수(count)만큼만 잘라서 새 배열로 복사해 돌려준다 - 네이티브 쪽이
    /// 정확히 몇 개를 반환할지 미리 알 수 없어서, 넉넉한 버퍼 + 사후 트리밍 방식을 쓴다.
    /// </summary>
    public static float[] RunInference(byte[] pixelData, int width, int height, bool isCustom)
    {
        if (!EnsureModelsLoaded()) return null;

        float[] buffer = new float[300 * 6];
        int count = _YoloCoreML_RunInference(pixelData, width, height, isCustom, buffer, buffer.Length);
        if (count <= 0) return null;

        float[] result = new float[count];
        Array.Copy(buffer, result, count);
        return result;
    }

    /// <summary>
    /// RunInference와 같은 추론인데, RunInference는 실패와 "모델 없음"을 모두 null로 돌려줘서 구분할 수 없다.
    /// 탐지 계약(IObjectDetector)은 셋을 구분해야 해서 이쪽을 쓴다. 성공이면 output은 null이 아니다.
    /// </summary>
    public static ModelRunStatus Run(byte[] pixelData, int width, int height, bool isCustom, out float[] output) =>
        Run(pixelData, width, height, isCustom ? ModelSlot.Custom : ModelSlot.Stock, out output);

    public static ModelRunStatus Run(byte[] pixelData, int width, int height, ModelSlot slot, out float[] output)
    {
        output = null;
        if (!EnsureModelsLoaded()) return ModelRunStatus.Failed;

#if UNITY_IOS && !UNITY_EDITOR
        if (!IsOnIosNativeBridge(slot)) return ModelRunStatus.NotConfigured;
        // 네이티브 쪽은 실패해도 0을 돌려준다. 모델 출력 개수를 모르니 0개를 빈 성공으로 치지 않고 실패로 본다.
        output = RunInference(pixelData, width, height, slot == ModelSlot.Custom);
        return output != null ? ModelRunStatus.Succeeded : ModelRunStatus.Failed;
#else
        if (slot != ModelSlot.Stock && !SentisDetector.IsLoaded(slot)) return ModelRunStatus.NotConfigured;
        output = SentisDetector.RunInference(pixelData, slot);
        return output != null ? ModelRunStatus.Succeeded : ModelRunStatus.Failed;
#endif
    }

    /// <summary>
    /// iOS 네이티브 브리지(YoloCoreMLBridge.mm)가 돌릴 수 있는 모델인지. 브리지는 stock·custom 두 모델만 받는다.
    /// 횡단보도(A-20)는 CoreML 모델을 아직 만들지 않아서 iOS에서는 NotConfigured로 둔다.
    /// </summary>
    public static bool IsOnIosNativeBridge(ModelSlot slot) => slot == ModelSlot.Stock || slot == ModelSlot.Custom;

    /// <summary>이 모델을 돌릴 수 있는지. 없으면 Run이 NotConfigured를 돌려준다. 탐지기는 없는 모델을 돌리느라 한 프레임을 기다리지 않게 먼저 본다.</summary>
    public static bool IsConfigured(ModelSlot slot)
    {
#if UNITY_IOS && !UNITY_EDITOR
        return IsOnIosNativeBridge(slot);
#else
        return slot == ModelSlot.Stock || SentisDetector.IsLoaded(slot);
#endif
    }

    /// <summary>
    /// Run과 같은 추론을 메인 스레드를 막지 않고 한다(B-11). 코루틴으로 돌리고, 끝나면 result에 상태와 결과가 있다.
    /// iOS는 네이티브 CoreML이 동기라서 바로 돌리고 끝낸다. iOS는 아직 재 보지 않아 동작을 바꾸지 않는다.
    /// </summary>
    public static IEnumerator RunAsync(byte[] pixelData, int width, int height, bool isCustom, SentisDetector.AsyncResult result) =>
        RunAsync(pixelData, width, height, isCustom ? ModelSlot.Custom : ModelSlot.Stock, result);

    public static IEnumerator RunAsync(byte[] pixelData, int width, int height, ModelSlot slot, SentisDetector.AsyncResult result)
    {
#if UNITY_IOS && !UNITY_EDITOR
        result.Status = Run(pixelData, width, height, slot, out result.Output);
        yield break;
#else
        if (!EnsureModelsLoaded())
        {
            result.Status = ModelRunStatus.Failed;
            result.Output = null;
            return Empty();
        }
        return SentisDetector.RunAsync(pixelData, slot, result);
#endif
    }

    private static IEnumerator Empty()
    {
        yield break;
    }
}