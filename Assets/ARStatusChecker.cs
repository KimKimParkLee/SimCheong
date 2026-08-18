using UnityEngine;
using UnityEngine.XR.ARFoundation;

public class ARStatusChecker : MonoBehaviour
{
    [SerializeField] private ARPlaneManager planeManager;

    void Update()
    {
        if (Time.frameCount % 60 == 0) // 1초에 한 번 정도만
        {
            Debug.Log($"[ARStatus] SessionState={ARSession.state}, PlaneManagerEnabled={planeManager.enabled}, TrackedPlaneCount={planeManager.trackables.count}");
        }
    }
}