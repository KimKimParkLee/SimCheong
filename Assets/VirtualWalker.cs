using UnityEngine;

public class VirtualWalker : MonoBehaviour
{
    [Header("에디터 전용 WASD 이동 (실제 폰에서는 GPS/AR이 우선 적용됨)")]
    [SerializeField] private float moveSpeed = 1.5f;
    [SerializeField] private float sprintMultiplier = 2.5f;
    [SerializeField] private float turnSpeed = 60f;
    [SerializeField] private float fixedHeight = 1.6f;

    private float yaw;

    void Start()
    {
        yaw = transform.eulerAngles.y;
    }

    void Update()
    {
        HandleLook();
        HandleMove();
        EnforceHeight(); // 매 프레임 계속 강제 - Start()에서 한 번만 하는 것보다 확실함
    }

    private void HandleLook()
    {
        float turnInput = 0f;
        if (Input.GetKey(KeyCode.LeftArrow)) turnInput -= 1f;
        if (Input.GetKey(KeyCode.RightArrow)) turnInput += 1f;

        yaw += turnInput * turnSpeed * Time.deltaTime;
        transform.rotation = Quaternion.Euler(0f, yaw, 0f);
    }

    private void HandleMove()
    {
        Vector3 inputDir = Vector3.zero;
        if (Input.GetKey(KeyCode.W)) inputDir += transform.forward;
        if (Input.GetKey(KeyCode.S)) inputDir -= transform.forward;
        if (Input.GetKey(KeyCode.D)) inputDir += transform.right;
        if (Input.GetKey(KeyCode.A)) inputDir -= transform.right;

        if (inputDir.sqrMagnitude < 0.01f) return;

        float speed = moveSpeed * (Input.GetKey(KeyCode.LeftShift) ? sprintMultiplier : 1f);
        transform.position += inputDir.normalized * speed * Time.deltaTime;
    }

    private void EnforceHeight()
    {
        Vector3 pos = transform.position;
        pos.y = fixedHeight;
        transform.position = pos;
    }
}