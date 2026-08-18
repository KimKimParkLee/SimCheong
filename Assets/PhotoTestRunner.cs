using UnityEngine;
using System.Collections.Generic;

[System.Serializable]
public class TestDetection
{
    public string label;
    public float conf;
    public float x1, y1, x2, y2;
}

[System.Serializable]
public class TestDetectionData
{
    public int photoWidth;
    public int photoHeight;
    public float assumedPitchDegrees;
    public List<TestDetection> detections;
}

public class PhotoTestRunner : MonoBehaviour
{
    [SerializeField] private TextAsset detectionsJsonFile; // detections.json 파일을 여기 드래그
    [SerializeField] private GameObject cylinderPrefab;
    [SerializeField] private float cameraHeight = 1.6f;
    [SerializeField] private float assumedFovDegrees = 65f;
    [SerializeField] private float refreshInterval = 0.3f;
    [SerializeField] private GeoAnchorController geoAnchorController;

    private TestDetectionData data;
    private WorldTracker worldTracker = new WorldTracker();
    private float focalLengthPx;
    private float pitchRad;
    private float nextRunTime;
    private Vector3 capturedPlayerPos;
    private Quaternion capturedPlayerRot;
    private bool poseSnapshotTaken = false;

    void Start()
    {
        data = JsonUtility.FromJson<TestDetectionData>(detectionsJsonFile.text);
        focalLengthPx = data.photoWidth / (2f * Mathf.Tan(assumedFovDegrees * 0.5f * Mathf.Deg2Rad));
        pitchRad = data.assumedPitchDegrees * Mathf.Deg2Rad;
        Debug.Log($"[PhotoTest] {data.detections.Count}개 탐지 결과 로드, focalLength={focalLengthPx:F1}px");
    }

    void Update()
    {
        if (!poseSnapshotTaken)
        {
            capturedPlayerPos = geoAnchorController.PlayerTransform.position;
            capturedPlayerRot = geoAnchorController.PlayerTransform.rotation;
            poseSnapshotTaken = true;
            Debug.Log($"[PhotoTest] 촬영 시점 스냅샷 고정: pos={capturedPlayerPos}, rot={capturedPlayerRot.eulerAngles}");
        }

        if (Time.time < nextRunTime) return;
        nextRunTime = Time.time + refreshInterval;

        foreach (var det in data.detections)
        {
            float bottomX = (det.x1 + det.x2) / 2f;
            float bottomY = det.y2;

            if (TryComputeGroundPosition(bottomX, bottomY, out Vector3 localGroundPos))
            {
                // 고정된 스냅샷만 사용 - 이후 플레이어가 어디로 움직이든 영향 안 받음
                Vector3 finalWorldPos = capturedPlayerPos + capturedPlayerRot * localGroundPos;

                var (track, isNew) = worldTracker.Update(det.label, finalWorldPos, isStatic: true, capturedPlayerPos);
                ApplyVisuals(track, isNew, det.label);
            }
        }
    }

    private bool TryComputeGroundPosition(float pixelX, float pixelY, out Vector3 worldPos)
    {
        worldPos = Vector3.zero;

        float principalX = data.photoWidth / 2f;
        float principalY = data.photoHeight / 2f;

        float xNdc = (pixelX - principalX) / focalLengthPx;
        float yNdc = (pixelY - principalY) / focalLengthPx;

        Vector3 dirCam = new Vector3(xNdc, -yNdc, 1f).normalized;

        // pitch만큼 회전 (수평 기준 아래로 기울임)
        float cosP = Mathf.Cos(pitchRad);
        float sinP = Mathf.Sin(pitchRad);
        float dirY = dirCam.y * cosP - dirCam.z * sinP;
        float dirZ = dirCam.y * sinP + dirCam.z * cosP;
        Vector3 dirWorld = new Vector3(dirCam.x, dirY, dirZ);

        if (dirWorld.y >= -0.001f) return false;

        float t = -cameraHeight / dirWorld.y;
        worldPos = new Vector3(dirWorld.x * t, 0f, dirWorld.z * t);
        return true;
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

    private float GetHeightForLabel(string label)
    {
        switch (label)
        {
            case "person": return 1.7f;
            case "car": return 1.5f;
            case "Bollard": return 0.8f;
            case "Pillar": return 1.8f;
            case "Stairs": return 0.3f;
            case "Kickboard": return 1.0f;
            case "bicycle": case "Bike": return 1.1f;
            case "motorcycle": return 1.3f;
            case "truck": return 2.2f;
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
            case "Stairs": return Color.red;
            default: return Color.gray;
        }
    }
}