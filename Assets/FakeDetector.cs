#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// B-3: 폰과 모델 없이 탐지 결과를 만들어 내는 가짜 탐지기. IObjectDetector 계약을 그대로 구현한다.
/// 기본은 요청을 받아 둔 뒤 Complete를 부르면 응답한다 (비동기 탐지기처럼).
/// RespondImmediately를 켜면 지금의 CameraObjectDetector처럼 TryRequest 안에서 바로 응답한다.
/// 받는 쪽은 두 방식을 모두 견뎌야 하므로 테스트는 둘 다 돌린다.
/// 실제 탐지기처럼 결과 목록을 재사용한다. 계약을 어기고 목록을 저장하면 다음 응답 때 내용이 사라진다.
/// 에디터 전용이라 폰 빌드에는 들어가지 않는다.
/// </summary>
public class FakeDetector : IObjectDetector
{
    private static readonly Vector2Int FakeImageSize = new Vector2Int(480, 640);

    private readonly Func<double> clock;
    private readonly List<DetectionResult> results = new List<DetectionResult>();
    private readonly Dictionary<string, ModelRunStatus> modelStatuses = new Dictionary<string, ModelRunStatus>();
    private long? pendingFrameId;
    private double pendingCapturedAt;

    public FakeDetector(Func<double> clock = null)
    {
        this.clock = clock ?? (() => Time.realtimeSinceStartupAsDouble);
    }

    public bool IsReady { get; set; } = true;
    public Texture2D LatestRotatedTexture { get; set; }
    public event Action<DetectionFrame> OnFrame;

    /// <summary>켜면 TryRequest 안에서 ImmediateStatus와 ImmediateResults로 바로 응답한다.</summary>
    public bool RespondImmediately { get; set; }
    public DetectionStatus ImmediateStatus { get; set; } = DetectionStatus.Success;
    public DetectionResult[] ImmediateResults { get; set; } = Array.Empty<DetectionResult>();

    /// <summary>끄면 커스텀 모델 파일이 없는 경우처럼 NotConfigured를 보낸다.</summary>
    public bool CustomModelConfigured { get; set; } = true;

    /// <summary>이전 요청이 안 끝났을 때만 false다. 준비가 안 됐으면 받은 뒤 Failed 프레임을 보낸다 (실제 탐지기와 같다).</summary>
    /// <summary>받아들인 요청 수. 요청 시점을 검증할 때 쓴다.</summary>
    public int RequestCount { get; private set; }

    public bool TryRequest(long frameId)
    {
        if (pendingFrameId.HasValue) return false;

        RequestCount++;
        pendingFrameId = frameId;
        pendingCapturedAt = clock();
        if (RespondImmediately) Complete(IsReady ? ImmediateStatus : DetectionStatus.Failed, ImmediateResults);
        return true;
    }

    /// <summary>받아 둔 요청에 응답한다. 요청이 없으면 예외를 낸다. 응답 중에 들어온 요청은 거절한다.</summary>
    public void Complete(DetectionStatus status, params DetectionResult[] frameResults)
    {
        if (!pendingFrameId.HasValue) throw new InvalidOperationException("응답할 탐지 요청이 없다.");

        results.Clear();
        if (status != DetectionStatus.Failed) results.AddRange(frameResults);
        FillModelStatuses(status);

        try
        {
            OnFrame?.Invoke(new DetectionFrame(
                pendingFrameId.Value,
                pendingCapturedAt,
                clock(),
                FakeImageSize,
                status,
                results,
                modelStatuses,
                null));
        }
        finally
        {
            pendingFrameId = null;
            results.Clear();
            modelStatuses.Clear();
        }
    }

    private void FillModelStatuses(DetectionStatus status)
    {
        modelStatuses.Clear();
        modelStatuses[ModelKeys.Stock] = status == DetectionStatus.Failed ? ModelRunStatus.Failed : ModelRunStatus.Succeeded;

        if (status == DetectionStatus.Success)
            modelStatuses[ModelKeys.Custom] = CustomModelConfigured ? ModelRunStatus.Succeeded : ModelRunStatus.NotConfigured;
        else
            modelStatuses[ModelKeys.Custom] = ModelRunStatus.Failed;
    }
}
#endif
