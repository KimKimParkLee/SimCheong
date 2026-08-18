using UnityEngine;
using UnityEngine.UI;

public enum AppMode { Touch, AutoDetect, Off }

public class AppModeController : MonoBehaviour
{
    [SerializeField] private OnDeviceDetector detector;
    [SerializeField] private TouchPlacer touchPlacer;
    [SerializeField] private Text modeLabel; // 화면에 현재 모드 표시용 (선택)
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private GameObject loadingScreenUI; // 로딩 중 보여줄 화면(Canvas 등)
    [SerializeField] private GameObject mainARUI; // RawImage, 디버깅 패널 등 평소 UI

    private AppMode currentMode = AppMode.AutoDetect; 

    void Start()
    {
        if (loadingScreenUI != null) loadingScreenUI.SetActive(true);
        if (mainARUI != null) mainARUI.SetActive(false);

        detector.enabled = false;
        touchPlacer.enabled = false;

        StartCoroutine(WaitForAnchorThenStart());
    }

    private System.Collections.IEnumerator WaitForAnchorThenStart()
    {
        while (!geoAnchorController.IsAnchored)
        {
            yield return null;
        }

        // 앵커링 끝나고도, 혹시 모를 잔여 불안정을 위해 살짝 더 대기
        yield return new WaitForSeconds(1.0f);

        if (loadingScreenUI != null) loadingScreenUI.SetActive(false);
        if (mainARUI != null) mainARUI.SetActive(true);

        ApplyMode(); // 기존에 있던, 초기 모드(AutoDetect) 적용하는 부분
    }

    private void ApplyMode()
    {
        detector.enabled = (currentMode == AppMode.AutoDetect);
        touchPlacer.enabled = (currentMode == AppMode.Touch);

        if (modeLabel != null) modeLabel.text = $"모드: {currentMode}";
        Debug.Log($"[AppModeController] 모드 전환: {currentMode}");
    }
}