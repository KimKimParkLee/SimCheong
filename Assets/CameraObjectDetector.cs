using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// A-4: 탐지 계약(IObjectDetector)의 구현. 카메라 캡처, 회전, 레터박스, 추론, 신뢰도 필터, bbox 복원까지 맡는다.
/// 추론은 CoreMLBridge가 플랫폼에 맞게 고른다 (iOS는 CoreML, 그 밖에는 Sentis).
/// yolo26은 모델 안에서 중복을 제거해서 NMS를 따로 하지 않는다.
///
/// 지금은 추론이 동기라 TryRequest 안에서 OnFrame이 바로 불린다. 비동기로 바꿔도(B-11) 계약은 그대로다.
/// </summary>
public class CameraObjectDetector : MonoBehaviour, IObjectDetector
{
    private const int ModelInputSize = 640;

    // COCO 학습 순서 그대로. 모델 출력의 classId가 인덱스다.
    private static readonly string[] stockLabels = {
        "person", "bicycle", "car", "motorcycle", "airplane", "bus", "train", "truck", "boat",
        "traffic light", "fire hydrant", "stop sign", "parking meter", "bench", "bird", "cat",
        "dog", "horse", "sheep", "cow", "elephant", "bear", "zebra", "giraffe", "backpack",
        "umbrella", "handbag", "tie", "suitcase", "frisbee", "skis", "snowboard", "sports ball",
        "kite", "baseball bat", "baseball glove", "skateboard", "surfboard", "tennis racket",
        "bottle", "wine glass", "cup", "fork", "knife", "spoon", "bowl", "banana", "apple",
        "sandwich", "orange", "broccoli", "carrot", "hot dog", "pizza", "donut", "cake", "chair",
        "couch", "potted plant", "bed", "dining table", "toilet", "tv", "laptop", "mouse",
        "remote", "keyboard", "cell phone", "microwave", "oven", "toaster", "sink", "refrigerator",
        "book", "clock", "vase", "scissors", "teddy bear", "hair drier", "toothbrush"
    };

    // 커스텀 모델 학습 순서 그대로.
    private static readonly string[] customLabels = {
        "Bike", "Bollard", "Car", "Curb", "Hole",
        "Kickboard", "Person", "Pillar", "Stairs"
    };

    [SerializeField] private ARCameraManager cameraManager;
    [SerializeField] private float stockConfThreshold = 0.7f;
    [SerializeField] private float customConfThreshold = 0.5f;

    [Header("A-8 캡처 시점 투영 (폰 확인 전까지 꺼 둠)")]
    [SerializeField] private bool useCapturedProjection = false;
    [SerializeField] private CameraProjectionTracker projectionTracker;

    private readonly List<DetectionResult> results = new List<DetectionResult>();
    private readonly Dictionary<string, ModelRunStatus> modelStatuses = new Dictionary<string, ModelRunStatus>();

    private Texture2D captureTex;
    private Texture2D rotatedTex;
    private NativeArray<byte> convertBuffer;
    private NativeArray<Color32> rotateDstBuffer;
    private bool modelsLoaded;
    private bool requesting;
    private bool warnedProjectionFallback;
    private bool loggedCpuImageSize;

    // 이번 주기의 단계별 시각. 추론까지 간 주기만 보고한다 (OnDeviceDetector도 캡처 실패 때는 보고하지 않았다).
    private bool warmUpDone;
    private bool ranModels;
    private float cycleStart, preprocessEnd, stockEnd, customEnd;

    // 워밍업 중에 같은 Worker로 추론하면 안 되므로 끝날 때까지 준비되지 않은 것으로 본다.
    public bool IsReady => cameraManager != null && modelsLoaded && warmUpDone;

    public event Action<DetectionFrame> OnFrame;

    public Texture2D LatestRotatedTexture => rotatedTex;

    // 걷는 중에 멈추지 않도록 시작할 때 미리 불러 둔다. 실패하면 다시 시도하지 않고 Failed 프레임을 보낸다.
    void Start()
    {
        modelsLoaded = CoreMLBridge.EnsureModelsLoaded();
        if (modelsLoaded) StartCoroutine(WarmUpModels());
    }

    private IEnumerator WarmUpModels()
    {
        IEnumerator warmUp = CoreMLBridge.WarmUp();
        while (true)
        {
            // 워밍업이 실패해도 탐지는 막지 않는다. 진짜 추론이 실패하면 그때 Failed 프레임으로 알린다.
            bool more;
            try
            {
                more = warmUp.MoveNext();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[CameraObjectDetector] 워밍업 실패: {e.Message}");
                break;
            }
            if (!more) break;
            yield return null;
        }
        warmUpDone = true;
    }

    public bool TryRequest(long frameId)
    {
        if (requesting) return false;

        requesting = true;
        try
        {
            OnFrame?.Invoke(RunCycle(frameId));
            ReportTimings();
        }
        finally
        {
            requesting = false;
        }
        return true;
    }

    // 후처리는 OnFrame에서 받는 쪽이 한 일(raycast, 추적, 판정)까지 포함한다. 지금 추론이 동기라 여기서 잴 수 있다.
    // 비동기로 바꾸면(B-11) 전체 시간이 여러 프레임에 걸치므로 다시 봐야 한다.
    private void ReportTimings()
    {
        if (!ranModels) return;

        float end = Time.realtimeSinceStartup;
        float preprocess = (preprocessEnd - cycleStart) * 1000f;
        float stock = (stockEnd - preprocessEnd) * 1000f;
        float custom = (customEnd - stockEnd) * 1000f;
        float postprocess = (end - customEnd) * 1000f;
        float total = (end - cycleStart) * 1000f;
        PerformanceHUD.Instance?.ReportTiming(preprocess, stock, custom, postprocess, total);
        MetricsLogger.ReportDetection(preprocess, stock, custom, postprocess, total);
    }

    private DetectionFrame RunCycle(long frameId)
    {
        cycleStart = Time.realtimeSinceStartup;
        ranModels = false;
        double capturedAt = Time.realtimeSinceStartupAsDouble;
        results.Clear();
        modelStatuses.Clear();

        // 영상을 받기 바로 전의 카메라를 저장한다. 추론이 끝난 뒤 폰이 돌아가도 광선은 이 기준으로 쏜다.
        CameraProjection? projection = TryCaptureProjection();

        byte[] input = null;
        float scale = 1f;
        int padX = 0, padY = 0;
        try
        {
            if (TryCapture())
                input = LetterboxUtil.ToLetterboxedBytes(rotatedTex, ModelInputSize, out scale, out padX, out padY);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[CameraObjectDetector] 캡처 실패: {e.Message}");
        }

        Vector2Int imageSize = rotatedTex != null ? new Vector2Int(rotatedTex.width, rotatedTex.height) : Vector2Int.zero;
        if (input != null && modelsLoaded)
        {
            ranModels = true;
            preprocessEnd = Time.realtimeSinceStartup;
            RunModel(input, ModelKeys.Stock, stockLabels, stockConfThreshold, false, scale, padX, padY, imageSize);
            stockEnd = Time.realtimeSinceStartup;
            RunModel(input, ModelKeys.Custom, customLabels, customConfThreshold, true, scale, padX, padY, imageSize);
            customEnd = Time.realtimeSinceStartup;
        }
        else
        {
            // 계약상 ModelStatuses에는 모델별 결과가 항상 있어야 한다. 받는 쪽이 키를 바로 읽어도 되게 채운다.
            modelStatuses[ModelKeys.Stock] = ModelRunStatus.Failed;
            modelStatuses[ModelKeys.Custom] = ModelRunStatus.Failed;
        }
        DetectionStatus status = DetectionMapping.DecideStatus(modelStatuses.Values);

        return new DetectionFrame(frameId, capturedAt, Time.realtimeSinceStartupAsDouble, imageSize, status, results, modelStatuses, projection);
    }

    private void RunModel(byte[] input, string modelKey, string[] labels, float threshold, bool isCustom, float scale, int padX, int padY, Vector2Int imageSize)
    {
        ModelRunStatus status;
        try
        {
            status = CoreMLBridge.Run(input, ModelInputSize, ModelInputSize, isCustom, out float[] output);
            if (status == ModelRunStatus.Succeeded)
            {
                DetectionMapping.AppendResults(output, modelKey, labels, threshold, scale, padX, padY, imageSize.x, imageSize.y, results,
                    out string bestLabel, out float bestConfidence);
                Debug.Log($"[{modelKey}] 프레임 최고conf: {bestLabel}={bestConfidence:F3} (threshold={threshold})");
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[CameraObjectDetector] {modelKey} 추론 실패: {e.Message}");
            status = ModelRunStatus.Failed;
        }
        modelStatuses[modelKey] = status;
    }

    private CameraProjection? TryCaptureProjection()
    {
        if (!useCapturedProjection) return null;
        if (projectionTracker != null && projectionTracker.TryCapture(out CameraProjection projection)) return projection;

        if (!warnedProjectionFallback)
        {
            warnedProjectionFallback = true;
            Debug.LogWarning("[CameraObjectDetector] A-8 새 경로를 못 써서(tracker·카메라·행렬 없음 또는 iOS) 예전 방식으로 계산한다.");
        }
        return null;
    }

    // 카메라 영상을 rotatedTex까지 만든다. 영상이 아직 없으면 false.
    private bool TryCapture()
    {
        if (cameraManager == null || !cameraManager.TryAcquireLatestCpuImage(out XRCpuImage image)) return false;

        int width, height;
        using (image)
        {
            width = image.width;
            height = image.height;
            if (useCapturedProjection && !loggedCpuImageSize)
            {
                loggedCpuImageSize = true; // 폰 확인용: GPU 텍스처 크기(CameraProjectionTracker 로그)와 비율 비교
                Debug.Log($"[CameraObjectDetector] CPU 이미지 {width}x{height}");
            }

            var conversionParams = new XRCpuImage.ConversionParams
            {
                inputRect = new RectInt(0, 0, width, height),
                outputDimensions = new Vector2Int(width, height),
                outputFormat = TextureFormat.RGBA32,
                transformation = XRCpuImage.Transformation.MirrorY
            };

            int requiredSize = image.GetConvertedDataSize(conversionParams);
            if (!convertBuffer.IsCreated || convertBuffer.Length != requiredSize)
            {
                if (convertBuffer.IsCreated) convertBuffer.Dispose();
                convertBuffer = new NativeArray<byte>(requiredSize, Allocator.Persistent);
            }
            image.Convert(conversionParams, convertBuffer);
        }

        if (captureTex == null) captureTex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        else if (captureTex.width != width || captureTex.height != height) captureTex.Reinitialize(width, height);
        captureTex.LoadRawTextureData(convertBuffer);
        captureTex.Apply();

        if (rotatedTex == null) rotatedTex = new Texture2D(height, width, TextureFormat.RGBA32, false);
        else if (rotatedTex.width != height || rotatedTex.height != width) rotatedTex.Reinitialize(height, width);
        RotateInto(captureTex, rotatedTex);
        return true;
    }

    // 카메라 센서는 가로라서 세로 화면에 맞게 90도 돌린다. 픽셀이 아래 줄부터 저장되는 특성 때문에 직접 옮긴다.
    private void RotateInto(Texture2D source, Texture2D destination)
    {
        int w = source.width;
        int h = source.height;
        NativeArray<Color32> src = source.GetRawTextureData<Color32>();

        if (!rotateDstBuffer.IsCreated || rotateDstBuffer.Length != w * h)
        {
            if (rotateDstBuffer.IsCreated) rotateDstBuffer.Dispose();
            rotateDstBuffer = new NativeArray<Color32>(w * h, Allocator.Persistent);
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int dstX = y;
                int dstY = w - 1 - x;
                rotateDstBuffer[dstY * h + dstX] = src[y * w + x];
            }
        }

        destination.SetPixelData(rotateDstBuffer, 0);
        destination.Apply();
    }

    void OnDestroy()
    {
        if (convertBuffer.IsCreated) convertBuffer.Dispose();
        if (rotateDstBuffer.IsCreated) rotateDstBuffer.Dispose();
        if (captureTex != null) Destroy(captureTex);
        if (rotatedTex != null) Destroy(rotatedTex);
    }
}
