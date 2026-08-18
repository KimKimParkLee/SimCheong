using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

public static class CoreMLBridge
{
    [DllImport("__Internal")]
    private static extern bool _YoloCoreML_LoadModels(string stockPath, string customPath);

    [DllImport("__Internal")]
    private static extern int _YoloCoreML_RunInference(byte[] pixelData, int width, int height, bool isCustom, float[] resultOut, int resultCapacity);

    private static bool modelsLoaded = false;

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

    // pixelData: RGBA32 원본 바이트, width*height*4 길이
    // 반환: (N,6) 형태를 펼친 float 배열 (없으면 null)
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
}