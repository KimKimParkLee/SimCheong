using UnityEngine;

/// <summary>
/// A-8: 카메라 영상 속 한 점을 월드 광선으로 바꾸는, 캡처 시점의 카메라 투영 스냅샷.
///
/// 지금 OnDeviceDetector는 영상 좌표를 화면 전체에 그대로 늘려서(화면 비율 무시) 광선을 쏜다.
/// AR 배경은 영상 가장자리를 잘라서 화면을 채우므로, 화면 가장자리 물체일수록 방향이 틀어진다.
/// 또 광선을 추론이 끝난 시점의 카메라로 쏴서, 그 사이 폰이 돌면 어긋난다.
///
/// 이 구조체는 캡처할 때의 카메라 포즈·투영 행렬·디스플레이 행렬을 같이 저장해 두고,
///   1) 영상 좌표 → 화면(viewport) 좌표: AR 배경 셰이더가 쓰는 displayMatrix를 거꾸로 풀어서 (잘림 반영)
///   2) 화면 좌표 → 월드 광선: 저장해 둔 투영 행렬과 포즈로 (캡처 시점 기준)
/// 계산한다.
///
/// 영상 좌표 규약은 카메라 텍스처 UV 그대로다 (0~1). ARCore CPU 이미지는 첫 줄이 맨 윗줄이라
/// "왼쪽 위 (0,0)"로 보면 되지만, 실제 기기에서 방향이 맞는지는 폰으로 확인해야 한다 (A-8 검증 항목).
///
/// 역산 식은 ARCore 배경 셰이더 기준 (u, v, 1, 0)이다. ARKit은 (u, v, 1, 1)이라 m30·m31이 0이 아니면 어긋난다.
/// 그래서 CameraProjectionTracker는 iOS에서 캡처를 거절하고, 탐지는 예전 경로로 간다.
/// 광선은 ScreenPointToRay처럼 near plane에서 나간다. 그래서 hit.distance(1.5m 하한, 라벨별 최대 거리)가 두 경로에서 같은 기준이다.
/// </summary>
public readonly struct CameraProjection
{
    public readonly Vector3 position;
    public readonly Quaternion rotation;
    public readonly Matrix4x4 projection;
    public readonly Matrix4x4 display;
    public readonly bool hasDisplay;
    public readonly bool flipV; // 폰 확인용 스위치. 세로 화면에서 텍스처 v는 좌우 방향이다 (BoundsPointToTextureUv)

    /// <summary>
    /// 예전 경로의 viewport 식(BoundsPointToLegacyViewport)을 캡처 시점 카메라로 계산한다(B-11).
    /// 추론이 비동기라 결과가 늦게 와도, 폰에서 검증된 예전 경로의 방향을 그대로 쓰면서 그 사이 폰이 돈 만큼은 어긋나지 않게 한다.
    /// </summary>
    public readonly bool legacyViewport;

    public CameraProjection(Vector3 position, Quaternion rotation, Matrix4x4 projection, Matrix4x4? display, bool flipV = false, bool legacyViewport = false)
    {
        this.flipV = flipV;
        this.legacyViewport = legacyViewport;
        this.position = position;
        this.rotation = rotation;
        this.projection = projection;
        this.display = display ?? Matrix4x4.identity;
        hasDisplay = display.HasValue;
    }

    /// <summary>지금 카메라 상태를 저장한다. 프레임 정보가 없으면 카메라의 투영 행렬을 쓴다.</summary>
    public static CameraProjection Capture(Camera camera, Matrix4x4? frameProjection, Matrix4x4? frameDisplay, bool flipV = false)
    {
        Transform t = camera.transform;
        return new CameraProjection(t.position, t.rotation, frameProjection ?? camera.projectionMatrix, frameDisplay, flipV);
    }

    /// <summary>
    /// 예전 경로를 캡처 시점으로 고정한 스냅샷(B-11). Camera.ViewportPointToRay와 같은 카메라 포즈와 투영 행렬을 저장한다.
    /// AR 배경이 카메라의 projectionMatrix를 매 프레임 영상 투영으로 맞추므로, 그대로 저장하면 된다.
    /// </summary>
    public static CameraProjection CaptureLegacy(Camera camera)
    {
        Transform t = camera.transform;
        return new CameraProjection(t.position, t.rotation, camera.projectionMatrix, null, legacyViewport: true);
    }

    /// <summary>
    /// 카메라 텍스처 UV → 화면 viewport 좌표 (왼쪽 아래 0,0 ~ 오른쪽 위 1,1).
    /// AR 배경 셰이더는 textureUV = (u, v, 1, 0) * display (행벡터) 로 화면 → 텍스처를 계산하므로, 그 식을 거꾸로 푼다.
    /// 화면 밖(잘려서 안 보이는 부분)이어도 값은 돌려준다. 행렬이 뒤집을 수 없는 모양이면 false.
    /// </summary>
    public bool TryTextureToViewport(Vector2 textureUv, out Vector2 viewport)
    {
        viewport = textureUv;
        if (!hasDisplay) return true;

        // tx = u*m00 + v*m10 + m20,  ty = u*m01 + v*m11 + m21
        float a = display.m00, b = display.m10, c = display.m01, d = display.m11;
        float det = a * d - b * c;
        if (Mathf.Abs(det) < 1e-6f) return false;

        float rx = textureUv.x - display.m20;
        float ry = textureUv.y - display.m21;
        viewport = new Vector2((d * rx - b * ry) / det, (a * ry - c * rx) / det);
        return true;
    }

    /// <summary>화면 viewport 좌표 → 캡처 시점 카메라의 월드 광선. Camera.ViewportPointToRay와 같은 계산 (near plane에서 출발).</summary>
    public Ray ViewportToWorldRay(Vector2 viewport)
    {
        // viewport → NDC(-1~1) → 투영 행렬을 되돌려 카메라 공간 점. 카메라 공간은 -Z가 앞이라 z를 뒤집어 로컬 좌표로 쓴다.
        Matrix4x4 inverse = projection.inverse;
        Vector3 near = Unproject(inverse, viewport, -1f);
        Vector3 far = Unproject(inverse, viewport, 1f);
        return new Ray(position + rotation * near, rotation * (far - near).normalized);
    }

    private static Vector3 Unproject(Matrix4x4 inverse, Vector2 viewport, float ndcZ)
    {
        Vector4 p = inverse * new Vector4(viewport.x * 2f - 1f, viewport.y * 2f - 1f, ndcZ, 1f);
        return new Vector3(p.x, p.y, -p.z) / p.w;
    }

    /// <summary>
    /// 예전 경로(영상을 화면 전체에 늘려 ScreenPointToRay)가 쓰는 viewport. 기기에서 방향이 검증된 식이라
    /// 새 경로가 같은 쪽으로 가는지 확인하는 기준으로 쓴다.
    /// </summary>
    public static Vector2 LegacyViewport(Vector2 point, int imageWidth, int imageHeight)
    {
        return new Vector2(point.y / imageHeight, 1f - point.x / imageWidth);
    }

    /// <summary>
    /// DetectionResult.Bounds 안의 점(세로 화면 방향 0~1, 왼쪽 위 0,0) → 예전 경로가 쓰는 viewport.
    /// Bounds는 전체 영상 기준이라 잘림은 반영되지 않는다 (예전 경로가 원래 그렇다).
    /// </summary>
    public static Vector2 BoundsPointToLegacyViewport(Vector2 boundsPoint)
    {
        return new Vector2(boundsPoint.x, 1f - boundsPoint.y);
    }

    /// <summary>
    /// DetectionResult.Bounds 안의 점 → 카메라 텍스처 UV. 텍스처는 가로 센서 방향이라 축이 바뀐다:
    /// 화면 아래로 갈수록 u가 커지고, 화면 오른쪽으로 갈수록 v가 작아진다.
    /// DetectorPointToTextureUv와 같은 위치를 가리키는지는 CameraProjectionTests가 확인한다.
    /// </summary>
    public Vector2 BoundsPointToTextureUv(Vector2 boundsPoint)
    {
        return new Vector2(boundsPoint.y, flipV ? boundsPoint.x : 1f - boundsPoint.x);
    }

    /// <summary>
    /// Bounds 안의 점에 대한 새 경로 viewport가 예전 경로와 좌우 반대인지 (폰에서 실제 displayMatrix 부호가 가정과 다를 때 잡으려고).
    /// 화면 가운데 근처(x가 0.5 ± centerMargin 안)는 잘림 때문에 갈릴 수 있어서 판단하지 않고 false.
    /// </summary>
    public bool IsMirroredFromLegacy(Vector2 boundsPoint, float centerMargin = 0.15f)
    {
        float legacyX = boundsPoint.x - 0.5f;
        if (Mathf.Abs(legacyX) < centerMargin) return false;
        if (!TryTextureToViewport(BoundsPointToTextureUv(boundsPoint), out Vector2 viewport)) return false;
        return Mathf.Sign(viewport.x - 0.5f) != Mathf.Sign(legacyX);
    }

    /// <summary>
    /// OnDeviceDetector가 넘기는 "회전 전" 점 → 카메라 텍스처 UV (0~1, 왼쪽 위 0,0).
    ///
    /// 이 점은 CPU 이미지 픽셀 그대로가 아니다. MirrorY(열 뒤집기) → RotateInto → SpawnAtRaycastHit의 역회전을
    /// 거치면 (rawX, H - rawY)가 된다 (raw는 CPU 이미지, 첫 줄이 맨 윗줄). 그래서 v = 1 - y/H로 되돌린다.
    /// 예전 경로(화면 x = y/H)와 같은 쪽으로 가는지는 CameraProjectionTests가 확인한다.
    ///
    /// 세로 화면에서 텍스처 v는 화면의 좌우 방향이다. flipV는 폰 확인용 스위치로,
    /// 폰에서 물체가 좌우 반대 위치에 잡히면 켠다 (A-8 검증 항목).
    /// </summary>
    public static Vector2 DetectorPointToTextureUv(Vector2 point, int imageWidth, int imageHeight, bool flipV)
    {
        float u = point.x / imageWidth;
        float v = 1f - point.y / imageHeight;
        return new Vector2(u, flipV ? 1f - v : v);
    }

    /// <summary>카메라 텍스처 UV → 캡처 시점 월드 광선.</summary>
    public bool TryTextureToWorldRay(Vector2 textureUv, out Ray ray)
    {
        ray = default;
        if (!TryTextureToViewport(textureUv, out Vector2 viewport)) return false;
        ray = ViewportToWorldRay(viewport);
        return true;
    }
}
