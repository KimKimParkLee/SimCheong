using NUnit.Framework;
using UnityEngine;

// 아이폰 영상(1920x1440)을 변환할 때 줄이는 크기(#163 리뷰). 안드로이드(640x480)는 그대로여야 한다.
public class CaptureSizeTests
{
    private const int ModelInput = 640;

    [TestCase(640, 480, 640, 480)]   // Buddy3·Flip5: 그대로
    [TestCase(1920, 1440, 640, 480)] // 아이폰(ARKit): 3배 줄여서 안드로이드와 같은 크기
    [TestCase(1280, 720, 640, 360)]  // 2배
    [TestCase(1440, 1080, 720, 540)] // 2배. 긴 변이 모델 입력보다 작아지지 않게 3배는 안 한다
    [TestCase(1000, 750, 1000, 750)] // 2배가 안 되면 그대로(레터박스가 줄인다)
    [TestCase(480, 360, 480, 360)]   // 모델 입력보다 작으면 그대로
    public void ShrinksByWholeFactorKeepingLongSideAtLeastModelInput(int width, int height, int expectedWidth, int expectedHeight)
    {
        Vector2Int size = CameraObjectDetector.CaptureSize(width, height, ModelInput);

        Assert.That(size, Is.EqualTo(new Vector2Int(expectedWidth, expectedHeight)));
        Assert.That(Mathf.Max(size.x, size.y), Is.GreaterThanOrEqualTo(Mathf.Min(Mathf.Max(width, height), ModelInput)));
    }

    [Test]
    public void KeepsAspectRatioForArKitImage()
    {
        Vector2Int size = CameraObjectDetector.CaptureSize(1920, 1440, ModelInput);
        Assert.That((float)size.x / size.y, Is.EqualTo(1920f / 1440f).Within(1e-4f));
    }

    [TestCase(0, 480)]
    [TestCase(640, 0)]
    public void InvalidSizeDoesNotThrow(int width, int height)
    {
        Vector2Int size = CameraObjectDetector.CaptureSize(width, height, ModelInput);
        Assert.That(size.x, Is.GreaterThanOrEqualTo(0));
        Assert.That(size.y, Is.GreaterThanOrEqualTo(0));
    }
}
