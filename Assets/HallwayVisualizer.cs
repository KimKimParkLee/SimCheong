using UnityEngine;

/// <summary>
/// HazardWarningManager가 "복도"(사용자 정면의 위험 판정 영역)를 판단하는 그 사각형을,
/// 실제로 눈에 보이게 그려주는 순수 시각화 컴포넌트. 판단 로직은 전혀 없고,
/// 오직 "지금 위험 상태인지 아닌지"를 전달받아 색만 바꾼다.
///
/// 셰이더는 Shader.Find로 런타임에 즉석 생성하지 않고, 미리 만들어둔 Material 애셋을
/// Inspector로 직접 연결해서 쓴다 - 즉석 생성 방식은 iOS 빌드에서 셰이더가 스트리핑되어
/// 분홍색(누락 셰이더)으로 렌더링되는 문제를 반복적으로 겪었기 때문에 폐기된 방식.
///
/// 모양 (A-26, 검정·회색 내비 스타일): 바닥에 눕힌 사각형 1장에 코드로 만든 텍스처를 입힌다.
/// 안쪽은 아주 옅은 흰색, 양쪽 가장자리는 밝은 선, 멀어질수록 흐려진다(내비 차선처럼).
/// 평소는 흰색, 긴박한 위험이 있으면 주황색이다. 예전의 꽉 찬 노란 판은 1인칭 화면 아래를 다 덮었다.
///
/// 깔때기 (C-41): 11/22부터 '위험' 판정 복도가 깔때기다(발밑 1.5m → 5m 1.6m → 8m 2.5m → 끝까지 2.5m, B #264·#266).
/// 화면도 같은 모양이어야 시연·확인 때 헷갈리지 않으므로, 폭을 B의 HazardEvaluator.HallwayHalfWidthAt(앞 거리)에서 그대로 받아
/// 그린다(숫자를 두 군데 적지 않는다). 위험이 풀리는 폭(+0.2m)과 계단 예외는 대상마다 다른 판정이라 그리지 않는다.
/// 깔때기 밖·예전 네모 안은 '주의'(비프)뿐이라 그리지 않는다. useFunnel을 끄면 예전 사각형(hallwayWidth)으로 돌아간다.
/// 성능: 0.5m 간격 줄로 만든 메시 1개(점 약 60개, 삼각형 약 60개)를 시작할 때 한 번만 만든다. 매 프레임은 위치·방향만 바꾸고,
/// 색은 상태가 바뀔 때만 칠한다.
/// </summary>
public class HallwayVisualizer : MonoBehaviour
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private float hallwayLength = 15f; // 사용자 정면으로 이만큼
    [SerializeField] private float hallwayWidth = 4f;    // 사각형일 때 좌우 전체 폭 (씬은 2.5m). useFunnel이 켜져 있으면 쓰지 않는다
    [SerializeField] private bool useFunnel = true;      // 판정과 같은 깔때기로 그린다 (C-41). 끄면 예전 사각형
    [SerializeField] private Material hallwayMaterial;   // 미리 만들어둔 반투명 Unlit 머티리얼
    [SerializeField] private HazardWarningManager warningManager; // 판정 복도 방향(HallwayForward)을 받는다. 비우면 씬에서 찾는다 (C-36)
    [SerializeField] private float turnSharpness = 8f; // 화면 복도가 새 방향으로 도는 빠르기. 판정 방향이 주기마다 바뀌어도 툭툭 끊기지 않게

    private const int TextureWidth = 64;
    private const int TextureLength = 256;
    private const float FillAlpha = 0.07f;   // 안쪽
    private const float EdgeAlpha = 0.42f;   // 가장자리 선
    private const float EdgeWidth = 0.035f;  // 폭 대비 선 두께 (한쪽). 2.5m 복도에서 약 9cm
    private const float FadeStart = 0.55f;   // 길이 대비 여기부터 멀어질수록 흐려진다
    private const float RowStep = 0.5f;      // 메시 줄 간격(m). 폭이 꺾이는 5m·8m가 줄 위에 오고, 텍스처가 사다리꼴에서 찌그러지지 않을 만큼 촘촘하게

    private GameObject hallwayObj;
    private Mesh laneMesh;
    private Renderer hallwayRenderer;
    private Material laneMaterial;
    private Texture2D laneTexture;
    private bool? shownWarning;
    private Vector3 shownForward; // 지금 화면 복도 방향 (부드럽게 따라간다). 0이면 아직 안 그림
    private bool managerSearched;

    /// <summary>씬에 연결된 반투명 Unlit 머티리얼 원본. 다른 표시(내 위치 원 등)가 복제해서 쓴다(빌드에 셰이더가 들어가 있다).</summary>
    public Material SourceMaterial => hallwayMaterial;

    void Start()
    {
        hallwayObj = GameObject.CreatePrimitive(PrimitiveType.Quad);

        // 물리 충돌에 관여하면 안 됨 - 특히 이 오브젝트가 지형 Raycast에 맞아버리면
        // 장애물 배치 로직 전체가 오염된다 (실제로 겪었던 문제).
        Collider col = hallwayObj.GetComponent<Collider>();
        if (col != null) Destroy(col);

        hallwayObj.name = "HallwayGuide";

        // 사각형 1장 대신 판정과 같은 모양의 메시를 한 번만 만든다 (C-41). 렌더러·머티리얼은 그대로 쓴다
        float rectHalfWidth = hallwayWidth * 0.5f;
        laneMesh = useFunnel
            ? BuildLaneMesh(hallwayLength, RowStep, HazardEvaluator.HallwayHalfWidthAt)
            : BuildLaneMesh(hallwayLength, RowStep, _ => rectHalfWidth);
        hallwayObj.GetComponent<MeshFilter>().sharedMesh = laneMesh;
        Debug.Log($"[C 복도] 화면 복도 {(useFunnel ? "깔때기" : "사각형")}: 발밑 폭 {(useFunnel ? HazardEvaluator.HallwayHalfWidthAt(0f) * 2f : hallwayWidth):F2}m, " +
                  $"끝 폭 {(useFunnel ? HazardEvaluator.HallwayHalfWidthAt(hallwayLength) * 2f : hallwayWidth):F2}m, 길이 {hallwayLength:F0}m");

        hallwayRenderer = hallwayObj.GetComponent<Renderer>();
        hallwayRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        hallwayRenderer.receiveShadows = false;

        laneTexture = MakeLaneTexture();
        laneMaterial = hallwayMaterial != null ? new Material(hallwayMaterial) : hallwayRenderer.material;
        laneMaterial.mainTexture = laneTexture;
        if (laneMaterial.HasProperty("_Cull")) laneMaterial.SetFloat("_Cull", 0f); // 경사에서 아래로 봐도 보이게 양면
        hallwayRenderer.sharedMaterial = laneMaterial;
        SetWarningState(false); // 시작은 항상 평소 상태
    }

    // HazardWarningManager가 매 프레임 호출: 지금 긴박한 위험이 하나라도 있으면 주황, 없으면 흰색.
    // 매 프레임 머티리얼을 건드리지 않게 상태가 바뀔 때만 칠한다.
    public void SetWarningState(bool warning)
    {
        if (laneMaterial == null || shownWarning == warning) return;
        shownWarning = warning;
        laneMaterial.color = warning ? UiTheme.LaneWarning : UiTheme.Lane;
    }

    // 매 프레임, 사용자 위치/방향을 따라 복도(사각형 판)를 다시 배치한다.
    // 판정 영역과 시각화가 일치하도록 판정에 쓴 복도 방향(HazardWarningManager.HallwayForward)을 쓴다 (C-36).
    // #235부터 판정 복도는 걷는 동안 걷는 방향이고, 서 있거나 폰 방향과 30° 넘게 다르면 폰 방향이다.
    // b_phone_hallway로 폰 방향 복도를 켜면 HallwayForward도 폰 방향이라 화면도 그대로 따라간다.
    // 판정이 아직 방향을 정하지 않았으면(0 벡터) 예전처럼 폰 방향을 쓴다.
    void Update()
    {
        if (geoAnchorController == null || !geoAnchorController.IsAnchored) return;
        if (hallwayObj == null) return;

        Transform player = geoAnchorController.PlayerTransform;
        Vector3 forward = GetHallwayForward(player);
        forward.y = 0f; // 위아래 기울기는 무시 - 평면 위의 가이드이므로

        if (forward.sqrMagnitude < 0.0001f) return; // 카메라가 완전히 위/아래를 보고 있으면 방향 계산 불가, 스킵
        forward.Normalize();

        // 판정 방향은 판정 주기마다 바뀌므로, 화면 복도는 짧게 부드럽게 따라간다 (처음에는 바로 맞춘다)
        shownForward = shownForward.sqrMagnitude < 0.0001f
            ? forward
            : Vector3.Slerp(shownForward, forward, 1f - Mathf.Exp(-turnSharpness * Time.deltaTime)).normalized;
        forward = shownForward;

        // 메시의 원점(0,0)이 사용자 발밑이고 메시 세로(+Y)가 앞쪽이다 (C-41: 사각형 중심 대신 발밑에 둔다)
        Vector3 foot = player.position;
        foot.y = player.position.y - geoAnchorController.CurrentEyeHeight + 0.02f; // 실제 폰 높이만큼 아래가 바닥이다

        hallwayObj.transform.position = foot;
        // 메시 앞면(-Z)이 위를 보게 눕히고, 메시 세로(텍스처 v)가 앞쪽을 향하게 돌린다. 크기는 메시가 이미 미터 단위다
        hallwayObj.transform.rotation = Quaternion.LookRotation(Vector3.down, forward);
        hallwayObj.transform.localScale = Vector3.one;
    }

    // 판정 복도 방향. HazardWarningManager가 없거나 아직 0 벡터면 폰 방향.
    private Vector3 GetHallwayForward(Transform player)
    {
        if (warningManager == null && !managerSearched)
        {
            warningManager = FindAnyObjectByType<HazardWarningManager>();
            managerSearched = true;
        }
        if (warningManager != null)
        {
            Vector3 hallway = warningManager.HallwayForward;
            if (hallway.sqrMagnitude > 0.0001f) return hallway;
        }
        return player.forward;
    }

    void OnDestroy()
    {
        if (hallwayObj != null) Destroy(hallwayObj);
        if (laneMaterial != null && laneMaterial != hallwayMaterial) Destroy(laneMaterial);
        if (laneTexture != null) Destroy(laneTexture);
        if (laneMesh != null) Destroy(laneMesh);
    }

    /// <summary>
    /// 바닥 복도 메시 (C-41). 로컬 좌표는 미터 단위로 x = 옆(오른쪽 +), y = 앞 거리(0 = 발밑 ~ length), 앞면은 -Z.
    /// rowStep 간격 줄마다 왼쪽·오른쪽 점을 하나씩 두고 폭은 halfWidthAt(앞 거리)로 정한다.
    /// 텍스처 u는 줄마다 왼쪽 0 ~ 오른쪽 1이라 가장자리 선이 깔때기 모서리를 따라간다. v는 앞 거리 / length.
    /// 삼각형 순서는 Unity 기본 Quad와 같다(-Z 쪽에서 보인다).
    /// </summary>
    public static Mesh BuildLaneMesh(float length, float rowStep, System.Func<float, float> halfWidthAt)
    {
        length = Mathf.Max(length, 0.01f);
        rowStep = Mathf.Max(rowStep, 0.01f);
        int rows = Mathf.CeilToInt(length / rowStep) + 1;

        var vertices = new Vector3[rows * 2];
        var uvs = new Vector2[rows * 2];
        var normals = new Vector3[rows * 2];
        var triangles = new int[(rows - 1) * 6];

        for (int i = 0; i < rows; i++)
        {
            float y = Mathf.Min(i * rowStep, length);
            float half = Mathf.Max(halfWidthAt(y), 0.01f);
            float v = y / length;
            vertices[i * 2] = new Vector3(-half, y, 0f);
            vertices[i * 2 + 1] = new Vector3(half, y, 0f);
            uvs[i * 2] = new Vector2(0f, v);
            uvs[i * 2 + 1] = new Vector2(1f, v);
            normals[i * 2] = Vector3.back;
            normals[i * 2 + 1] = Vector3.back;
        }

        for (int i = 0; i < rows - 1; i++)
        {
            int l0 = i * 2, r0 = l0 + 1, l1 = l0 + 2, r1 = l0 + 3;
            int t = i * 6;
            triangles[t] = l0; triangles[t + 1] = r1; triangles[t + 2] = r0;
            triangles[t + 3] = r1; triangles[t + 4] = l0; triangles[t + 5] = l1;
        }

        var mesh = new Mesh { name = "HallwayLaneMeshGenerated" };
        mesh.vertices = vertices;
        mesh.uv = uvs;
        mesh.normals = normals;
        mesh.triangles = triangles;
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>
    /// 복도 텍스처의 투명도. u는 폭(0~1, 0.5가 가운데), v는 길이(0 = 사용자 발밑, 1 = 먼 끝).
    /// 가장자리는 진하고 안쪽은 옅으며, FadeStart부터 먼 끝까지 0으로 흐려진다. 발밑 5%도 살짝 흐리게 시작한다.
    /// </summary>
    public static float LaneAlpha(float u, float v)
    {
        float side = Mathf.Abs(u - 0.5f) * 2f; // 0 가운데 ~ 1 가장자리
        float edge = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f - EdgeWidth * 2f - 0.04f, 1f - EdgeWidth * 2f, side))
                   * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.97f, 1f, side)));
        float a = Mathf.Lerp(FillAlpha, EdgeAlpha, edge);
        float far = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(FadeStart, 1f, v));
        float near = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.05f, v));
        return a * far * near;
    }

    private static Texture2D MakeLaneTexture()
    {
        var tex = new Texture2D(TextureWidth, TextureLength, TextureFormat.RGBA32, true)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            name = "HallwayLaneGenerated",
        };
        var pixels = new Color32[TextureWidth * TextureLength];
        for (int y = 0; y < TextureLength; y++)
        {
            float v = (y + 0.5f) / TextureLength;
            for (int x = 0; x < TextureWidth; x++)
            {
                float u = (x + 0.5f) / TextureWidth;
                pixels[y * TextureWidth + x] = new Color32(255, 255, 255, (byte)(LaneAlpha(u, v) * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(true, true); // 밉맵 만들고 CPU 사본은 버린다
        return tex;
    }
}
