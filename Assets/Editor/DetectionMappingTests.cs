using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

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
    [TestCase(float.NegativeInfinity, 0f, float.PositiveInfinity, 100f)] // 영상 전체 상자가 되면 안 된다
    [TestCase(0f, float.NegativeInfinity, 100f, float.PositiveInfinity)]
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
    public void AppendResults_InfiniteConfidenceIsIgnored()
    {
        float[] output = { 100f, 100f, 200f, 200f, float.PositiveInfinity, 1f };
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(output, ModelKeys.Custom, CustomLabels, 0.5f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results, out string bestLabel, out float bestConfidence);

        Assert.That(results, Is.Empty);
        Assert.IsNull(bestLabel);
        Assert.That(bestConfidence, Is.EqualTo(0f));
    }

    [TestCase(0)] // Bike
    [TestCase(2)] // Car
    [TestCase(6)] // Person
    public void AppendResults_CustomLabelsCoveredByStockAreDropped(int classId)
    {
        float[] output = { 100f, 100f, 200f, 200f, 0.9f, classId };
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(output, ModelKeys.Custom, CustomLabels, 0.5f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results, out _, out float bestConfidence);

        Assert.That(results, Is.Empty);
        Assert.That(bestConfidence, Is.EqualTo(0.9f), "기준값을 정하는 로그에는 남는다");
    }

    [Test]
    public void AppendResults_StockKeepsSameLabels()
    {
        float[] output = { 100f, 100f, 200f, 200f, 0.9f, 0f };
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(output, ModelKeys.Stock, new[] { "person" }, 0.5f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results, out _, out _);

        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(results[0].Label, Is.EqualTo(DetectionLabels.Person));
    }

    // A-16: 회전 영상 전체(x 80~560, y 0~640)를 덮는 상자. 바닥 무늬를 가까이 볼 때 계단으로 잡히는 모양이다.
    private const int StairsClass = 8, BollardClass = 1;

    [TestCase(StairsClass, 0f, 640f, 0.83f, false)] // 보도블록 재현 점수(0.79·0.83): 거른다
    [TestCase(StairsClass, 0f, 640f, 0.92f, true)]  // 꽉 차도 점수가 높으면 믿는다
    [TestCase(StairsClass, 320f, 640f, 0.75f, true)] // 높이 0.5: 다가오는 계단 모양은 지금 기준 그대로
    [TestCase(StairsClass, 96f, 640f, 0.8f, true)]  // 높이 0.85: 꽉 찬 것이 아니다
    [TestCase(BollardClass, 0f, 640f, 0.8f, true)]  // 계단만 바꾼다
    public void AppendResults_FullFrameStairsNeedsHigherConfidence(int classId, float y1, float y2, float confidence, bool kept)
    {
        float[] output = { PadX, y1, PadX + RotatedWidth, y2, confidence, classId };
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(output, ModelKeys.Custom, CustomLabels, 0.7f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results, out string bestLabel, out float bestConfidence);

        Assert.That(results.Count, Is.EqualTo(kept ? 1 : 0));
        Assert.That(bestConfidence, Is.EqualTo(confidence), "거른 것도 기준값을 정하는 로그에는 남는다");
        Assert.That(bestLabel, Is.EqualTo(DetectionMapping.NormalizeLabel(CustomLabels[classId])));
    }

    // #159 찬빈 리뷰: 최고 점수 로그에 상자 크기를 남겨서 "화면을 꽉 채운 상자였는지" 걷기 로그로 본다.
    [Test]
    public void AppendResults_ReturnsBestBoundsEvenBelowThreshold()
    {
        float[] output =
        {
            PadX, 320f, PadX + RotatedWidth, 640f, 0.6f, StairsClass, // 기준 미달이지만 최고 점수
            100f, 100f, 200f, 200f, 0.4f, BollardClass,
        };
        var results = new List<DetectionResult>();

        DetectionMapping.AppendResults(output, ModelKeys.Custom, CustomLabels, 0.7f, Scale, PadX, PadY, RotatedWidth, RotatedHeight, results,
            out string bestLabel, out float bestConfidence, out Rect bestBounds);

        Assert.That(results, Is.Empty);
        Assert.That(bestLabel, Is.EqualTo(DetectionLabels.Stairs));
        Assert.That(bestBounds.width, Is.EqualTo(1f).Within(1e-5f));
        Assert.That(bestBounds.height, Is.EqualTo(0.5f).Within(1e-5f));
    }

    [Test]
    public void FormatBestLog_ShowsBoxSizeAndFullFrameDrop()
    {
        string dropped = DetectionMapping.FormatBestLog(ModelKeys.Custom, DetectionLabels.Stairs, 0.823f, new Rect(0f, 0.01f, 1f, 0.99f), 0.7f);
        Assert.That(dropped, Is.EqualTo("[custom] 프레임 최고conf: stairs=0.823 상자 1.00x0.99 아래 끝 1.00 (threshold=0.7) 꽉 찬 계단이라 거름"));

        string kept = DetectionMapping.FormatBestLog(ModelKeys.Custom, DetectionLabels.Stairs, 0.75f, new Rect(0f, 0.5f, 1f, 0.5f), 0.7f);
        Assert.That(kept, Is.EqualTo("[custom] 프레임 최고conf: stairs=0.750 상자 1.00x0.50 아래 끝 1.00 (threshold=0.7)"));

        // A-20: 횡단보도는 아래 끝으로 B의 "아래 잘림"(0.97 이상 버림)에 걸렸는지 걷기 로그에서 본다
        string crosswalk = DetectionMapping.FormatBestLog(ModelKeys.Crosswalk, DetectionLabels.Crosswalk, 0.724f, Rect.MinMaxRect(0.02f, 0.2f, 0.99f, 0.95f), 0.4f);
        Assert.That(crosswalk, Is.EqualTo("[crosswalk] 프레임 최고conf: crosswalk=0.724 상자 0.97x0.75 아래 끝 0.95 (threshold=0.4)"));

        string noBox = DetectionMapping.FormatBestLog(ModelKeys.Stock, null, 0f, default, 0.5f);
        Assert.That(noBox, Is.EqualTo("[stock] 프레임 최고conf: =0.000 (threshold=0.5)"));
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
    [TestCase(ModelRunStatus.Succeeded, ModelRunStatus.Skipped, DetectionStatus.Success)] // B-11: custom을 건너뛴 주기도 성공이다
    [TestCase(ModelRunStatus.Failed, ModelRunStatus.Skipped, DetectionStatus.Failed)]
    public void DecideStatus(ModelRunStatus stock, ModelRunStatus custom, DetectionStatus expected)
    {
        Assert.That(DetectionMapping.DecideStatus(new[] { stock, custom }), Is.EqualTo(expected));
    }

    // B-11: custom은 customEveryCycles 주기에 한 번, 첫 주기부터 돈다. 1 이하면 매 주기 돈다.
    [Test]
    public void ShouldRunCustom_RunsFirstCycleThenEveryNth()
    {
        bool[] everyTwo = new bool[6];
        for (int i = 0; i < everyTwo.Length; i++) everyTwo[i] = CameraObjectDetector.ShouldRunCustom(i, 2);
        Assert.That(everyTwo, Is.EqualTo(new[] { true, false, true, false, true, false }));

        for (int i = 0; i < 5; i++)
        {
            Assert.That(CameraObjectDetector.ShouldRunCustom(i, 1), Is.True);
            Assert.That(CameraObjectDetector.ShouldRunCustom(i, 0), Is.True, "잘못된 값(0)이면 매 주기 돌린다");
        }
    }

    // A-20: 횡단보도는 custom이 쉬는 주기(offset 1)에 돈다. 한 주기에 세 모델이 같이 돌지 않는다.
    // A-21: 기본은 2주기(1·3·5…)다. 4주기(1·5·9…)로 되돌려도 안 겹친다.
    [TestCase(2, new[] { 1, 3, 5, 7, 9, 11, 13, 15 })]
    [TestCase(4, new[] { 1, 5, 9, 13 })]
    public void ShouldRunEvery_CrosswalkNeverSharesCycleWithCustom(int crosswalkEvery, int[] expected)
    {
        var crosswalkCycles = new System.Collections.Generic.List<int>();
        for (int i = 0; i < 16; i++)
        {
            bool custom = CameraObjectDetector.ShouldRunCustom(i, 2);
            bool crosswalk = CameraObjectDetector.ShouldRunEvery(i, crosswalkEvery, 1);
            Assert.That(custom && crosswalk, Is.False, $"{i}번째 주기에 세 모델이 같이 돔");
            if (crosswalk) crosswalkCycles.Add(i);
        }
        Assert.That(crosswalkCycles, Is.EqualTo(expected));
        Assert.That(CameraObjectDetector.ShouldRunEvery(3, 1, 1), Is.True, "1 이하면 매 주기 돈다");
        Assert.That(CameraObjectDetector.ShouldRunEvery(3, 4, -1), Is.True, "음수 offset은 everyCycles 안으로 돌린다");
    }

    // A-20: iOS 네이티브 브리지는 stock·custom만 돌린다. 횡단보도는 iOS에서 NotConfigured다.
    [Test]
    public void IosNativeBridge_DoesNotRunCrosswalk()
    {
        Assert.That(CoreMLBridge.IsOnIosNativeBridge(ModelSlot.Stock), Is.True);
        Assert.That(CoreMLBridge.IsOnIosNativeBridge(ModelSlot.Custom), Is.True);
        Assert.That(CoreMLBridge.IsOnIosNativeBridge(ModelSlot.Crosswalk), Is.False);
        Assert.That(CoreMLBridge.IsConfigured(ModelSlot.Stock), Is.True);
        Assert.That(CoreMLBridge.IsConfigured(ModelSlot.Crosswalk), Is.EqualTo(SentisDetector.IsCrosswalkLoaded), "에디터는 모델 파일이 있을 때만 횡단보도를 돌린다");
    }

    [Test]
    public void DecideStatus_NoModelRanIsFailed()
    {
        Assert.That(DetectionMapping.DecideStatus(new ModelRunStatus[0]), Is.EqualTo(DetectionStatus.Failed));
    }

    [Test]
    public void Detector_WithoutCamera_SendsFailedFrameWithEveryModelKey()
    {
        var host = new GameObject("A4 Detector");
        try
        {
            var detector = host.AddComponent<CameraObjectDetector>();
            int frames = 0;
            detector.OnFrame += frame =>
            {
                frames++;
                Assert.That(frame.FrameId, Is.EqualTo(7));
                Assert.That(frame.Status, Is.EqualTo(DetectionStatus.Failed));
                Assert.That(frame.Results, Is.Empty);
                Assert.That(frame.ModelStatuses[ModelKeys.Stock], Is.EqualTo(ModelRunStatus.Failed));
                Assert.That(frame.ModelStatuses[ModelKeys.Custom], Is.EqualTo(ModelRunStatus.Failed));
                Assert.That(frame.ModelStatuses[ModelKeys.Crosswalk], Is.EqualTo(ModelRunStatus.Failed));
                Assert.That(frame.CapturedAtSeconds, Is.GreaterThan(0d));
                Assert.That(detector.TryRequest(8), Is.False, "처리 중에는 다음 요청을 받지 않는다");
            };

            Assert.That(detector.IsReady, Is.False);
            Assert.That(detector.TryRequest(7), Is.True);
            Assert.That(frames, Is.EqualTo(1));
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }

    [Test]
    public void Detector_WithoutCamera_DoesNotReportTimings()
    {
        var loggerHost = new GameObject("A4 Logger");
        var detectorHost = new GameObject("A4 Detector");
        var csv = new StringWriter();
        try
        {
            var logger = loggerHost.AddComponent<MetricsLogger>();
            logger.Begin(csv, () => new MetricsMemory(0, 0, 0), 0f);

            Assert.That(detectorHost.AddComponent<CameraObjectDetector>().TryRequest(1), Is.True);

            Assert.That(csv.ToString(), Does.Not.Contain("detect,"), "추론까지 안 간 주기를 측정값에 섞으면 안 된다");
            logger.End();
        }
        finally
        {
            Object.DestroyImmediate(detectorHost);
            Object.DestroyImmediate(loggerHost);
        }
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

    // B-11: 비동기 추론은 결과가 늦게 와서, 예전 경로를 캡처 시점 카메라로 고정한 스냅샷을 프레임에 담는다.
    // 카메라가 그대로면 예전 경로(지금 카메라의 ViewportPointToRay)와 같아야 한다. 폰에서 검증된 방향을 바꾸지 않는다.
    [Test]
    public void Rays_LegacySnapshot_MatchesOldPathWhenCameraStill()
    {
        var cameraObject = new GameObject("B11 Camera");
        try
        {
            var camera = cameraObject.AddComponent<Camera>();
            camera.aspect = 9f / 20f;
            cameraObject.transform.SetPositionAndRotation(new Vector3(1f, 1.6f, 2f), Quaternion.Euler(10f, 30f, 0f));

            CameraProjection snapshot = CameraProjection.CaptureLegacy(camera);
            Assert.IsTrue(DetectionRays.TryCreate(FrameWith(snapshot), new Vector2(0.2f, 0.9f), out Ray ray));

            Ray expected = camera.ViewportPointToRay(new Vector3(0.2f, 0.1f, 0f)); // y는 화면 아래가 0
            Assert.That(Vector3.Dot(expected.direction, ray.direction), Is.GreaterThan(0.99999f));
            Assert.That(Vector3.Distance(expected.origin, ray.origin), Is.LessThan(1e-3f));
        }
        finally
        {
            Object.DestroyImmediate(cameraObject);
        }
    }

    [Test]
    public void Rays_LegacySnapshot_UsesCaptureTimeCamera()
    {
        var cameraObject = new GameObject("B11 Camera");
        try
        {
            var camera = cameraObject.AddComponent<Camera>();
            camera.aspect = 9f / 20f;
            cameraObject.transform.SetPositionAndRotation(new Vector3(1f, 1.6f, 2f), Quaternion.Euler(10f, 30f, 0f));

            CameraProjection snapshot = CameraProjection.CaptureLegacy(camera);
            Ray expected = camera.ViewportPointToRay(new Vector3(0.2f, 0.1f, 0f));

            // 추론을 기다리는 동안 폰이 돌고 걸어감
            cameraObject.transform.Rotate(0f, 40f, 0f);
            cameraObject.transform.position += new Vector3(0f, 0f, 1f);
            Ray now = camera.ViewportPointToRay(new Vector3(0.2f, 0.1f, 0f));

            Assert.IsTrue(DetectionRays.TryCreate(FrameWith(snapshot), new Vector2(0.2f, 0.9f), out Ray ray));
            Assert.That(Vector3.Dot(expected.direction, ray.direction), Is.GreaterThan(0.99999f));
            Assert.That(Vector3.Distance(expected.origin, ray.origin), Is.LessThan(1e-3f));
            Assert.That(Vector3.Dot(now.direction, ray.direction), Is.LessThan(0.99f), "지금 카메라가 아니라 캡처 시점 카메라여야 한다");
        }
        finally
        {
            Object.DestroyImmediate(cameraObject);
        }
    }

    [Test]
    public void Rays_MirroredProjection_FallsBackToOldPath()
    {
        GameObject created = null;
        if (Camera.main == null)
        {
            created = new GameObject("A4 Camera") { tag = "MainCamera" };
            created.AddComponent<Camera>();
        }
        try
        {
            // 가정한 세로 행렬과 부호가 반대: 텍스처 v = 화면 x
            Matrix4x4 display = Matrix4x4.identity;
            display.m00 = 0f;  display.m01 = 1f;
            display.m10 = -1f; display.m11 = 0f;
            display.m20 = 1f;  display.m21 = 0f;
            var projection = new CameraProjection(new Vector3(100f, 0f, 0f), Quaternion.identity, Matrix4x4.Perspective(60f, 0.5f, 0.1f, 100f), display);

            LogAssert.Expect(LogType.Warning, new Regex("좌우 반대"));
            DetectionRays.ResetWarningForTests();
            Assert.IsTrue(DetectionRays.TryCreate(FrameWith(projection), new Vector2(0.2f, 0.9f), out Ray ray));

            Ray expected = Camera.main.ViewportPointToRay(new Vector3(0.2f, 0.1f, 0f));
            Assert.That(Vector3.Dot(expected.direction, ray.direction), Is.GreaterThan(0.99999f));
            Assert.That(Vector3.Distance(expected.origin, ray.origin), Is.LessThan(1e-4f), "캡처 카메라(x=100)가 아니라 예전 경로여야 한다");
        }
        finally
        {
            if (created != null) Object.DestroyImmediate(created);
        }
    }

    [Test]
    public void Rays_SingularDisplayMatrix_ReturnsFalse()
    {
        var projection = new CameraProjection(Vector3.zero, Quaternion.identity, Matrix4x4.Perspective(60f, 0.5f, 0.1f, 100f), Matrix4x4.zero);

        Assert.IsFalse(DetectionRays.TryCreate(FrameWith(projection), new Vector2(0.5f, 0.5f), out _));
    }
}
