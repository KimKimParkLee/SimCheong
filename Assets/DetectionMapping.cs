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
    /// 회전 영상 밖은 0~1로 자른다. NaN, 뒤집힌 상자, 잘라서 없어진 상자는 false.
    /// </summary>
    public static bool TryModelBoxToBounds(float x1, float y1, float x2, float y2, float scale, int padX, int padY,
        int rotatedWidth, int rotatedHeight, out Rect bounds)
    {
        bounds = default;
        if (float.IsNaN(x1) || float.IsNaN(y1) || float.IsNaN(x2) || float.IsNaN(y2) || x2 <= x1 || y2 <= y1) return false;

        float left = Mathf.Clamp01(1f - (x2 - padX) / scale / rotatedWidth);
        float right = Mathf.Clamp01(1f - (x1 - padX) / scale / rotatedWidth);
        float top = Mathf.Clamp01((y1 - padY) / scale / rotatedHeight);
        float bottom = Mathf.Clamp01((y2 - padY) / scale / rotatedHeight);
        if (right <= left || bottom <= top) return false;

        bounds = Rect.MinMaxRect(left, top, right, bottom);
        return true;
    }

    /// <summary>
    /// 모델 출력 한 개에서 기준을 넘은 탐지를 results에 더한다. 어떤 라벨을 경고할지는 B가 정하므로 라벨로 거르지 않는다.
    /// bestLabel, bestConfidence는 기준을 못 넘은 것까지 포함한 최고값이다 (기준값을 정할 때 로그로 본다).
    /// </summary>
    public static void AppendResults(float[] output, string modelKey, string[] labels, float confThreshold, float scale, int padX, int padY,
        int rotatedWidth, int rotatedHeight, List<DetectionResult> results, out string bestLabel, out float bestConfidence)
    {
        bestLabel = null;
        bestConfidence = 0f;

        for (int i = 0; i + ValuesPerDetection <= output.Length; i += ValuesPerDetection)
        {
            float confidence = output[i + 4];
            if (!(confidence > bestConfidence) && !(confidence >= confThreshold)) continue; // NaN도 여기서 걸러진다

            int classId = Mathf.RoundToInt(output[i + 5]);
            string label = classId >= 0 && classId < labels.Length ? NormalizeLabel(labels[classId]) : $"{modelKey}_class_{classId}";

            if (confidence > bestConfidence)
            {
                bestConfidence = confidence;
                bestLabel = label;
            }

            if (confidence >= confThreshold
                && TryModelBoxToBounds(output[i], output[i + 1], output[i + 2], output[i + 3], scale, padX, padY, rotatedWidth, rotatedHeight, out Rect bounds))
            {
                results.Add(new DetectionResult(modelKey, classId, label, confidence, bounds));
            }
        }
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
