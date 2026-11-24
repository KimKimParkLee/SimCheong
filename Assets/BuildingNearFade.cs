using System.Collections;
using Esri.ArcGISMapsSDK.Components;
using Esri.GameEngine.Layers;
using UnityEngine;

/// <summary>
/// A 11/23: 1인칭 3D 지도에서 가까운 건물을 점무늬(디더)로 비치게 한다(성운 11/23 걷기: "건물 때문에 트인 곳이 안 보일 때가 있다").
/// GPS 기준점이 몇 m만 틀려도 건물이 길 위로 와서 앞을 막는다. 먼 건물은 그대로 두고 가까운 것만 비치게 해 길과 위험 표시가 보이게 한다.
///
/// 방법: ArcGIS 건물 셰이더(SceneNodeSurface)를 복사한 SceneNodeSurfaceNearFade(Resources/Shaders)를 쓴다.
/// SDK 셰이더는 원래 Alpha를 Dither와 비교해 잘라서(레이어 Opacity가 이렇게 동작), Alpha에 거리 비율만 곱하면 그만큼 점이 빠진다.
/// 반투명 블렌딩이 아니라 불투명 그리기 그대로라 그리는 비용이 거의 같다(Buddy3 FPS가 빠듯하다).
/// 3D 건물 레이어의 MaterialReference에 이 재질을 넣으면 새로 받는 건물 조각에 쓰이고, 이미 만들어진 조각은 셰이더만 바꿔 끼운다.
///
/// 끄기: 앱 폴더에 a_building_fade_off 파일이 있으면 아무것도 안 한다(시연 전 문제 생길 때).
/// </summary>
public class BuildingNearFade : MonoBehaviour
{
    public const string OffSwitchFileName = "a_building_fade_off";
    public const string FadeShaderPath = "Shaders/SceneNodeSurfaceNearFade";
    private const string SdkMaterialPath = "Materials/Renderables/SceneNodeSurface";

    // 카메라에서 수평 거리. 8m 안은 30%만 그리고, 25m까지 점점 진해진다. 사람 눈높이에서 길 건너 건물(10~20m)은 반쯤 비친다.
    public const float FadeStart = 8f;
    public const float FadeEnd = 25f;
    public const float MinAlpha = 0.3f;

    private static readonly int FadeStartId = Shader.PropertyToID("_SimBuildingFadeStart");
    private static readonly int FadeEndId = Shader.PropertyToID("_SimBuildingFadeEnd");
    private static readonly int MinAlphaId = Shader.PropertyToID("_SimBuildingFadeMinAlpha");

    private Shader fadeShader;
    private Material fadeMaterial;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<ArcGISMapComponent>() == null) return; // 지도 없는 씬(테스트 등)
        var go = new GameObject("BuildingNearFade");
        DontDestroyOnLoad(go);
        go.AddComponent<BuildingNearFade>();
    }

    /// <summary>카메라에서 수평 거리 distance(m)인 곳에서 남기는 비율. 셰이더(BuildingNearFade.hlsl)와 같은 식이다.</summary>
    public static float AlphaAt(float distance, float start = FadeStart, float end = FadeEnd, float minAlpha = MinAlpha)
    {
        if (end <= 0f) return 1f;
        float t = Mathf.Clamp01((distance - start) / Mathf.Max(end - start, 0.001f));
        return Mathf.Lerp(minAlpha, 1f, t);
    }

    private static bool HasOffSwitch()
    {
        try { return System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, OffSwitchFileName)); }
        catch { return false; }
    }

    private IEnumerator Start()
    {
        if (HasOffSwitch())
        {
            Shader.SetGlobalFloat(FadeEndId, 0f);
            Debug.Log($"[A 건물] 가까운 건물 비치기 끔 ({OffSwitchFileName} 파일)");
            yield break;
        }

        fadeShader = Resources.Load<Shader>(FadeShaderPath);
        var sdkMaterial = Resources.Load<Material>(SdkMaterialPath);
        if (fadeShader == null || !fadeShader.isSupported || sdkMaterial == null)
        {
            Debug.LogWarning($"[A 건물] 비치기 셰이더를 못 씀 (셰이더 {(fadeShader == null ? "없음" : fadeShader.isSupported ? "됨" : "지원 안 됨")}, SDK 재질 {(sdkMaterial == null ? "없음" : "있음")}) → 건물 그대로");
            yield break;
        }

        Shader.SetGlobalFloat(FadeStartId, FadeStart);
        Shader.SetGlobalFloat(FadeEndId, FadeEnd);
        Shader.SetGlobalFloat(MinAlphaId, MinAlpha);
        fadeMaterial = new Material(sdkMaterial) { name = "SceneNodeSurfaceNearFade", shader = fadeShader };

        var map = FindAnyObjectByType<ArcGISMapComponent>();
        int layers = 0;
        float deadline = Time.realtimeSinceStartup + 30f;
        while (layers == 0 && Time.realtimeSinceStartup < deadline)
        {
            layers = SetLayerMaterial(map);
            SwapExisting(map);
            if (layers == 0) yield return new WaitForSecondsRealtime(0.5f);
        }
        Debug.Log($"[A 건물] 가까운 건물 비치기 켬: {FadeStart:F0}m 안 {MinAlpha * 100f:F0}% → {FadeEnd:F0}m 그대로 (3D 건물 레이어 {layers}개)");

        // 레이어에 넣기 전에 만들어진 조각을 몇 번 더 바꿔 끼우고, 실제로 몇 개가 새 셰이더인지 남긴다(SDK가 되돌리는지 확인).
        for (int i = 0; i < 4; i++)
        {
            yield return new WaitForSecondsRealtime(5f);
            int swapped = SwapExisting(map);
            if (i == 3) Debug.Log($"[A 건물] 건물 조각 {CountFaded(map)}개가 비치기 셰이더 (방금 바꿔 끼움 {swapped}개)");
        }
    }

    // 3D 건물 레이어에 재질을 넣는다. 넣은 레이어 수.
#pragma warning disable 618 // APIObject는 다음 버전에서 빠진다고 표시돼 있다. 지금(2.3)은 레이어에 재질을 넣는 유일한 길이다
    private int SetLayerMaterial(ArcGISMapComponent map)
    {
        if (map == null || map.Layers == null) return 0;
        int n = 0;
        foreach (var layer in map.Layers)
        {
            if (layer?.APIObject is ArcGIS3DObjectSceneLayer objects)
            {
                objects.MaterialReference = fadeMaterial;
                n++;
            }
        }
        return n;
    }
#pragma warning restore 618

    // 이미 만들어진 건물 조각의 재질 셰이더를 바꿔 끼운다. SDK는 조각마다 재질을 복제해 쓰고 속성 이름이 같아 값은 그대로 남는다.
    private int SwapExisting(ArcGISMapComponent map)
    {
        if (map == null) return 0;
        int n = 0;
        foreach (var r in map.GetComponentsInChildren<MeshRenderer>(false))
        {
            Material m = r.sharedMaterial;
            if (m == null || m.shader == fadeShader || !IsSdkBuildingShader(m.shader)) continue;
            m.shader = fadeShader;
            n++;
        }
        return n;
    }

    private int CountFaded(ArcGISMapComponent map)
    {
        int n = 0;
        foreach (var r in map.GetComponentsInChildren<MeshRenderer>(false))
            if (r.sharedMaterial != null && r.sharedMaterial.shader == fadeShader) n++;
        return n;
    }

    // SDK의 조명 건물 셰이더만(SceneNodeSurface). 지형(TileSurface)·조명 없는 건물(UnlitSceneNodeSurface)은 건드리지 않는다.
    private static bool IsSdkBuildingShader(Shader s) => s != null && s.name.EndsWith("/SceneNodeSurface");

    private void OnDestroy()
    {
        if (fadeMaterial != null) Destroy(fadeMaterial);
    }
}
