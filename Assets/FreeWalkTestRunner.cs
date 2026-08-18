using UnityEngine;
using System.Collections.Generic;

public class FreeWalkTestRunner : MonoBehaviour
{
    [SerializeField] private TextAsset replayJsonFile;
    [SerializeField] private GameObject cylinderPrefab;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private GameObject playerMarkerPrefab;
    [SerializeField] private Camera freeLookCamera; // 재생 끝난 뒤 자유롭게 조작할 카메라

    private ReplayData data;
    private WorldTracker worldTracker = new WorldTracker();
    private float focalLengthPx;
    private Vector3 startPlayerPos;
    private Quaternion startPlayerRot;
    private bool poseSnapshotTaken = false;
    private float playbackStartTime;
    private int lastProcessedFrame = -1;
    private GameObject playerMarkerInstance;
    private bool replayFinished = false;

    void Start()
    {
        data = JsonUtility.FromJson<ReplayData>(replayJsonFile.text);
        playbackStartTime = Time.time;

        if (playerMarkerPrefab != null)
        {
            playerMarkerInstance = Instantiate(playerMarkerPrefab);
        }

        if (freeLookCamera != null)
        {
            freeLookCamera.gameObject.SetActive(false); // 재생 중엔 꺼둠
        }
    }

    void Update()
    {
        if (replayFinished) return; // 재생 끝나면 이 스크립트는 더 이상 아무것도 안 함

        if (!poseSnapshotTaken)
        {
            startPlayerPos = geoAnchorController.PlayerTransform.position;
            startPlayerRot = geoAnchorController.PlayerTransform.rotation;
            poseSnapshotTaken = true;
            playbackStartTime = Time.time;
        }

        float elapsed = Time.time - playbackStartTime;

        // 현재 시각 이하의 프레임들 중, 아직 처리 안 한 것들을 순서대로 처리
        while (lastProcessedFrame + 1 < data.frames.Count &&
               data.frames[lastProcessedFrame + 1].time <= elapsed)
        {
            lastProcessedFrame++;
            ProcessFrame(data.frames[lastProcessedFrame]);
        }

        // 마지막 프레임까지 다 처리했으면 재생 종료 -> 자유 이동 전환
        if (lastProcessedFrame >= data.frames.Count - 1 && !replayFinished)
        {
            FinishReplay();
        }
    }

    private void ProcessFrame(ReplayFrame frame)
    {
        // 녹화 당시의 상대 위치/회전을, 시작 위치 기준으로 월드에 반영
        Vector3 recordedPos = new Vector3(frame.pos[0], frame.pos[1], frame.pos[2]);
        Quaternion recordedRot = Quaternion.Euler(frame.rot[0], frame.rot[1], frame.rot[2]);

        // 첫 프레임의 기록된 pose를 기준(원점)으로 삼아, 시작 위치/방향에 상대적으로 맞춤
        if (lastProcessedFrame == 0)
        {
            recordedStartPos = recordedPos;
            recordedStartRot = recordedRot;
        }

        Vector3 deltaPos = recordedPos - recordedStartPos;
        Quaternion deltaRot = Quaternion.Inverse(recordedStartRot) * recordedRot;

        Vector3 currentPos = startPlayerPos + startPlayerRot * deltaPos;
        Quaternion currentRot = startPlayerRot * deltaRot;

        if (playerMarkerInstance != null)
        {
            playerMarkerInstance.transform.position = currentPos;
            playerMarkerInstance.transform.rotation = currentRot;
        }

        focalLengthPx = frame.photoWidth / (2f * Mathf.Tan(65f * 0.5f * Mathf.Deg2Rad));

        foreach (var det in frame.detections)
        {
            float bottomX = (det.x1 + det.x2) / 2f;
            float bottomY = det.y2;

            if (TryComputeLocalGroundPosition(bottomX, bottomY, frame.photoWidth, frame.photoHeight, out Vector3 localGroundPos))
            {
                Vector3 finalWorldPos = currentPos + currentRot * localGroundPos;
                bool isStatic = det.label == "Bollard" || det.label == "Kickboard" || det.label == "Stairs";
                var (track, isNew) = worldTracker.Update(det.label, finalWorldPos, isStatic, currentPos);
                ApplyVisuals(track, isNew, det.label);
            }
        }
    }

    private Vector3 recordedStartPos;
    private Quaternion recordedStartRot;

    private void FinishReplay()
    {
        replayFinished = true;
        Debug.Log("[Replay] 재생 완료 - 자유 이동 모드로 전환");

        if (playerMarkerInstance != null)
        {
            Destroy(playerMarkerInstance);
        }

        if (freeLookCamera != null)
        {
            freeLookCamera.gameObject.SetActive(true);
            // 재생이 끝난 그 지점에서 자유 이동을 시작하도록 위치 맞춤
            if (data.frames.Count > 0)
            {
                var lastFrame = data.frames[data.frames.Count - 1];
                Vector3 recordedPos = new Vector3(lastFrame.pos[0], lastFrame.pos[1], lastFrame.pos[2]);
                Vector3 deltaPos = recordedPos - recordedStartPos;
                freeLookCamera.transform.position = startPlayerPos + startPlayerRot * deltaPos + Vector3.up * 1.6f;
            }
        }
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

        float t = -1.6f / dirCam.y;
        localPos = new Vector3(dirCam.x * t, 0f, dirCam.z * t);
        return true;
    }

    private void ApplyVisuals(WorldTrack track, bool isNew, string label)
    {
        if (isNew)
        {
            if (cylinderPrefab == null) return;
            GameObject instance = Instantiate(cylinderPrefab, track.position, Quaternion.identity);
            instance.transform.localScale = new Vector3(0.4f, 1.5f, 0.4f);
            instance.name = $"{label}_{track.id}";

            GameObject labelObj = new GameObject("Label");
            labelObj.transform.SetParent(instance.transform);
            labelObj.transform.localPosition = Vector3.up * 1.0f;
            TextMesh tm = labelObj.AddComponent<TextMesh>();
            tm.text = $"{label}\nid:{track.id}";
            tm.characterSize = 0.15f;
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