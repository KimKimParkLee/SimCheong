using UnityEngine;

/// <summary>
/// 앱 화면 색 (A-26, 검정·회색 내비 스타일). 화면마다 색을 따로 정하지 않고 여기 값을 같이 쓴다.
/// 바탕은 거의 검정, 판·카드는 진회색, 글자는 흰색·밝은 회색이다. 상태 색(안전 초록, 주의 주황, 위험 빨강)만 색을 쓴다.
/// 글자 색은 WCAG AA 대비(4.5:1) 이상이 되게 골랐다(UiThemeTests가 확인한다).
/// </summary>
public static class UiTheme
{
    // 바탕·지도
    public static readonly Color Background = Hex(0x0A0A0A);      // 카메라 바탕, 안개
    public static readonly Color Ground = Hex(0x121212);
    public static readonly Color Ambient = Hex(0x2E2E2E);         // 지도·모델 주변광 (그늘진 면 밝기)

    // 판·카드
    public static readonly Color Surface = Hex(0x1A1A1A, 0.94f);  // 배너·패널 바탕 (살짝 비친다)
    public static readonly Color SurfaceSolid = Hex(0x1A1A1A);
    public static readonly Color Raised = Hex(0x262626);          // 버튼·목록 칸
    public static readonly Color Border = Hex(0x2A2A2A);
    public static readonly Color BorderStrong = Hex(0x404040);

    // 글자
    public static readonly Color TextPrimary = Hex(0xFAFAFA);
    public static readonly Color TextBody = Hex(0xE5E5E5);
    public static readonly Color TextSecondary = Hex(0xA3A3A3);
    public static readonly Color TextMuted = Hex(0x737373);

    // 상태
    public static readonly Color Safe = Hex(0x4ADE80);            // 아이콘·글자용 밝은 초록
    public static readonly Color SafeFill = Hex(0x16A34A);
    public static readonly Color Caution = Hex(0xF59E0B);
    public static readonly Color CautionText = Hex(0x1A1A1A);     // 주황 바탕 위 글자 (흰색은 대비가 부족하다)
    public static readonly Color Danger = Hex(0xEF4444);          // 바닥 고리·아이콘
    public static readonly Color DangerFill = Hex(0xDC2626);      // 위험 배너 바탕 (흰 글자 대비 4.8:1)
    public static readonly Color Stale = Hex(0x737373);

    // 3D 표시
    public static readonly Color Lane = new Color(1f, 1f, 1f, 1f); // 복도 (투명도는 텍스처가 정한다)
    public static readonly Color LaneWarning = Hex(0xF59E0B);
    public static readonly Color Model = Hex(0xD4D4D4);           // 위험 대상 모델

    public static Color WithAlpha(Color c, float a) => new Color(c.r, c.g, c.b, a);

    public static Color Hex(int rgb, float alpha = 1f)
    {
        return new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);
    }

    /// <summary>"#RRGGBB" (TMP 서식 태그용)</summary>
    public static string ToHtml(Color c) => "#" + ColorUtility.ToHtmlStringRGB(c);

    /// <summary>WCAG 상대 휘도 대비 (1~21). 불투명 색끼리만 의미가 있다.</summary>
    public static float ContrastRatio(Color a, Color b)
    {
        float la = Luminance(a), lb = Luminance(b);
        if (la < lb) (la, lb) = (lb, la);
        return (la + 0.05f) / (lb + 0.05f);
    }

    private static float Luminance(Color c)
    {
        return 0.2126f * Channel(c.r) + 0.7152f * Channel(c.g) + 0.0722f * Channel(c.b);
    }

    private static float Channel(float v) => v <= 0.03928f ? v / 12.92f : Mathf.Pow((v + 0.055f) / 1.055f, 2.4f);
}
