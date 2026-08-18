using UnityEngine;
using Unity.Collections;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using System.Collections.Generic;
using System.Linq;

public class OnDeviceDetector : MonoBehaviour
{
    [Header("Stock 모델 (COCO 클래스)")]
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
    private static readonly HashSet<string> relevantStockLabels = new HashSet<string>
    {
        "person", "bicycle", "car", "motorcycle", "bus", "truck",
        "traffic light", "stop sign", "parking meter",
        "bench",
    };

    private static readonly HashSet<string> relevantCustomLabels = new HashSet<string>
    {
        "Bollard", "Kickboard", "Stairs"
    };

    [Header("Custom 모델 (9클래스)")]
    private readonly string[] customLabels = {
        "Bike", "Bollard", "Car", "Curb", "Hole",
        "Kickboard", "Person", "Pillar", "Stairs"
    };

    // recording to replay
    [Header("Pose 녹화")]
    [SerializeField] private bool isRecording = false;
    private List<string> poseLogLines = new List<string>();
    private float recordStartTime;

    [SerializeField] private ARCameraManager cameraManager;
    [SerializeField] private ARRaycastManager raycastManager;
    [SerializeField] private GameObject cylinderPrefab;
    [SerializeField] private float safetyMargin = 1.2f;
    [SerializeField] private float inferInterval = 0.3f;
    [SerializeField] private float stockConfThreshold = 0.7f;
    [SerializeField] private float customConfThreshold = 0.5f;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private PrefabManager prefabManager;
    [SerializeField] private UnityEngine.UI.RawImage previewImage;
    [SerializeField] private LayerMask terrainLayerMask = ~0;
    [SerializeField] private float removalDistance = 30f;
    [SerializeField] private float bearingCorrectionDegrees = 24f;
    [SerializeField] private float staleTimeout = 10f;
    [SerializeField] private bool useTestPhoto = false;
    [SerializeField] private string testPhotoFileName = "bollard4.png";
    [SerializeField] private float simulatedPitchDegrees = 7f; // Python에서 찾은 값
    [SerializeField] private float maxAllowedMovementDuringCapture = 0.5f; // 이 이상 움직이면 프레임 폐기

    private static readonly HashSet<string> staticClasses = new HashSet<string>
    {
        "Bollard", "Curb", "Pillar", "Stairs", "Hole",
        "traffic light", "fire hydrant", "stop sign", "parking meter", "bench", "potted plant"
    };
    private bool IsStaticClass(string label) => staticClasses.Contains(label);

    private const int staticConfirmHitCount = 3;

    private float nextInferTime;
    private static readonly List<ARRaycastHit> hits = new List<ARRaycastHit>();
    private float letterboxScale;
    private int letterboxPadX, letterboxPadY;
    private int rotatedWidth, rotatedHeight;
    private WorldTracker worldTracker = new WorldTracker();

    private Texture2D captureTex;
    private Texture2D rotatedTex;
    private NativeArray<byte> convertBuffer;
    private NativeArray<Color32> rotateDstBuffer;

    private Vector3 capturedCameraPosition;
    private Quaternion capturedCameraRotation;
    private GeoAnchorController.AnchorSnapshot capturedAnchorSnapshot;
    private readonly List<Rect> debugBoxes = new List<Rect>();
    private Texture2D testPhotoTex;
    private Vector3 capturedPlayerPos;
    private Quaternion capturedPlayerRot;
    private TextMesh shadowLabelRef; // CreateOutlinedLabel 안에서 임시로 쓰는 참조
    private int recordFrameIndex = 0;
    private string recordFolderPath = "";
        
    void Start()
    {
        CoreMLBridge.EnsureModelsLoaded();
        captureTex = new Texture2D(640, 640, TextureFormat.RGBA32, false);
        rotatedTex = new Texture2D(640, 640, TextureFormat.RGBA32, false);
        if (previewImage != null) previewImage.texture = rotatedTex;
        if (useTestPhoto)
        {
            string path = System.IO.Path.Combine(Application.streamingAssetsPath, "TestPhotos", testPhotoFileName);
            byte[] fileData = System.IO.File.ReadAllBytes(path);
            testPhotoTex = new Texture2D(2, 2);
            testPhotoTex.LoadImage(fileData);
        }
    }

    void Update()
    {
        if (!geoAnchorController.IsAnchored) return; // 초기화 전 작동 x

        UpdateAllDistances(); // 거리 갱신
        
        if (Time.time < nextInferTime) return;
        nextInferTime = Time.time + inferInterval;

        Vector3 playerPos = geoAnchorController.PlayerTransform.position;
        Ray straightDown = new Ray(playerPos, Vector3.down);

        RunBothModels();

        worldTracker.UpdateStatesAndRemove(
            removalDistance: removalDistance,
            playerPos: geoAnchorController.PlayerTransform.position,
            onRemove: t =>
            {
                if (t.instance != null) Destroy(t.instance);
                if (t.labelObj != null) Destroy(t.labelObj);
            }
        );
    }

    private float GetMaxDistanceForLabel(string label, bool isStatic)
    {
        if (isStatic) return 4f;   // 정적: 4m부터
        return 15f;                 // 동적: 15m부터
    }

    public void StartRecording()
    {
        isRecording = true;
        poseLogLines.Clear();
        Debug.Log("[PoseRecorder] 녹화 시작");
    }

    public void StopRecording()
    {
        isRecording = false;
        if (!string.IsNullOrEmpty(recordFolderPath))
        {
            string csvPath = System.IO.Path.Combine(recordFolderPath, "pose_log.csv");
            System.IO.File.WriteAllLines(csvPath, poseLogLines);
            Debug.Log($"[PoseRecorder] 저장됨: {recordFolderPath}, 프레임 {recordFrameIndex}장");
        }
    }

    private void UpdateAllDistances()
    {
        Vector3 playerPos = geoAnchorController.PlayerTransform.position;
        foreach (var track in worldTracker.GetAllTracks()) // WorldTracker에 이 접근자 추가 필요
        {
            if (track.instance == null) continue;
            float dist = Vector3.Distance(track.instance.transform.position, playerPos);
            string text = $"{track.label}\nid: {track.id}, {dist:F1}m";
            track.labelText.text = text;
            if (track.shadowLabelText != null) track.shadowLabelText.text = text;
        }
    }

    private float GetFixedDiameterForLabel(string label)
    {
        switch (label)
        {
            case "person": return 0.6f;
            case "car": return 1.0f;   // 1.8 -> 1.0
            case "truck": return 1.3f; // 2.2 -> 1.3
            case "bus": return 1.5f;   // 2.5 -> 1.5
            case "motorcycle": return 0.7f;
            case "bicycle": case "Bike": return 0.7f;
            case "Bollard": return 0.4f;
            case "Kickboard": return 0.5f;
            case "Pillar": return 0.5f;
            case "Stairs": return 1.2f;
            case "Curb": return 0.3f;
            default: return 0.6f;
        }
    }

    private Color GetColorForLabel(string label)
    {
        switch (label)
        {
            case "person": return Color.yellow;
            case "car": case "truck": case "bus": return Color.blue;
            case "Bollard": return Color.black;
            case "Curb": return Color.gray;
            case "Kickboard": return Color.green;
            case "Pillar": return Color.gray;
            case "Stairs": return Color.red;
            case "bicycle": case "Bike": case "motorcycle": return new Color(1f, 0.5f, 0f); // orange
            case "traffic light": return Color.gray;
            case "fire hydrant": return Color.red;
            case "stop sign": return Color.red;
            case "parking meter": return Color.gray;
            case "bench": return Color.gray;
            default: return Color.gray;
        }
    }

    private float GetFixedHeightForLabel(string label)
    {
        switch (label)
        {
            case "person": return 1.7f;
            case "car": return 1.8f;
            case "truck": return 2.2f;
            case "bus": return 2.5f;
            case "Bollard": return 0.8f;
            case "Pillar": return 1.8f;
            case "Stairs": return 0.5f; // 0.3 -> 0.5로 상향, 눈에 더 잘 띄게
            case "Curb": return 0.15f;
            case "Kickboard": return 1.0f;
            case "bicycle": case "Bike": case "motorcycle": return 1.1f;
            case "fire hydrant": return 0.7f;
            case "traffic light": return 2.5f;
            case "stop sign": return 2.0f;
            case "parking meter": return 1.2f;
            case "bench": return 0.8f;
            default: return 1.0f;
        }
    }

    private float GetPushDistance(string label, float diameter)
    {
        if (label == "car" || label == "truck" || label == "bus")
        {
            return 2.5f; // 차량류는 diameter 절반이 아니라, 고정된 넉넉한 값으로
        }
        return diameter / 2f; // 나머지는 기존 방식 그대로
    }

    private void VerifyIntrinsicsAlignment(int origWidth, int origHeight)
    {
        Vector2 sensorCenter = new Vector2(origWidth / 2f, origHeight / 2f);

        if (!cameraManager.TryGetIntrinsics(out XRCameraIntrinsics intrinsics)) return;

        float rawY = origHeight - sensorCenter.y;
        float x = (sensorCenter.x - intrinsics.principalPoint.x) / intrinsics.focalLength.x;
        float y = (rawY - intrinsics.principalPoint.y) / intrinsics.focalLength.y;

        Vector3 rayDirCameraSpace = new Vector3(x, -y, 1f).normalized;
        Vector3 rayDirArLocal = capturedCameraRotation * rayDirCameraSpace;
        Vector3 rayDirWorld = GeoAnchorController.ConvertArLocalDirectionToWorld(capturedAnchorSnapshot, rayDirArLocal);

        Vector3 cameraForwardWorld = GeoAnchorController.ConvertArLocalDirectionToWorld(capturedAnchorSnapshot, capturedCameraRotation * Vector3.forward);

        float angleDiff = Vector3.Angle(rayDirWorld, cameraForwardWorld);
        Debug.Log($"[IntrinsicsCheck] 센터픽셀 계산방향 vs 카메라 정면방향, 각도차={angleDiff:F2}도 (0도에 가까워야 정상)");
    }
    
    private void RunBothModels()
    {
        float t0 = Time.realtimeSinceStartup;

        Vector3 posBeforeCapture = geoAnchorController.PlayerTransform.position;
        var (bytes, origWidth, origHeight, success) = CaptureAndPreprocess();
        if (!success) return;

        Vector3 posAfterCapture = geoAnchorController.PlayerTransform.position;
        float movedDuringCapture = Vector3.Distance(posBeforeCapture, posAfterCapture);
        if (movedDuringCapture > maxAllowedMovementDuringCapture) return;

        float t1 = Time.realtimeSinceStartup;

        debugBoxes.Clear();

        float[] stockOutput = CoreMLBridge.RunInference(bytes, 640, 640, isCustom: false);
        float t2 = Time.realtimeSinceStartup; // stock 끝난 시점, 다시 분리

        float[] customOutput = CoreMLBridge.RunInference(bytes, 640, 640, isCustom: true);
        float t3 = Time.realtimeSinceStartup;

        Vector3 posAfterInference = geoAnchorController.PlayerTransform.position;
        float movedDuringInference = Vector3.Distance(posAfterCapture, posAfterInference);
        if (movedDuringInference > maxAllowedMovementDuringCapture) return;

        if (stockOutput != null)
            ProcessOutput(stockOutput, origWidth, origHeight, stockLabels, "stock");
        if (customOutput != null)
            ProcessOutput(customOutput, origWidth, origHeight, customLabels, "custom");

        DrawDebugMarkers();

        float t4 = Time.realtimeSinceStartup;
        PerformanceHUD.Instance?.ReportTiming((t1 - t0) * 1000f, (t2 - t1) * 1000f, (t3 - t2) * 1000f, (t4 - t3) * 1000f, (t4 - t0) * 1000f);
    }

    private void DrawDebugMarkers()
    {
        if (debugBoxes.Count == 0) return;

        Color32[] pixels = rotatedTex.GetPixels32();
        int w = rotatedTex.width;
        int h = rotatedTex.height;
        int thickness = Mathf.Max(w, h) / 150;

        foreach (var box in debugBoxes)
        {
            int x1 = Mathf.Clamp(Mathf.RoundToInt(box.x), 0, w - 1);
            int y1 = Mathf.Clamp(Mathf.RoundToInt(h - 1 - box.y), 0, h - 1);
            int x2 = Mathf.Clamp(Mathf.RoundToInt(box.x + box.width), 0, w - 1);
            int y2 = Mathf.Clamp(Mathf.RoundToInt(h - 1 - (box.y + box.height)), 0, h - 1);

            DrawThickLine(pixels, w, h, x1, y1, x2, y1, thickness);
            DrawThickLine(pixels, w, h, x1, y2, x2, y2, thickness);
            DrawThickLine(pixels, w, h, x1, y1, x1, y2, thickness);
            DrawThickLine(pixels, w, h, x2, y1, x2, y2, thickness);
        }

        rotatedTex.SetPixels32(pixels);
        rotatedTex.Apply();
    }

    private void DrawThickLine(Color32[] pixels, int w, int h, int x1, int y1, int x2, int y2, int thickness)
    {
        int minX = Mathf.Max(0, Mathf.Min(x1, x2) - thickness);
        int maxX = Mathf.Min(w - 1, Mathf.Max(x1, x2) + thickness);
        int minY = Mathf.Max(0, Mathf.Min(y1, y2) - thickness);
        int maxY = Mathf.Min(h - 1, Mathf.Max(y1, y2) + thickness);

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                pixels[y * w + x] = new Color32(255, 0, 255, 255);
            }
        }
    }

    private (byte[] bytes, int origWidth, int origHeight, bool success) CaptureAndPreprocess()
    {
        if (useTestPhoto)
        {
            return CaptureFromTestPhoto();
        }

        capturedCameraPosition = cameraManager.transform.position;
        capturedCameraRotation = cameraManager.transform.rotation;
        capturedAnchorSnapshot = geoAnchorController.CaptureSnapshot();

        capturedPlayerRot = geoAnchorController.CurrentPlayerRotation;   
        capturedPlayerPos = geoAnchorController.PlayerTransform.position; 
        
        // for recording to replay
        if (isRecording)
        {
            if (poseLogLines.Count == 0)
            {
                recordStartTime = Time.time;
                recordFrameIndex = 0;
                recordFolderPath = System.IO.Path.Combine(Application.persistentDataPath, $"Session_{System.DateTime.Now:yyyyMMdd_HHmmss}");
                System.IO.Directory.CreateDirectory(recordFolderPath);
            }

            float t = Time.time - recordStartTime;
            poseLogLines.Add($"{recordFrameIndex},{t:F3},{capturedPlayerPos.x:F4},{capturedPlayerPos.y:F4},{capturedPlayerPos.z:F4},{capturedPlayerRot.eulerAngles.x:F2},{capturedPlayerRot.eulerAngles.y:F2},{capturedPlayerRot.eulerAngles.z:F2}");

            // 실제 YOLO 입력 프레임을 그대로 저장
            byte[] jpgBytes = rotatedTex.EncodeToJPG(85);
            string framePath = System.IO.Path.Combine(recordFolderPath, $"frame_{recordFrameIndex:D5}.jpg");
            System.IO.File.WriteAllBytes(framePath, jpgBytes);

            recordFrameIndex++;
        }

        if (!cameraManager.TryAcquireLatestCpuImage(out XRCpuImage image))
            return (null, 0, 0, false);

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

    private (byte[] bytes, int origWidth, int origHeight, bool success) CaptureFromTestPhoto()
    {
        int origWidth = testPhotoTex.width;
        int origHeight = testPhotoTex.height;

        if (captureTex.width != origWidth || captureTex.height != origHeight)
            captureTex.Reinitialize(origWidth, origHeight);
        captureTex.SetPixels32(testPhotoTex.GetPixels32());
        captureTex.Apply();

        rotatedWidth = origHeight;
        rotatedHeight = origWidth;
        if (rotatedTex.width != rotatedWidth || rotatedTex.height != rotatedHeight)
            rotatedTex.Reinitialize(rotatedWidth, rotatedHeight);
        RotateInto(captureTex, rotatedTex);

        byte[] letterboxed = LetterboxUtil.ToLetterboxedBytes(rotatedTex, 640, out letterboxScale, out letterboxPadX, out letterboxPadY);

        // 진짜 AR 대신, 고정된 가짜 카메라 상태를 만들어서 사용
        capturedCameraPosition = Vector3.zero;
        capturedCameraRotation = Quaternion.Euler(simulatedPitchDegrees, 0f, 0f);
        capturedAnchorSnapshot = new GeoAnchorController.AnchorSnapshot
        {
            arTrackerPos = Vector3.zero,
            playerWorldPos = geoAnchorController.PlayerTransform.position, // 실제 GeoPlayer 위치는 그대로 사용
            yawOffsetDegrees = 0f
        };

        return (letterboxed, origWidth, origHeight, true);
    }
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

            float rotX1 = (x1 - letterboxPadX) / letterboxScale;
            float rotY1 = (y1 - letterboxPadY) / letterboxScale;
            float rotX2 = (x2 - letterboxPadX) / letterboxScale;
            float rotY2 = (y2 - letterboxPadY) / letterboxScale;

            Rect box = new Rect(rotX1, rotY1, rotX2 - rotX1, rotY2 - rotY1);

            debugBoxes.Add(box); // 이 줄 추가 - 크기 필터보다 먼저, 무조건 기록

            if (label == "truck" || label == "car")
            {
                Debug.Log($"[BBoxRaw] YOLO원본=({x1:F0},{y1:F0})-({x2:F0},{y2:F0}), letterboxPad=({letterboxPadX},{letterboxPadY}), scale={letterboxScale:F3}, 역변환후=({rotX1:F0},{rotY1:F0})-({rotX2:F0},{rotY2:F0}), rotatedTex크기=({rotatedWidth}x{rotatedHeight})");
            }

            float bboxDiagonal = Mathf.Sqrt(box.width * box.width + box.height * box.height);

            if (bboxDiagonal < 30f || bboxDiagonal > 900f) continue; // 상한선 추가 검토

            SpawnAtRaycastHit(box, origWidth, origHeight, label, conf, source); // source 추가
            
        }

        string maxLabel = maxConfClassId >= 0 && maxConfClassId < labels.Length ? labels[maxConfClassId] : $"class_{maxConfClassId}";
        float threshold = source == "stock" ? stockConfThreshold : customConfThreshold;
        Debug.Log($"[{source}] 프레임 최고conf: {maxLabel}={maxConf:F3} (threshold={threshold})");
    }

    private bool TryRaycastAtPoint(Vector2 unrotatedImagePoint, int origWidth, int origHeight, out Vector3 hitPosition, out float distance, out string hitJudgement)
    {
        hitPosition = Vector3.zero;
        distance = 0f;
        hitJudgement = "?";

        float screenX = (unrotatedImagePoint.y / origHeight) * Screen.width;
        float screenY = Screen.height - (unrotatedImagePoint.x / origWidth) * Screen.height;

        if (TouchPlacer.TryPlaceAtScreenPoint(new Vector2(screenX, screenY), terrainLayerMask, 17f, out Vector3 hitPos, out float dist))
        {
            hitJudgement = "땅";
            hitPosition = hitPos;
            distance = dist;
            return true;
        }
        return false;
    }

    private void SpawnAtRaycastHit(Rect box, int origWidth, int origHeight, string label, float conf, string source)
    {
        float extendedPixels = Mathf.Min(box.height * 0.08f, 20f);
        float[] sampleFractionsX = { 0.2f, 0.5f, 0.8f };
        List<Vector3> successfulHits = new List<Vector3>();
        List<float> successfulDistances = new List<float>();
        List<string> successfulJudgements = new List<string>(); // 새로 추가

        foreach (float frac in sampleFractionsX)
        {
            Vector2 rotPoint = new Vector2(box.x + box.width * frac, box.y + box.height);
            float unrotatedX = rotPoint.y;
            float unrotatedY = rotatedWidth - rotPoint.x;
            if (TryRaycastAtPoint(new Vector2(unrotatedX, unrotatedY), origWidth, origHeight, out Vector3 hitPos, out float dist, out string judgement))
            {
                successfulHits.Add(hitPos);
                successfulDistances.Add(dist);
                successfulJudgements.Add(judgement); // 새로 추가
            }
        }

        Vector2 extendedRotPoint = new Vector2(box.x + box.width * 0.5f, box.y + box.height + extendedPixels);
        float extUnrotatedX = extendedRotPoint.y;
        float extUnrotatedY = rotatedWidth - extendedRotPoint.x;
        if (TryRaycastAtPoint(new Vector2(extUnrotatedX, extUnrotatedY), origWidth, origHeight, out Vector3 extHitPos, out float extDist, out string extJudgement))
        {
            successfulHits.Add(extHitPos);
            successfulDistances.Add(extDist);
            successfulJudgements.Add(extJudgement); // 새로 추가
        }

        if (successfulHits.Count == 0) return;

        var sortedIndices = Enumerable.Range(0, successfulDistances.Count).OrderBy(i => successfulDistances[i]).ToList();
        int medianIdx = sortedIndices[sortedIndices.Count / 2];
        Vector3 chosenHit = successfulHits[medianIdx];
        float chosenDistance = successfulDistances[medianIdx];
        string chosenJudgement = successfulJudgements[medianIdx]; // 새로 추가

        if (successfulDistances.Count >= 2)
        {
            float maxSpread = successfulDistances.Max() - successfulDistances.Min();
            float spreadRatio = maxSpread / Mathf.Max(chosenDistance, 0.5f);
            if (spreadRatio > 1.5f) // source 구분 없이 통일, 훨씬 느슨하게
            {
                return;
            }
        }

        bool isStatic = IsStaticClass(label);
        float effectiveMaxDist = GetMaxDistanceForLabel(label, isStatic);

        if (chosenDistance > effectiveMaxDist) return;   
        if (chosenDistance < 1.5f) return;

        var (track, isNew) = worldTracker.Update(label, chosenHit, isStatic, geoAnchorController.PlayerTransform.position);

        float realWidth = (box.width / GetFocalLengthX()) * chosenDistance;
        float realHeight = (box.height / GetFocalLengthY()) * chosenDistance;
        ApplyTrackVisuals(track, isNew, label, conf, realWidth, chosenJudgement); // 마지막 인자 추가
    }

    private void ApplyTrackVisuals(WorldTrack track, bool isNew, string label, float conf, float realWidth, string hitJudgement)
    {
        float height = GetFixedHeightForLabel(label);
        float diameter = GetFixedDiameterForLabel(label);

        if (track.state != WorldTrackState.Confirmed)
        {
            return;
        }

        // 핵심: 아직 한 번도 스폰 안 됐다면, "충분히 가까워졌는지"까지 확인 (확신 후 배치)
        if (!track.visualsSpawned)
        {
            float distToPlayerNow = Vector3.Distance(track.position, geoAnchorController.PlayerTransform.position);
            float spawnDistanceThreshold = IsStaticClass(label) ? 5f : 10f;

            if (distToPlayerNow > spawnDistanceThreshold)
            {
                return; // 아직 멀어서, 계속 조용히 관찰만 함
            }

            track.visualsSpawned = true;
            if (cylinderPrefab == null) return;

            Vector3 rayDirNormalized = (track.position - geoAnchorController.PlayerTransform.position).normalized;
            float pushDist = GetPushDistance(label, diameter);
            Vector3 adjustedCenter = track.position + rayDirNormalized * pushDist;

            GameObject instance = Instantiate(cylinderPrefab, adjustedCenter + Vector3.up * (height / 2f), Quaternion.identity);
            foreach (Transform child in instance.GetComponentsInChildren<Transform>(true))
            {
                child.gameObject.layer = LayerMask.NameToLayer("SpawnedHazards");
            }
            instance.transform.localScale = new Vector3(diameter, height, diameter);
            instance.name = $"{label}_{track.id}";

            Renderer renderer = instance.GetComponentInChildren<Renderer>();
            if (renderer != null) renderer.material.color = GetColorForLabel(label);

            GameObject labelObj = new GameObject("Label");
            labelObj.transform.position = adjustedCenter + Vector3.up * (height / 2f + 0.3f);

            float distToPlayer = Vector3.Distance(adjustedCenter, geoAnchorController.PlayerTransform.position);
            string labelText = $"{label}\nid: {track.id}, {distToPlayer:F1}m";

            TextMesh mainText = CreateOutlinedLabel(labelObj.transform, Vector3.zero);
            mainText.text = labelText;
            shadowLabelRef.text = labelText;

            track.instance = instance;
            track.labelObj = labelObj;
            track.labelText = mainText;
            track.shadowLabelText = shadowLabelRef;
            return;
        }

        // 이미 만들어진 것 - 위치만 갱신 (크기는 절대 안 바뀜)
        if (!(track.isStatic && track.positionConfirmed) && !track.BehavesStatic)
        {
            Vector3 rayDirNormalized = (track.position - geoAnchorController.PlayerTransform.position).normalized;
            float pushDist = GetPushDistance(label, diameter);
            Vector3 adjustedCenter = track.position + rayDirNormalized * pushDist;
            track.instance.transform.position = adjustedCenter + Vector3.up * (height / 2f);
        }

        if (track.isStatic && track.hitCount >= staticConfirmHitCount)
        {
            track.positionConfirmed = true;
        }

        track.labelObj.transform.position = track.instance.transform.position + Vector3.up * (height / 2f + 0.3f);

        float distToPlayerUpdate = Vector3.Distance(track.instance.transform.position, geoAnchorController.PlayerTransform.position);
        string updatedText = $"{label}\nid: {track.id}, {distToPlayerUpdate:F1}m";
        track.labelText.text = updatedText;
        if (track.shadowLabelText != null) track.shadowLabelText.text = updatedText;
    }

    private float Median(IEnumerable<float> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2f : sorted[mid];
    }

    private TextMesh CreateOutlinedLabel(Transform parent, Vector3 localPos)
    {
        // 그림자(테두리 역할) - 살짝 어긋난 위치에 검은색으로 먼저
        GameObject shadowObj = new GameObject("LabelShadow");
        shadowObj.transform.SetParent(parent, false);
        shadowObj.transform.localPosition = localPos + new Vector3(0.02f, -0.02f, 0f);
        TextMesh shadowMesh = shadowObj.AddComponent<TextMesh>();
        shadowMesh.fontSize = 24;
        shadowMesh.characterSize = 0.05f;
        shadowMesh.anchor = TextAnchor.LowerCenter;
        shadowMesh.alignment = TextAlignment.Center;
        shadowMesh.color = Color.black;
        shadowObj.AddComponent<BillboardLabel>();

        // 실제 글씨 - 흰색, 그림자보다 앞에
        GameObject mainObj = new GameObject("LabelMain");
        mainObj.transform.SetParent(parent, false);
        mainObj.transform.localPosition = localPos;
        TextMesh mainMesh = mainObj.AddComponent<TextMesh>();
        mainMesh.fontSize = 24;
        mainMesh.characterSize = 0.05f;
        mainMesh.anchor = TextAnchor.LowerCenter;
        mainMesh.alignment = TextAlignment.Center;
        mainMesh.color = Color.white;
        mainObj.AddComponent<BillboardLabel>();

        // 렌더링 순서 보정 - 그림자가 먼저, 글씨가 나중에 그려지게
        shadowMesh.GetComponent<Renderer>().sortingOrder = 0;
        mainMesh.GetComponent<Renderer>().sortingOrder = 1;

        shadowLabelRef = shadowMesh; // 갱신할 때 같이 움직이려고 참조 저장
        return mainMesh;
    }

    private float GetFocalLengthX()
    {
        cameraManager.TryGetIntrinsics(out XRCameraIntrinsics intrinsics);
        return intrinsics.focalLength.x;
    }
    private float GetFocalLengthY()
    {
        cameraManager.TryGetIntrinsics(out XRCameraIntrinsics intrinsics);
        return intrinsics.focalLength.y;
    }

    void OnDestroy()
    {
        if (convertBuffer.IsCreated) convertBuffer.Dispose();
        if (rotateDstBuffer.IsCreated) rotateDstBuffer.Dispose();
        if (captureTex != null) Destroy(captureTex);
        if (rotatedTex != null) Destroy(rotatedTex);
    }
}