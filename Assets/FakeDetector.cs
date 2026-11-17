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

    /// <summary>
    /// custom 모델을 몇 번의 응답에 한 번만 돌린 것처럼 보낸다(#139, B-11). 1이면 매번 돈다.
    /// 차례는 실제 탐지기(CameraObjectDetector.ShouldRunCustom)와 같게 첫 응답부터 센다. 실패(Failed) 응답은 모델이 안 돈 것으로 보고 세지 않는다.
    /// 쉰 차례의 Success 응답은 custom을 Skipped로 보내고, 넘겨받은 결과 중 custom 모델 결과는 뺀다.
    /// PartialFailure는 custom이 돌다 실패한 경우라 차례와 상관없이 custom을 Failed로 보낸다.
    /// </summary>
    public int CustomEveryCycles { get; set; } = 1;
    private int modelCycleCount;

    /// <summary>
    /// #202: 횡단보도 모델을 몇 번의 응답에 한 번 돌린 것처럼 보낸다. 0(기본)이면 모델 파일이 없을 때처럼 NotConfigured다.
    /// 차례는 실제 탐지기처럼 두 번째 응답부터 센다(4면 1·5·9…번째, custom의 0·2·4…와 안 겹친다).
    /// 쉰 차례는 Skipped이고, 넘겨받은 결과 중 횡단보도 모델 결과는 뺀다. 모델이 없을 때도 뺀다.
    /// </summary>
    public int CrosswalkEveryCycles { get; set; }
    private const int CrosswalkCycleOffset = 1; // CameraObjectDetector.CrosswalkCycleOffset과 같다

    private bool customSkipped, crosswalkSkipped; // 이번 응답에서 돌지 않은 모델. 그 모델의 결과는 없다

    /// <summary>받아들인 요청 수. 요청 시점을 검증할 때 쓴다.</summary>
    public int RequestCount { get; private set; }

    /// <summary>이전 요청이 안 끝났을 때만 false다. 준비가 안 됐으면 받은 뒤 Failed 프레임을 보낸다 (실제 탐지기와 같다).</summary>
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
        FillModelStatuses(status);
        if (status != DetectionStatus.Failed)
        {
            foreach (DetectionResult result in frameResults)
            {
                // 돌지 않은 모델의 결과는 없다
                if (customSkipped && result.ModelKey == ModelKeys.Custom) continue;
                if (crosswalkSkipped && result.ModelKey == ModelKeys.Crosswalk) continue;
                results.Add(result);
            }
        }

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

    // 모델마다 상태를 채우고, 이번 응답에서 돌지 않은 모델(customSkipped, crosswalkSkipped)을 정한다.
    private void FillModelStatuses(DetectionStatus status)
    {
        modelStatuses.Clear();
        customSkipped = false;
        crosswalkSkipped = false;
        if (status == DetectionStatus.Failed)
        {
            modelStatuses[ModelKeys.Stock] = ModelRunStatus.Failed;
            modelStatuses[ModelKeys.Custom] = ModelRunStatus.Failed;
            modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.Failed;
            return;
        }

        int cycle = modelCycleCount++;
        modelStatuses[ModelKeys.Stock] = ModelRunStatus.Succeeded;

        if (CrosswalkEveryCycles <= 0)
        {
            // A-20: 기본은 횡단보도 모델이 없다. 실제 탐지기에서 모델 파일이 없을 때(iOS 등)와 같다.
            modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.NotConfigured;
            crosswalkSkipped = true;
        }
        else
        {
            crosswalkSkipped = !CameraObjectDetector.ShouldRunEvery(cycle, CrosswalkEveryCycles, CrosswalkCycleOffset);
            modelStatuses[ModelKeys.Crosswalk] = crosswalkSkipped ? ModelRunStatus.Skipped : ModelRunStatus.Succeeded;
        }

        bool customTurn = CameraObjectDetector.ShouldRunCustom(cycle, CustomEveryCycles);
        if (status == DetectionStatus.PartialFailure)
        {
            modelStatuses[ModelKeys.Custom] = ModelRunStatus.Failed;
            return;
        }
        if (!customTurn)
        {
            // 실제 탐지기처럼 custom 모델이 없어도 쉰 차례는 Skipped다.
            modelStatuses[ModelKeys.Custom] = ModelRunStatus.Skipped;
            customSkipped = true;
            return;
        }
        modelStatuses[ModelKeys.Custom] = CustomModelConfigured ? ModelRunStatus.Succeeded : ModelRunStatus.NotConfigured;
    }
}
#endif
