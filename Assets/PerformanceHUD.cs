using UnityEngine;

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

    private Font cachedFont;
    private GUIStyle cachedStyle;

    void Awake()
    {
        Instance = this;
        cachedFont = Font.CreateDynamicFontFromOSFont("Courier New", 20);
        cachedStyle = new GUIStyle
        {
            fontSize = 20,
            normal = { textColor = Color.green },
            font = cachedFont,
            alignment = TextAnchor.UpperLeft
        };
    }

    public void ReportTiming(float preprocess, float stockInfer, float customInfer, float postprocess, float total)
    {
        preprocessMs = preprocess;
        stockInferMs = stockInfer;
        customInferMs = customInfer;
        postprocessMs = postprocess;
        totalMs = total;
    }

    public void ReportGps(bool active) => gpsActive = active;

    void Update()
    {
        fps = 1f / Time.unscaledDeltaTime;
    }

    void OnGUI()
    {
        Rect safeArea = Screen.safeArea;

        float panelWidth = 160f;
        float panelHeight = 260f;
        float panelX = safeArea.x + safeArea.width - panelWidth - 20f;
        float panelY = safeArea.y + 920f; 

        GUIStyle narrowStyle = new GUIStyle(cachedStyle) { fontSize = 20 }; // 18 -> 26

        string text =
            $"FPS:{fps:00}\n" +
            $"전처리:{preprocessMs:000}ms\n" +
            $"추론(S):{stockInferMs:000}ms\n" +
            $"추론(C):{customInferMs:000}ms\n" +
            $"합계:{totalMs:0000}ms\n" +
            $"GPS:{(gpsActive ? "ON" : "OFF")}";

        GUI.Box(new Rect(panelX, panelY, panelWidth, panelHeight), "");
        GUI.Label(new Rect(panelX + 8, panelY + 8, panelWidth - 16, panelHeight - 16), text, narrowStyle);
    }
}