using NUnit.Framework;
using UnityEngine;

// PerformanceHUD가 폰에서 작고 YOLO 미리보기와 겹치던 문제를 검증한다. 화면 없이 좌표만 계산한다.
public class PerformanceHudLayoutTests
{
    // 씬의 오른쪽 위 기준 값이다 (Canvas 1080x2400). 가운데 위치와 크기가 이렇게 놓여 있다.
    private static readonly Vector2 PreviewCenter = new Vector2(-180f, -580f);
    private static readonly Vector2 MinimapCenter = new Vector2(-180f, -920f);
    private const float FrameSize = 320f;

    [TestCase(1080, 2400)]
    [TestCase(1440, 3200)]
    [TestCase(720, 1600)]
    [TestCase(1080, 1920)]
    [TestCase(1170, 2532)]
    public void PanelDoesNotOverlapPreviewOrMinimap(int width, int height)
    {
        Rect panel = Panel(width, height);

        Assert.IsFalse(panel.Overlaps(FrameRect(PreviewCenter, width, height)), "YOLO 미리보기와 겹치면 안 된다.");
        Assert.IsFalse(panel.Overlaps(FrameRect(MinimapCenter, width, height)), "미니맵과 겹치면 안 된다.");
    }

    [TestCase(1080, 2400)]
    [TestCase(1440, 3200)]
    [TestCase(720, 1600)]
    [TestCase(1080, 1920)]
    public void PanelStaysInsideScreen(int width, int height)
    {
        Rect panel = Panel(width, height);

        Assert.That(panel.xMin, Is.GreaterThanOrEqualTo(0f));
        Assert.That(panel.yMin, Is.GreaterThanOrEqualTo(0f));
        Assert.That(panel.xMax, Is.LessThanOrEqualTo(width + 0.01f));
        Assert.That(panel.yMax, Is.LessThanOrEqualTo(height + 0.01f));
    }

    [Test]
    public void PanelAvoidsCutoutOnTheRight()
    {
        var safeArea = new Rect(0f, 0f, 1000f, 2400f);

        Rect panel = PerformanceHudLayout.GetPanel(1080, 2400, safeArea);

        Assert.That(panel.xMax, Is.LessThanOrEqualTo(1000f + 0.01f));
    }

    [Test]
    public void FontMatchesReferenceResolution()
    {
        Assert.AreEqual(PerformanceHudLayout.BaseFontSize, PerformanceHudLayout.GetFontSize(1080, 2400));
    }

    // 고정 크기였을 때는 해상도가 높을수록 글씨가 작아 보였다.
    [Test]
    public void FontGrowsWithResolution()
    {
        Assert.AreEqual(48, PerformanceHudLayout.GetFontSize(1440, 3200));
        Assert.AreEqual(24, PerformanceHudLayout.GetFontSize(720, 1600));
    }

    [Test]
    public void ScaleMatchesCanvasScalerAtHalfMatch()
    {
        Assert.AreEqual(1f, PerformanceHudLayout.GetScale(1080, 2400), 0.0001f);
        Assert.AreEqual(Mathf.Sqrt(0.8f), PerformanceHudLayout.GetScale(1080, 1920), 0.0001f);
    }

    private static Rect Panel(int width, int height)
    {
        return PerformanceHudLayout.GetPanel(width, height, new Rect(0f, 0f, width, height));
    }

    // 오른쪽 위 기준 값을 화면 좌표(왼쪽 위 0,0)로 바꾼다. Canvas Scaler와 같은 배율을 쓴다.
    private static Rect FrameRect(Vector2 center, int width, int height)
    {
        float scale = PerformanceHudLayout.GetScale(width, height);
        float size = FrameSize * scale;
        return new Rect(width + center.x * scale - size / 2f, -center.y * scale - size / 2f, size, size);
    }
}
