using NUnit.Framework;
using UnityEngine;

// A-8: CameraProjection 계산을 에디터에서 확인한다. 실제 displayMatrix 모양과 영상 좌우 방향은 폰으로 따로 확인해야 한다.
public class CameraProjectionTests
{
    private GameObject cameraObject;
    private Camera camera;

    [SetUp]
    public void SetUp()
    {
        cameraObject = new GameObject("A8 Camera");
        camera = cameraObject.AddComponent<Camera>();
        camera.fieldOfView = 63f;
        camera.aspect = 9f / 20f; // 세로로 긴 폰 화면
        cameraObject.transform.SetPositionAndRotation(new Vector3(3f, 1.6f, -2f), Quaternion.Euler(12f, 37f, -4f));
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(cameraObject);
    }

    [TestCase(0.5f, 0.5f)]
    [TestCase(0.1f, 0.2f)]
    [TestCase(0.9f, 0.05f)]
    [TestCase(0f, 1f)]
    public void ViewportRay_MatchesUnityCamera(float u, float v)
    {
        var projection = CameraProjection.Capture(camera, null, null);
        Ray expected = camera.ViewportPointToRay(new Vector3(u, v, 0f));
        Ray actual = projection.ViewportToWorldRay(new Vector2(u, v));

        Assert.That(Vector3.Dot(expected.direction, actual.direction), Is.GreaterThan(0.99999f));
        Assert.That(Vector3.Distance(actual.origin, expected.origin), Is.LessThan(1e-3f), "near plane에서 출발해야 거리 기준이 예전 경로와 같음");
    }

    [Test]
    public void CapturedPose_IgnoresLaterCameraMovement()
    {
        var projection = CameraProjection.Capture(camera, null, null);
        Ray before = camera.ViewportPointToRay(new Vector3(0.3f, 0.6f, 0f));

        cameraObject.transform.Rotate(0f, 25f, 0f); // 추론하는 동안 폰이 돌아감
        Ray actual = projection.ViewportToWorldRay(new Vector2(0.3f, 0.6f));

        Assert.That(Vector3.Dot(before.direction, actual.direction), Is.GreaterThan(0.99999f));
    }

    [Test]
    public void TextureToViewport_InvertsDisplayMatrix()
    {
        // 세로 화면 + 영상 좌우 잘림처럼: 90도 회전, 한쪽 축 축소, 이동
        Matrix4x4 display = Matrix4x4.identity;
        display.m00 = 0f;     display.m01 = -0.75f;
        display.m10 = -1f;    display.m11 = 0f;
        display.m20 = 1f;     display.m21 = 0.875f;
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, display);

        foreach (var viewport in new[] { new Vector2(0.5f, 0.5f), new Vector2(0.1f, 0.9f), new Vector2(0.8f, 0.2f) })
        {
            // AR 배경 셰이더와 같은 식: textureUV = (u, v, 1, 0) * display
            var texture = new Vector2(
                viewport.x * display.m00 + viewport.y * display.m10 + display.m20,
                viewport.x * display.m01 + viewport.y * display.m11 + display.m21);

            Assert.That(projection.TryTextureToViewport(texture, out Vector2 back), Is.True);
            Assert.That(Vector2.Distance(back, viewport), Is.LessThan(1e-5f));
        }
    }

    [Test]
    public void TextureToViewport_WithoutDisplayMatrix_IsIdentity()
    {
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, null);
        Assert.That(projection.TryTextureToViewport(new Vector2(0.25f, 0.7f), out Vector2 viewport), Is.True);
        Assert.That(viewport, Is.EqualTo(new Vector2(0.25f, 0.7f)));
    }

    // 탐지기의 점은 (rawX, H - rawY)라서 v = rawY/H = 1 - y/H
    [TestCase(0f, 0f, false, 0f, 1f)]
    [TestCase(480f, 180f, false, 0.25f, 0.625f)]
    [TestCase(480f, 180f, true, 0.25f, 0.375f)]
    [TestCase(1920f, 480f, false, 1f, 0f)]
    public void DetectorPointToTextureUv_UndoesMirrorAndRotation(float x, float y, bool flipV, float u, float v)
    {
        Vector2 uv = CameraProjection.DetectorPointToTextureUv(new Vector2(x, y), 1920, 480, flipV);
        Assert.That(Vector2.Distance(uv, new Vector2(u, v)), Is.LessThan(1e-6f));
    }

    // 세로 화면 ARCore displayMatrix를 이 모양으로 가정한다: 텍스처 u = 1 - 화면 y, 텍스처 v = 1 - 화면 x (잘림 없음).
    // 실제 행렬은 폰 로그([CameraProjection] displayMatrix)로 확인해야 한다.
    private static Matrix4x4 PortraitDisplay(float scaleX, float offsetX)
    {
        Matrix4x4 display = Matrix4x4.identity;
        display.m00 = 0f;      display.m01 = -scaleX;
        display.m10 = -1f;     display.m11 = 0f;
        display.m20 = 1f;      display.m21 = offsetX;
        return display;
    }

    [TestCase(200f, 60f)]   // 화면 왼쪽 위
    [TestCase(1700f, 420f)] // 화면 오른쪽 아래
    [TestCase(960f, 240f)]  // 가운데
    public void DetectorPoint_WithoutCrop_MatchesOldPath(float x, float y)
    {
        var point = new Vector2(x, y);
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, PortraitDisplay(1f, 1f));

        Vector2 uv = CameraProjection.DetectorPointToTextureUv(point, 1920, 480, false);
        Assert.That(projection.TryTextureToViewport(uv, out Vector2 viewport), Is.True);

        Assert.That(Vector2.Distance(viewport, CameraProjection.LegacyViewport(point, 1920, 480)), Is.LessThan(1e-5f));
    }

    [TestCase(200f, 96f)]   // 왼쪽 물체 (예전 경로 화면 x = 0.2)
    [TestCase(1700f, 400f)] // 오른쪽 물체 (예전 경로 화면 x ≈ 0.83)
    public void DetectorPoint_WithCrop_StaysOnSameSideAsOldPath(float x, float y)
    {
        var point = new Vector2(x, y);
        // 리뷰 예시와 같은 잘림: 텍스처 v = 0.875 - 0.75 * 화면 x
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, PortraitDisplay(0.75f, 0.875f));

        Vector2 uv = CameraProjection.DetectorPointToTextureUv(point, 1920, 480, false);
        Assert.That(projection.TryTextureToViewport(uv, out Vector2 viewport), Is.True);
        Vector2 old = CameraProjection.LegacyViewport(point, 1920, 480);

        Assert.That(Mathf.Sign(viewport.x - 0.5f), Is.EqualTo(Mathf.Sign(old.x - 0.5f)), "좌우가 예전 경로와 반대");
        Assert.That(viewport.y, Is.EqualTo(old.y).Within(1e-5f), "잘리지 않는 세로 방향은 예전 경로와 같아야 함");
    }

    [Test]
    public void TextureToWorldRay_UsesCapturePoseAndDisplay()
    {
        Matrix4x4 display = Matrix4x4.identity;
        display.m00 = 0f;     display.m01 = -0.75f;
        display.m10 = -1f;    display.m11 = 0f;
        display.m20 = 1f;     display.m21 = 0.875f;
        var projection = CameraProjection.Capture(camera, null, display);
        Vector2 viewport = new Vector2(0.3f, 0.8f);
        var texture = new Vector2(
            viewport.x * display.m00 + viewport.y * display.m10 + display.m20,
            viewport.x * display.m01 + viewport.y * display.m11 + display.m21);
        Ray expected = camera.ViewportPointToRay(new Vector3(viewport.x, viewport.y, 0f));

        cameraObject.transform.Rotate(0f, -30f, 0f); // 캡처 뒤에 폰이 돌아감
        Assert.That(projection.TryTextureToWorldRay(texture, out Ray actual), Is.True);

        Assert.That(Vector3.Dot(expected.direction, actual.direction), Is.GreaterThan(0.99999f));
        Assert.That(Vector3.Distance(actual.origin, expected.origin), Is.LessThan(1e-3f));
    }

    // 좌우를 뒤집은 행렬: 텍스처 v = 0.125 + 0.75 * 화면 x (가정한 세로 행렬과 부호가 반대인 경우)
    private static Matrix4x4 MirroredPortraitDisplay()
    {
        Matrix4x4 display = PortraitDisplay(0.75f, 0.875f);
        display.m01 = 0.75f;
        display.m21 = 0.125f;
        return display;
    }

    [TestCase(0.2f, 0.1f)]  // 왼쪽 물체
    [TestCase(0.83f, 0.9f)] // 오른쪽 물체
    public void IsMirroredFromLegacy_FalseForAssumedMatrix(float x, float y)
    {
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, PortraitDisplay(0.75f, 0.875f));
        Assert.That(projection.IsMirroredFromLegacy(new Vector2(x, y)), Is.False);
    }

    [TestCase(0.2f, 0.1f)]
    [TestCase(0.83f, 0.9f)]
    public void IsMirroredFromLegacy_TrueWhenMatrixSignDiffers(float x, float y)
    {
        var mirrored = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, MirroredPortraitDisplay());
        Assert.That(mirrored.IsMirroredFromLegacy(new Vector2(x, y)), Is.True);

        var flipped = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, MirroredPortraitDisplay(), flipV: true);
        Assert.That(flipped.IsMirroredFromLegacy(new Vector2(x, y)), Is.False, "flipV를 켜면 다시 같은 쪽");
    }

    [Test]
    public void IsMirroredFromLegacy_IgnoresCenter()
    {
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, MirroredPortraitDisplay());
        Assert.That(projection.IsMirroredFromLegacy(new Vector2(0.52f, 0.5f)), Is.False);
    }

    // 회전 영상 픽셀 (rx, ry) → Bounds 점 (1 - rx/H, ry/W), OnDeviceDetector가 쓰던 점 (ry, H - rx). H=480, W=1920
    [TestCase(0f, 0f)]
    [TestCase(96f, 1700f)]
    [TestCase(240f, 960f)]
    [TestCase(480f, 1920f)]
    public void BoundsPoint_MatchesDetectorPointConversions(float rx, float ry)
    {
        var boundsPoint = new Vector2(1f - rx / 480f, ry / 1920f);
        var detectorPoint = new Vector2(ry, 480f - rx);
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, PortraitDisplay(1f, 1f));

        Assert.That(Vector2.Distance(projection.BoundsPointToTextureUv(boundsPoint),
            CameraProjection.DetectorPointToTextureUv(detectorPoint, 1920, 480, false)), Is.LessThan(1e-5f));
        Assert.That(Vector2.Distance(CameraProjection.BoundsPointToLegacyViewport(boundsPoint),
            CameraProjection.LegacyViewport(detectorPoint, 1920, 480)), Is.LessThan(1e-5f));
    }

    [Test]
    public void BoundsPointToTextureUv_FlipVMatchesDetectorPointFlip()
    {
        var boundsPoint = new Vector2(1f - 96f / 480f, 1700f / 1920f);
        var detectorPoint = new Vector2(1700f, 480f - 96f);
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, null, flipV: true);

        Assert.That(Vector2.Distance(projection.BoundsPointToTextureUv(boundsPoint),
            CameraProjection.DetectorPointToTextureUv(detectorPoint, 1920, 480, true)), Is.LessThan(1e-5f));
    }

    [Test]
    public void TextureToViewport_SingularMatrix_ReturnsFalse()
    {
        Matrix4x4 display = Matrix4x4.zero;
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, display);
        Assert.That(projection.TryTextureToViewport(new Vector2(0.5f, 0.5f), out _), Is.False);
    }
}
