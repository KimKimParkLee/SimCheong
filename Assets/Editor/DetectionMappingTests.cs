using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// A-4: 모델 출력 → 탐지 계약 변환과 광선 생성을 확인한다. 실제 카메라와 모델은 폰으로 확인해야 한다.
public class DetectionMappingTests
{
    // 회전 영상 480x640을 640으로 넣으면 scale=1, 좌우 여백 80
    private const float Scale = 1f;
    private const int PadX = 80, PadY = 0, RotatedWidth = 480, RotatedHeight = 640;

    private static readonly string[] CustomLabels = { "Bike", "Bollard", "Car", "Curb", "Hole", "Kickboard", "Person", "Pillar", "Stairs" };

    [TestCase("Bollard", "bollard")]
    [TestCase("Stairs", "stairs")]
    [TestCase("Bike", "bicycle")]
    [TestCase("person", "person")]
    [TestCase("traffic light", "traffic light")]
    public void NormalizeLabel_MatchesContractLabels(string modelLabel, string expected)
    {
        Assert.That(DetectionMapping.NormalizeLabel(modelLabel), Is.EqualTo(expected));
    }

    [Test]
    public void ModelBox_UndoesLetterboxAndFlipsX()
    {
        // 회전 영상 픽셀 x 48~144, y 320~640 → 화면 x = 1 - rx/480
        bool ok = DetectionMapping.TryModelBoxToBounds(48f + PadX, 320f, 144f + PadX, 640f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, out Rect bounds);

        Assert.IsTrue(ok);
        Assert.That(bounds.xMin, Is.EqualTo(0.7f).Within(1e-5f));
        Assert.That(bounds.xMax, Is.EqualTo(0.9f).Within(1e-5f));
        Assert.That(bounds.yMin, Is.EqualTo(0.5f).Within(1e-5f));
        Assert.That(bounds.yMax, Is.EqualTo(1f).Within(1e-5f), "yMax가 물체 아래쪽");
    }

    [Test]
    public void ModelBox_UsesScale()
    {
        // 회전 영상이 960x1280이면 scale=0.5. 같은 모델 좌표는 같은 정규화 좌표가 된다.
        bool ok = DetectionMapping.TryModelBoxToBounds(48f + PadX, 320f, 144f + PadX, 640f, 0.5f, PadX, PadY, 960, 1280, out Rect bounds);

        Assert.IsTrue(ok);
        Assert.That(bounds.xMin, Is.EqualTo(0.7f).Within(1e-5f));
        Assert.That(bounds.yMax, Is.EqualTo(1f).Within(1e-5f));
    }

    [Test]
    public void ModelBox_ClampsOutsideImage()
    {
        // 왼쪽 여백까지 넘어간 상자
        bool ok = DetectionMapping.TryModelBoxToBounds(0f, -20f, 180f, 100f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, out Rect bounds);

        Assert.IsTrue(ok);
        Assert.That(bounds.xMax, Is.EqualTo(1f));
        Assert.That(bounds.yMin, Is.EqualTo(0f));
    }

    [TestCase(float.NaN, 0f, 100f, 100f)]
    [TestCase(200f, 0f, 100f, 100f)]   // 좌우 뒤집힘
    [TestCase(100f, 100f, 200f, 100f)] // 높이 0
    [TestCase(0f, 0f, 60f, 100f)]      // 전부 왼쪽 여백 안
    public void ModelBox_RejectsInvalid(float x1, float y1, float x2, float y2)
    {
        Assert.IsFalse(DetectionMapping.TryModelBoxToBounds(x1, y1, x2, y2, Scale, PadX, PadY, RotatedWidth, RotatedHeight, out _));
    }

    [Test]
    public void AppendResults_KeepsOnlyAboveThresholdAndNormalizesLabel()
    {
        float[] output =
        {
            100f, 100f, 200f, 200f, 0.9f, 1f, // Bollard, 통과
            100f, 100f, 200f, 200f, 0.3f, 8f, // Stairs, 기준 미달
            100f, 100f, 200f, 200f, float.NaN, 8f,
        };
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(output, ModelKeys.Custom, CustomLabels, 0.5f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results, out string bestLabel, out float bestConfidence);

        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Label, Is.EqualTo(DetectionLabels.Bollard));
        Assert.That(results[0].ModelKey, Is.EqualTo(ModelKeys.Custom));
        Assert.That(results[0].ClassId, Is.EqualTo(1));
        Assert.That(bestLabel, Is.EqualTo(DetectionLabels.Bollard));
        Assert.That(bestConfidence, Is.EqualTo(0.9f));
    }

    [Test]
    public void AppendResults_BestIncludesBelowThreshold()
    {
        float[] output = { 100f, 100f, 200f, 200f, 0.3f, 8f };
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(output, ModelKeys.Custom, CustomLabels, 0.5f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results, out string bestLabel, out float bestConfidence);

        Assert.That(results, Is.Empty);
        Assert.That(bestLabel, Is.EqualTo(DetectionLabels.Stairs));
        Assert.That(bestConfidence, Is.EqualTo(0.3f));
    }

    [Test]
    public void AppendResults_UnknownClassStillHasLabel()
    {
        float[] output = { 100f, 100f, 200f, 200f, 0.9f, 99f };
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(output, ModelKeys.Stock, new[] { "person" }, 0.5f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results, out _, out _);

        Assert.That(results[0].Label, Is.EqualTo("stock_class_99"));
    }

    [Test]
    public void AppendResults_NoDetectionsAddsNothing()
    {
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(new float[0], ModelKeys.Stock, new[] { "person" }, 0.5f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results, out string bestLabel, out float bestConfidence);

        Assert.That(results, Is.Empty);
        Assert.IsNull(bestLabel);
        Assert.That(bestConfidence, Is.EqualTo(0f));
    }

    [TestCase(ModelRunStatus.Succeeded, ModelRunStatus.Succeeded, DetectionStatus.Success)]
    [TestCase(ModelRunStatus.Succeeded, ModelRunStatus.NotConfigured, DetectionStatus.Success)] // 커스텀 모델 없음은 실패가 아니다
    [TestCase(ModelRunStatus.Succeeded, ModelRunStatus.Failed, DetectionStatus.PartialFailure)]
    [TestCase(ModelRunStatus.Failed, ModelRunStatus.Succeeded, DetectionStatus.PartialFailure)]
    [TestCase(ModelRunStatus.Failed, ModelRunStatus.Failed, DetectionStatus.Failed)]
    [TestCase(ModelRunStatus.Failed, ModelRunStatus.NotConfigured, DetectionStatus.Failed)]
    public void DecideStatus(ModelRunStatus stock, ModelRunStatus custom, DetectionStatus expected)
    {
        Assert.That(DetectionMapping.DecideStatus(new[] { stock, custom }), Is.EqualTo(expected));
    }

    [Test]
    public void DecideStatus_NoModelRanIsFailed()
    {
        Assert.That(DetectionMapping.DecideStatus(new ModelRunStatus[0]), Is.EqualTo(DetectionStatus.Failed));
    }

    private static DetectionFrame FrameWith(CameraProjection? projection)
    {
        return new DetectionFrame(1, 0, 0, new Vector2Int(480, 640), DetectionStatus.Success, new List<DetectionResult>(), new Dictionary<string, ModelRunStatus>(), projection);
    }

    [Test]
    public void Rays_WithoutProjection_UseMainCameraLikeOldPath()
    {
        // 열려 있는 씬에 메인 카메라가 있으면 그게 잡히므로, 없을 때만 만든다.
        GameObject created = null;
        if (Camera.main == null)
        {
            created = new GameObject("A4 Camera") { tag = "MainCamera" };
            created.AddComponent<Camera>();
        }
        try
        {
            Assert.IsTrue(DetectionRays.TryCreate(FrameWith(null), new Vector2(0.2f, 0.9f), out Ray ray));

            Ray expected = Camera.main.ViewportPointToRay(new Vector3(0.2f, 0.1f, 0f)); // y는 화면 아래가 0
            Assert.That(Vector3.Dot(expected.direction, ray.direction), Is.GreaterThan(0.99999f));
            Assert.That(Vector3.Distance(expected.origin, ray.origin), Is.LessThan(1e-4f));
        }
        finally
        {
            if (created != null) Object.DestroyImmediate(created);
        }
    }

    [Test]
    public void Rays_WithProjection_UseCapturedCamera()
    {
        var cameraObject = new GameObject("A4 Camera");
        try
        {
            var camera = cameraObject.AddComponent<Camera>();
            camera.aspect = 9f / 20f;
            cameraObject.transform.SetPositionAndRotation(new Vector3(1f, 1.6f, 2f), Quaternion.Euler(10f, 30f, 0f));

            // 세로 화면, 잘림 없음: 텍스처 u = 1 - 화면 y, v = 1 - 화면 x
            Matrix4x4 display = Matrix4x4.identity;
            display.m00 = 0f;  display.m01 = -1f;
            display.m10 = -1f; display.m11 = 0f;
            display.m20 = 1f;  display.m21 = 1f;
            CameraProjection projection = CameraProjection.Capture(camera, null, display);
            Ray expected = camera.ViewportPointToRay(new Vector3(0.2f, 0.1f, 0f));

            cameraObject.transform.Rotate(0f, 40f, 0f); // 캡처 뒤에 폰이 돌아감
            Assert.IsTrue(DetectionRays.TryCreate(FrameWith(projection), new Vector2(0.2f, 0.9f), out Ray ray));

            Assert.That(Vector3.Dot(expected.direction, ray.direction), Is.GreaterThan(0.99999f));
            Assert.That(Vector3.Distance(expected.origin, ray.origin), Is.LessThan(1e-3f));
        }
        finally
        {
            Object.DestroyImmediate(cameraObject);
        }
    }

    [Test]
    public void Rays_SingularDisplayMatrix_ReturnsFalse()
    {
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, Matrix4x4.Perspective(60f, 0.5f, 0.1f, 100f), Matrix4x4.zero);

        Assert.IsFalse(DetectionRays.TryCreate(FrameWith(projection), new Vector2(0.5f, 0.5f), out _));
    }
}
