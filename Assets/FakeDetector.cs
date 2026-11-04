#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// B-3: 폰과 모델 없이 탐지 결과를 만들어 내는 가짜 탐지기. IObjectDetector 계약을 그대로 따른다.
/// 요청을 받아 둔 뒤 Complete를 부르면 원하는 결과로 응답하므로, 실패나 빈 결과처럼 실제로 재현하기 어려운 경우를 시험할 수 있다.
/// 에디터 전용이라 폰 빌드에는 들어가지 않는다.
/// </summary>
public class FakeDetector : IObjectDetector
{
    private static readonly Vector2Int FakeImageSize = new Vector2Int(480, 640);

    private readonly Func<double> clock;
    private long? pendingFrameId;
    private double pendingCapturedAt;

    public FakeDetector(Func<double> clock = null)
    {
        this.clock = clock ?? (() => Time.realtimeSinceStartupAsDouble);
    }

    public bool IsReady { get; set; } = true;
    public Texture2D LatestRotatedTexture { get; set; }
    public event Action<DetectionFrame> OnFrame;

    public bool TryRequest(long frameId)
    {
        if (!IsReady || pendingFrameId.HasValue) return false;

        pendingFrameId = frameId;
        pendingCapturedAt = clock();
        return true;
    }

    /// <summary>받아 둔 요청에 응답한다. 요청이 없으면 예외를 낸다.</summary>
    public void Complete(DetectionStatus status, params DetectionResult[] results)
    {
        if (!pendingFrameId.HasValue) throw new InvalidOperationException("응답할 탐지 요청이 없다.");

        long frameId = pendingFrameId.Value;
        pendingFrameId = null;

        OnFrame?.Invoke(new DetectionFrame(
            frameId,
            pendingCapturedAt,
            clock(),
            FakeImageSize,
            status,
            new List<DetectionResult>(results),
            ModelStatusesFor(status),
            null));
    }

    // 커스텀 모델은 아직 없으므로 항상 NotConfigured다. PartialFailure는 모델 하나만 있어 표현할 수 없으니 커스텀 실패로 둔다.
    private static Dictionary<string, ModelRunStatus> ModelStatusesFor(DetectionStatus status)
    {
        return new Dictionary<string, ModelRunStatus>
        {
            { ModelKeys.Stock, status == DetectionStatus.Failed ? ModelRunStatus.Failed : ModelRunStatus.Succeeded },
            { ModelKeys.Custom, status == DetectionStatus.PartialFailure ? ModelRunStatus.Failed : ModelRunStatus.NotConfigured },
        };
    }
}
#endif
