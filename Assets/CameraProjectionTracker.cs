using UnityEngine;
using UnityEngine.XR.ARFoundation;

/// <summary>
/// ARCameraManager의 최신 프레임 행렬을 기억해 두었다가, 캡처할 때 CameraProjection으로 묶어 준다.
/// 탐지기(A-4 어댑터)가 카메라 영상을 가져오는 순간 Capture()를 부르면 된다.
/// </summary>
public class CameraProjectionTracker : MonoBehaviour
{
    [SerializeField] private ARCameraManager cameraManager;
    [SerializeField] private Camera arCamera;

    private Matrix4x4? lastProjection;
    private Matrix4x4? lastDisplay;

    void OnEnable()
    {
        if (cameraManager != null) cameraManager.frameReceived += OnFrame;
    }

    void OnDisable()
    {
        if (cameraManager != null) cameraManager.frameReceived -= OnFrame;
    }

    void OnFrame(ARCameraFrameEventArgs args)
    {
        if (args.projectionMatrix.HasValue) lastProjection = args.projectionMatrix;
        if (args.displayMatrix.HasValue) lastDisplay = args.displayMatrix;
    }

    public CameraProjection Capture()
    {
        Camera cam = arCamera != null ? arCamera : Camera.main;
        return CameraProjection.Capture(cam, lastProjection, lastDisplay);
    }
}
