using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 탑다운 화면에서 "지금 내 위치와 보는 방향"을 표시하는 마커.
/// HallwayVisualizer와 동일하게, 코드가 직접 오브젝트를 생성하고 매 프레임 위치/회전을 직접 갱신한다.
///
/// 모양 (A-26, 검정·회색 내비 스타일): 내비 앱처럼 흰 화살촉(가운데가 파인 꺾쇠 모양) + 옅은 흰 원(테두리 링).
/// 예전의 꽉 찬 빨간 원판은 빨강이 "위험" 색과 겹쳤고, 1인칭 화면 아래를 크게 가렸다.
/// 1인칭 카메라에는 그리지 않는다: 그 카메라는 내 눈 위치에 있어서 발밑 마커가 화면 아래를 가리기만 한다.
/// 카메라가 그리기 직전·직후에 렌더러를 껐다 켠다(RenderPipelineManager). 레이어를 새로 만들지 않아도 된다.
/// </summary>
public class PlayerMarkerVisualizer : MonoBehaviour
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private float markerSize = 4f;
    [SerializeField] private float heightBelowPlayer = 1.5f; // GeoAnchorController가 있으면 실제 폰 높이(CurrentEyeHeight)를 쓴다
    [SerializeField] private Material discMaterial;  // 쓰지 않음(예전 빨간 원판). 씬 연결을 깨지 않으려고 남겨 둔다
    [SerializeField] private Material arrowMaterial; // 불투명 흰색 Unlit (화살촉)
    [SerializeField] private Material haloMaterial;  // 반투명 Unlit. 비우면 HallwayVisualizer의 머티리얼(HallwayMat)을 찾아 복제한다

    private const int HaloTextureSize = 128;
    private const float HaloAlpha = 0.14f;

    private GameObject haloObj;    // 옅은 원
    private GameObject arrowObj;   // 화살촉
    private Renderer haloRenderer, arrowRenderer;
    private Material haloInstance;
    private Texture2D haloTexture;
    private Camera firstPersonCamera;

    void Start()
    {
        haloObj = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(haloObj.GetComponent<Collider>());
        haloObj.name = "PlayerMarkerHalo";
        haloRenderer = haloObj.GetComponent<Renderer>();
        haloTexture = MakeHaloTexture();
        Material haloSource = haloMaterial != null ? haloMaterial : FindHallwayMaterial();
        haloInstance = haloSource != null ? new Material(haloSource) : haloRenderer.material;
        haloInstance.mainTexture = haloTexture;
        haloInstance.color = Color.white;
        haloInstance.renderQueue = 3020; // 복도(3000) 위, 위험 원(3100) 아래
        if (haloInstance.HasProperty("_Cull")) haloInstance.SetFloat("_Cull", 0f);
        haloRenderer.sharedMaterial = haloInstance;
        Prepare(haloRenderer);

        arrowObj = new GameObject("PlayerMarkerArrow");
        arrowObj.AddComponent<MeshFilter>().sharedMesh = MakeArrowMesh(markerSize * 0.5f);
        arrowRenderer = arrowObj.AddComponent<MeshRenderer>();
        arrowRenderer.sharedMaterial = arrowMaterial;
        Prepare(arrowRenderer);

        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        RenderPipelineManager.endCameraRendering += OnEndCamera;
    }

    void Update()
    {
        if (geoAnchorController == null || !geoAnchorController.IsAnchored) return;
        if (haloObj == null) return;

        Transform player = geoAnchorController.PlayerTransform;
        if (firstPersonCamera == null) firstPersonCamera = player.GetComponent<Camera>();

        float eye = geoAnchorController != null ? geoAnchorController.CurrentEyeHeight : heightBelowPlayer;
        Vector3 pos = player.position;
        pos.y -= eye;
        Vector3 forward = player.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
        forward.Normalize();

        haloObj.transform.position = pos + Vector3.up * 0.06f;
        haloObj.transform.rotation = Quaternion.LookRotation(Vector3.down, forward);
        haloObj.transform.localScale = new Vector3(markerSize, markerSize, 1f);

        // 화살촉은 원 위에, 뾰족한 끝이 진행 방향(=복도 방향)을 향하게
        arrowObj.transform.position = pos + Vector3.up * 0.09f;
        arrowObj.transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
    }

    // 1인칭 카메라가 그릴 때만 숨긴다
    private void OnBeginCamera(ScriptableRenderContext context, Camera cam)
    {
        if (cam != firstPersonCamera || cam == null) return;
        SetRenderersEnabled(false);
    }

    private void OnEndCamera(ScriptableRenderContext context, Camera cam)
    {
        if (cam != firstPersonCamera || cam == null) return;
        SetRenderersEnabled(true);
    }

    private void SetRenderersEnabled(bool on)
    {
        if (haloRenderer != null) haloRenderer.enabled = on;
        if (arrowRenderer != null) arrowRenderer.enabled = on;
    }

    void OnDestroy()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        RenderPipelineManager.endCameraRendering -= OnEndCamera;
        if (haloObj != null) Destroy(haloObj);
        if (arrowObj != null) Destroy(arrowObj);
        if (haloInstance != null && haloInstance != haloMaterial) Destroy(haloInstance);
        if (haloTexture != null) Destroy(haloTexture);
    }

    private static void Prepare(Renderer r)
    {
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
    }

    private static Material FindHallwayMaterial()
    {
        var hallway = FindAnyObjectByType<HallwayVisualizer>();
        return hallway != null ? hallway.SourceMaterial : null;
    }

    /// <summary>
    /// 바닥에 눕힌 내비 화살촉(꺾쇠). 반지름 radius 원 안에 들어가고 뾰족한 끝이 +Z다.
    /// 꼭짓점 4개: 끝, 오른쪽 뒤, 가운데 파인 곳, 왼쪽 뒤. 삼각형 2개.
    /// </summary>
    public static Mesh MakeArrowMesh(float radius)
    {
        float tip = radius * 0.62f, back = -radius * 0.42f, notch = -radius * 0.16f, half = radius * 0.46f;
        var mesh = new Mesh
        {
            name = "PlayerMarkerArrow",
            vertices = new[]
            {
                new Vector3(0f, 0f, tip),
                new Vector3(half, 0f, back),
                new Vector3(0f, 0f, notch),
                new Vector3(-half, 0f, back),
            },
            triangles = new[] { 0, 1, 2, 0, 2, 3 }, // 위에서 볼 때 시계 방향 (Unity 앞면)
        };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    // 옅은 흰 원 + 바깥 링. 색은 머티리얼(흰색), 투명도는 텍스처가 정한다.
    private static Texture2D MakeHaloTexture()
    {
        var tex = new Texture2D(HaloTextureSize, HaloTextureSize, TextureFormat.RGBA32, true)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            name = "PlayerMarkerHaloGenerated",
        };
        var pixels = new Color32[HaloTextureSize * HaloTextureSize];
        float half = HaloTextureSize * 0.5f;
        float aa = 1.5f / half;
        for (int y = 0; y < HaloTextureSize; y++)
        {
            for (int x = 0; x < HaloTextureSize; x++)
            {
                float r = new Vector2(x + 0.5f - half, y + 0.5f - half).magnitude / half;
                float inside = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f - aa * 2f, 1f, r));
                float ring = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.9f - aa, 0.9f + aa, r));
                float a = Mathf.Lerp(HaloAlpha, 0.55f, ring) * inside;
                pixels[y * HaloTextureSize + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(true, true);
        return tex;
    }
}
