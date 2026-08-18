using UnityEngine;

public class EditorVirtualWalker : MonoBehaviour
{
    [SerializeField] private Transform arTrackerTarget; // GeoAnchorController랑 같은 arTracker 연결
    [SerializeField] private float moveSpeed = 1.4f; // 사람 걷는 속도 정도
    [SerializeField] private float rotateSpeed = 60f;

    void Update()
    {
        if (arTrackerTarget == null) return;

        float forward = Input.GetAxis("Vertical");   // W/S 또는 화살표 위/아래
        float strafe = Input.GetAxis("Horizontal");   // A/D 또는 화살표 좌/우

        Vector3 move = arTrackerTarget.forward * forward + arTrackerTarget.right * strafe;
        arTrackerTarget.position += move * moveSpeed * Time.deltaTime;

        if (Input.GetKey(KeyCode.Q)) arTrackerTarget.Rotate(Vector3.up, -rotateSpeed * Time.deltaTime);
        if (Input.GetKey(KeyCode.E)) arTrackerTarget.Rotate(Vector3.up, rotateSpeed * Time.deltaTime);
    }
}