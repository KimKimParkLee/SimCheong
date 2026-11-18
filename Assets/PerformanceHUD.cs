using UnityEngine;

/// <summary>
/// 실기기에서 성능(FPS, 각 파이프라인 단계별 소요시간, GPS 상태)을 화면 구석에
/// 실시간으로 보여주는 디버그 오버레이. 탐지기, GeoAnchorController가
/// 이 클래스의 static Instance를 통해 매 프레임/매 추론마다 수치를 보고한다.
///
/// A-26: 예전에는 OnGUI(초록 Courier 글씨 + 회색 상자)였다. OnGUI는 매 프레임 레이아웃을 두 번 돌고 문자열을 매 프레임 만들었다.
/// 지금은 uGUI 진회색 카드(DevPanelUi)에 이름은 회색, 값은 흰색으로 쓰고, 값은 초당 RefreshHz번만 바꾼다.
/// FPS는 그 사이 프레임 수를 세서 평균을 낸다(한 프레임 값은 흔들려서 읽기 어렵다).
/// 위치는 PerformanceHudLayout(미니맵 아래, 오른쪽 열)을 그대로 쓴다.
/// </summary>
public class PerformanceHUD : MonoBehaviour
{
    public static PerformanceHUD Instance;

    private const float RefreshHz = 2f;

    private float stockInferMs;
    private float customInferMs;
    private float preprocessMs;
    private float postprocessMs;
    private float totalMs;
    private float fps;
    private bool gpsActive;

    private Canvas canvas;
    private TMPro.TextMeshProUGUI names, values;
    private float nextRefresh;
    private int framesSinceRefresh;
    private float timeSinceRefresh;
    private readonly System.Text.StringBuilder sb = new System.Text.StringBuilder(128);

    void Awake()
    {
        Instance = this;
        BuildCard();
    }

    private void BuildCard()
    {
        canvas = DevPanelUi.CreateOverlayCanvas("PerformanceHudCanvas", transform, 4, interactive: false);
        var font = DarkUiTheme.FindKoreanFont();
        var size = new Vector2(PerformanceHudLayout.ReferencePanelWidth, PerformanceHudLayout.ReferencePanelHeight);
        var panel = DevPanelUi.CreatePanel("Panel", canvas.transform, new Vector2(1f, 1f),
            new Vector2(-PerformanceHudLayout.ReferenceRightMargin, -PerformanceHudLayout.ReferenceTopOffset), size);

        names = DevPanelUi.CreateTopText(panel.transform, font, "Names", 22f, size.y - 44f, 28f, UiTheme.TextSecondary, 26f);
        names.lineSpacing = 18f;
        names.text = "FPS\n전처리\n추론(S)\n추론(C)\n합계\nGPS";
        values = DevPanelUi.CreateTopText(panel.transform, font, "Values", 22f, size.y - 44f, 28f, UiTheme.TextPrimary, 26f);
        values.lineSpacing = 18f;
        values.alignment = TMPro.TextAlignmentOptions.TopRight;
        values.fontStyle = TMPro.FontStyles.Bold;
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // 탐지기가 매 추론 사이클마다 각 단계 소요시간(ms)을 보고
    public void ReportTiming(float preprocess, float stockInfer, float customInfer, float postprocess, float total)
    {
        preprocessMs = preprocess;
        stockInferMs = stockInfer;
        customInferMs = customInfer;
        postprocessMs = postprocess;
        totalMs = total;
    }

    // GeoAnchorController가 GPS 획득 성공 여부를 보고
    public void ReportGps(bool active) => gpsActive = active;

    void Update()
    {
        framesSinceRefresh++;
        timeSinceRefresh += Time.unscaledDeltaTime;
        if (Time.unscaledTime < nextRefresh) return;
        nextRefresh = Time.unscaledTime + 1f / RefreshHz;

        fps = timeSinceRefresh > 0f ? framesSinceRefresh / timeSinceRefresh : 0f;
        framesSinceRefresh = 0;
        timeSinceRefresh = 0f;
        if (values == null) return;

        // FPS는 25 아래면 주황, 이상이면 초록 (앱 목표 30)
        string fpsColor = UiTheme.ToHtml(fps >= 25f ? UiTheme.Safe : UiTheme.Caution);
        sb.Clear();
        sb.Append("<color=").Append(fpsColor).Append('>').Append(fps.ToString("0")).Append("</color>\n")
          .Append(preprocessMs.ToString("0")).Append("ms\n")
          .Append(stockInferMs.ToString("0")).Append("ms\n")
          .Append(customInferMs.ToString("0")).Append("ms\n")
          .Append(totalMs.ToString("0")).Append("ms\n")
          .Append(gpsActive ? "켜짐" : "꺼짐");
        values.text = sb.ToString();
    }
}

/// <summary>
/// HUD의 크기와 위치를 정한다. 씬의 Canvas와 같은 기준(1080x2400, 가로·세로 절반씩 반영)으로 키워서
/// 해상도가 높은 폰에서도 글씨가 작아지지 않는다. 폰 없이 테스트할 수 있게 화면 크기를 밖에서 받는다.
/// 오른쪽 열은 위에서부터 버튼, YOLO 미리보기, 미니맵이 차지하므로 미니맵 아래에 둔다.
/// </summary>
public static class PerformanceHudLayout
{
    public const int BaseFontSize = 36;
    public const float ReferencePadding = 8f;

    private const float ReferenceWidth = 1080f;
    private const float ReferenceHeight = 2400f;
    private const float PanelWidth = 320f;
    private const float PanelHeight = 300f; // 여섯 줄이 들어가는 높이
    private const float RightMargin = 20f; // 미리보기·미니맵의 오른쪽 여백과 같다
    private const float TopOffset = 1100f; // 미니맵 아래쪽(1080) + 간격

    // uGUI 카드(A-26)가 쓰는 기준 해상도 단위 값. Canvas Scaler가 화면 크기에 맞춰 키운다.
    public const float ReferencePanelWidth = PanelWidth;
    public const float ReferencePanelHeight = PanelHeight;
    public const float ReferenceRightMargin = RightMargin;
    public const float ReferenceTopOffset = TopOffset;

    /// <summary>Canvas Scaler의 Scale With Screen Size(Match 0.5)와 같은 계산이다.</summary>
    public static float GetScale(int screenWidth, int screenHeight)
    {
        return Mathf.Sqrt(screenWidth / ReferenceWidth * (screenHeight / ReferenceHeight));
    }

    public static int GetFontSize(int screenWidth, int screenHeight)
    {
        return Mathf.Max(1, Mathf.RoundToInt(BaseFontSize * GetScale(screenWidth, screenHeight)));
    }

    /// <summary>화면 좌표(왼쪽 위 0,0)의 패널 위치. 화면이 작아도 밖으로 나가지 않게 한다.</summary>
    public static Rect GetPanel(int screenWidth, int screenHeight, Rect safeArea)
    {
        float scale = GetScale(screenWidth, screenHeight);
        float width = PanelWidth * scale;
        float height = PanelHeight * scale;

        // 미리보기·미니맵과 같은 열에 맞추되, 노치 등으로 가려지는 오른쪽 영역은 피한다.
        float x = Mathf.Min(screenWidth - (RightMargin + PanelWidth) * scale, safeArea.xMax - width);
        float y = Mathf.Min(TopOffset * scale, screenHeight - height);
        return new Rect(Mathf.Max(0f, x), Mathf.Max(0f, y), width, height);
    }
}
