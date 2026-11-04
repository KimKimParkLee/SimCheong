using UnityEngine;

/// <summary>
/// DetectionResult.Bounds 안의 점을 월드 광선으로 바꾼다. B는 이 광선을 TouchPlacer.TryPlaceAlongRay에 넣으면 된다.
///
/// frame.Projection이 있으면 캡처 시점 카메라와 displayMatrix로(A-8 새 경로), 없으면 지금 Camera.main에서(예전 경로) 만든다.
/// 예전 경로는 기기에서 검증됐고, 새 경로는 에디터 테스트만 통과한 상태라 탐지기 설정으로 꺼져 있다.
/// </summary>
public static class DetectionRays
{
    private static bool warnedMirrored;

    /// <param name="boundsPoint">Bounds와 같은 좌표(세로 화면 방향 0~1, 왼쪽 위 0,0). 물체 발밑이면 (x, Bounds.yMax).</param>
    public static bool TryCreate(in DetectionFrame frame, Vector2 boundsPoint, out Ray ray)
    {
        if (frame.Projection.HasValue)
        {
            CameraProjection projection = frame.Projection.Value;
            if (!warnedMirrored && projection.IsMirroredFromLegacy(boundsPoint))
            {
                warnedMirrored = true;
                Debug.LogWarning("[DetectionRays] 새 경로가 예전 경로와 좌우 반대다. 실제 displayMatrix를 확인하고 flipV를 켜 본다.");
            }
            return projection.TryTextureToWorldRay(projection.BoundsPointToTextureUv(boundsPoint), out ray);
        }

        ray = default;
        Camera camera = Camera.main;
        if (camera == null) return false;

        Vector2 viewport = CameraProjection.BoundsPointToLegacyViewport(boundsPoint);
        ray = camera.ViewportPointToRay(new Vector3(viewport.x, viewport.y, 0f));
        return true;
    }
}
