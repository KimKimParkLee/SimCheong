using UnityEngine;

/// <summary>
/// 텍스트 라벨(원기둥 위에 뜨는 라벨)이 항상 카메라를 정면으로 바라보게 하는
/// 빌보드 효과. ObstaclePlacer.CreateOutlinedLabel이 라벨과 그 그림자, 두 곳에
/// 이 컴포넌트를 붙여서, 사용자가 어느 각도에서 봐도 텍스트가 똑바로 읽히게 한다.
/// </summary>
public class BillboardLabel : MonoBehaviour
{
    void LateUpdate()
    {
        if (Camera.main == null) return;
        transform.LookAt(transform.position + Camera.main.transform.rotation * Vector3.forward,
                          Camera.main.transform.rotation * Vector3.up);
    }
}