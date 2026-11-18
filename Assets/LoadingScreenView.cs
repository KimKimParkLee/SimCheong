using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 로딩 화면 꾸미기 (C-33). 문구와 음성은 AppModeController가 정하고, 이 컴포넌트는 그 둘레의 모양만 맡는다.
///   - 위: 앱 이름 "심청" + "SimCheong"
///   - 가운데: 지금 단계 아이콘 (위치 핀 / 멈춤 / 걸음 화살표 / 체크 / 경고) + 진행 중이면 천천히 도는 고리
///   - 아래: 3단계 막대(위치 · 멈춤 · 걸음). 지난 단계는 흰색, 지금 단계는 강조색, 남은 단계는 흐리게. 글자도 같이 써서 색만으로 구분하지 않는다
///   - 바탕: 짙은 남색 세로 그라데이션
/// 실제 사용자는 화면을 못 보지만, 보호자·저시력 사용자·시연 관객이 "지금 무엇을 하는 중인지" 한눈에 보게 하기 위함.
///
/// AppModeController가 로딩 캔버스(loadingScreenUI)에 붙여 쓴다 - 씬을 고치지 않아도 된다.
/// 로딩 캔버스를 기준 해상도(1080×2400) 비율로 맞춰서, 폰 해상도가 달라도 같은 크기로 보이게 한다.
/// 새 한글은 쓰지 않는다 - C-31 정적 아틀라스(SimCheongChars.txt)에 있는 글자만 쓴다.
/// 성능: 이미지는 처음 한 번 코드로 만들고(UiSprites), 매 프레임 하는 일은 고리 하나를 돌리는 것뿐이다.
/// </summary>
public class LoadingScreenView : MonoBehaviour
{
    public enum Icon { None, Permission, Locating, Holding, Walking, Ready, Warning }

    // A-26: 검정·회색 내비 스타일 (UiTheme). 바탕은 위가 조금 밝은 검정, 진행 중은 흰색, 상태 색만 색을 쓴다.
    private static readonly Color BackgroundTop = UiTheme.Hex(0x161616);
    private static readonly Color BackgroundBottom = UiTheme.Background;
    private static readonly Color AccentColor = UiTheme.TextPrimary; // 진행 중 (흰색)
    private static readonly Color WarningColor = UiTheme.Caution; // 권한·GPS 문제 (주황, 배너 주의색과 같음)
    private static readonly Color ReadyColor = UiTheme.Safe; // 안내 시작 (초록)

    private const float SpinDegreesPerSecond = 120f;
    private static readonly string[] StepNames = { "위치", "멈춤", "걸음" };

    private TextMeshProUGUI mainText;
    private Image iconCircle;
    private Image iconImage;
    private Image spinner;
    private Image[] stepBars;
    private TextMeshProUGUI[] stepLabels;
    private bool spinning;
    private bool built;

    /// <summary>로딩 문구(TMP)를 받아 화면을 꾸민다. 한 번만 부르면 된다.</summary>
    public void Init(TextMeshProUGUI loadingText)
    {
        if (built) return;
        built = true;
        mainText = loadingText;
        TMP_FontAsset font = loadingText != null ? loadingText.font : null;

        // 폰마다 같은 비율로 보이게 기준 해상도에 맞춘다 (배너 캔버스와 같은 기준)
        var scaler = GetComponent<CanvasScaler>();
        if (scaler != null)
        {
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 2400f);
            scaler.matchWidthOrHeight = 0.5f;
        }

        // 기존 검은 바탕 이미지가 있으면 그라데이션으로 바꾸고, 없으면 만든다
        Image background = null;
        foreach (var image in GetComponentsInChildren<Image>(true))
        {
            if (image.transform.parent == transform) { background = image; break; }
        }
        if (background == null)
        {
            background = NewImage("Background", transform, null);
            background.transform.SetAsFirstSibling();
            Stretch(background.rectTransform);
        }
        background.sprite = UiSprites.VerticalGradient(BackgroundTop, BackgroundBottom);
        background.type = Image.Type.Simple;
        background.color = Color.white;

        // 위: 앱 이름
        var title = NewText("Title", font, 132f, Color.white);
        Place(title.rectTransform, new Vector2(0.5f, 0.86f), new Vector2(900f, 170f));
        title.text = "심청";
        var subtitle = NewText("Subtitle", font, 44f, UiTheme.TextSecondary);
        Place(subtitle.rectTransform, new Vector2(0.5f, 0.815f), new Vector2(900f, 70f));
        subtitle.characterSpacing = 12f;
        subtitle.text = "SimCheong";

        // 가운데: 아이콘 + 도는 고리
        iconCircle = NewImage("IconCircle", transform, UiSprites.Circle(256));
        Place(iconCircle.rectTransform, new Vector2(0.5f, 0.6f), new Vector2(300f, 300f));
        spinner = NewImage("Spinner", transform, UiSprites.Strokes("load_spinner", 256, 12f,
            UiSprites.Arc(new Vector2(128f, 128f), 112f, 90f, 200f, 24)));
        Place(spinner.rectTransform, new Vector2(0.5f, 0.6f), new Vector2(380f, 380f));
        iconImage = NewImage("Icon", transform, null);
        Place(iconImage.rectTransform, new Vector2(0.5f, 0.6f), new Vector2(170f, 170f));

        // 문구는 아이콘 아래 가운데로
        if (mainText != null)
        {
            var r = mainText.rectTransform;
            r.anchorMin = new Vector2(0f, 0.29f);
            r.anchorMax = new Vector2(1f, 0.48f);
            r.offsetMin = new Vector2(60f, 0f);
            r.offsetMax = new Vector2(-60f, 0f);
            mainText.alignment = TextAlignmentOptions.Center;
            mainText.fontSizeMax = 76f;
            mainText.fontSizeMin = 40f;
            mainText.transform.SetAsLastSibling();
        }

        // 아래: 3단계 막대 + 이름
        stepBars = new Image[StepNames.Length];
        stepLabels = new TextMeshProUGUI[StepNames.Length];
        const float barWidth = 220f, gap = 28f;
        float totalWidth = StepNames.Length * barWidth + (StepNames.Length - 1) * gap;
        for (int i = 0; i < StepNames.Length; i++)
        {
            float x = -totalWidth * 0.5f + barWidth * 0.5f + i * (barWidth + gap);
            stepBars[i] = NewImage($"Step{i + 1}", transform, UiSprites.RoundedRect(64, 16f));
            stepBars[i].type = Image.Type.Sliced;
            Place(stepBars[i].rectTransform, new Vector2(0.5f, 0.17f), new Vector2(barWidth, 22f), x);

            stepLabels[i] = NewText($"StepLabel{i + 1}", font, 40f, Color.white);
            Place(stepLabels[i].rectTransform, new Vector2(0.5f, 0.145f), new Vector2(barWidth, 60f), x);
            stepLabels[i].text = StepNames[i];
        }
        ColorSteps(0, AccentColor);

        Show(Icon.None, 0);
    }

    /// <summary>단계 아이콘과 막대를 바꾼다. step은 1~3(로딩 단계), 0이면 막대를 그대로 둔다(권한·오류·안내 시작).</summary>
    public void Show(Icon icon, int step)
    {
        if (!built) return;

        Color accent = icon == Icon.Warning ? WarningColor : icon == Icon.Ready ? ReadyColor : AccentColor;
        iconImage.sprite = GetIconSprite(icon);
        iconImage.enabled = iconImage.sprite != null;
        iconImage.color = accent;
        iconCircle.color = icon == Icon.Warning || icon == Icon.Ready
            ? new Color(accent.r, accent.g, accent.b, 0.16f)
            : UiTheme.Raised; // 진행 중: 진회색 원 위에 흰 아이콘
        iconCircle.enabled = icon != Icon.None;

        // 기다리는 중일 때만 돈다. 오류는 사용자가 무언가 해야 하고, 안내 시작은 끝난 것이라 멈춘다.
        spinning = icon == Icon.Permission || icon == Icon.Locating || icon == Icon.Holding || icon == Icon.Walking;
        spinner.enabled = spinning;
        spinner.color = accent;

        int current = icon == Icon.Ready ? StepNames.Length + 1 : step; // 안내 시작이면 세 단계 모두 지난 것으로
        if (current > 0) ColorSteps(current, accent);
    }

    // current보다 앞은 지난 단계(흰색), current는 지금 단계(강조색), 뒤는 남은 단계(흐리게). 0이면 모두 남은 단계.
    private void ColorSteps(int current, Color accent)
    {
        for (int i = 0; i < stepBars.Length; i++)
        {
            int n = i + 1;
            // 지난 단계 = 중간 회색, 지금 단계 = 강조색(흰색), 남은 단계 = 진회색. 글자도 같이 바꿔 색만으로 구분하지 않는다
            stepBars[i].color = n < current ? UiTheme.TextMuted : n == current ? accent : UiTheme.Raised;
            stepLabels[i].color = n < current ? UiTheme.TextSecondary : n == current ? accent : UiTheme.TextMuted;
        }
    }

    void Update()
    {
        if (spinning) spinner.rectTransform.Rotate(0f, 0f, -SpinDegreesPerSecond * Time.unscaledDeltaTime);
    }

    // 아이콘은 128px 기준 좌표(아래가 0)의 선으로 그린다
    private static Sprite GetIconSprite(Icon icon)
    {
        const float t = 11f;
        switch (icon)
        {
            case Icon.Locating: // 위치 핀: 둥근 머리 + 아래 뾰족한 끝 + 가운데 점
            {
                var s = UiSprites.Arc(new Vector2(64f, 76f), 32f, -40f, 220f, 28);
                s.Add(new Vector4(64f + 32f * Mathf.Cos(-40f * Mathf.Deg2Rad), 76f + 32f * Mathf.Sin(-40f * Mathf.Deg2Rad), 64f, 18f));
                s.Add(new Vector4(64f + 32f * Mathf.Cos(220f * Mathf.Deg2Rad), 76f + 32f * Mathf.Sin(220f * Mathf.Deg2Rad), 64f, 18f));
                s.AddRange(UiSprites.Arc(new Vector2(64f, 76f), 6f, 0f, 360f, 8));
                return UiSprites.Strokes("load_pin", 128, t, s);
            }
            case Icon.Holding: // 멈춤: 세로 막대 두 개
                return UiSprites.Strokes("load_pause", 128, 18f, new[]
                {
                    new Vector4(46f, 28f, 46f, 100f),
                    new Vector4(82f, 28f, 82f, 100f),
                });
            case Icon.Walking: // 걸음: 위로 가는 꺾쇠 두 개
                return UiSprites.Strokes("load_walk", 128, t, new[]
                {
                    new Vector4(30f, 52f, 64f, 86f), new Vector4(64f, 86f, 98f, 52f),
                    new Vector4(30f, 22f, 64f, 56f), new Vector4(64f, 56f, 98f, 22f),
                });
            case Icon.Ready: // 체크
                return UiSprites.Strokes("load_check", 128, t + 2f, new[]
                {
                    new Vector4(26f, 66f, 54f, 38f),
                    new Vector4(54f, 38f, 104f, 90f),
                });
            case Icon.Permission: // 자물쇠: 몸통 테두리 + 고리
            {
                var s = new System.Collections.Generic.List<Vector4>
                {
                    new Vector4(30f, 20f, 98f, 20f), new Vector4(98f, 20f, 98f, 68f),
                    new Vector4(98f, 68f, 30f, 68f), new Vector4(30f, 68f, 30f, 20f),
                    new Vector4(44f, 68f, 44f, 82f), new Vector4(84f, 68f, 84f, 82f),
                    new Vector4(64f, 38f, 64f, 50f),
                };
                s.AddRange(UiSprites.Arc(new Vector2(64f, 82f), 20f, 0f, 180f, 16));
                return UiSprites.Strokes("load_lock", 128, t, s);
            }
            case Icon.Warning: // 삼각형 + 느낌표
                return UiSprites.Strokes("load_warning", 128, t, new[]
                {
                    new Vector4(64f, 108f, 16f, 22f), new Vector4(16f, 22f, 112f, 22f), new Vector4(112f, 22f, 64f, 108f),
                    new Vector4(64f, 78f, 64f, 52f), new Vector4(64f, 38f, 64f, 37f),
                });
            default:
                return null;
        }
    }

    // ---------- 만들기 도우미 ----------

    private static void Stretch(RectTransform r)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = Vector2.zero;
        r.offsetMax = Vector2.zero;
    }

    // anchor 위치(화면 비율)에 size 크기로, 가로로 offsetX만큼 옮겨 둔다
    private static void Place(RectTransform r, Vector2 anchor, Vector2 size, float offsetX = 0f)
    {
        r.anchorMin = r.anchorMax = anchor;
        r.pivot = new Vector2(0.5f, 0.5f);
        r.sizeDelta = size;
        r.anchoredPosition = new Vector2(offsetX, 0f);
    }

    private static Image NewImage(string name, Transform parent, Sprite sprite)
    {
        var obj = new GameObject(name, typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        var image = obj.AddComponent<Image>();
        image.sprite = sprite;
        image.raycastTarget = false;
        return image;
    }

    private TextMeshProUGUI NewText(string name, TMP_FontAsset font, float size, Color color)
    {
        var obj = new GameObject(name, typeof(RectTransform));
        obj.transform.SetParent(transform, false);
        var text = obj.AddComponent<TextMeshProUGUI>();
        if (font != null) text.font = font;
        text.fontSize = size;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.Center;
        text.color = color;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.raycastTarget = false;
        return text;
    }
}
