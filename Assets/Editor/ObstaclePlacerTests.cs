using NUnit.Framework;
using UnityEngine;

// #146: 정적 물체를 받는 거리와, 정적 물체 위치를 확정하는 거리를 확인한다.
public class ObstaclePlacerTests
{
    [TestCase("bollard", true, 6f)]
    [TestCase("stairs", true, 6f)]
    [TestCase("curb", true, 3.5f)] // 바닥에 붙은 납작한 것은 그대로
    [TestCase("hole", true, 3.5f)]
    [TestCase("person", false, 15f)]
    [TestCase("car", false, 15f)]
    public void MaxDistanceByLabel(string label, bool isStatic, float expected)
    {
        Assert.AreEqual(expected, ObstaclePlacer.GetMaxDistanceForLabel(label, isStatic), 1e-5f);
    }

    // 6m부터 받으면서, 먼 관측으로 잡은 위치가 굳지 않게 3.5m 안까지 와야 확정한다.
    [TestCase(5.0f, 6, false)]
    [TestCase(3.6f, 6, false)]
    [TestCase(3.4f, 6, true)]
    [TestCase(3.4f, 3, false)] // 관측 4번 전에는 확정하지 않는다
    public void StaticPositionLocksOnlyWhenNear(float distance, int hits, bool expected)
    {
        var track = new WorldTrack { label = "bollard", isStatic = true, hitCount = hits, position = new Vector3(0f, 0f, distance) };

        Assert.AreEqual(expected, ObstaclePlacer.ShouldLockStaticPosition(track, new Vector3(0f, 1.4f, 0f)));
    }

    [Test]
    public void MovingTrackIsNeverLockedHere()
    {
        var track = new WorldTrack { label = "person", isStatic = false, hitCount = 10, position = new Vector3(0f, 0f, 1f) };

        Assert.IsFalse(ObstaclePlacer.ShouldLockStaticPosition(track, Vector3.zero));
    }
}
