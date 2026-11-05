using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 화면 맨 위 상태 배너 (C-8, C-2 와이어프레임 ②③). 안내 중일 때 지금 상태와 가장 위험한 대상 하나를
/// 큰 글씨로 보여준다. 실제 사용자는 화면을 못 보지만, 저시력 사용자·보호자·시연 관객이 소리와 같은 정보를
/// 눈으로도 볼 수 있게 하기 위함. 그래서 문구는 음성(HazardPresenter)과 같은 내용을 짧게 쓴다.
///   - 위험 없음: 초록 바탕 "안내 중 / 위험 없음"
///   - 주의: 노랑 바탕 + 검정 글씨 "주의 / 오른쪽 앞 6m 자전거" (흰 글씨는 노랑 위에서 대비가 부족함)
///   - 위험: 빨강 바탕 "위험 / 정면 5m 자동차", 배너가 조금 더 커진다
///   - 추적 끊김: 회색 바탕 "인식 끊김 / 휴대폰을 앞으로 들어 주세요" (C-19)
///   - 탐지 입력 끊김: 회색 바탕 "탐지 멈춤 / 주의해서 걸어 주세요" (C-20)
///   - 위험이 있는데 모두 Stale: 회색 바탕 "탐지 멈춤 / 위험 정보를 다시 확인 중" - "위험 없음"으로 보이면 안전하다고 오해한다
/// 색만으로 구분하지 않도록 "주의/위험" 글자를 같이 쓴다 (C-2 원칙 3).
///
/// Canvas 아래 빈 오브젝트에 붙이면 배경과 글씨를 스스로 만든다. Canvas Scaler 기준 해상도(1080×2400) 단위로
/// 크기를 정하고, 노치 영역(safeArea)만큼 아래로 내려 그린다. 문구·색이 바뀔 때만 갱신한다 (성능).
/// </summary>
[RequireComponent(typeof(RectTransform))]
public class HazardBanner : MonoBehaviour
{
    [SerializeField] private HazardPresenter presenter; // 비우면 씬에서 찾는다
    [SerializeField] private AppModeController appMode; // 비우면 씬에서 찾는다. 로딩이 끝난 뒤에만 보인다
    [SerializeField] private TMP_FontAsset font; // 한글이 나오는 폰트 (AppleGothic SDF 1)
    [SerializeField] private float height = 240f; // 평소 높이 (기준 해상도 단위, 화면 높이의 약 10%)
    [SerializeField] private float dangerHeight = 290f; // 위험일 때 높이 (약 12%)

    // C-2 5.1 색. 배너 글자는 모두 WCAG AA 대비(4.5:1) 이상.
    private static readonly Color SafeColor = new Color32(0x1B, 0x5E, 0x20, 0xFF);
    private static readonly Color CautionColor = new Color32(0xFF, 0xB3, 0x00, 0xFF);
    private static readonly Color DangerColor = new Color32(0xB7, 0x1C, 0x1C, 0xFF);
    private static readonly Color UnknownColor = new Color32(0x42, 0x42, 0x42, 0xFF); // 위험을 알 수 없음 (흰 글씨 대비 10:1)

    private RectTransform rect;
    private Image background;
    private TextMeshProUGUI label;
    private Canvas canvas;
    private string lastKey;

    void Awake()
    {
        rect = (RectTransform)transform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = Vector2.zero;

        background = gameObject.GetComponent<Image>();
        if (background == null) background = gameObject.AddComponent<Image>();
        background.raycastTarget = false; // 배너는 누르는 곳이 아니다 (사용자 모드에는 버튼을 두지 않음)

        var labelObj = new GameObject("Label", typeof(RectTransform));
        labelObj.transform.SetParent(transform, false);
        label = labelObj.AddComponent<TextMeshProUGUI>();
        if (font != null) label.font = font;
        else Debug.LogWarning("[HazardBanner] 한글 폰트가 비어 있음 - Inspector의 Font에 AppleGothic SDF 1을 넣어야 한글이 보인다");
        label.alignment = TextAlignmentOptions.Center;
        label.enableAutoSizing = true;
        label.fontSizeMin = 36f;
        label.fontSizeMax = 80f;
        label.fontStyle = FontStyles.Bold;
        label.raycastTarget = false;

        var labelRect = label.rectTransform;
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.pivot = new Vector2(0.5f, 0.5f);

        canvas = GetComponentInParent<Canvas>(true);
        if (presenter == null) presenter = FindAnyObjectByType<HazardPresenter>();
        if (appMode == null) appMode = FindAnyObjectByType<AppModeController>();
    }

    void Update()
    {
        bool loadingDone = appMode == null || appMode.IsLoadingDone;
        if (!loadingDone)
        {
            SetVisible(false);
            return;
        }
        SetVisible(true);

        string title, detail;
        Color bg, fg;
        float h = height;
        HazardEvent? top = presenter != null ? presenter.CurrentTop : null;
        if (appMode != null && appMode.CurrentPhase == AppPhase.TrackingLost)
        {
            title = "인식 끊김"; detail = "휴대폰을 앞으로 들어 주세요"; bg = UnknownColor; fg = Color.white;
        }
        else if (appMode != null && appMode.CurrentPhase == AppPhase.DetectionUnavailable)
        {
            title = "탐지 멈춤"; detail = "주의해서 걸어 주세요"; bg = UnknownColor; fg = Color.white;
        }
        else if (top.HasValue && top.Value.Level == HazardLevel.Imminent)
        {
            title = "위험"; detail = BuildScreenPhrase(top.Value); bg = DangerColor; fg = Color.white; h = dangerHeight;
        }
        else if (top.HasValue)
        {
            title = "주의"; detail = BuildScreenPhrase(top.Value); bg = CautionColor; fg = Color.black;
        }
        else if (HasOnlyStaleHazards())
        {
            title = "탐지 멈춤"; detail = "위험 정보를 다시 확인 중"; bg = UnknownColor; fg = Color.white;
        }
        else
        {
            title = "안내 중"; detail = "위험 없음"; bg = SafeColor; fg = Color.white;
        }

        string key = $"{title}|{detail}|{Screen.safeArea}";
        if (key == lastKey) return; // 바뀐 게 없으면 아무것도 안 한다
        lastKey = key;

        // 노치·상태 표시줄 영역만큼 배너를 늘리고 글씨는 그 아래에 둔다
        float inset = GetTopInset();
        rect.sizeDelta = new Vector2(0f, h + inset);
        label.rectTransform.offsetMin = new Vector2(32f, 8f);
        label.rectTransform.offsetMax = new Vector2(-32f, -inset - 8f);

        background.color = bg;
        label.color = fg;
        label.text = $"<size=60%>{title}</size>\n{detail}";
    }

    // 화면용 짧은 문구. 음성 "정면 5미터 자동차"와 같은 내용을 "정면 5m 자동차"로 쓴다.
    private string BuildScreenPhrase(HazardEvent e)
    {
        string target = HazardPresenter.GetSpokenLabel(e.Label);
        float near = presenter != null ? presenter.NearDistance : 1.5f;
        if (e.DistanceMeters.HasValue && e.DistanceMeters.Value < near) return $"바로 앞 {target}";

        string direction = e.BearingDegrees.HasValue ? HazardPresenter.GetDirectionWord(e.BearingDegrees.Value) + " " : "";
        string distance = e.DistanceMeters.HasValue ? HazardPresenter.GetDistanceWord(e.DistanceMeters.Value).Replace("미터", "m") + " " : "";
        return $"{direction}{distance}{target}";
    }

    // 1등 대상이 없는데 활성 위험이 남아 있으면, 모두 Stale(탐지 정보가 오래됨)이라 고르지 못한 것이다
    private bool HasOnlyStaleHazards()
    {
        if (presenter == null) return false;
        foreach (var e in presenter.ActiveHazards)
        {
            if (e.Evidence == HazardEvidence.Stale) return true;
        }
        return false;
    }

    // 화면 위쪽 노치 영역 높이를 Canvas 단위로
    private float GetTopInset()
    {
        float scale = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        return (Screen.height - Screen.safeArea.yMax) / scale;
    }

    private void SetVisible(bool visible)
    {
        if (background.enabled == visible) return;
        background.enabled = visible;
        label.enabled = visible;
        if (!visible) lastKey = null; // 다시 보일 때 처음부터 그린다
    }
}
