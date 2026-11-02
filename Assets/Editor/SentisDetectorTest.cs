using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// SentisDetector가 에디터에서 제대로 탐지하는지 확인하는 테스트 메뉴.
/// Ultralytics 샘플 사진(bus.jpg)을 실제 파이프라인과 같은 방식(LetterboxUtil)으로 640 입력으로 만들고,
/// 버스 1대와 사람 여러 명이 나오는지 본다. Python(onnxruntime)에서는 bus 0.93, person 0.92/0.90/0.86이 나왔다.
/// </summary>
public static class SentisDetectorTest
{
    const string ImagePath = "Assets/Editor/TestData/bus.jpg";

    [MenuItem("Tools/SimCheong/Test Sentis Inference (bus.jpg)")]
    public static void Run()
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        tex.LoadImage(File.ReadAllBytes(ImagePath));

        byte[] bytes = LetterboxUtil.ToLetterboxedBytes(tex, 640, out float scale, out int padX, out int padY);
        // Texture2D는 아래 줄부터 저장되므로, 모델이 기대하는 "첫 줄 = 맨 윗줄"로 뒤집는다
        FlipRows(bytes, 640);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        float[] result = SentisDetector.RunInference(bytes, isCustom: false);
        sw.Stop();

        if (result == null)
        {
            Debug.LogError("[SentisDetectorTest] 실패: 모델을 불러오지 못함");
            return;
        }

        int buses = 0, persons = 0;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i + 5 < result.Length; i += 6)
        {
            float conf = result[i + 4];
            if (conf < 0.5f) continue;
            int cls = Mathf.RoundToInt(result[i + 5]);
            if (cls == 5) buses++;
            if (cls == 0) persons++;
            sb.AppendLine($"  class={cls} conf={conf:F2} box=({result[i]:F0},{result[i + 1]:F0},{result[i + 2]:F0},{result[i + 3]:F0})");
        }

        bool pass = buses >= 1 && persons >= 3;
        string msg = $"[SentisDetectorTest] {(pass ? "PASS" : "FAIL")}: 버스 {buses}, 사람 {persons}, 추론 {sw.ElapsedMilliseconds}ms (첫 실행은 모델 로딩 포함)\n{sb}";
        if (pass) Debug.Log(msg); else Debug.LogError(msg);
        Object.DestroyImmediate(tex);
    }

    static void FlipRows(byte[] rgba, int size)
    {
        int stride = size * 4;
        var tmp = new byte[stride];
        for (int top = 0, bottom = size - 1; top < bottom; top++, bottom--)
        {
            System.Buffer.BlockCopy(rgba, top * stride, tmp, 0, stride);
            System.Buffer.BlockCopy(rgba, bottom * stride, rgba, top * stride, stride);
            System.Buffer.BlockCopy(tmp, 0, rgba, bottom * stride, stride);
        }
    }
}
