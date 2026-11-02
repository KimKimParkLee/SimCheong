using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// #27: 기본 모델 탐지 필터가 A-9 결정과 일치하는지 검증한다. 모델 추론이나 AR은 실행하지 않는다.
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
        Assert.That(ReadFilter(), Does.Contain(label));
        Assert.That(ReadStockLabels(), Does.Contain(label), "모델 라벨에 없는 이름은 필터에 넣어도 동작하지 않는다.");
    }

    // A-9: 고정물은 길에 너무 많아 경고 피로를 만들기 때문에 기본 모델 필터에서 끈다.
    [TestCase("traffic light")]
    [TestCase("fire hydrant")]
    [TestCase("bench")]
    [TestCase("potted plant")]
    public void FixedObjectStaysFiltered(string label)
    {
        Assert.That(ReadFilter(), Does.Not.Contain(label));
    }

    private static HashSet<string> ReadFilter()
    {
        var field = typeof(OnDeviceDetector).GetField("relevantStockLabels", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(field, Is.Not.Null);
        return (HashSet<string>)field.GetValue(null);
    }

    private static List<string> ReadStockLabels()
    {
        var host = new GameObject("#27 Detector");
        host.SetActive(false);
        try
        {
            var detector = host.AddComponent<OnDeviceDetector>();
            var field = typeof(OnDeviceDetector).GetField("stockLabels", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(field, Is.Not.Null);
            return ((string[])field.GetValue(detector)).ToList();
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }
}
