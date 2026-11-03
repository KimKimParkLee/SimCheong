using NUnit.Framework;
using UnityEngine;

// A-8: CameraProjection 계산을 에디터에서 확인한다. 실제 카메라 영상 방향(위아래)은 폰으로 따로 확인해야 한다.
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
        Assert.That(Vector3.Distance(actual.origin, camera.transform.position), Is.LessThan(1e-5f));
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

    [TestCase(0f, 0f, false, 0f, 0f)]
    [TestCase(480f, 180f, false, 0.25f, 0.375f)]
    [TestCase(480f, 180f, true, 0.25f, 0.625f)]
    [TestCase(1920f, 480f, false, 1f, 1f)]
    public void ImagePixelToTextureUv_NormalizesAndOptionallyFlips(float x, float y, bool flipV, float u, float v)
    {
        Vector2 uv = CameraProjection.ImagePixelToTextureUv(new Vector2(x, y), 1920, 480, flipV);
        Assert.That(Vector2.Distance(uv, new Vector2(u, v)), Is.LessThan(1e-6f));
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
        Assert.That(Vector3.Distance(actual.origin, cameraObject.transform.position), Is.LessThan(1e-5f));
    }

    [Test]
    public void TextureToViewport_SingularMatrix_ReturnsFalse()
    {
        Matrix4x4 display = Matrix4x4.zero;
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, camera.projectionMatrix, display);
        Assert.That(projection.TryTextureToViewport(new Vector2(0.5f, 0.5f), out _), Is.False);
    }
}
