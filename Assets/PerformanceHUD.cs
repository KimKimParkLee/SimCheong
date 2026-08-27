using UnityEngine;

/// <summary>
/// 실기기에서 성능(FPS, 각 파이프라인 단계별 소요시간, GPS 상태)을 화면 구석에
/// 실시간으로 보여주는 디버그 오버레이. OnDeviceDetector, GeoAnchorController가
/// 이 클래스의 static Instance를 통해 매 프레임/매 추론마다 수치를 보고한다.
///
/// UI Canvas 대신 레거시 OnGUI를 쓰는 이유: 별도의 UI 오브젝트 설정 없이,
/// 코드 몇 줄로 즉시 화면에 텍스트를 띄울 수 있는 디버그 전용 도구이기 때문.
/// </summary>
public class PerformanceHUD : MonoBehaviour
{
    public static PerformanceHUD Instance;

    private float stockInferMs;
    private float customInferMs;
    private float preprocessMs;
    private float postprocessMs;
    private float totalMs;
    private float fps;
    private bool gpsActive;

    private GUIStyle cachedStyle; // OnGUI가 매 프레임 호출되므로, 스타일을 한 번만 만들어 재사용

    void Awake()
    {
        Instance = this;
        Font font = Font.CreateDynamicFontFromOSFont("Courier New", 20); // 고정폭 폰트 - 숫자 자리가 흔들리지 않게
        cachedStyle = new GUIStyle
        {
            fontSize = 20,
            normal = { textColor = Color.green },
            font = font,
            alignment = TextAnchor.UpperLeft
        };
    }

    // OnDeviceDetector.RunBothModels()가 매 추론 사이클마다 각 단계 소요시간(ms)을 보고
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
        fps = 1f / Time.unscaledDeltaTime;
    }

    void OnGUI()
    {
        Rect safeArea = Screen.safeArea; // 노치/홈 인디케이터 영역을 피해서 배치
        float panelWidth = 160f;
        float panelHeight = 260f;
        float panelX = safeArea.x + safeArea.width - panelWidth - 20f;
        float panelY = safeArea.y + 500f;

        string text =
            $"FPS:{fps:00}\n" +
            $"전처리:{preprocessMs:000}ms\n" +
            $"추론(S):{stockInferMs:000}ms\n" +
            $"추론(C):{customInferMs:000}ms\n" +
            $"합계:{totalMs:0000}ms\n" +
            $"GPS:{(gpsActive ? "ON" : "OFF")}";

        GUI.Box(new Rect(panelX, panelY, panelWidth, panelHeight), "");
        GUI.Label(new Rect(panelX + 8, panelY + 8, panelWidth - 16, panelHeight - 16), text, cachedStyle);
    }
}