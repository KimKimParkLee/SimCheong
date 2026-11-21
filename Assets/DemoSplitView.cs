using TMPro;
using Unity.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// A-33: 시연 화면. 위에는 실제 카메라 영상, 아래에는 심청 3D 화면을 같이 보여 준다.
/// 11/21 최종 미팅에서 멘토가 "3D 화면만 보면 실제로 무엇을 보고 안내하는지 알 수 없다"고 해서 만들었다.
/// 시연 영상(눈 가리고 걷기)을 화면 녹화 한 번으로 찍을 수 있다.
///
/// 켜고 끄기: 손 동작은 C(규민)의 터치 모드가 맡는다(11/22 공지). 거기서 DemoSplitView.SetOn/Toggle을 부른다.
///   예: 좌상단 3번 '일반 모드'(보는 사람용)일 때 켜기. 마지막 상태는 앱을 다시 켜도 남는다.
///   손 동작이 들어오기 전 시연·시험용으로, 앱 폴더에 a_demo_view 파일이 있으면 시작할 때 켠다(c_dev_unlock과 같은 방식).
/// 카메라 영상은 탐지용 영상(0.4~0.5초마다 바뀜)을 쓰지 않고, 초당 15번 작게(320x240) 따로 받아 끊기지 않게 한다.
/// 90도 돌리기는 CPU로 하지 않고 화면(RawImage)을 돌려서 한다.
/// 3D 화면은 MainDisplay를 아래 절반으로 옮기고, 찌그러지지 않게 가운데 아래쪽 절반만 잘라 보여 준다.
/// </summary>
public class DemoSplitView : MonoBehaviour
{
    private const string PrefsKey = "SimCheong.DemoView";
    public const string UnlockFile = "a_demo_view";
    private const float CameraFps = 15f;
    private const int CameraWidth = 320; // 안드로이드 CPU 영상 640x480의 절반
    public const float CameraShare = 0.5f; // 화면 위쪽에서 카메라가 차지하는 비율
    // 3D 화면(세로 전체)에서 보여 줄 세로 구간의 아래 끝. 폰에서 보니 아래 절반에 바닥(복도·위험 원)이 다 들어오고 위쪽은 빈 하늘이라 맨 아래부터 자른다
    public const float ThreeDViewBottom = 0f;

    public static bool IsOn { get; private set; }

    private static DemoSplitView instance;

    private ARCameraManager cameraManager;
    private RawImage mainDisplay;
    private RectTransform mainRect;
    private Vector2 savedAnchorMin, savedAnchorMax, savedOffsetMin, savedOffsetMax;
    private Rect savedUv;
    private bool layoutApplied;
    private GameObject cameraRoot;
    private RawImage cameraImage;
    private Texture2D cameraTex;
    private NativeArray<byte> buffer;
    private float nextFrameTime;
    private bool loggedSize;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateOnStartup()
    {
        if (instance != null) return;
        var host = new GameObject("DemoSplitView");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<DemoSplitView>();
    }

    void Awake()
    {
        IsOn = PlayerPrefs.GetInt(PrefsKey, 0) == 1 || HasUnlockFile();
        if (IsOn) Debug.Log("[A 시연] 시연 화면 켬 (저장된 값 또는 a_demo_view 파일)");
    }

    private static bool HasUnlockFile()
    {
        try { return System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, UnlockFile)); }
        catch (System.Exception) { return false; }
    }

    /// <summary>시연 화면을 켜고 끈다. announce면 "시연 화면 켜짐/꺼짐"이라고 말한다. C의 터치 모드가 부른다.</summary>
    public static void SetOn(bool on, bool announce)
    {
        if (IsOn == on) return;
        IsOn = on;
        PlayerPrefs.SetInt(PrefsKey, on ? 1 : 0);
        PlayerPrefs.Save();
        if (announce) TTSBridge.Speak(on ? "시연 화면 켜짐" : "시연 화면 꺼짐");
        Debug.Log($"[A 시연] 시연 화면 {(on ? "켬" : "끔")}");
    }

    public static void Toggle() => SetOn(!IsOn, announce: true);

    void OnDestroy()
    {
        if (instance == this) instance = null;
        if (buffer.IsCreated) buffer.Dispose();
        if (cameraTex != null) Destroy(cameraTex);
    }

    void Update()
    {
        if (IsOn) EnsureLayout();
        else RestoreLayout();

        if (IsOn && layoutApplied && Time.unscaledTime >= nextFrameTime)
        {
            nextFrameTime = Time.unscaledTime + 1f / CameraFps;
            UpdateCameraFrame();
        }
    }

    // MainDisplay를 찾으면 아래 절반으로 옮기고, 그 바로 위 형제로 카메라 화면을 만든다.
    // 같은 Canvas 안에 두어야 배너·버튼이 카메라 화면 위에 그대로 보인다.
    private void EnsureLayout()
    {
        if (layoutApplied) return;
        if (mainDisplay == null)
        {
            var obj = GameObject.Find("MainDisplay");
            if (obj == null) return; // 로딩 중이라 Canvas가 꺼져 있으면 다음 프레임에 다시 찾는다
            mainDisplay = obj.GetComponent<RawImage>();
            if (mainDisplay == null) return;
            mainRect = mainDisplay.rectTransform;
            savedAnchorMin = mainRect.anchorMin;
            savedAnchorMax = mainRect.anchorMax;
            savedOffsetMin = mainRect.offsetMin;
            savedOffsetMax = mainRect.offsetMax;
            savedUv = mainDisplay.uvRect;
        }
        if (cameraManager == null) cameraManager = FindAnyObjectByType<ARCameraManager>();
        if (cameraRoot == null) BuildCameraView();

        mainRect.anchorMin = Vector2.zero;
        mainRect.anchorMax = new Vector2(1f, 1f - CameraShare);
        mainRect.offsetMin = Vector2.zero;
        mainRect.offsetMax = Vector2.zero;
        mainDisplay.uvRect = ThreeDUv(CameraShare);
        cameraRoot.SetActive(true);
        layoutApplied = true;
        nextFrameTime = 0f;
    }

    private void RestoreLayout()
    {
        if (!layoutApplied) return;
        if (mainRect != null)
        {
            mainRect.anchorMin = savedAnchorMin;
            mainRect.anchorMax = savedAnchorMax;
            mainRect.offsetMin = savedOffsetMin;
            mainRect.offsetMax = savedOffsetMax;
            mainDisplay.uvRect = savedUv;
        }
        if (cameraRoot != null) cameraRoot.SetActive(false);
        layoutApplied = false;
    }

    /// <summary>화면 아래 (1 - cameraShare)만 쓰는 3D 화면에서 찌그러지지 않게 보여 줄 세로 구간(uv). 전체 화면 렌더 텍스처 기준.</summary>
    public static Rect ThreeDUv(float cameraShare)
    {
        float height = Mathf.Clamp01(1f - cameraShare);
        float bottom = Mathf.Clamp(ThreeDViewBottom, 0f, 1f - height);
        return new Rect(0f, bottom, 1f, height);
    }

    /// <summary>
    /// 세로 영상(가로 w, 세로 h 비율)을 가로 areaW·세로 areaH 칸에 꽉 채울 때 잘라 낼 비율(가운데 기준).
    /// 반환값 x는 가로에서, y는 세로에서 보여 줄 비율이다(1이면 자르지 않음).
    /// </summary>
    public static Vector2 FillCrop(float imageW, float imageH, float areaW, float areaH)
    {
        if (imageW <= 0f || imageH <= 0f || areaW <= 0f || areaH <= 0f) return Vector2.one;
        float imageAspect = imageW / imageH;
        float areaAspect = areaW / areaH;
        if (imageAspect > areaAspect) return new Vector2(areaAspect / imageAspect, 1f); // 영상이 더 넓다 → 좌우를 자른다
        return new Vector2(1f, imageAspect / areaAspect); // 영상이 더 길다 → 위아래를 자른다
    }

    private void BuildCameraView()
    {
        Transform parent = mainRect.parent;
        cameraRoot = new GameObject("DemoCameraArea", typeof(RectTransform));
        cameraRoot.transform.SetParent(parent, false);
        cameraRoot.transform.SetSiblingIndex(mainRect.GetSiblingIndex() + 1);
        var area = (RectTransform)cameraRoot.transform;
        area.anchorMin = new Vector2(0f, 1f - CameraShare);
        area.anchorMax = Vector2.one;
        area.offsetMin = Vector2.zero;
        area.offsetMax = Vector2.zero;
        cameraRoot.AddComponent<RectMask2D>(); // 돌린 영상이 칸 밖으로 나가지 않게

        var background = cameraRoot.AddComponent<Image>();
        background.color = Color.black;
        background.raycastTarget = false;

        var imageObj = new GameObject("DemoCameraImage", typeof(RectTransform));
        imageObj.transform.SetParent(cameraRoot.transform, false);
        cameraImage = imageObj.AddComponent<RawImage>();
        cameraImage.raycastTarget = false;
        cameraImage.color = Color.white;
        var r = cameraImage.rectTransform;
        r.anchorMin = r.anchorMax = r.pivot = new Vector2(0.5f, 0.5f);
        // 센서 영상은 가로다. 탐지 미리보기와 같은 방향이 되도록 화면에서 90도 돌린다(아래 UpdateCameraFrame 참고)
        r.localEulerAngles = new Vector3(0f, 0f, 90f);

        // 카메라 칸 왼쪽 아래에 "실제 카메라" 한 줄만 둔다. 아래 3D 쪽은 화면만 봐도 알 수 있다
        AddCaption(cameraRoot.transform, DarkUiTheme.FindKoreanFont(), "실제 카메라");
    }

    private static void AddCaption(Transform parent, TMP_FontAsset font, string label)
    {
        var text = DevPanelUi.CreateText("DemoCaption", parent, font, 34f, Color.white);
        text.text = label;
        text.alignment = TextAlignmentOptions.BottomLeft;
        var r = text.rectTransform;
        r.anchorMin = new Vector2(0f, 0f);
        r.anchorMax = new Vector2(1f, 0f);
        r.pivot = new Vector2(0f, 0f);
        r.anchoredPosition = new Vector2(28f, 18f);
        r.sizeDelta = new Vector2(-56f, 60f);
        text.outlineWidth = 0.2f;
        text.outlineColor = new Color32(0, 0, 0, 220);
    }

    private void UpdateCameraFrame()
    {
        if (cameraManager == null)
        {
            cameraManager = FindAnyObjectByType<ARCameraManager>();
            if (cameraManager == null) return;
        }
        if (!cameraManager.TryAcquireLatestCpuImage(out XRCpuImage image)) return;

        int width, height;
        using (image)
        {
            width = Mathf.Min(CameraWidth, image.width);
            height = Mathf.Max(1, Mathf.RoundToInt(width * (float)image.height / image.width));
            var conversion = new XRCpuImage.ConversionParams
            {
                inputRect = new RectInt(0, 0, image.width, image.height),
                outputDimensions = new Vector2Int(width, height),
                outputFormat = TextureFormat.RGBA32,
                transformation = XRCpuImage.Transformation.MirrorY // 탐지(CameraObjectDetector.TryCapture)와 같게
            };
            int size = image.GetConvertedDataSize(conversion);
            if (!buffer.IsCreated || buffer.Length != size)
            {
                if (buffer.IsCreated) buffer.Dispose();
                buffer = new NativeArray<byte>(size, Allocator.Persistent);
            }
            image.Convert(conversion, buffer);
            if (!loggedSize)
            {
                loggedSize = true;
                Debug.Log($"[A 시연] 카메라 영상 {image.width}x{image.height} → 화면용 {width}x{height}, 초당 {CameraFps:F0}번");
            }
        }

        if (cameraTex == null) cameraTex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        else if (cameraTex.width != width || cameraTex.height != height) cameraTex.Reinitialize(width, height);
        cameraTex.LoadRawTextureData(buffer);
        cameraTex.Apply(false);
        cameraImage.texture = cameraTex;

        // 영상은 가로(width x height)이고 화면에서 90도 돌려 세로로 보인다. 돌리기 전 크기를 칸에 맞춘다.
        // 탐지는 같은 영상을 시계 방향으로 돌린 뒤 미리보기에서 다시 180도 돌려 보여 준다 = 반시계 90도(z +90).
        var area = ((RectTransform)cameraRoot.transform).rect;
        float portraitW = height, portraitH = width; // 돌린 뒤 세로 영상 크기
        Vector2 crop = FillCrop(portraitW, portraitH, area.width, area.height);
        // 칸을 꽉 채우는 크기(돌린 뒤 기준)
        float shownW = area.width / crop.x;
        float shownH = area.height / crop.y;
        cameraImage.rectTransform.sizeDelta = new Vector2(shownH, shownW); // 돌리기 전에는 가로·세로가 바뀐다
    }
}
