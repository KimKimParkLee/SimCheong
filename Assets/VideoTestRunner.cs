using UnityEngine;
using System.Collections.Generic;

[System.Serializable]
public class VideoFrameData
{
    public int frameIndex;
    public int photoWidth, photoHeight;
    public List<TestDetection> detections;
}

[System.Serializable]
public class VideoTestData
{
    public float fps;
    public float assumedPitchDegrees;
    public List<VideoFrameData> frames;
}

public class VideoTestRunner : MonoBehaviour
{
    [SerializeField] private TextAsset videoJsonFile;
    [SerializeField] private GameObject cylinderPrefab;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private float cameraHeight = 1.6f;
    [SerializeField] private float assumedFovDegrees = 65f;
    [SerializeField] private float walkSpeed = 1.4f; // 사람 걷는 속도(m/s)
    [SerializeField] private GameObject playerMarkerPrefab; // 눈에 띄는 색의 캡슐/구 등
    private GameObject playerMarkerInstance;

    private VideoTestData data;
    private WorldTracker worldTracker = new WorldTracker();
    private float focalLengthPx;
    private float pitchRad;

    private Vector3 capturedPlayerPos;
    private Quaternion capturedPlayerRot;
    private bool poseSnapshotTaken = false;

    private float playbackStartTime;
    private int lastProcessedFrame = -1;

    void Start()
    {
        if (playerMarkerPrefab != null)
        {
            playerMarkerInstance = Instantiate(playerMarkerPrefab);
        }
        data = JsonUtility.FromJson<VideoTestData>(videoJsonFile.text);
        pitchRad = data.assumedPitchDegrees * Mathf.Deg2Rad;
        playbackStartTime = Time.time;
        Debug.Log($"[VideoTest] {data.frames.Count}개 프레임 로드, fps={data.fps}");
    }

    void Update()
    {
        if (!poseSnapshotTaken)
        {
            capturedPlayerPos = geoAnchorController.PlayerTransform.position;
            capturedPlayerRot = geoAnchorController.PlayerTransform.rotation;
            poseSnapshotTaken = true;
            playbackStartTime = Time.time;
        }

        float elapsed = Time.time - playbackStartTime;
        int currentFrame = Mathf.FloorToInt(elapsed * data.fps);

        if (currentFrame >= data.frames.Count) return; // 영상 끝
        if (currentFrame == lastProcessedFrame) return; // 이미 처리한 프레임
        lastProcessedFrame = currentFrame;

        VideoFrameData frame = data.frames[currentFrame];
        focalLengthPx = frame.photoWidth / (2f * Mathf.Tan(assumedFovDegrees * 0.5f * Mathf.Deg2Rad));

        // 핵심: 걸은 시간만큼, 원래 보던 방향으로 카메라가 전진했다고 가정 (회전은 그대로 고정)
        float traveledDistance = walkSpeed * elapsed;
        Vector3 currentCameraPos = capturedPlayerPos + capturedPlayerRot * Vector3.forward * traveledDistance;

        if (playerMarkerInstance != null)
        {
            playerMarkerInstance.transform.position = currentCameraPos;
            playerMarkerInstance.transform.rotation = capturedPlayerRot;
        }

        foreach (var det in frame.detections)
        {
            float bottomX = (det.x1 + det.x2) / 2f;
            float bottomY = det.y2;

            if (TryComputeLocalGroundPosition(bottomX, bottomY, frame.photoWidth, frame.photoHeight, out Vector3 localGroundPos))
            {
                Vector3 finalWorldPos = currentCameraPos + capturedPlayerRot * localGroundPos;
                var (track, isNew) = worldTracker.Update(det.label, finalWorldPos, isStatic: IsStaticLabel(det.label), currentCameraPos);
                ApplyVisuals(track, isNew, det.label);
            }
        }
    }

    private bool IsStaticLabel(string label)
    {
        return label != "person" && label != "Person" && label != "car" && label != "Car";
    }

    private bool TryComputeLocalGroundPosition(float pixelX, float pixelY, int imgWidth, int imgHeight, out Vector3 localPos)
    {
        localPos = Vector3.zero;
        float principalX = imgWidth / 2f;
        float principalY = imgHeight / 2f;

        float xNdc = (pixelX - principalX) / focalLengthPx;
        float yNdc = (pixelY - principalY) / focalLengthPx;

        Vector3 dirCam = new Vector3(xNdc, -yNdc, 1f).normalized;

        float cosP = Mathf.Cos(pitchRad);
        float sinP = Mathf.Sin(pitchRad);
        float dirY = dirCam.y * cosP - dirCam.z * sinP;
        float dirZ = dirCam.y * sinP + dirCam.z * cosP;
        Vector3 dirWorld = new Vector3(dirCam.x, dirY, dirZ);

        if (dirWorld.y >= -0.001f) return false;

        float t = -cameraHeight / dirWorld.y;
        localPos = new Vector3(dirWorld.x * t, 0f, dirWorld.z * t);
        return true;
    }

    private float GetHeightForLabel(string label)
    {
        switch (label)
        {
            case "person": return 1.7f;
            case "car": return 1.5f;
            case "Bollard": return 0.8f;
            case "Kickboard": return 1.0f;
            default: return 1.0f;
        }
    }

    private Color GetColorForLabel(string label)
    {
        switch (label)
        {
            case "person": return Color.yellow;
            case "car": return Color.blue;
            case "Bollard": return Color.black;
            case "Kickboard": return Color.green;
            default: return Color.gray;
        }
    }

    private void ApplyVisuals(WorldTrack track, bool isNew, string label)
    {
        float height = GetHeightForLabel(label);

        if (isNew)
        {
            if (cylinderPrefab == null) return;
            GameObject instance = Instantiate(cylinderPrefab, track.position + Vector3.up * (height / 2f), Quaternion.identity);
            instance.transform.localScale = new Vector3(0.3f, height, 0.3f);
            instance.name = $"{label}_{track.id}";

            Renderer rend = instance.GetComponentInChildren<Renderer>();
            if (rend != null) rend.material.color = GetColorForLabel(label);

            GameObject labelObj = new GameObject("Label");
            labelObj.transform.SetParent(instance.transform);
            labelObj.transform.localPosition = Vector3.up * (height / 2f + 0.3f);
            TextMesh tm = labelObj.AddComponent<TextMesh>();
            tm.text = $"{label}\nid:{track.id}";
            tm.characterSize = 0.1f;
            tm.anchor = TextAnchor.LowerCenter;

            track.instance = instance;
            track.labelText = tm;
        }
        else if (track.instance != null)
        {
            track.instance.transform.position = track.position + Vector3.up * (height / 2f);
        }
    }
}