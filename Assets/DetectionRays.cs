using UnityEngine;

/// <summary>
/// DetectionResult.Bounds 안의 점을 월드 광선으로 바꾼다. B는 이 광선을 TouchPlacer.TryPlaceAlongRay에 넣으면 된다.
///
/// frame.Projection이 있으면 캡처 시점 카메라와 displayMatrix로(A-8 새 경로), 없으면 지금 Camera.main에서(예전 경로) 만든다.
/// Projection이 예전 경로 스냅샷(legacyViewport)이면 예전 경로 식을 캡처 시점 카메라로 계산한다(B-11 비동기 추론).
/// 예전 경로는 기기에서 검증됐고, 새 경로는 에디터 테스트만 통과한 상태라 탐지기 설정으로 꺼져 있다.
/// 새 경로가 예전 경로와 좌우 반대면 반대쪽으로 위험을 알리게 되므로, 그 점은 예전 경로로 계산한다.
/// </summary>
public static class DetectionRays
{
    private static bool warnedMirrored;

    /// <summary>경고는 앱 실행 중 한 번만 나온다. 테스트가 순서와 상관없이 경고를 확인할 수 있게 되돌린다.</summary>
    public static void ResetWarningForTests() => warnedMirrored = false;

    /// <param name="boundsPoint">Bounds와 같은 좌표(세로 화면 방향 0~1, 왼쪽 위 0,0). 물체 발밑이면 (x, Bounds.yMax).</param>
    public static bool TryCreate(in DetectionFrame frame, Vector2 boundsPoint, out Ray ray)
    {
        if (frame.Projection.HasValue && frame.Projection.Value.legacyViewport)
        {
            // 예전 경로와 같은 식을 캡처 시점 카메라로 계산한다. 추론이 비동기라 결과가 늦게 와도 그 사이 폰이 돈 만큼 어긋나지 않는다(B-11).
            ray = frame.Projection.Value.ViewportToWorldRay(CameraProjection.BoundsPointToLegacyViewport(boundsPoint));
            return true;
        }

        if (frame.Projection.HasValue)
        {
            CameraProjection projection = frame.Projection.Value;
            if (!projection.IsMirroredFromLegacy(boundsPoint))
                return projection.TryTextureToWorldRay(projection.BoundsPointToTextureUv(boundsPoint), out ray);

            if (!warnedMirrored)
            {
                warnedMirrored = true;
                Debug.LogWarning("[DetectionRays] 새 경로가 예전 경로와 좌우 반대라 예전 경로로 계산한다. 실제 displayMatrix를 확인하고 flipV를 켜 본다.");
            }
        }

        ray = default;
        Camera camera = Camera.main;
        if (camera == null) return false;

        Vector2 viewport = CameraProjection.BoundsPointToLegacyViewport(boundsPoint);
        ray = camera.ViewportPointToRay(new Vector3(viewport.x, viewport.y, 0f));
        return true;
    }
}
