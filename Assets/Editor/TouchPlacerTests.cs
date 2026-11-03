using NUnit.Framework;
using UnityEngine;

// A-8: 광선을 직접 받는 TryPlaceAlongRay가 화면 좌표 버전과 같은 바닥 판정을 하는지 확인한다.
public class TouchPlacerTests
{
    private GameObject floor;
    private GameObject wall;

    [SetUp]
    public void SetUp()
    {
        floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position = new Vector3(0f, -0.5f, 0f);
        floor.transform.localScale = new Vector3(40f, 1f, 40f); // 윗면이 y=0인 바닥

        wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.position = new Vector3(0f, 2f, 10.5f);
        wall.transform.localScale = new Vector3(10f, 4f, 1f); // 앞면이 z=10인 벽
        Physics.SyncTransforms();
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(floor);
        Object.DestroyImmediate(wall);
    }

    [Test]
    public void AlongRay_HitsFloor()
    {
        var ray = new Ray(new Vector3(0f, 1.6f, 0f), new Vector3(0f, -1.6f, 4f).normalized);

        bool ok = TouchPlacer.TryPlaceAlongRay(ray, ~0, 17f, out Vector3 hit, out float distance);

        Assert.IsTrue(ok);
        Assert.That(Vector3.Distance(hit, new Vector3(0f, 0f, 4f)), Is.LessThan(1e-3f));
        Assert.That(distance, Is.EqualTo(new Vector3(0f, -1.6f, 4f).magnitude).Within(1e-3f));
    }

    [Test]
    public void AlongRay_RejectsWall()
    {
        var ray = new Ray(new Vector3(0f, 1.6f, 0f), Vector3.forward);

        Assert.IsFalse(TouchPlacer.TryPlaceAlongRay(ray, ~0, 17f, out _, out _));
    }

    [Test]
    public void AlongRay_FailsBeyondMaxDistance()
    {
        // 벽이 없는 옆쪽(+x)으로 쏴서, 바닥까지 약 15.1m. 17m면 맞고 10m면 거리 때문에 실패해야 한다.
        var ray = new Ray(new Vector3(0f, 1.6f, 0f), new Vector3(15f, -1.6f, 0f).normalized);

        Assert.IsTrue(TouchPlacer.TryPlaceAlongRay(ray, ~0, 17f, out _, out _));
        Assert.IsFalse(TouchPlacer.TryPlaceAlongRay(ray, ~0, 10f, out _, out _));
    }

    [Test]
    public void AlongRay_IgnoresMaskedLayer()
    {
        var ray = new Ray(new Vector3(0f, 1.6f, 0f), new Vector3(0f, -1.6f, 4f).normalized);
        LayerMask onlyOtherLayer = 1 << 31;

        Assert.IsFalse(TouchPlacer.TryPlaceAlongRay(ray, onlyOtherLayer, 17f, out _, out _));
    }
}
