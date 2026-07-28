using UnityEngine;
 
using Unity.Collections;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using System.Collections.Generic;

public class OnDeviceDetector : MonoBehaviour
{
    [Header("Stock 모델 (COCO 클래스)")]
    [SerializeField] private Unity.InferenceEngine.ModelAsset stockModelAsset;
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
        "traffic light", "fire hydrant", "stop sign", "parking meter",
        "bench", "dog", "cat", "backpack", "umbrella", "suitcase", "potted plant"
    };

    [Header("Custom 모델 (9클래스)")]
    [SerializeField] private Unity.InferenceEngine.ModelAsset customModelAsset;
    private readonly string[] customLabels = {
        "Bike", "Bollard", "Car", "Curb", "Hole",
        "Kickboard", "Person", "Pillar", "Stairs"
    };

    [SerializeField] private ARCameraManager cameraManager;
    [SerializeField] private ARRaycastManager raycastManager;
    [SerializeField] private GameObject cylinderPrefab; // 클래스 무관, 원기둥 하나로 통일
    [SerializeField] private float safetyMargin = 1.2f; // 실제보다 살짝 크게 - 회피 여유 확보

    [SerializeField] private float inferInterval = 0.3f;

    [SerializeField] private float stockConfThreshold = 0.7f;
    [SerializeField] private float customConfThreshold = 0.5f;

    [SerializeField] private GeoAnchorController geoAnchorController; 

    [SerializeField] private PrefabManager prefabManager;

    [SerializeField] private SimpleLogOverlay logOverlay;

    private class TrackedDetection
    {
        public GameObject instance;
        public GameObject labelObj;
        public TextMesh label;
        public float lastSeenTime;
    }

    private readonly List<TrackedDetection> trackedObjects = new List<TrackedDetection>();
    private const float mergeDistance = 1.5f;
    private const float staleTimeout = 60.0f;

    private Unity.InferenceEngine.Worker stockWorker;
    private Unity.InferenceEngine.Worker customWorker;
    private float nextInferTime;
    private static readonly List<ARRaycastHit> hits = new List<ARRaycastHit>();

    void Start()
    {
        logOverlay?.AddLine("오버레이 테스트 - 이게 보이면 정상");
        stockWorker = new Unity.InferenceEngine.Worker(Unity.InferenceEngine.ModelLoader.Load(stockModelAsset), Unity.InferenceEngine.BackendType.GPUCompute);
        customWorker = new Unity.InferenceEngine.Worker(Unity.InferenceEngine.ModelLoader.Load(customModelAsset), Unity.InferenceEngine.BackendType.GPUCompute);
    }

    void Update()
    {
        if (Time.time < nextInferTime) return;
        nextInferTime = Time.time + inferInterval;
        RunInference();

        // 오래 안 보인 트랙은 삭제
        trackedObjects.RemoveAll(t =>
        {
            if (t.instance == null) return true;
            if (Time.time - t.lastSeenTime > staleTimeout)
            {
                Destroy(t.instance);
                if (t.labelObj != null) Destroy(t.labelObj);
                return true;
            }
            return false;
        });
    }

    private Texture2D RotateTexture90CW(Texture2D original)
    {
        int w = original.width;
        int h = original.height;
        Color32[] src = original.GetPixels32();
        Color32[] dst = new Color32[w * h];

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int dstX = h - 1 - y;
                int dstY = x;
                dst[dstY * h + dstX] = src[y * w + x];
            }
        }

        Texture2D rotated = new Texture2D(h, w, original.format, false);
        rotated.SetPixels32(dst);
        rotated.Apply();
        return rotated;
    }
    private void SpawnOrUpdate(Vector3 worldPos, string label, float conf, float realWidth, float realHeight)
    {
        trackedObjects.RemoveAll(t => t.instance == null);

        float diameter = Mathf.Max(realWidth, 0.3f) * safetyMargin;
        float height = Mathf.Max(realHeight, 0.3f);

        foreach (var t in trackedObjects)
        {
            if (t.instance.name.StartsWith(label) && Vector3.Distance(t.instance.transform.position, worldPos) < mergeDistance)
            {
                t.instance.transform.position = worldPos;
                t.instance.transform.localScale = new Vector3(diameter, height, diameter);
                t.labelObj.transform.position = worldPos + Vector3.up * (height / 2f + 0.3f);
                t.lastSeenTime = Time.time;
                t.label.text = $"{label}\nconf={conf:F2}";
                return;
            }
        }

        if (cylinderPrefab == null) return;

        GameObject instance = Instantiate(cylinderPrefab, worldPos, Quaternion.identity);
        instance.transform.localScale = new Vector3(diameter, height, diameter);
        instance.name = $"{label}_{Time.frameCount}";

        Renderer renderer = instance.GetComponentInChildren<Renderer>();
        if (renderer != null)
        {
            renderer.material.color = GetColorForLabel(label);
        }

        GameObject labelObj = new GameObject("Label");
        labelObj.transform.position = worldPos + Vector3.up * (height / 2f + 0.3f);

        TextMesh textMesh = labelObj.AddComponent<TextMesh>();
        textMesh.text = $"{label}\nconf={conf:F2}";
        textMesh.fontSize = 48;
        textMesh.characterSize = 0.1f;
        textMesh.anchor = TextAnchor.LowerCenter;
        textMesh.alignment = TextAlignment.Center;
        textMesh.color = Color.white;

        labelObj.AddComponent<BillboardLabel>();

        trackedObjects.Add(new TrackedDetection
        {
            instance = instance,
            labelObj = labelObj,
            label = textMesh,
            lastSeenTime = Time.time
        });
    }

    private Color GetColorForLabel(string label)
    {
        switch (label)
        {
            case "person": return Color.yellow;
            case "car": return Color.blue;
            case "Bollard": return Color.black;
            case "curb": return Color.gray;
            case "hole": return Color.gray;
            case "kickboard": return Color.green;
            case "pillar": return Color.gray;
            case "stairs": return Color.red;
            case "bike": return Color.orange;
            case "animal": return Color.brown;
            case "traffic light": return Color.gray;
            case "fire hydrant": return Color.red;
            case "obstacle": return Color.gray;
            // 필요한 클래스 계속 추가
            default: return Color.white;
        }
    }

    private void RunInference()
    {
        if (!cameraManager.TryAcquireLatestCpuImage(out XRCpuImage image)) return;

        int origWidth = image.width;
        int origHeight = image.height;
        Texture2D tex;

        using (image)
        {
            var conversionParams = new XRCpuImage.ConversionParams
            {
                inputRect = new RectInt(0, 0, image.width, image.height),
                outputDimensions = new Vector2Int(640, 640),
                outputFormat = TextureFormat.RGB24,
                transformation = XRCpuImage.Transformation.MirrorY
            };

            var buffer = new NativeArray<byte>(image.GetConvertedDataSize(conversionParams), Allocator.Temp);
            image.Convert(conversionParams, buffer);

            tex = new Texture2D(640, 640, TextureFormat.RGB24, false);
            tex.LoadRawTextureData(buffer);
            tex.Apply();
            buffer.Dispose();

            Texture2D rotatedTex = RotateTexture90CW(tex);
            Destroy(tex);
            tex = rotatedTex;
        }

        using Unity.InferenceEngine.Tensor<float> input = Unity.InferenceEngine.TextureConverter.ToTensor(tex, 640, 640, 3);

        stockWorker.Schedule(input);
        var stockOutput = stockWorker.PeekOutput() as Unity.InferenceEngine.Tensor<float>;
        ProcessOutput(stockOutput, origWidth, origHeight, stockLabels, "stock");

        customWorker.Schedule(input);
        var customOutput = customWorker.PeekOutput() as Unity.InferenceEngine.Tensor<float>;
        ProcessOutput(customOutput, origWidth, origHeight, customLabels, "custom");

        Destroy(tex);
    }

    private void ProcessOutput(Unity.InferenceEngine.Tensor<float> output, int origWidth, int origHeight, string[] labels, string source)
    {
        var data = output.DownloadToArray();
        int numDetections = output.shape[1];
        int stride = output.shape[2];

        float scaleX = origWidth / 640f;
        float scaleY = origHeight / 640f;

        for (int i = 0; i < numDetections; i++)
        {
            int baseIdx = i * stride;
            float conf = data[baseIdx + 4];
            float confThreshold = source == "stock" ? stockConfThreshold : customConfThreshold;
            if (conf < confThreshold) continue;

            float x1 = data[baseIdx + 0];
            float y1 = data[baseIdx + 1];
            float x2 = data[baseIdx + 2];
            float y2 = data[baseIdx + 3];
            int classId = Mathf.RoundToInt(data[baseIdx + 5]);

            string label = classId >= 0 && classId < labels.Length ? labels[classId] : $"{source}_class_{classId}";

            // 이 줄 추가: stock 모델일 때만, 관심 없는 클래스는 건너뜀
            if (source == "stock" && !relevantStockLabels.Contains(label)) continue;

            Rect box = new Rect(x1 * scaleX, y1 * scaleY, (x2 - x1) * scaleX, (y2 - y1) * scaleY);
            Vector2 bottomCenter = new Vector2(box.x + box.width / 2f, box.y + box.height);

            Debug.Log($"[{source}] {label} conf={conf:F2} box=({x1:F0},{y1:F0},{x2:F0},{y2:F0})");

            Vector2 bottomCenterInImage = new Vector2(
                (x1 + x2) / 2f * (origWidth / 640f),
                y2 * (origHeight / 640f)
            );

            float unrotatedX = bottomCenter.y;
            float unrotatedY = origWidth - bottomCenter.x;
            Vector2 unrotatedPoint = new Vector2(unrotatedX, unrotatedY);
            
            SpawnAtRaycastHit(unrotatedPoint, origWidth, origHeight, label, conf, box.width, box.height);
        }
    }

    private void SpawnAtRaycastHit(Vector2 imagePixelPoint, int imageWidth, int imageHeight, string label, float conf, float bboxPixelWidth, float bboxPixelHeight)
    {
        if (!cameraManager.TryGetIntrinsics(out XRCameraIntrinsics intrinsics)) return;

        float rawY = imageHeight - imagePixelPoint.y;
        float x = (imagePixelPoint.x - intrinsics.principalPoint.x) / intrinsics.focalLength.x;
        float y = (rawY - intrinsics.principalPoint.y) / intrinsics.focalLength.y;

        Vector3 rayDirCameraSpace = new Vector3(x, -y, 1f).normalized;
        Vector3 rayDirWorld = cameraManager.transform.TransformDirection(rayDirCameraSpace);
        Ray ray = new Ray(cameraManager.transform.position, rayDirWorld);

        // Raycast 실패하면 여기서 그냥 끝 - 아무것도 그리지 않음
        if (!raycastManager.Raycast(ray, hits, TrackableType.PlaneWithinPolygon))
        {
            return;
        }

        Vector3 arLocalHitPosition = hits[0].pose.position;
        float distance = Vector3.Distance(cameraManager.transform.position, arLocalHitPosition);

        // 핀홀 카메라 모델로 실제 물리적 크기 역산: (픽셀크기 / 초점거리) × 거리 = 실제 크기(m)
        float realWidth = (bboxPixelWidth / intrinsics.focalLength.x) * distance;
        float realHeight = (bboxPixelHeight / intrinsics.focalLength.y) * distance;

        Vector3 worldPos = geoAnchorController.ConvertArLocalOffsetToWorld(arLocalHitPosition);
        SpawnOrUpdate(worldPos, label, conf, realWidth, realHeight);
    }

    void OnDestroy()
    {
        stockWorker?.Dispose();
        customWorker?.Dispose();
    }
}