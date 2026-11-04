using UnityEngine;
using UnityEngine.XR.ARFoundation;

/// <summary>
/// ARCameraManager의 최신 프레임 행렬을 기억해 두었다가, 캡처할 때 CameraProjection으로 묶어 준다.
/// 탐지기(A-4 어댑터)가 카메라 영상을 가져오기 바로 전에 TryCapture()를 부르면 된다.
/// </summary>
public class CameraProjectionTracker : MonoBehaviour
{
    [SerializeField] private ARCameraManager cameraManager;
    [SerializeField] private Camera arCamera;
    [SerializeField] private bool flipV = false; // 세로 화면에서는 좌우 방향. 폰에서 물체가 좌우 반대로 잡히면 켠다

    private Matrix4x4? lastProjection;
    private Matrix4x4? lastDisplay;
    private Vector2Int lastTextureSize;
    private bool loggedFirstCapture;

    void OnEnable()
    {
        if (cameraManager != null) cameraManager.frameReceived += OnFrame;
    }

    void OnDisable()
    {
        if (cameraManager != null) cameraManager.frameReceived -= OnFrame;
        // 다시 켰을 때 꺼지기 전 행렬로 캡처하지 않게, 새 프레임이 올 때까지 TryCapture는 false.
        lastProjection = null;
        lastDisplay = null;
        lastTextureSize = Vector2Int.zero;
    }

    void OnFrame(ARCameraFrameEventArgs args)
    {
        if (args.projectionMatrix.HasValue) lastProjection = args.projectionMatrix;
        if (args.displayMatrix.HasValue) lastDisplay = args.displayMatrix;
        if (args.textures != null && args.textures.Count > 0 && args.textures[0] != null)
            lastTextureSize = new Vector2Int(args.textures[0].width, args.textures[0].height);
    }

    /// <summary>
    /// 지금 카메라를 저장한다. 다음 경우엔 false - 호출한 쪽은 예전 경로를 쓰면 된다.
    ///  - 카메라가 없음 (Camera.main도 없음)
    ///  - displayMatrix를 아직 못 받음: 없으면 회전 전 UV를 viewport로 써서 광선이 90도 어긋난다
    ///  - projectionMatrix를 아직 못 받음: Camera.projectionMatrix로 대신하면 카메라 영상과 화각이 다를 수 있다
    ///  - iOS: CameraProjection의 역산이 ARCore 식이라 ARKit 행렬에는 안 맞는다
    /// </summary>
    public bool TryCapture(out CameraProjection projection)
    {
        projection = default;
#if UNITY_IOS
        return false;
#else
        Camera cam = arCamera != null ? arCamera : Camera.main;
        if (cam == null || !lastDisplay.HasValue || !lastProjection.HasValue) return false;

        projection = CameraProjection.Capture(cam, lastProjection, lastDisplay, flipV);
        if (!loggedFirstCapture)
        {
            // 폰 확인용: CPU 이미지와 GPU 텍스처 비율이 같은지, 세로 화면 행렬이 어떤 모양인지 남긴다.
            loggedFirstCapture = true;
            Debug.Log($"[CameraProjection] GPU 텍스처 {lastTextureSize.x}x{lastTextureSize.y}, displayMatrix\n{lastDisplay.Value}");
        }
        return true;
#endif
    }
}
