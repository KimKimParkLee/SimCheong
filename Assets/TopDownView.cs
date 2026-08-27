using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 화면을 "1인칭 뷰"와 "3인칭 추적 뷰"(테슬라 네비 스타일, 플레이어 뒤 위쪽에서
/// 비스듬히 내려다보는 시점) 두 가지로 렌더링하고, 작은 미리보기 창을 터치하면
/// 메인 화면과 서로 자리를 바꾸는(swap) 기능을 담당한다.
///
/// 구조: 1인칭 카메라와 3인칭 전용 카메라, 둘 다 화면에 직접 그리지 않고 각자의
/// RenderTexture에만 그린다. mainDisplay/smallDisplay(RawImage)가 그 텍스처들을 어느
/// 화면 위치(크게/작게)에 표시할지만 결정한다 - 카메라 자체는 항상 동일하게 계속 렌더링되고,
/// 바뀌는 건 오직 "어느 텍스처를 어디에 보여줄지"뿐이다.
///
/// PlayerMarker(위치/방향 표시)는 이 클래스가 관리하지 않는다 - 별도의
/// PlayerMarkerVisualizer가 독립적으로 GeoPlayer 위치를 따라가며 자체 관리한다.
/// </summary>
public class TopDownView : MonoBehaviour
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private float heightAbovePlayer = 6f;      // 3인칭 카메라를 플레이어 위 몇 미터에 띄울지
    [SerializeField] private float distanceBehindPlayer = 8f;    // 플레이어 뒤로 얼마나 뺄지
    [SerializeField] private float pitchAngle = 55f;             // 카메라 기울기 (90=완전 수직, 낮을수록 비스듬한 3인칭)
    [SerializeField] private float fieldOfView = 60f;

    [SerializeField] private RawImage mainDisplay;  // 화면 전체를 차지하는 메인 표시 영역
    [SerializeField] private RawImage smallDisplay; // 구석의 작은 미리보기 (터치하면 메인과 교체됨)
    [SerializeField] private Camera firstPersonCamera; // GeoPlayer의 기존 1인칭 카메라
    [SerializeField] private int smallDisplayScaleDivisor = 2; // 작은 화면 해상도를 몇 분의 1로 낮출지

    

    private Camera topCam;
    private RenderTexture topRt; // 3인칭 카메라 전용 렌더 타겟
    private RenderTexture fpRt;  // 1인칭 카메라 전용 렌더 타겟
    private bool isSwapped = false;
    private RenderTexture topRtFull, topRtSmall;
    private RenderTexture fpRtFull, fpRtSmall;

    public Texture GetMainDisplayTexture() => mainDisplay.texture;

    void Start()
    {
        GameObject camObj = new GameObject("TopDownCamera");
        topCam = camObj.AddComponent<Camera>();
        topCam.orthographic = false;
        topCam.fieldOfView = fieldOfView;
        topCam.nearClipPlane = 0.1f;
        topCam.farClipPlane = 100f;
        topCam.clearFlags = CameraClearFlags.SolidColor;
        topCam.backgroundColor = Color.black;

        int fullW = Screen.width;
        int fullH = Screen.height;
        int smallW = fullW / smallDisplayScaleDivisor;
        int smallH = fullH / smallDisplayScaleDivisor;

        // 각 카메라마다, "풀 해상도"와 "작은 해상도" 텍스처를 미리 하나씩 만들어둔다.
        // 상황(메인/작은창)에 따라 어느 텍스처에 그릴지만 매 프레임 바꿔 낀다.
        topRtFull = new RenderTexture(fullW, fullH, 16);
        topRtSmall = new RenderTexture(smallW, smallH, 16);
        fpRtFull = new RenderTexture(fullW, fullH, 16);
        fpRtSmall = new RenderTexture(smallW, smallH, 16);

        ApplyDisplayState();
    }

    // 매 프레임, 3인칭 카메라를 플레이어 뒤쪽 위에서 비스듬히 내려다보도록 배치한다.
    void LateUpdate()
    {
        if (!geoAnchorController.IsAnchored || topCam == null) return;

        Transform player = geoAnchorController.PlayerTransform;
        float yaw = player.eulerAngles.y;

        Vector3 backward = Quaternion.Euler(0f, yaw, 0f) * Vector3.back;
        Vector3 pos = player.position + backward * distanceBehindPlayer + Vector3.up * heightAbovePlayer;

        topCam.transform.position = pos;
        topCam.transform.rotation = Quaternion.Euler(pitchAngle, yaw, 0f);
    }

    public void OnSmallDisplayClicked()
    {
        isSwapped = !isSwapped;
        ApplyDisplayState();
    }

    private void ApplyDisplayState()
    {
        if (isSwapped)
        {
            // 탑다운이 메인 -> 탑다운 카메라는 풀 해상도로, 1인칭 카메라는 작은 해상도로 그림
            topCam.targetTexture = topRtFull;
            firstPersonCamera.targetTexture = fpRtSmall;
            mainDisplay.texture = topRtFull;
            smallDisplay.texture = fpRtSmall;
        }
        else
        {
            firstPersonCamera.targetTexture = fpRtFull;
            topCam.targetTexture = topRtSmall;
            mainDisplay.texture = fpRtFull;
            smallDisplay.texture = topRtSmall;
        }
    }
}