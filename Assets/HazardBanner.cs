using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 화면 맨 위 상태 배너 (C-8, C-2 와이어프레임 ②③). 안내 중일 때 지금 상태와 가장 위험한 대상 하나를
/// 큰 글씨로 보여준다. 실제 사용자는 화면을 못 보지만, 저시력 사용자·보호자·시연 관객이 소리와 같은 정보를
/// 눈으로도 볼 수 있게 하기 위함. 그래서 문구는 음성(HazardPresenter)과 같은 내용을 짧게 쓴다.
///   - 위험 없음: 초록 바탕 "안내 중 / 위험 없음", 배지는 체크
///   - 주의: 노랑 바탕 + 검정 글씨 "주의 / 오른쪽 앞 6m 자전거" (흰 글씨는 노랑 위에서 대비가 부족함)
///   - 위험: 빨강 바탕 "위험 / 정면 5m 자동차", 배너가 조금 더 커진다
///   - 위험·주의 배지는 대상 쪽을 가리키는 화살표 (방향을 모르면 "!")
///   - 추적 끊김: 회색 바탕 "인식 끊김 / 휴대폰을 앞으로 들어 주세요" (C-19), 배지 "?"
///   - 탐지 입력 끊김: 회색 바탕 "탐지 멈춤 / 주의해서 걸어 주세요" (C-20), 배지 "?"
///   - 위험이 있는데 모두 Stale: 회색 바탕 "탐지 멈춤 / 위험 정보를 다시 확인 중" - "위험 없음"으로 보이면 안전하다고 오해한다
/// 색만으로 구분하지 않도록 "주의/위험" 글자를 같이 쓴다 (C-2 원칙 3).
///
/// 모양 (C-31): 화면 위에 떠 있는 둥근 모서리 카드 + 옅은 그림자 + 왼쪽 동그란 배지. 이미지(둥근 사각형·원·화살표·체크)는
/// 파일 없이 처음 한 번 코드로 만들어 모든 배너가 같이 쓴다. 9-slice라 크기가 바뀌어도 모서리가 찌그러지지 않는다.
/// 색이 바뀔 때는 0.2초 동안 부드럽게 바뀐다.
///
/// Canvas 아래 빈 오브젝트에 붙이면 배경과 글씨를 스스로 만든다. Canvas Scaler 기준 해상도(1080×2400) 단위로
/// 크기를 정하고, 노치 영역(safeArea)만큼 아래로 내려 그린다.
/// 성능: 상태(종류·대상·방향·거리)를 숫자로 비교해서 바뀔 때만 글자를 만든다 - 매 프레임 문자열을 만들지 않는다.
/// 색이 바뀌는 0.2초 동안만 색을 매 프레임 칠하고, 화살표는 방향이 5° 넘게 바뀔 때만 돌린다.
/// </summary>
[RequireComponent(typeof(RectTransform))]
public class HazardBanner : MonoBehaviour
{
    [SerializeField] private HazardPresenter presenter; // 비우면 씬에서 찾는다
    [SerializeField] private AppModeController appMode; // 비우면 씬에서 찾는다. 로딩이 끝난 뒤에만 보인다
    [SerializeField] private TMP_FontAsset font; // 한글이 나오는 폰트 (Pretendard-Bold SDF, C-31)
    [SerializeField] private float height = 240f; // 평소 카드 높이 (기준 해상도 단위, 화면 높이의 약 10%)
    [SerializeField] private float dangerHeight = 290f; // 위험일 때 카드 높이 (약 12%)

    // C-2 5.1 색. 배너 글자는 모두 WCAG AA 대비(4.5:1) 이상.
    private static readonly Color SafeColor = new Color32(0x1B, 0x5E, 0x20, 0xFF);
    private static readonly Color CautionColor = new Color32(0xFF, 0xB3, 0x00, 0xFF);
    private static readonly Color DangerColor = new Color32(0xB7, 0x1C, 0x1C, 0xFF);
    private static readonly Color UnknownColor = new Color32(0x42, 0x42, 0x42, 0xFF); // 위험을 알 수 없음 (흰 글씨 대비 10:1)
    private static readonly Color ShadowColor = new Color(0f, 0f, 0f, 0.35f);

    private const float SideMargin = 24f; // 카드 좌우 여백 (기준 해상도 단위)
    private const float TopMargin = 16f; // 노치 아래 여백
    private const float Padding = 32f; // 카드 안쪽 여백
    private const float BadgeSize = 128f; // 왼쪽 동그란 배지 지름
    private const float FadeSeconds = 0.2f; // 색이 바뀌는 시간
    private const float ArrowStepDegrees = 5f; // 화살표는 이만큼 넘게 바뀔 때만 돌린다

    private enum Kind { Safe, Caution, Danger, TrackingLost, DetectionLost, StaleOnly }

    // 배너에 보이는 것을 정하는 값. 숫자·참조만 비교해서 매 프레임 문자열을 만들지 않는다.
    private struct State
    {
        public Kind kind;
        public string label; // 탐지 라벨 (참조 비교)
        public int distance; // 화면에 쓰는 반올림 거리(m). -1 = 바로 앞, -2 = 모름
        public string direction; // HazardPresenter.GetDirectionWord가 돌려주는 상수 문자열 (참조 비교)
        public Rect safeArea;

        public bool SameAs(in State o)
        {
            return kind == o.kind && ReferenceEquals(label, o.label) && distance == o.distance
                && ReferenceEquals(direction, o.direction) && safeArea == o.safeArea;
        }
    }

    private RectTransform rect;
    private GameObject content;
    private RectTransform card;
    private Image cardImage;
    private Image badgeImage;
    private Image badgeIcon;
    private TextMeshProUGUI badgeText;
    private TextMeshProUGUI label;
    private Canvas canvas;

    private State shown;
    private bool hasShown;
    private Color fadeFrom, fadeTo;
    private float fadeT = 1f;
    private float shownArrowAngle = float.NaN;

    // 코드로 만든 이미지. 모든 배너가 같이 쓴다 (처음 한 번만 만든다).
    private static Sprite roundedSprite, shadowSprite, circleSprite, arrowSprite, checkSprite;

    void Awake()
    {
        rect = (RectTransform)transform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = Vector2.zero;

        // 예전 배너는 이 오브젝트에 Image를 붙였다. 남아 있으면 카드 뒤에 사각형이 보이므로 끈다.
        var oldImage = GetComponent<Image>();
        if (oldImage != null) oldImage.enabled = false;

        EnsureSprites();
        BuildHierarchy();

        canvas = GetComponentInParent<Canvas>(true);
        if (presenter == null) presenter = FindAnyObjectByType<HazardPresenter>();
        if (appMode == null) appMode = FindAnyObjectByType<AppModeController>();
    }

    private void BuildHierarchy()
    {
        content = new GameObject("Content", typeof(RectTransform));
        var contentRect = (RectTransform)content.transform;
        contentRect.SetParent(transform, false);
        Stretch(contentRect);

        // 그림자: 카드보다 조금 아래로, 가장자리가 흐린 둥근 사각형
        var shadow = NewImage("Shadow", contentRect, shadowSprite, ShadowColor, Image.Type.Sliced);
        Stretch(shadow.rectTransform);
        shadow.rectTransform.offsetMin = new Vector2(SideMargin - 10f, -14f);
        shadow.rectTransform.offsetMax = new Vector2(-SideMargin + 10f, 0f); // 위쪽은 Apply에서 노치에 맞춘다

        cardImage = NewImage("Card", contentRect, roundedSprite, SafeColor, Image.Type.Sliced);
        card = cardImage.rectTransform;
        Stretch(card);

        badgeImage = NewImage("Badge", card, circleSprite, new Color(1f, 1f, 1f, 0.2f), Image.Type.Simple);
        var badgeRect = badgeImage.rectTransform;
        badgeRect.anchorMin = badgeRect.anchorMax = new Vector2(0f, 0.5f);
        badgeRect.pivot = new Vector2(0f, 0.5f);
        badgeRect.anchoredPosition = new Vector2(Padding, 0f);
        badgeRect.sizeDelta = new Vector2(BadgeSize, BadgeSize);

        badgeIcon = NewImage("Icon", badgeRect, arrowSprite, Color.white, Image.Type.Simple);
        var iconRect = badgeIcon.rectTransform;
        iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(0.5f, 0.5f);
        iconRect.sizeDelta = new Vector2(BadgeSize * 0.62f, BadgeSize * 0.62f);

        badgeText = NewText("Mark", badgeRect, 84f);
        Stretch(badgeText.rectTransform);
        badgeText.alignment = TextAlignmentOptions.Center;

        label = NewText("Label", card, 80f);
        label.alignment = TextAlignmentOptions.Left;
        label.enableAutoSizing = true; // 글자가 바뀔 때만 다시 계산한다
        label.fontSizeMin = 36f;
        label.fontSizeMax = 76f;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        var labelRect = label.rectTransform;
        Stretch(labelRect);
        labelRect.offsetMin = new Vector2(Padding + BadgeSize + 28f, 12f);
        labelRect.offsetMax = new Vector2(-Padding, -12f);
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

        HazardEvent? top = presenter != null ? presenter.CurrentTop : null;
        State next = ReadState(top);

        if (!hasShown || !next.SameAs(shown))
        {
            Apply(next);
            shown = next;
            hasShown = true;
        }

        if (next.kind == Kind.Caution || next.kind == Kind.Danger) UpdateArrow(top);
        UpdateFade();
    }

    private State ReadState(HazardEvent? top)
    {
        var s = new State { kind = Kind.Safe, distance = -2, safeArea = Screen.safeArea };
        if (appMode != null && appMode.CurrentPhase == AppPhase.TrackingLost) s.kind = Kind.TrackingLost;
        else if (appMode != null && appMode.CurrentPhase == AppPhase.DetectionUnavailable) s.kind = Kind.DetectionLost;
        else if (top.HasValue)
        {
            HazardEvent e = top.Value;
            s.kind = e.Level == HazardLevel.Imminent ? Kind.Danger : Kind.Caution;
            s.label = e.Label;
            s.direction = e.BearingDegrees.HasValue ? HazardPresenter.GetDirectionWord(e.BearingDegrees.Value) : null;
            float near = presenter != null ? presenter.NearDistance : 1.5f;
            if (e.DistanceMeters.HasValue)
            {
                float m = e.DistanceMeters.Value;
                // HazardPresenter.GetDistanceWord와 같은 반올림 (10m까지 1m, 그 위는 5m 단위)
                s.distance = m < near ? -1 : m <= 10f ? Mathf.RoundToInt(m) : Mathf.RoundToInt(m / 5f) * 5;
            }
        }
        else if (HasOnlyStaleHazards()) s.kind = Kind.StaleOnly;
        return s;
    }

    // 상태가 바뀌었을 때만 부른다. 글자·크기·배지를 정하고 색 전환을 시작한다.
    private void Apply(in State s)
    {
        string title, detail;
        Color bg, fg;
        float h = height;
        switch (s.kind)
        {
            case Kind.TrackingLost:
                title = "인식 끊김"; detail = "휴대폰을 앞으로 들어 주세요"; bg = UnknownColor; fg = Color.white; break;
            case Kind.DetectionLost:
                title = "탐지 멈춤"; detail = "주의해서 걸어 주세요"; bg = UnknownColor; fg = Color.white; break;
            case Kind.StaleOnly:
                title = "탐지 멈춤"; detail = "위험 정보를 다시 확인 중"; bg = UnknownColor; fg = Color.white; break;
            case Kind.Danger:
                title = "위험"; detail = BuildScreenPhrase(s); bg = DangerColor; fg = Color.white; h = dangerHeight; break;
            case Kind.Caution:
                title = "주의"; detail = BuildScreenPhrase(s); bg = CautionColor; fg = Color.black; break;
            default:
                title = "안내 중"; detail = "위험 없음"; bg = SafeColor; fg = Color.white; break;
        }

        // 노치·상태 표시줄 아래에 카드를 띄운다
        float inset = GetTopInset();
        rect.sizeDelta = new Vector2(0f, inset + TopMargin + h);
        card.offsetMin = new Vector2(SideMargin, 0f);
        card.offsetMax = new Vector2(-SideMargin, -(inset + TopMargin));
        var shadowRect = (RectTransform)content.transform.GetChild(0);
        shadowRect.offsetMax = new Vector2(shadowRect.offsetMax.x, -(inset + TopMargin) + 2f);

        label.color = fg;
        label.text = $"<size=55%>{title}</size>\n{detail}";

        // 배지: 위험·주의는 방향 화살표(방향 모르면 "!"), 끊김은 "?", 안전은 체크
        badgeImage.color = new Color(fg.r, fg.g, fg.b, 0.2f);
        badgeIcon.color = fg;
        badgeText.color = fg;
        bool hazard = s.kind == Kind.Danger || s.kind == Kind.Caution;
        bool hasArrow = hazard && s.direction != null;
        if (hasArrow)
        {
            ShowIcon(arrowSprite);
            shownArrowAngle = float.NaN; // 아래 UpdateArrow가 바로 돌린다
        }
        else if (s.kind == Kind.Safe) ShowIcon(checkSprite);
        else ShowMark(hazard ? "!" : "?");

        // 색은 0.2초 동안 바꾼다. 처음 보일 때는 바로 칠한다.
        if (!hasShown)
        {
            cardImage.color = bg;
            fadeT = 1f;
        }
        else
        {
            fadeFrom = cardImage.color;
            fadeTo = bg;
            fadeT = 0f;
        }
    }

    private void ShowIcon(Sprite sprite)
    {
        badgeIcon.sprite = sprite;
        badgeIcon.enabled = true;
        badgeIcon.rectTransform.localRotation = Quaternion.identity;
        badgeText.enabled = false;
    }

    private void ShowMark(string mark)
    {
        badgeIcon.enabled = false;
        badgeText.enabled = true;
        badgeText.text = mark;
    }

    // 화살표는 위쪽이 정면. 방위각(오른쪽 +)만큼 시계 방향으로 돌린다. 5°보다 작게 바뀌면 그대로 둔다.
    private void UpdateArrow(HazardEvent? top)
    {
        if (!badgeIcon.enabled || badgeIcon.sprite != arrowSprite || !top.HasValue || !top.Value.BearingDegrees.HasValue) return;
        float angle = Mathf.DeltaAngle(0f, top.Value.BearingDegrees.Value);
        if (!float.IsNaN(shownArrowAngle) && Mathf.Abs(Mathf.DeltaAngle(angle, shownArrowAngle)) < ArrowStepDegrees) return;
        shownArrowAngle = angle;
        badgeIcon.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -angle);
    }

    private void UpdateFade()
    {
        if (fadeT >= 1f) return;
        fadeT = Mathf.Min(1f, fadeT + Time.unscaledDeltaTime / FadeSeconds);
        cardImage.color = Color.Lerp(fadeFrom, fadeTo, Mathf.SmoothStep(0f, 1f, fadeT));
    }

    // 화면용 짧은 문구. 음성 "정면 5미터 자동차"와 같은 내용을 "정면 5m 자동차"로 쓴다.
    private static string BuildScreenPhrase(in State s)
    {
        string target = HazardPresenter.GetSpokenLabel(s.label);
        if (s.distance == -1) return $"바로 앞 {target}";

        string direction = s.direction != null ? s.direction + " " : "";
        string distance = s.distance >= 0 ? $"{s.distance}m " : "";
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
        if (content.activeSelf == visible) return;
        content.SetActive(visible);
        if (!visible) hasShown = false; // 다시 보일 때 처음부터 그린다
    }

    // ---------- 만들기 도우미 ----------

    private static void Stretch(RectTransform r)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.pivot = new Vector2(0.5f, 0.5f);
        r.offsetMin = Vector2.zero;
        r.offsetMax = Vector2.zero;
    }

    private static Image NewImage(string name, Transform parent, Sprite sprite, Color color, Image.Type type)
    {
        var obj = new GameObject(name, typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        var image = obj.AddComponent<Image>();
        image.sprite = sprite;
        image.type = type;
        image.color = color;
        image.raycastTarget = false; // 배너는 누르는 곳이 아니다 (사용자 모드에는 버튼을 두지 않음)
        return image;
    }

    private TextMeshProUGUI NewText(string name, Transform parent, float size)
    {
        var obj = new GameObject(name, typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        var text = obj.AddComponent<TextMeshProUGUI>();
        if (font != null) text.font = font;
        else Debug.LogWarning("[HazardBanner] 한글 폰트가 비어 있음 - Inspector의 Font에 Pretendard-Bold SDF를 넣어야 한글이 보인다");
        text.fontSize = size;
        text.fontStyle = FontStyles.Bold;
        text.raycastTarget = false;
        return text;
    }

    // 둥근 사각형(카드)·흐린 둥근 사각형(그림자)·원(배지)·화살표·체크를 한 번만 만든다. 모두 64~128px 흰색이라 메모리는 무시할 만하다.
    private static void EnsureSprites()
    {
        if (roundedSprite != null) return;
        roundedSprite = MakeRoundedRect(128, 40f, 0f);
        shadowSprite = MakeRoundedRect(128, 40f, 14f);
        circleSprite = MakeRoundedRect(128, 64f, 0f, sliced: false);
        // 화살표: 위를 가리키는 줄기 + 꺾쇠 머리 (64px 기준 좌표, 아래가 0)
        arrowSprite = MakeStrokes(64, 7f, new[]
        {
            new Vector4(32f, 10f, 32f, 52f),
            new Vector4(32f, 54f, 15f, 37f),
            new Vector4(32f, 54f, 49f, 37f),
        });
        checkSprite = MakeStrokes(64, 7f, new[]
        {
            new Vector4(14f, 33f, 27f, 20f),
            new Vector4(27f, 20f, 51f, 45f),
        });
    }

    // 가장자리를 1px 부드럽게(softness 0) 또는 softness px만큼 흐리게 칠한 흰 둥근 사각형
    private static Sprite MakeRoundedRect(int size, float radius, float softness, bool sliced = true)
    {
        var tex = NewTexture(size);
        var pixels = new Color32[size * size];
        float half = size * 0.5f;
        float inner = half - softness; // 흐림 영역만큼 안쪽에 실제 사각형을 둔다
        float r = Mathf.Min(radius, inner);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float px = Mathf.Abs(x + 0.5f - half) - (inner - r);
                float py = Mathf.Abs(y + 0.5f - half) - (inner - r);
                float outside = new Vector2(Mathf.Max(px, 0f), Mathf.Max(py, 0f)).magnitude + Mathf.Min(Mathf.Max(px, py), 0f) - r;
                float a = softness > 0f ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((outside + 1f) / softness)) : Mathf.Clamp01(0.5f - outside);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true); // GPU로 올리고 CPU 사본은 버린다
        float border = sliced ? radius + softness : 0f;
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
    }

    // 둥근 끝을 가진 선분들(x1, y1, x2, y2)로 그린 흰 아이콘
    private static Sprite MakeStrokes(int size, float thickness, Vector4[] strokes)
    {
        var tex = NewTexture(size);
        var pixels = new Color32[size * size];
        float halfT = thickness * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                float d = float.MaxValue;
                foreach (var s in strokes) d = Mathf.Min(d, DistanceToSegment(p, new Vector2(s.x, s.y), new Vector2(s.z, s.w)));
                float a = Mathf.Clamp01(halfT + 0.5f - d);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }

    private static Texture2D NewTexture(int size)
    {
        return new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            name = "HazardBannerGenerated",
        };
    }
}
