using UnityEngine;

/// <summary>
/// 탑다운 화면에서 "지금 내 위치와 보는 방향"을 표시하는 마커.
/// 빨간 원판(Disc) 위에, 뾰족한 모서리가 진행 방향(Hallway가 있는 쪽)을 가리키는
/// 흰색 삼각형을 얹은 형태. HallwayVisualizer와 동일하게, 코드가 직접 오브젝트를
/// 생성하고 매 프레임 위치/회전을 직접 갱신한다.
/// </summary>
public class PlayerMarkerVisualizer : MonoBehaviour
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private float markerSize = 4f;
    [SerializeField] private float heightBelowPlayer = 1.5f;
    [SerializeField] private Material discMaterial;
    [SerializeField] private Material arrowMaterial;

    private GameObject markerObj;   // Disc
    private GameObject arrowObj;    // 삼각형 화살표

    void Start()
    {
        markerObj = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Collider discCol = markerObj.GetComponent<Collider>();
        if (discCol != null) Destroy(discCol);
        markerObj.transform.localScale = new Vector3(markerSize, 0.02f, markerSize);
        markerObj.name = "PlayerMarkerDisc";
        markerObj.GetComponent<Renderer>().material = discMaterial; // 색 대입 대신, 미리 만든 Material 그대로 사용

        arrowObj = new GameObject("PlayerMarkerArrow");
        MeshFilter mf = arrowObj.AddComponent<MeshFilter>();
        MeshRenderer mr = arrowObj.AddComponent<MeshRenderer>();

        float radius = markerSize / 2f;
        float halfWidth = radius * 0.5f;   // 밑변 폭의 절반
        float zBase = -radius * 0.35f;     // 밑변 위치 (중심보다 뒤)
        float zTip = radius * 0.7f;        // 꼭짓점 위치 (중심보다 앞) — 무게중심이 정확히 0이 되도록 계산됨

        Mesh mesh = new Mesh();
        mesh.vertices = new Vector3[3]
        {
            new Vector3(-halfWidth, 0f, zBase),
            new Vector3(halfWidth, 0f, zBase),
            new Vector3(0f, 0f, zTip),
        };
        mesh.triangles = new int[3] { 0, 2, 1 };
        mesh.RecalculateNormals();
        mf.mesh = mesh;

        mr.material = arrowMaterial; // 복제 대신, 미리 만든 Material 그대로 사용
    }

    void Update()
    {
        if (geoAnchorController == null || !geoAnchorController.IsAnchored) return;
        if (markerObj == null) return;

        Transform player = geoAnchorController.PlayerTransform;
        Vector3 pos = player.position;
        pos.y = player.position.y - heightBelowPlayer;

        Quaternion yawRot = Quaternion.Euler(0f, player.eulerAngles.y, 0f);

        markerObj.transform.position = pos + Vector3.up * 0.1f;
        markerObj.transform.rotation = yawRot;

        if (arrowObj != null)
        {
            // Disc 표면 바로 위, 뾰족한 끝이 진행 방향(=Hallway 방향)을 향하게
            arrowObj.transform.position = pos + Vector3.up * 0.13f;
            arrowObj.transform.rotation = yawRot;
        }
    }

    void OnDestroy()
    {
        if (markerObj != null) Destroy(markerObj);
        if (arrowObj != null) Destroy(arrowObj);
    }
}