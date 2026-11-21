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
/// 성능: 사각형 1장(삼각형 2개), 색은 상태가 바뀔 때만 칠한다.
/// </summary>
public class HallwayVisualizer : MonoBehaviour
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private float hallwayLength = 15f; // 사용자 정면으로 이만큼
    [SerializeField] private float hallwayWidth = 4f;    // 좌우로 이 폭만큼 (편도 2m)
    [SerializeField] private Material hallwayMaterial;   // 미리 만들어둔 반투명 Unlit 머티리얼
    [SerializeField] private HazardWarningManager warningManager; // 판정 복도 방향(HallwayForward)을 받는다. 비우면 씬에서 찾는다 (C-36)
    [SerializeField] private float turnSharpness = 8f; // 화면 복도가 새 방향으로 도는 빠르기. 판정 방향이 주기마다 바뀌어도 툭툭 끊기지 않게

    private const int TextureWidth = 64;
    private const int TextureLength = 256;
    private const float FillAlpha = 0.07f;   // 안쪽
    private const float EdgeAlpha = 0.42f;   // 가장자리 선
    private const float EdgeWidth = 0.035f;  // 폭 대비 선 두께 (한쪽). 2.5m 복도에서 약 9cm
    private const float FadeStart = 0.55f;   // 길이 대비 여기부터 멀어질수록 흐려진다

    private GameObject hallwayObj;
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

        // 사각형의 중심을, 사용자 앞으로 hallwayLength의 절반만큼 이동시킨 지점에 배치
        Vector3 center = player.position + forward * (hallwayLength / 2f);
        center.y = player.position.y - geoAnchorController.CurrentEyeHeight + 0.02f; // 실제 폰 높이만큼 아래가 바닥이다

        hallwayObj.transform.position = center;
        // 사각형 앞면(-Z)이 위를 보게 눕히고, 텍스처 세로(v)가 앞쪽을 향하게 돌린다
        hallwayObj.transform.rotation = Quaternion.LookRotation(Vector3.down, forward);
        hallwayObj.transform.localScale = new Vector3(hallwayWidth, hallwayLength, 1f);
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
