using NUnit.Framework;
using UnityEngine;

// A-26: 검정·회색 화면 색과 코드로 만든 모양(복도·내 위치 화살촉) 확인
public class UiThemeTests
{
    [Test]
    public void TextColors_MeetWcagAaOnTheirBackgrounds()
    {
        Color card = UiTheme.SurfaceSolid;
        Assert.That(UiTheme.ContrastRatio(UiTheme.TextPrimary, card), Is.GreaterThanOrEqualTo(4.5f), "카드 위 흰 글자");
        Assert.That(UiTheme.ContrastRatio(UiTheme.TextSecondary, card), Is.GreaterThanOrEqualTo(4.5f), "카드 위 회색 글자");
        Assert.That(UiTheme.ContrastRatio(UiTheme.TextBody, UiTheme.Raised), Is.GreaterThanOrEqualTo(4.5f), "버튼 글자");
        Assert.That(UiTheme.ContrastRatio(Color.white, UiTheme.DangerFill), Is.GreaterThanOrEqualTo(4.5f), "위험 배너 흰 글자");
        Assert.That(UiTheme.ContrastRatio(UiTheme.CautionText, UiTheme.Caution), Is.GreaterThanOrEqualTo(4.5f), "주의 배너 검정 글자");
        Assert.That(UiTheme.ContrastRatio(UiTheme.Safe, card), Is.GreaterThanOrEqualTo(4.5f), "안전 배지 초록");
    }

    [Test]
    public void ContrastRatio_KnownValues()
    {
        Assert.That(UiTheme.ContrastRatio(Color.white, Color.black), Is.EqualTo(21f).Within(0.01f));
        Assert.That(UiTheme.ContrastRatio(Color.gray, Color.gray), Is.EqualTo(1f).Within(0.001f));
        Assert.That(UiTheme.ContrastRatio(Color.black, Color.white), Is.EqualTo(21f).Within(0.01f), "순서가 바뀌어도 같다");
    }

    [Test]
    public void Hex_ReadsRgb()
    {
        Color c = UiTheme.Hex(0x0A1B2C, 0.5f);
        Assert.That(c.r, Is.EqualTo(10f / 255f).Within(1e-6f));
        Assert.That(c.g, Is.EqualTo(27f / 255f).Within(1e-6f));
        Assert.That(c.b, Is.EqualTo(44f / 255f).Within(1e-6f));
        Assert.That(c.a, Is.EqualTo(0.5f));
        Assert.That(UiTheme.ToHtml(UiTheme.Hex(0xFAFAFA)), Is.EqualTo("#FAFAFA"));
    }

    [Test]
    public void LaneAlpha_EdgesBrighterThanMiddle_AndFadesFarAway()
    {
        float middle = HallwayVisualizer.LaneAlpha(0.5f, 0.3f);
        float edge = HallwayVisualizer.LaneAlpha(0.975f, 0.3f); // 가장자리 선은 폭의 바깥 3~5% 근처
        Assert.That(edge, Is.GreaterThan(middle * 4f), "가장자리 선이 안쪽보다 훨씬 진하다");
        Assert.That(middle, Is.GreaterThan(0f).And.LessThan(0.15f), "안쪽은 아주 옅다");
        Assert.That(HallwayVisualizer.LaneAlpha(0.975f, 0.8f), Is.LessThan(edge), "멀어질수록 흐려진다");
        Assert.That(HallwayVisualizer.LaneAlpha(0.975f, 1f), Is.EqualTo(0f).Within(1e-4f), "먼 끝은 투명");
        Assert.That(HallwayVisualizer.LaneAlpha(0.5f, 0f), Is.EqualTo(0f).Within(1e-4f), "발밑 시작도 부드럽게");
        Assert.That(HallwayVisualizer.LaneAlpha(0.2f, 0.3f), Is.EqualTo(HallwayVisualizer.LaneAlpha(0.8f, 0.3f)).Within(1e-5f), "좌우 대칭");
    }

    [Test]
    public void FarClip_StopsJustPastLinearFog()
    {
        Assert.That(DarkUiTheme.FarClipFor(1000f, true, FogMode.Linear, 260f), Is.EqualTo(280f), "안개 끝 + 20m");
        Assert.That(DarkUiTheme.FarClipFor(1000f, false, FogMode.Linear, 260f), Is.EqualTo(1000f), "안개가 없으면 그대로");
        Assert.That(DarkUiTheme.FarClipFor(1000f, true, FogMode.Exponential, 260f), Is.EqualTo(1000f), "선형 안개만");
        Assert.That(DarkUiTheme.FarClipFor(100f, true, FogMode.Linear, 260f), Is.EqualTo(100f), "원래보다 늘리지 않는다");
    }

    [Test]
    public void ArrowMesh_PointsForward_AndFacesUp()
    {
        Mesh mesh = PlayerMarkerVisualizer.MakeArrowMesh(1f);
        try
        {
            Assert.That(mesh.vertexCount, Is.EqualTo(4));
            Assert.That(mesh.triangles.Length, Is.EqualTo(6));
            Assert.That(mesh.bounds.max.z, Is.GreaterThan(-mesh.bounds.min.z), "뾰족한 끝(+Z)이 뒤보다 멀다");
            Assert.That(mesh.bounds.extents.x, Is.LessThan(1f), "반지름 안에 들어간다");
            foreach (var n in mesh.normals) Assert.That(n.y, Is.GreaterThan(0.99f), "위에서 보이는 면");
        }
        finally
        {
            Object.DestroyImmediate(mesh);
        }
    }
}
