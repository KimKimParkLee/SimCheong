using NUnit.Framework;
using UnityEditor;
using UnityEngine;

// A 11/23: 가까운 건물 비치기(BuildingNearFade). 손으로 고친 셰이더 그래프가 오류 셰이더로 들어가도 빌드는 실패하지 않아서 여기서 막는다.
public class BuildingNearFadeTests
{
    [Test]
    public void AlphaAt_FadesNearBuildingsOnly()
    {
        Assert.That(BuildingNearFade.AlphaAt(0f), Is.EqualTo(BuildingNearFade.MinAlpha).Within(1e-5f), "발밑은 가장 많이 비친다");
        Assert.That(BuildingNearFade.AlphaAt(BuildingNearFade.FadeStart), Is.EqualTo(BuildingNearFade.MinAlpha).Within(1e-5f));
        Assert.That(BuildingNearFade.AlphaAt(BuildingNearFade.FadeEnd), Is.EqualTo(1f).Within(1e-5f), "끝 거리부터 그대로");
        Assert.That(BuildingNearFade.AlphaAt(100f), Is.EqualTo(1f), "먼 건물은 그대로");
        float mid = BuildingNearFade.AlphaAt((BuildingNearFade.FadeStart + BuildingNearFade.FadeEnd) * 0.5f);
        Assert.That(mid, Is.GreaterThan(BuildingNearFade.MinAlpha).And.LessThan(1f), "가운데는 반쯤");
        Assert.That(BuildingNearFade.AlphaAt(5f, 0f, 0f, 0.3f), Is.EqualTo(1f), "값을 안 넣으면(끝 0) 페이드 없음");
    }

    [Test]
    public void FadeShader_ImportsWithoutErrors_AndKeepsSdkProperties()
    {
        var fade = Resources.Load<Shader>(BuildingNearFade.FadeShaderPath);
        Assert.That(fade, Is.Not.Null, "Resources/Shaders/SceneNodeSurfaceNearFade");
        Assert.That(ShaderUtil.ShaderHasError(fade), Is.False, "셰이더 그래프가 오류 없이 들어와야 한다");
        Assert.That(fade.name, Does.Contain("SceneNodeSurface"), "DarkUiTheme의 건물 색칠이 이름으로 찾는다");

        var sdk = Resources.Load<Material>("Materials/Renderables/SceneNodeSurface");
        Assert.That(sdk, Is.Not.Null);
        Shader original = sdk.shader;
        int n = original.GetPropertyCount();
        for (int i = 0; i < n; i++)
        {
            string name = original.GetPropertyName(i);
            Assert.That(fade.FindPropertyIndex(name), Is.GreaterThanOrEqualTo(0), $"SDK가 이름으로 넣는 속성 {name}");
        }
    }
}
