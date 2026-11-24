// A 11/23: 가까운 건물을 점무늬(디더)로 비치게 한다. SceneNodeSurfaceNearFade.shadergraph의 Custom Function이 부른다.
// 1인칭 3D 지도에서 바로 옆 건물이 화면을 막아 트인 곳이 안 보였다(GPS 기준점이 몇 m 틀리면 건물이 길 위로 온다).
// SDK 셰이더는 이미 Alpha를 Dither 기준과 비교해 자른다(AlphaClipThreshold = Dither). 그래서 Alpha만 줄이면 그만큼 점이 빠진다.
// 거리는 카메라에서 수평 거리다. 높은 벽도 아래만이 아니라 기둥처럼 통째로 비친다.
// 값은 BuildingNearFade.cs가 전역으로 넣는다. 안 넣으면(0) 끝 거리가 0이라 페이드가 없다.
#ifndef SIMCHEONG_BUILDING_NEAR_FADE_INCLUDED
#define SIMCHEONG_BUILDING_NEAR_FADE_INCLUDED

float _SimBuildingFadeStart;    // 이 거리(m) 안은 가장 많이 비친다
float _SimBuildingFadeEnd;      // 이 거리(m) 밖은 그대로
float _SimBuildingFadeMinAlpha; // 가장 가까울 때 남기는 비율 (0.3이면 점의 30%만 그린다)

float SimBuildingFade(float3 worldPosition)
{
    if (_SimBuildingFadeEnd <= 0.0) return 1.0;
    float2 d = worldPosition.xz - _WorldSpaceCameraPos.xz;
    float dist = length(d);
    float t = saturate((dist - _SimBuildingFadeStart) / max(_SimBuildingFadeEnd - _SimBuildingFadeStart, 0.001));
    return lerp(_SimBuildingFadeMinAlpha, 1.0, t);
}

void BuildingNearFade_float(float3 WorldPosition, float Alpha, out float Out)
{
    Out = Alpha * SimBuildingFade(WorldPosition);
}

void BuildingNearFade_half(half3 WorldPosition, half Alpha, out half Out)
{
    Out = Alpha * (half)SimBuildingFade((float3)WorldPosition);
}

#endif
