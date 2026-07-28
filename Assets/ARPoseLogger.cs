using UnityEngine;
using UnityEngine.XR.ARFoundation;

public class ARPoseLogger : MonoBehaviour
{
    [SerializeField] private ARCameraManager cameraManager;

    void OnEnable()
    {
        cameraManager.frameReceived += OnFrameReceived;
    }

    void OnDisable()
    {
        cameraManager.frameReceived -= OnFrameReceived;
    }

    private void OnFrameReceived(ARCameraFrameEventArgs args)
    {
        Transform camTransform = cameraManager.transform;
        Debug.Log($"[ARPose] pos={camTransform.position}, rot={camTransform.eulerAngles}, " +
                  $"trackingState={ARSession.state}");
    }
}