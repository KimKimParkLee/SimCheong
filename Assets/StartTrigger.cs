using UnityEngine;

public class StartTrigger : MonoBehaviour
{
    [SerializeField] private SocketReceiver socketReceiver;
    private bool triggered = false;

    void Update()
    {
        if (triggered) return;

        bool keyPressed = Input.GetKeyDown(KeyCode.Space);
        bool touched = Input.touchCount > 0 && Input.GetTouch(0).phase == TouchPhase.Began;

        if (keyPressed || touched)
        {
            if (socketReceiver.SendStartSignal())
            {
                triggered = true;
                Debug.Log("[StartTrigger] 시작 신호 전송함");
            }
            else
            {
                Debug.LogWarning("[StartTrigger] 아직 연결 안 됨 - 다시 터치해주세요");
            }
        }
    }
}