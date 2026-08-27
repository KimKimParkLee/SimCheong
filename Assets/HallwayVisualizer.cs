using UnityEngine;

/// <summary>
/// HazardWarningManager가 "복도"(사용자 정면의 위험 판정 영역)를 판단하는 그 사각형을,
/// 실제로 눈에 보이게 그려주는 순수 시각화 컴포넌트. 판단 로직은 전혀 없고,
/// 오직 "지금 위험 상태인지 아닌지"를 전달받아 색만 바꾼다.
///
/// 셰이더는 Shader.Find로 런타임에 즉석 생성하지 않고, 미리 만들어둔 Material 애셋을
/// Inspector로 직접 연결해서 쓴다 - 즉석 생성 방식은 iOS 빌드에서 셰이더가 스트리핑되어
/// 분홍색(누락 셰이더)으로 렌더링되는 문제를 반복적으로 겪었기 때문에 폐기된 방식.
/// </summary>
public class HallwayVisualizer : MonoBehaviour
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private float hallwayLength = 15f; // 사용자 정면으로 이만큼
    [SerializeField] private float hallwayWidth = 4f;    // 좌우로 이 폭만큼 (편도 2m)
    [SerializeField] private Material hallwayMaterial;   // 미리 만들어둔 반투명 Unlit 머티리얼

    private GameObject hallwayObj;
    private Renderer hallwayRenderer;

    void Start()
    {
        hallwayObj = GameObject.CreatePrimitive(PrimitiveType.Cube);

        // 물리 충돌에 관여하면 안 됨 - 특히 이 오브젝트가 지형 Raycast에 맞아버리면
        // 장애물 배치 로직 전체가 오염된다 (실제로 겪었던 문제).
        Collider col = hallwayObj.GetComponent<Collider>();
        if (col != null) Destroy(col);

        // 아주 얇은 판(바닥에서 살짝 뜬 정도)으로 만들어, 바닥 위에 깔린 가이드라인처럼 보이게 한다.
        hallwayObj.transform.localScale = new Vector3(hallwayWidth, 0.001f, hallwayLength);
        hallwayObj.name = "HallwayGuide";

        hallwayRenderer = hallwayObj.GetComponent<Renderer>();
        hallwayRenderer.material = hallwayMaterial;
        SetWarningState(false); // 시작은 항상 평소 상태(노랑)
    }

    // HazardWarningManager가 매 프레임 호출: 지금 긴박한 위험이 하나라도 있으면 주황,
    // 없으면 평소 노랑으로 전환한다.
    public void SetWarningState(bool warning)
    {
        if (hallwayRenderer == null) return;

        Color c = warning
            ? new Color(1f, 0.5f, 0f, 0.45f)  // 주황 - 경고 중, 눈에 잘 띄도록 더 진하게
            : new Color(1f, 0.9f, 0f, 0.35f); // 노랑 - 평소 상태

        hallwayRenderer.material.color = c;
    }

    // 매 프레임, 사용자 위치/방향을 따라 복도(사각형 판)를 다시 배치한다.
    // HazardWarningManager.IsInHallway가 쓰는 것과 동일한 "정면 forward" 기준이라야
    // 판정 영역과 시각화가 정확히 일치한다.
    void Update()
    {
        if (geoAnchorController == null || !geoAnchorController.IsAnchored) return;
        if (hallwayObj == null) return;

        Transform player = geoAnchorController.PlayerTransform;
        Vector3 forward = player.forward;
        forward.y = 0f; // 위아래 기울기는 무시 - 평면 위의 가이드이므로

        if (forward.sqrMagnitude < 0.0001f) return; // 카메라가 완전히 위/아래를 보고 있으면 방향 계산 불가, 스킵
        forward.Normalize();

        // 사각형의 중심을, 사용자 앞으로 hallwayLength의 절반만큼 이동시킨 지점에 배치
        Vector3 center = player.position + forward * (hallwayLength / 2f);
        center.y = player.position.y - 1.5f; // 카메라 눈높이 기준, 대략 발밑 바닥 높이로 낮춤

        hallwayObj.transform.position = center;
        hallwayObj.transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
    }

    void OnDestroy()
    {
        if (hallwayObj != null) Destroy(hallwayObj);
    }
}