using UnityEngine;
using TMPro;

/// <summary>
/// 앱 시작 시 로딩 화면을 보여주고, GeoAnchorController의 앵커링(GPS 정렬)과
/// 방향 재확정이 모두 끝날 때까지 대기한 뒤, 실제 탐지 기능을 켜는 진입점 역할.
///
/// 로딩 화면은 2단계로 안내 문구가 바뀐다:
///   1) "Initializing..." - GPS/센서 초기화 대기 중
///   2) "Please walk a few steps..." - 나침반 오차를 보정하기 위해 사용자가
///      실제로 걸어야 하는 단계 (GeoAnchorController.TryRecalculateHeadingFromMovement)
/// </summary>
public class AppModeController : MonoBehaviour
{
    [SerializeField] private OnDeviceDetector detector;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private GameObject loadingScreenUI; // 로딩 중 보여줄 화면(Canvas 등)
    [SerializeField] private GameObject mainARUI; // RawImage, 디버깅 패널 등 평소 UI
    [SerializeField] private TextMeshProUGUI loadingText;

    void Start()
    {
        if (loadingScreenUI != null) loadingScreenUI.SetActive(true);
        if (mainARUI != null) mainARUI.SetActive(false);

        detector.enabled = false; // 로딩이 끝나기 전까지 확실히 꺼둔다

        StartCoroutine(WaitForAnchorThenStart());
    }

    private System.Collections.IEnumerator WaitForAnchorThenStart()
    {
        // 로딩 화면이 떠 있는 이 시간을 활용해, 오디오 클립 생성/오디오 세션 활성화 같은
        // 무거운 일회성 초기화를 미리 끝내둔다 (실제 경고가 처음 발생하는 시점에
        // 이 초기화가 겹쳐서 버벅이는 문제를 막기 위함)
        HazardBeeper.WarmUp();
        TTSBridge.WarmUp();

        if (loadingText != null) loadingText.text = "Initializing...";
        while (!geoAnchorController.IsAnchored)
        {
            yield return null;
        }

        if (loadingText != null) loadingText.text = "Loading...";
        while (!geoAnchorController.IsFullyReady)
        {
            yield return null;
        }

        yield return new WaitForSeconds(0.5f);

        if (loadingScreenUI != null) loadingScreenUI.SetActive(false);
        if (mainARUI != null) mainARUI.SetActive(true);

        detector.enabled = true;
        Debug.Log("[AppModeController] 로딩 완료, 탐지 시작");
    }
}