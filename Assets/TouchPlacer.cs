using UnityEngine;

/// <summary>
/// 화면 좌표를 3D 월드 위치로 변환하는 핵심 유틸리티.
///
/// 원래는 "화면을 직접 터치해서 장애물을 수동 배치하는" 기능(TouchPlacer라는
/// 이름의 유래)이었는데, 그 기능 자체는 지금 안 쓰인다. 대신 이 클래스의
/// TryPlaceAtScreenPoint 함수가, 회전 버그 해결 이후 메인 탐지 파이프라인
/// (OnDeviceDetector.TryRaycastAtPoint)의 핵심 좌표 변환 로직으로 재사용되고 있다.
///
/// 왜 이게 중요한지: 예전에는 카메라 렌즈 정보(intrinsics)와 AR 회전값, GPS 방향
/// 보정값을 조합해 3D 방향을 직접 재계산했는데, 요소가 많아 하나라도 어긋나면
/// 전체가 틀어지는 구조적 취약점이 있었다. 이 문제를, 수 주간 한 번도 오작동하지
/// 않았던 (당시) 터치 배치 기능의 검증된 경로(Camera.ScreenPointToRay + Physics.Raycast,
/// 즉 Unity 엔진이 이미 검증한 화면->3D 투영)를 그대로 재사용하는 방식으로 해결했다 -
/// 재구현 대신 검증된 기능 재사용으로, 오류가 발생할 수 있는 지점 자체를 줄인 것.
///
/// A-8 이후: OnDeviceDetector는 광선을 직접 만들어 TryPlaceAlongRay를 부른다. 기본은 여전히
/// ScreenPointToRay로 만든 광선(위의 검증된 경로)이고, 캡처 시점 카메라로 만든 광선(CameraProjection)은
/// 에디터 테스트만 통과한 상태라 폰 확인 전까지 꺼져 있다. 바닥 판정은 두 경로가 같다.
/// </summary>
public static class TouchPlacer
{
    /// <summary>
    /// 화면 좌표 하나에서 광선을 쏘아, 지형(mask)에 처음 부딪히는 지점을 찾는다.
    /// 바닥으로 인정하는 기준(floorDot)을 둬서, 벽처럼 수직에 가까운 표면에
    /// 맞았을 때는 실패로 처리한다 - 장애물은 항상 "바닥 위"에 놓여야 하기 때문.
    /// </summary>
    public static bool TryPlaceAtScreenPoint(Vector2 screenPoint, LayerMask mask, float maxDist, out Vector3 hitPos, out float distance)
    {
        return TryPlaceAlongRay(Camera.main.ScreenPointToRay(screenPoint), mask, maxDist, out hitPos, out distance);
    }

    /// <summary>
    /// A-8: 광선을 직접 받아서 TryPlaceAtScreenPoint와 같은 바닥 판정을 한다.
    /// 캡처 시점 카메라로 만든 광선(CameraProjection)을 쓸 때 부른다.
    /// </summary>
    public static bool TryPlaceAlongRay(Ray ray, LayerMask mask, float maxDist, out Vector3 hitPos, out float distance)
    {
        hitPos = Vector3.zero;
        distance = 0f;

        if (Physics.Raycast(ray, out RaycastHit hit, maxDist, mask))
        {
            float floorDot = Vector3.Dot(hit.normal, Vector3.up);
            if (floorDot < 0.7f) return false; // 수직에 가까운 표면(벽 등)은 바닥으로 안 침

            hitPos = hit.point;
            distance = hit.distance;
            return true;
        }
        return false;
    }
}