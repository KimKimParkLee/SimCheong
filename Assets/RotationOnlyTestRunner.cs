using UnityEngine;
using System.Collections.Generic;

public class RotationOnlyTestRunner : MonoBehaviour
{
    [SerializeField] private TextAsset videoJsonFile; // 버스 영상으로 뽑은 detections.json
    [SerializeField] private GameObject cylinderPrefab;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private float cameraHeight = 1.6f;
    [SerializeField] private float assumedFovDegrees = 65f;

    // 핵심: 위치는 고정, 방향만 시간에 따라 변함 (실제 시나리오 그대로)
    [SerializeField] private float rotationStartTime = 2f;   // 몇 초부터 고개 돌리기 시작할지
    [SerializeField] private float rotationDuration = 1f;    // 얼마나 빠르게 돌릴지
    [SerializeField] private float rotationAmountDeg = 45f;  // 왼쪽으로 몇 도

    private VideoTestData data;
    private WorldTracker worldTracker = new WorldTracker();
    private float focalLengthPx;
    private Vector3 fixedPlayerPos;
    private Quaternion basePlayerRot;
    private bool poseSnapshotTaken = false;
    private float playbackStartTime;
    private int lastProcessedFrame = -1;

    void Start()
    {
        data = JsonUtility.FromJson<VideoTestData>(videoJsonFile.text);
        playbackStartTime = Time.time;
    }

    void Update()
    {
        if (!poseSnapshotTaken)
        {
            fixedPlayerPos = geoAnchorController.PlayerTransform.position; // 위치는 절대 안 바뀜 (제자리)
            basePlayerRot = geoAnchorController.PlayerTransform.rotation;
            poseSnapshotTaken = true;
            playbackStartTime = Time.time;
        }

        float elapsed = Time.time - playbackStartTime;
        int currentFrame = Mathf.FloorToInt(elapsed * data.fps);
        if (currentFrame >= data.frames.Count) return;
        if (currentFrame == lastProcessedFrame) return;
        lastProcessedFrame = currentFrame;

        // 현재 시각 기준, 고개가 몇 도 돌아가 있어야 하는지 계산
        float rotationProgress = Mathf.Clamp01((elapsed - rotationStartTime) / rotationDuration);
        float currentYawDelta = -rotationAmountDeg * rotationProgress; // 왼쪽 = 음수

        Quaternion currentPlayerRot = basePlayerRot * Quaternion.Euler(0f, currentYawDelta, 0f);

        VideoFrameData frame = data.frames[currentFrame];
        focalLengthPx = frame.photoWidth / (2f * Mathf.Tan(assumedFovDegrees * 0.5f * Mathf.Deg2Rad));

        foreach (var det in frame.detections)
        {
            float bottomX = (det.x1 + det.x2) / 2f;
            float bottomY = det.y2;

            if (TryComputeLocalGroundPosition(bottomX, bottomY, frame.photoWidth, frame.photoHeight, out Vector3 localGroundPos))
            {
                // 실제 파이프라인과 동일한 방식: "그 순간의" 회전을 그대로 곱함
                Vector3 finalWorldPos = fixedPlayerPos + currentPlayerRot * localGroundPos;
                var (track, isNew) = worldTracker.Update(det.label, finalWorldPos, isStatic: false, fixedPlayerPos);
                ApplyVisuals(track, isNew, det.label);
            }
        }

        Debug.Log($"[RotationTest] t={elapsed:F1}s, yawDelta={currentYawDelta:F1}도, 트랙수={CountActiveTracks()}");
    }

    private int CountActiveTracks()
    {
        // 간단 카운트용 - WorldTracker에 별도 접근자 없으면 생략 가능
        return 0;
    }

    private bool TryComputeLocalGroundPosition(float pixelX, float pixelY, int imgWidth, int imgHeight, out Vector3 localPos)
    {
        localPos = Vector3.zero;
        float principalX = imgWidth / 2f;
        float principalY = imgHeight / 2f;

        float xNdc = (pixelX - principalX) / focalLengthPx;
        float yNdc = (pixelY - principalY) / focalLengthPx;

        Vector3 dirCam = new Vector3(xNdc, -yNdc, 1f).normalized;

        if (dirCam.y >= -0.001f) return false;

        float t = -cameraHeight / dirCam.y;
        localPos = new Vector3(dirCam.x * t, 0f, dirCam.z * t);
        return true;
    }

    private void ApplyVisuals(WorldTrack track, bool isNew, string label)
    {
        if (isNew)
        {
            if (cylinderPrefab == null) return;
            GameObject instance = Instantiate(cylinderPrefab, track.position, Quaternion.identity);
            instance.transform.localScale = new Vector3(0.3f, 1.5f, 0.3f);
            instance.name = $"{label}_{track.id}";

            GameObject labelObj = new GameObject("Label");
            labelObj.transform.SetParent(instance.transform);
            labelObj.transform.localPosition = Vector3.up * 1.0f;
            TextMesh tm = labelObj.AddComponent<TextMesh>();
            tm.text = $"{label}\nid:{track.id}";
            tm.characterSize = 0.1f;
            tm.anchor = TextAnchor.LowerCenter;

            track.instance = instance;
            track.labelText = tm;
        }
        else if (track.instance != null)
        {
            track.instance.transform.position = track.position;
        }
    }
}