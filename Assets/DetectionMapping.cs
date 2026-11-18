using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 모델 출력을 탐지 계약(DetectionResult, DetectionStatus)으로 옮기는 계산.
/// 카메라와 모델 없이 테스트할 수 있게 CameraObjectDetector에서 분리했다.
/// </summary>
public static class DetectionMapping
{
    private const int ValuesPerDetection = 6; // x1, y1, x2, y2, conf, classId

    /// <summary>모델 라벨을 계약 라벨(DetectionLabels, 소문자)로 바꾼다. 커스텀 모델의 Bike만 이름이 달라서 따로 바꾼다.</summary>
    public static string NormalizeLabel(string modelLabel)
    {
        string label = modelLabel.ToLowerInvariant();
        return label == "bike" ? DetectionLabels.Bicycle : label;
    }

    /// <summary>
    /// 모델 입력 좌표의 상자 → Bounds. 레터박스(pad, scale)를 되돌리고, 회전 영상의 x가 화면과 반대인 것을 뒤집는다.
    /// 회전 영상 밖은 0~1로 자른다. NaN·무한대, 뒤집힌 상자, 잘라서 없어진 상자는 false.
    /// </summary>
    public static bool TryModelBoxToBounds(float x1, float y1, float x2, float y2, float scale, int padX, int padY,
        int rotatedWidth, int rotatedHeight, out Rect bounds)
    {
        bounds = default;
        if (!IsFinite(x1) || !IsFinite(y1) || !IsFinite(x2) || !IsFinite(y2) || x2 <= x1 || y2 <= y1) return false;

        float left = Mathf.Clamp01(1f - (x2 - padX) / scale / rotatedWidth);
        float right = Mathf.Clamp01(1f - (x1 - padX) / scale / rotatedWidth);
        float top = Mathf.Clamp01((y1 - padY) / scale / rotatedHeight);
        float bottom = Mathf.Clamp01((y2 - padY) / scale / rotatedHeight);
        if (right <= left || bottom <= top) return false;

        bounds = Rect.MinMaxRect(left, top, right, bottom);
        return true;
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    /// <summary>
    /// 커스텀 모델의 사람·자전거·자동차는 stock 모델과 겹친다 (#29). 그대로 보내면 한 물체가 한 프레임에 두 번 와서
    /// 트랙이 두 번 갱신되고, stock 기준에 못 미친 것도 custom 기준으로 통과할 수 있다. 그래서 stock 쪽만 보낸다.
    /// </summary>
    public static bool IsCoveredByStock(string modelKey, string label)
    {
        return modelKey == ModelKeys.Custom
            && (label == DetectionLabels.Person || label == DetectionLabels.Bicycle || label == DetectionLabels.Car);
    }

    /// <summary>계단 상자가 화면을 이만큼(폭·높이 모두) 덮으면 "화면 꽉 찬 계단"으로 본다(A-16).</summary>
    public const float FullFrameStairsCoverage = 0.9f;
    /// <summary>화면 꽉 찬 계단은 이 점수 이상이어야 믿는다(A-16).</summary>
    public const float FullFrameStairsMinConfidence = 0.9f;

    /// <summary>
    /// A-16: 바닥 무늬(보도블록·점자블록)를 가까이 보면 custom 모델이 화면 전체를 계단 상자로 잡는다(찬빈 11/13 걷기 3번, 재현 0.79·0.83).
    /// 진짜 계단은 화면 꽉 찬 상자여도 점수가 높거나, 다가오는 동안 더 작은 상자로 먼저 잡힌다. 그래서 꽉 찬 계단 상자만 기준을 0.9로 올린다.
    /// </summary>
    public static bool IsDoubtfulFullFrameStairs(string label, Rect bounds, float confidence)
    {
        return label == DetectionLabels.Stairs
            && bounds.width >= FullFrameStairsCoverage
            && bounds.height >= FullFrameStairsCoverage
            && confidence < FullFrameStairsMinConfidence;
    }

    /// <summary>
    /// 모델 출력 한 개에서 기준을 넘은 탐지를 results에 더한다. 어떤 라벨을 경고할지는 B가 정하므로 stock과 겹치는 것만 거른다.
    /// 화면 꽉 찬 계단 상자는 기준을 올려서 거른다(A-16).
    /// bestLabel, bestConfidence는 기준을 못 넘은 것까지 포함한 최고값이다 (기준값을 정할 때 로그로 본다).
    /// </summary>
    public static void AppendResults(float[] output, string modelKey, string[] labels, float confThreshold, float scale, int padX, int padY,
        int rotatedWidth, int rotatedHeight, List<DetectionResult> results, out string bestLabel, out float bestConfidence)
    {
        AppendResults(output, modelKey, labels, confThreshold, scale, padX, padY, rotatedWidth, rotatedHeight, results,
            out bestLabel, out bestConfidence, out _);
    }

    /// <summary>
    /// 위와 같고, 최고 점수 상자의 화면 비율 상자(bestBounds)도 돌려준다. 상자가 잘못됐으면 크기 0이다.
    /// 로그로 "화면을 꽉 채운 상자였는지" 보려고 남긴다(#159 찬빈 리뷰).
    /// </summary>
    public static void AppendResults(float[] output, string modelKey, string[] labels, float confThreshold, float scale, int padX, int padY,
        int rotatedWidth, int rotatedHeight, List<DetectionResult> results, out string bestLabel, out float bestConfidence, out Rect bestBounds)
    {
        bestLabel = null;
        bestConfidence = 0f;
        bestBounds = default;

        for (int i = 0; i + ValuesPerDetection <= output.Length; i += ValuesPerDetection)
        {
            float confidence = output[i + 4];
            if (!IsFinite(confidence) || (confidence <= bestConfidence && confidence < confThreshold)) continue;

            int classId = Mathf.RoundToInt(output[i + 5]);
            string label = classId >= 0 && classId < labels.Length ? NormalizeLabel(labels[classId]) : $"{modelKey}_class_{classId}";
            bool hasBounds = TryModelBoxToBounds(output[i], output[i + 1], output[i + 2], output[i + 3], scale, padX, padY, rotatedWidth, rotatedHeight, out Rect bounds);

            if (confidence > bestConfidence)
            {
                bestConfidence = confidence;
                bestLabel = label;
                bestBounds = hasBounds ? bounds : default;
            }

            if (confidence >= confThreshold
                && !IsCoveredByStock(modelKey, label)
                && hasBounds
                && !IsDoubtfulFullFrameStairs(label, bounds, confidence))
            {
                results.Add(new DetectionResult(modelKey, classId, label, confidence, bounds));
            }
        }
    }

    /// <summary>
    /// 프레임 최고 점수 로그 한 줄. 상자 폭·높이와 아래 끝(yMax, 화면 맨 아래가 1)은 화면 비율이다.
    /// 아래 끝은 A-20 걷기 확인용이다. B는 횡단보도 아래 끝이 0.97 이상이면 버린다(#204).
    /// 예: "[custom] 프레임 최고conf: stairs=0.823 상자 1.00x0.99 아래 끝 1.00 (threshold=0.7) 꽉 찬 계단이라 거름"
    /// </summary>
    public static string FormatBestLog(string modelKey, string bestLabel, float bestConfidence, Rect bestBounds, float threshold)
    {
        string box = bestBounds.width > 0f && bestBounds.height > 0f ? $" 상자 {bestBounds.width:F2}x{bestBounds.height:F2} 아래 끝 {bestBounds.yMax:F2}" : "";
        string dropped = bestConfidence >= threshold && IsDoubtfulFullFrameStairs(bestLabel, bestBounds, bestConfidence) ? " 꽉 찬 계단이라 거름" : "";
        return $"[{modelKey}] 프레임 최고conf: {bestLabel}={bestConfidence:F3}{box} (threshold={threshold}){dropped}";
    }

    /// <summary>모델별 실행 결과로 프레임 상태를 정한다. 결과가 0개인 것은 실패가 아니고, 모델 없음(NotConfigured)도 실패가 아니다.</summary>
    public static DetectionStatus DecideStatus(IEnumerable<ModelRunStatus> statuses)
    {
        bool anySucceeded = false, anyFailed = false;
        foreach (ModelRunStatus status in statuses)
        {
            anySucceeded |= status == ModelRunStatus.Succeeded;
            anyFailed |= status == ModelRunStatus.Failed;
        }

        if (!anySucceeded) return DetectionStatus.Failed;
        return anyFailed ? DetectionStatus.PartialFailure : DetectionStatus.Success;
    }
}
