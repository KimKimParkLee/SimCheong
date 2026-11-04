using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

// #27: 탐지 필터가 A-9 결정과 일치하는지 검증한다. 모델 추론이나 AR은 실행하지 않는다.
public class OnDeviceDetectorFilterTests
{
    [TestCase("person")]
    [TestCase("bicycle")]
    [TestCase("car")]
    [TestCase("motorcycle")]
    [TestCase("truck")]
    [TestCase("bus")]
    public void HazardLabelPassesFilter(string label)
    {
        Assert.IsTrue(DetectionFrameProcessor.IsRelevant(ModelKeys.Stock, label));
        Assert.That(ReadStockLabels(), Does.Contain(label), "모델 라벨에 없는 이름은 필터에 넣어도 동작하지 않는다.");
    }

    // A-9: 고정물은 길에 너무 많아 경고 피로를 만들기 때문에 기본 모델 필터에서 끈다.
    [TestCase("traffic light")]
    [TestCase("fire hydrant")]
    [TestCase("bench")]
    [TestCase("potted plant")]
    public void FixedObjectStaysFiltered(string label)
    {
        Assert.IsFalse(DetectionFrameProcessor.IsRelevant(ModelKeys.Stock, label));
    }

    // 커스텀 모델은 볼라드와 계단만 쓴다. 멀틱스 README와 지금까지의 동작이 같다.
    [TestCase(DetectionLabels.Bollard, true)]
    [TestCase(DetectionLabels.Stairs, true)]
    [TestCase(DetectionLabels.Kickboard, false)]
    [TestCase(DetectionLabels.Pillar, false)]
    [TestCase(DetectionLabels.Hole, false)]
    [TestCase(DetectionLabels.Curb, false)]
    public void CustomModelKeepsOnlyBollardAndStairs(string label, bool expected)
    {
        Assert.AreEqual(expected, DetectionFrameProcessor.IsRelevant(ModelKeys.Custom, label));
    }

    [Test]
    public void LabelsAreTiedToTheirModel()
    {
        Assert.IsFalse(DetectionFrameProcessor.IsRelevant(ModelKeys.Stock, DetectionLabels.Bollard));
        Assert.IsFalse(DetectionFrameProcessor.IsRelevant(ModelKeys.Custom, DetectionLabels.Car));
        Assert.IsFalse(DetectionFrameProcessor.IsRelevant("other", DetectionLabels.Car));
    }

    private static List<string> ReadStockLabels()
    {
        var field = typeof(CameraObjectDetector).GetField("stockLabels", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(field, Is.Not.Null);
        return ((string[])field.GetValue(null)).ToList();
    }
}
