using UnityEngine;
using Unity.Collections;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// 이 프로젝트의 메인 탐지 파이프라인.
///
/// 매 프레임(inferInterval 간격으로) 다음 순서로 동작한다:
///   1. 카메라 프레임 캡처 (CaptureAndPreprocess)
///   2. 90도 회전 + 레터박스 전처리
///   3. CoreML 이중 모델(Stock+Custom) 추론
///   4. 각 bbox를 화면 좌표로 변환 후 Raycast로 3D 위치 산출 (SpawnAtRaycastHit)
///   5. WorldTracker에 위치를 반영 -> 상태(Confirmed 등) 판단은 WorldTracker의 몫
///   6. ObstaclePlacer로 실제 시각화 -> "어떻게 보여줄지"는 ObstaclePlacer의 몫
/// </summary>
public class OnDeviceDetector : MonoBehaviour
{
    [Header("Stock 모델 (COCO 클래스)")]
    // COCO 데이터셋 학습 시의 클래스 인덱스 순서 그대로. 모델 출력의 classId가 이 배열의
    // 인덱스와 1:1 대응되므로, 순서를 임의로 바꾸면 라벨이 완전히 틀어진다.
    private readonly string[] stockLabels = {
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

    // 모델이 잡아내는 80/9개 클래스 전체 중, 보행 안전과 실제로 관련된 라벨만 필터링해서
    // 그 이후 파이프라인(스폰, 경고 등)에 흘려보낸다. 여기 없는 라벨은 감지는 되어도 무시된다.
    private static readonly HashSet<string> relevantStockLabels = new HashSet<string>
    {
        "person", "bicycle", "car", "motorcycle", "truck", "bus",
    };
    private static readonly HashSet<string> relevantCustomLabels = new HashSet<string>
    {
        "Bollard", "Stairs"
    };

    [Header("Custom 모델 (9클래스)")]
    // 보행로 특화 장애물(볼라드, 계단 등) - 공개 데이터셋에 없어서 직접 라벨링해서 학습시킨 모델.
    // stockLabels와 마찬가지로, classId가 이 배열 인덱스와 대응되니 순서 변경 금지.
    private readonly string[] customLabels = {
        "Bike", "Bollard", "Car", "Curb", "Hole",
        "Kickboard", "Person", "Pillar", "Stairs"
    };

    [SerializeField] private ARCameraManager cameraManager;
    [SerializeField] private GameObject cylinderPrefab; // 스폰될 장애물의 기본 3D 모델 (원기둥)
    [SerializeField] private float inferInterval = 0.3f; // 추론 주기 - 너무 짧으면 발열/배터리 부담, 너무 길면 반응이 느림
    [SerializeField] private float stockConfThreshold = 0.7f;
    [SerializeField] private float customConfThreshold = 0.5f;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private UnityEngine.UI.RawImage previewImage; // YOLO가 실제로 보는 640x640 화면을 그대로 보여주는 디버그용 미리보기
    [SerializeField] private LayerMask terrainLayerMask = ~0; // Raycast가 "지면"으로 인식할 레이어 (ArcGIS 지형)

    [SerializeField] private float removalDistance = 30f; // 이보다 멀어진 트랙은 WorldTracker가 완전히 삭제

    // 카메라 캡처 시작 시점과 추론 완료 시점 사이에 사용자가 이 거리 이상 움직였다면,
    // 그 프레임의 위치 정보는 더 이상 정확하지 않다고 보고 통째로 폐기한다.
    [SerializeField] private float maxAllowedMovementDuringCapture = 0.5f;

    [Header("A-8 캡처 시점 투영 (폰 확인 전까지 꺼 둠)")]
    // 켜면 영상 잘림(displayMatrix)과 캡처 시점 카메라 포즈로 광선을 쏜다. 끄거나 tracker가 없으면 예전 방식 그대로.
    // 실제 displayMatrix와 영상 좌우 방향을 폰으로 확인하기 전에는 켜지 않는다 - 틀리면 거리·방향 경고가 전부 틀어진다.
    [SerializeField] private bool useCapturedProjection = false;
    [SerializeField] private CameraProjectionTracker projectionTracker;
    [SerializeField] private bool flipProjectionV = false; // 세로 화면에서는 좌우 방향. 폰에서 물체가 좌우 반대로 잡히면 켠다

    private const float maxRaycastDistance = 17f; // 두 경로 공통 - 광선이 지형을 찾는 최대 거리

    // 물리적으로 위치가 절대 안 바뀌는 라벨 목록. ObstaclePlacer.IsStaticClass와 내용은 같지만,
    // 이 클래스에서는 SpawnAtRaycastHit의 게이팅/거리 판단에 쓰인다.
    private static readonly HashSet<string> staticClasses = new HashSet<string>
    {
        "Bollard", "Curb", "Pillar", "Stairs", "Hole",
        "traffic light", "fire hydrant", "stop sign", "parking meter", "bench", "potted plant"
    };

    private float nextInferTime;
    private float letterboxScale;
    private int letterboxPadX, letterboxPadY;
    private int rotatedWidth, rotatedHeight; // 90도 회전 후 텍스처 크기 (세로가 긴 원본 -> 회전 후 가로가 긴 형태)
    private WorldTracker worldTracker = new WorldTracker();
    private Texture2D captureTex;   // 카메라에서 받은 원본 그대로 (회전 전)
    private Texture2D rotatedTex;   // 90도 회전 완료된, 실제로 CoreML에 들어가는 텍스처
    private NativeArray<byte> convertBuffer;   // XRCpuImage -> RGBA32 변환용 임시 버퍼 (재사용으로 GC 부담 줄임)
    private NativeArray<Color32> rotateDstBuffer; // RotateInto 픽셀 재배치용 임시 버퍼
    private CameraProjection? captureProjection; // 이번 프레임을 캡처할 때의 카메라 (새 경로를 못 쓰면 null)
    private bool warnedProjectionFallback;
    private bool loggedCpuImageSize;

    public WorldTracker GetWorldTracker() => worldTracker; // HazardWarningManager가 트랙 목록을 읽어갈 때 사용
    public GameObject CylinderPrefab => cylinderPrefab;    // 에디터에서 가짜 위험을 띄울 때 FakeHazardDriver가 쓴다
    public Texture2D GetLatestRotatedTex() => rotatedTex;   // RecordingManager가 "현실 카메라 프레임" 녹화용으로 읽어감

    void Start()
    {
        CoreMLBridge.EnsureModelsLoaded();
        captureTex = new Texture2D(640, 640, TextureFormat.RGBA32, false);
        rotatedTex = new Texture2D(640, 640, TextureFormat.RGBA32, false);
        if (previewImage != null) previewImage.texture = rotatedTex;
    }

    void Update()
    {
        if (!geoAnchorController.IsAnchored) return; // GPS/방향 정렬이 끝나기 전엔 return

        // 라벨에 표시되는 거리 숫자는, 추론 주기(0.3초)와 무관하게 매 프레임 갱신해서
        // 걸을 때 숫자가 부드럽게 줄어드는 것처럼 보이게 한다.
        UpdateAllDistances();
        worldTracker.ExtrapolateLostTracks(Time.deltaTime); // 매 프레임, Lost 상태 동적 트랙 위치 예측

        if (Time.time < nextInferTime) return;
        nextInferTime = Time.time + inferInterval;

        RunBothModels();

        // 매 추론 사이클마다, 오래되거나 너무 멀어진 트랙을 정리한다.
        worldTracker.UpdateStatesAndRemove(
            removalDistance: removalDistance,
            playerPos: geoAnchorController.PlayerTransform.position,
            onRemove: t =>
            {
                HazardView.Unregister(t.id);
                if (t.instance != null) Destroy(t.instance);
                if (t.labelObj != null) Destroy(t.labelObj);
            }
        );
    }

    // 라벨별 최소 bbox 대각선 길이 - 이보다 작게(=너무 멀리서) 잡힌 탐지는 신뢰하지 않고 버린다.
    // 차량류는 물리적으로 커서 멀어도 화면에 크게 잡히므로 기준을 낮게, 작은 정적 물체는
    // 기존 기준(30)을 그대로 유지한다.
    private float GetMinBboxDiagonal(string label)
    {
        if (label == "car" || label == "truck" || label == "bus") return 15f;
        if (label == "person" || label == "bicycle") return 20f;
        return 30f;
    }

    private void UpdateAllDistances()
    {
        Vector3 playerPos = geoAnchorController.PlayerTransform.position;
        foreach (var track in worldTracker.GetAllTracks())
        {
            if (track.instance == null) continue;

            // Lost 상태의 동적 트랙은, 예측된 위치로 오브젝트 자체를 매 프레임 이동시킨다
            if (track.state == WorldTrackState.Lost && !track.isStatic)
            {
                float height = ObstaclePlacer.GetFixedHeightForLabel(track.label);
                float diameter = ObstaclePlacer.GetFixedDiameterForLabel(track.label);
                Vector3 rayDir = (track.position - playerPos).normalized;
                float pushDist = ObstaclePlacer.GetPushDistance(track.label, diameter);
                Vector3 adjustedCenter = track.position + rayDir * pushDist;
                track.instance.transform.position = adjustedCenter + Vector3.up * (height / 2f);
            }

            float dist = Vector3.Distance(track.instance.transform.position, playerPos);
            string text = $"{track.label}\nid: {track.id}, {dist:F1}m";
            track.labelText.text = text;
            if (track.shadowLabelText != null) track.shadowLabelText.text = text;
        }
    }

    /// <summary>
    /// 한 프레임의 전체 탐지 사이클: 캡처 -> Stock/Custom 추론 -> 결과 처리.
    /// 캡처 시작~추론 완료 사이에 사용자가 너무 많이 움직였으면(maxAllowedMovementDuringCapture),
    /// 그 프레임 전체를 폐기한다 - 위치가 부정확한 채로 스폰을 시도하는 것보다,
    /// 그냥 이번 사이클을 건너뛰는 게 안전하다는 판단.
    /// </summary>
    private void RunBothModels()
    {
        float t0 = Time.realtimeSinceStartup;
        Vector3 posBeforeCapture = geoAnchorController.PlayerTransform.position;

        var (bytes, origWidth, origHeight, success) = CaptureAndPreprocess();
        if (!success) return;

        Vector3 posAfterCapture = geoAnchorController.PlayerTransform.position;
        if (Vector3.Distance(posBeforeCapture, posAfterCapture) > maxAllowedMovementDuringCapture) return;

        float t1 = Time.realtimeSinceStartup;

        // Stock과 Custom, 두 모델을 순차적으로 돌린다. 같은 전처리된 이미지(bytes)를 공유해서
        // 캡처/전처리를 두 번 반복하지 않는다.
        float[] stockOutput = CoreMLBridge.RunInference(bytes, 640, 640, isCustom: false);
        float t2 = Time.realtimeSinceStartup;
        float[] customOutput = CoreMLBridge.RunInference(bytes, 640, 640, isCustom: true);
        float t3 = Time.realtimeSinceStartup;

        Vector3 posAfterInference = geoAnchorController.PlayerTransform.position;
        if (Vector3.Distance(posAfterCapture, posAfterInference) > maxAllowedMovementDuringCapture) return;

        if (stockOutput != null)
            ProcessOutput(stockOutput, origWidth, origHeight, stockLabels, "stock");
        if (customOutput != null)
            ProcessOutput(customOutput, origWidth, origHeight, customLabels, "custom");

        float t4 = Time.realtimeSinceStartup;
        // 각 단계별 소요 시간을 HUD에 보고 - 캡처/Stock추론/Custom추론/후처리 구간별로 병목을 확인할 수 있음
        PerformanceHUD.Instance?.ReportTiming((t1 - t0) * 1000f, (t2 - t1) * 1000f, (t3 - t2) * 1000f, (t4 - t3) * 1000f, (t4 - t0) * 1000f);
        MetricsLogger.ReportDetection((t1 - t0) * 1000f, (t2 - t1) * 1000f, (t3 - t2) * 1000f, (t4 - t3) * 1000f, (t4 - t0) * 1000f);
    }

    /// <summary>
    /// 카메라 프레임 하나를 가져와서, 90도 회전 + 레터박스 전처리까지 마친 바이트 배열을 반환한다.
    /// 이 함수가 반환하는 bytes가 그대로 CoreML 입력이 된다.
    /// </summary>
    private (byte[] bytes, int origWidth, int origHeight, bool success) CaptureAndPreprocess()
    {
        // 영상을 받기 바로 전의 카메라를 저장해 둔다. 추론이 끝난 뒤 폰이 돌아가도 광선은 이 기준으로 쏜다.
        // 이미지를 잡은 뒤에 하면, 여기서 예외가 났을 때 image가 해제되지 않는다.
        captureProjection = TryCaptureProjection();

        if (!cameraManager.TryAcquireLatestCpuImage(out XRCpuImage image))
            return (null, 0, 0, false);

        if (captureProjection.HasValue && !loggedCpuImageSize)
        {
            loggedCpuImageSize = true; // 폰 확인용: GPU 텍스처 크기(CameraProjectionTracker 로그)와 비율 비교
            Debug.Log($"[OnDeviceDetector] CPU 이미지 {image.width}x{image.height}");
        }

        int origWidth = image.width;
        int origHeight = image.height;

        var conversionParams = new XRCpuImage.ConversionParams
        {
            inputRect = new RectInt(0, 0, image.width, image.height),
            outputDimensions = new Vector2Int(image.width, image.height),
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
        image.Dispose();

        if (captureTex.width != origWidth || captureTex.height != origHeight)
        {
            captureTex.Reinitialize(origWidth, origHeight);
        }
        captureTex.LoadRawTextureData(convertBuffer);
        captureTex.Apply();

        // 폰이 세로로 들려있으므로, 가로로 찍히는 카메라 센서 원본을 세로 화면에 맞게 90도 회전
        rotatedWidth = origHeight;
        rotatedHeight = origWidth;
        if (rotatedTex.width != rotatedWidth || rotatedTex.height != rotatedHeight)
        {
            rotatedTex.Reinitialize(rotatedWidth, rotatedHeight);
        }
        RotateInto(captureTex, rotatedTex);

        byte[] letterboxed = LetterboxUtil.ToLetterboxedBytes(rotatedTex, 640, out letterboxScale, out letterboxPadX, out letterboxPadY);
        return (letterboxed, origWidth, origHeight, true);
    }

    // Unity Texture2D의 픽셀 데이터가 "아래에서 위로" 저장되는 특성 때문에, 단순히 회전
    // API를 쓰는 대신 픽셀 하나하나를 직접 재배치해서 90도 회전을 구현한다.
    // source의 (x, y) 픽셀이 destination의 (h-1-x, y) 자리로 옮겨간다.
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

    /// <summary>
    /// 모델 출력(개수 x 6, 각 행은 x1,y1,x2,y2,conf,classId)을 순회하며,
    /// confidence -> 관련 라벨 여부 -> bbox 크기, 세 단계 필터를 통과한 탐지만
    /// 실제 3D 배치 시도(SpawnAtRaycastHit)로 넘긴다.
    /// </summary>
    private void ProcessOutput(float[] data, int origWidth, int origHeight, string[] labels, string source)
    {
        int numDetections = data.Length / 6;
        float maxConf = 0f;
        int maxConfClassId = -1;

        for (int i = 0; i < numDetections; i++)
        {
            int baseIdx = i * 6;
            float x1 = data[baseIdx + 0];
            float y1 = data[baseIdx + 1];
            float x2 = data[baseIdx + 2];
            float y2 = data[baseIdx + 3];
            float conf = data[baseIdx + 4];
            int classId = Mathf.RoundToInt(data[baseIdx + 5]);

            // 필터를 통과하지 못해도, "이 프레임에서 가장 자신 있었던 탐지가 뭐였는지"는 항상 기록
            // (로그로 확인용 - 임계값을 어느 정도로 잡아야 할지 판단하는 데 도움)
            if (conf > maxConf)
            {
                maxConf = conf;
                maxConfClassId = classId;
            }

            float confThreshold = source == "stock" ? stockConfThreshold : customConfThreshold;
            if (conf < confThreshold) continue;

            string label = classId >= 0 && classId < labels.Length ? labels[classId] : $"{source}_class_{classId}";
            if (source == "stock" && !relevantStockLabels.Contains(label)) continue;
            if (source == "custom" && !relevantCustomLabels.Contains(label)) continue;

            // 레터박스로 인해 생긴 여백(pad)과 축소 비율(scale)을 되돌려서,
            // 회전된 텍스처(rotatedTex) 좌표계로 bbox를 복원한다.
            float rotX1 = (x1 - letterboxPadX) / letterboxScale;
            float rotY1 = (y1 - letterboxPadY) / letterboxScale;
            float rotX2 = (x2 - letterboxPadX) / letterboxScale;
            float rotY2 = (y2 - letterboxPadY) / letterboxScale;
            Rect box = new Rect(rotX1, rotY1, rotX2 - rotX1, rotY2 - rotY1);

            float bboxDiagonal = Mathf.Sqrt(box.width * box.width + box.height * box.height);
            if (bboxDiagonal < GetMinBboxDiagonal(label) || bboxDiagonal > 900f) continue;

            SpawnAtRaycastHit(box, origWidth, origHeight, label, conf, source);
        }

        string maxLabel = maxConfClassId >= 0 && maxConfClassId < labels.Length ? labels[maxConfClassId] : $"class_{maxConfClassId}";
        float threshold = source == "stock" ? stockConfThreshold : customConfThreshold;
        Debug.Log($"[{source}] 프레임 최고conf: {maxLabel}={maxConf:F3} (threshold={threshold})");
    }

    // A-8 새 경로를 쓸 수 있으면 캡처 시점 카메라를 돌려준다. 꺼져 있거나 못 쓰면 null (예전 경로).
    private CameraProjection? TryCaptureProjection()
    {
        if (!useCapturedProjection) return null;
        if (projectionTracker != null && projectionTracker.TryCapture(out CameraProjection projection)) return projection;

        if (!warnedProjectionFallback)
        {
            warnedProjectionFallback = true;
            Debug.LogWarning("[OnDeviceDetector] A-8 새 경로를 못 써서(tracker·카메라·displayMatrix 없음 또는 iOS) 예전 방식으로 계산한다.");
        }
        return null;
    }

    // 회전 전 점 하나((rawX, H - rawY), CameraProjection.DetectorPointToTextureUv 참고)에서 광선을 만들어
    // TouchPlacer(Physics.Raycast + 바닥 판정)로 지형에 쏜다. 광선을 만드는 방법은 두 가지다.
    //  - 예전 경로 (기본): 영상 좌표를 화면 전체에 늘려 화면 좌표로 바꾸고 Camera.ScreenPointToRay.
    //    "직접 방향을 계산하지 않고 검증된 Touch 배치 경로를 재사용"하는 원칙으로 만든 것이고, 기기에서 검증됐다.
    //    대신 화면 비율과 영상 비율이 다르면 가장자리 쪽이 틀어지고, 추론이 끝난 시점의 카메라를 쓴다.
    //  - A-8 새 경로 (useCapturedProjection): displayMatrix로 잘림을 되돌리고 캡처 시점 카메라로 광선을 만든다.
    //    에디터 테스트만 통과한 상태 - 폰으로 방향을 확인하기 전까지 꺼 둔다.
    private bool TryRaycastAtPoint(Vector2 unrotatedImagePoint, int origWidth, int origHeight, out Vector3 hitPosition, out float distance)
    {
        hitPosition = Vector3.zero;
        distance = 0f;

        Ray ray;
        if (captureProjection.HasValue)
        {
            Vector2 uv = CameraProjection.DetectorPointToTextureUv(unrotatedImagePoint, origWidth, origHeight, flipProjectionV);
            if (!captureProjection.Value.TryTextureToWorldRay(uv, out ray)) return false;
        }
        else
        {
            float screenX = (unrotatedImagePoint.y / origHeight) * Screen.width;
            float screenY = Screen.height - (unrotatedImagePoint.x / origWidth) * Screen.height;
            ray = Camera.main.ScreenPointToRay(new Vector2(screenX, screenY));
        }

        return TouchPlacer.TryPlaceAlongRay(ray, terrainLayerMask, maxRaycastDistance, out hitPosition, out distance);
    }

    /// <summary>
    /// bbox 하단을, 좌/중/우 세 지점과 살짝 더 아래로 연장된 지점 하나까지 총 4곳에서
    /// 샘플링해 각각 Raycast하고, 그 결과들의 중앙값을 최종 위치로 채택한다.
    /// 단일 지점만 쓰면 지형 경계나 물체 가장자리에서 결과가 튀는 경우가 있어서,
    /// 여러 지점 median으로 이를 완화한다. 편차(spreadRatio)가 너무 크면 아예 버린다 -
    /// 샘플들끼리 거리가 크게 엇갈린다는 건, 이 관측 자체를 신뢰할 수 없다는 신호이기 때문.
    /// </summary>
    private void SpawnAtRaycastHit(Rect box, int origWidth, int origHeight, string label, float conf, string source)
    {
        float extendedPixels = Mathf.Min(box.height * 0.08f, 20f);
        float[] sampleFractionsX = { 0.2f, 0.5f, 0.8f };
        List<Vector3> successfulHits = new List<Vector3>();
        List<float> successfulDistances = new List<float>();

        foreach (float frac in sampleFractionsX)
        {
            Vector2 rotPoint = new Vector2(box.x + box.width * frac, box.y + box.height);
            float unrotatedX = rotPoint.y;
            float unrotatedY = rotatedWidth - rotPoint.x;
            if (TryRaycastAtPoint(new Vector2(unrotatedX, unrotatedY), origWidth, origHeight, out Vector3 hitPos, out float dist))
            {
                successfulHits.Add(hitPos);
                successfulDistances.Add(dist);
            }
        }

        // bbox 하단보다 살짝 더 아래(연장)까지 한 번 더 확인 - 물체 발밑을 더 안정적으로 잡기 위함
        Vector2 extendedRotPoint = new Vector2(box.x + box.width * 0.5f, box.y + box.height + extendedPixels);
        float extUnrotatedX = extendedRotPoint.y;
        float extUnrotatedY = rotatedWidth - extendedRotPoint.x;
        if (TryRaycastAtPoint(new Vector2(extUnrotatedX, extUnrotatedY), origWidth, origHeight, out Vector3 extHitPos, out float extDist))
        {
            successfulHits.Add(extHitPos);
            successfulDistances.Add(extDist);
        }

        if (successfulHits.Count == 0) return; // 4곳 모두 지형에 안 맞았으면(허공 등) 이번 탐지는 포기

        var sortedIndices = Enumerable.Range(0, successfulDistances.Count).OrderBy(i => successfulDistances[i]).ToList();
        int medianIdx = sortedIndices[sortedIndices.Count / 2];
        Vector3 chosenHit = successfulHits[medianIdx];
        float chosenDistance = successfulDistances[medianIdx];

        if (successfulDistances.Count >= 2)
        {
            float maxSpread = successfulDistances.Max() - successfulDistances.Min();
            float spreadRatio = maxSpread / Mathf.Max(chosenDistance, 0.5f);
            if (spreadRatio > 1.5f) return; // 샘플 지점 간 거리 편차가 지나치게 크면 신뢰 못 함
        }

        // 라벨 성격(정적/동적)에 따라 최대 인식 거리가 다르다 - ObstaclePlacer.GetMaxDistanceForLabel 참고.
        bool isStatic = ObstaclePlacer.IsStaticClass(label);
        float effectiveMaxDist = ObstaclePlacer.GetMaxDistanceForLabel(label, isStatic);
        if (chosenDistance > effectiveMaxDist) return;
        if (chosenDistance < 1.5f) return; // 안전 마진보다 가까우면, 계산 오류일 가능성이 더 높다고 보고 버림

        var (track, isNew) = worldTracker.Update(label, chosenHit, isStatic, geoAnchorController.PlayerTransform.position);
        ObstaclePlacer.ApplyTrackVisuals(track, label, cylinderPrefab, geoAnchorController.PlayerTransform);
    }

    void OnDestroy()
    {
        // NativeArray는 GC가 관리 안 하는 언매니지드 메모리라, 명시적으로 해제해야 메모리 누수가 없다.
        if (convertBuffer.IsCreated) convertBuffer.Dispose();
        if (rotateDstBuffer.IsCreated) rotateDstBuffer.Dispose();
        if (captureTex != null) Destroy(captureTex);
        if (rotatedTex != null) Destroy(rotatedTex);
    }
}