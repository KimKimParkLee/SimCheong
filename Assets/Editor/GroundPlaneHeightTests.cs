using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Sample = GroundHeightEstimator.PlaneSample;

// AR 평면에서 바닥 높이를 고르는 규칙을 확인한다. 실제 평면이 어떻게 잡히는지는 Buddy3에서 [A 바닥] 로그로 본다.
public class GroundPlaneHeightTests
{
    private const float CameraY = 1.4f; // 바닥 0에서 폰을 든 높이

    private static Sample Floor(float y, float area = 4f) => new Sample(y, area, isHorizontalUp: true, isTracking: true);

    private static bool Pick(List<Sample> planes, out float y, out int usable) =>
        GroundHeightEstimator.TryPick(planes, CameraY, out y, out usable);

    [Test]
    public void NoPlanes_HasNoGround()
    {
        Assert.IsFalse(Pick(new List<Sample>(), out _, out int usable));
        Assert.AreEqual(0, usable);
        Assert.IsFalse(GroundHeightEstimator.TryPick(null, CameraY, out _, out _));
    }

    [Test]
    public void SingleFloor_IsGround()
    {
        Assert.IsTrue(Pick(new List<Sample> { Floor(0.02f) }, out float y, out int usable));
        Assert.AreEqual(0.02f, y, 1e-5f);
        Assert.AreEqual(1, usable);
    }

    [Test]
    public void TableAndFloor_PicksLowerFloor()
    {
        // 바닥에서 0.75m 높이의 탁자(카메라 아래 0.65m)도 범위 안이지만 바닥이 더 낮다.
        var planes = new List<Sample> { Floor(0.75f), Floor(0f), Floor(0.15f) };
        Assert.IsTrue(Pick(planes, out float y, out int usable));
        Assert.AreEqual(0f, y, 1e-5f);
        Assert.AreEqual(3, usable);
    }

    [Test]
    public void PlaneCloserThanMinCameraHeight_IsIgnored()
    {
        // 카메라 아래 0.3m: 손에 든 폰 바로 아래 가방·난간 같은 것
        Assert.IsFalse(Pick(new List<Sample> { Floor(CameraY - 0.3f) }, out _, out _));
    }

    [Test]
    public void PlaneFartherThanMaxCameraHeight_IsIgnored()
    {
        // 카메라 아래 3m: 낮은 층이나 잘못 잡힌 평면. 바닥이 따로 있으면 그쪽을 쓴다.
        var planes = new List<Sample> { Floor(CameraY - 3f), Floor(0f) };
        Assert.IsTrue(Pick(planes, out float y, out int usable));
        Assert.AreEqual(0f, y, 1e-5f);
        Assert.AreEqual(1, usable);
    }

    [Test]
    public void PlaneAboveCamera_IsIgnored()
    {
        Assert.IsFalse(Pick(new List<Sample> { Floor(CameraY + 1f) }, out _, out _));
    }

    [Test]
    public void SmallPlane_IsIgnored()
    {
        Assert.IsFalse(Pick(new List<Sample> { Floor(0f, GroundHeightEstimator.MinArea * 0.5f) }, out _, out _));
        Assert.IsTrue(Pick(new List<Sample> { Floor(0f, GroundHeightEstimator.MinArea) }, out _, out _));
    }

    [Test]
    public void NotHorizontalUpOrNotTracking_IsIgnored()
    {
        var planes = new List<Sample>
        {
            new Sample(0f, 4f, isHorizontalUp: false, isTracking: true), // 천장(아래를 보는 면)이나 벽
            new Sample(-0.1f, 4f, isHorizontalUp: true, isTracking: false), // 시야에서 벗어나 위치를 못 믿는 평면
        };
        Assert.IsFalse(Pick(planes, out _, out int usable));
        Assert.AreEqual(0, usable);
    }

    [Test]
    public void WorksWhenWorldIsShifted()
    {
        // 위치 정렬로 XR Origin이 옮겨져도 카메라와 평면이 같이 움직이므로 결과도 같이 움직인다.
        const float shift = -37.2f;
        var planes = new List<Sample> { Floor(0.75f + shift), Floor(shift) };
        Assert.IsTrue(GroundHeightEstimator.TryPick(planes, CameraY + shift, out float y, out _));
        Assert.AreEqual(shift, y, 1e-4f);
    }

    [Test]
    public void WithoutPlaneManager_HasNoGroundHeight()
    {
        // 에디터 테스트 씬에는 AR 평면 감지가 없다. 이때는 늘 지형만 쓴다.
        Assert.IsFalse(GroundPlaneHeight.IsPlaneDetectionOn);
        Assert.IsFalse(GroundPlaneHeight.TryGetGroundHeight(out _));
        Assert.IsFalse(GroundPlaneHeight.TryGetPhoneHeight(out _));
    }

    // 찬빈 11/15 (1): 로그에는 AR 좌표끼리 뺀 폰 높이를 남긴다. GeoPlayer·지형과 섞지 않는다.
    [Test]
    public void FormatLog_ShowsPhoneHeightFromArCamera()
    {
        Assert.That(GroundPlaneHeight.FormatLog(4, 2, 0.18f, -1.14f),
            Is.EqualTo("[A 바닥] 평면 4개(쓸 만한 수평 2) 폰 높이 1.32m (AR 카메라 y=0.18, 바닥 y=-1.14)"));
        Assert.That(GroundPlaneHeight.FormatLog(1, 0, 0.18f, null),
            Is.EqualTo("[A 바닥] 평면 1개(쓸 만한 수평 0) 바닥 없음 (AR 카메라 y=0.18)"));
    }

    [Test]
    public void PicksFloorBelowArCameraNotGeoPlayer()
    {
        // GeoPlayer는 지형 위 1.5m(예: y=1.5)에 고정이고, AR 세션 좌표의 카메라는 y=0.2, 바닥 평면은 y=-1.1이다.
        // GeoPlayer 높이(1.5)로 고르면 바닥(-1.1)이 2.6m 아래라 범위(2.5m) 밖으로 버려진다. AR 카메라 높이로 골라야 한다.
        var planes = new List<Sample> { Floor(-1.1f) };
        Assert.IsFalse(GroundHeightEstimator.TryPick(planes, 1.5f, out _, out _), "GeoPlayer 높이로 고르면 놓친다");
        Assert.IsTrue(GroundHeightEstimator.TryPick(planes, 0.2f, out float y, out _));
        Assert.AreEqual(-1.1f, y, 1e-5f);
    }

    // #185: 수평 거리(카메라에서 평면 가장자리까지, 카메라가 평면 위면 0)를 넣은 평면
    private static Sample At(float y, float horizontalDistance) =>
        new Sample(y, 4f, isHorizontalUp: true, isTracking: true, horizontalDistance: horizontalDistance);

    [Test]
    public void Uphill_IgnoresOldLowerPlaneBehind()
    {
        // 11/17 걷기: 오르막을 올라오는 동안 아래쪽 옛 평면(카메라 아래 2.3m, 수평 8m 뒤)이 남아 뽑혀 폰 높이가 2.3m였다.
        // 지금 발밑 평면(카메라 아래 1.35m)을 골라야 한다.
        var planes = new List<Sample> { At(CameraY - 2.3f, 8f), At(CameraY - 1.35f, 0f) };
        Assert.IsTrue(Pick(planes, out float y, out int usable));
        Assert.AreEqual(CameraY - 1.35f, y, 1e-5f);
        Assert.AreEqual(1, usable, "3m 넘게 떨어진 평면은 쓸 만한 수에도 안 든다");
    }

    [Test]
    public void OnlyFarPlane_HasNoGround()
    {
        // 수평으로 3m 넘게 떨어진 평면뿐이면 바닥을 모른다고 한다. B는 마지막 값이나 기본값을 쓴다.
        Assert.IsFalse(Pick(new List<Sample> { At(0f, GroundHeightEstimator.MaxHorizontalDistance + 0.5f) }, out _, out int usable));
        Assert.AreEqual(0, usable);
        Assert.IsTrue(Pick(new List<Sample> { At(0f, GroundHeightEstimator.MaxHorizontalDistance) }, out _, out _), "3m는 쓴다");
    }

    [Test]
    public void Sidewalk_IsPickedOverLowerRoadBeside()
    {
        // #181 리뷰: 보도(0.15m 높음) 위에 서 있고 1.2m 옆에 차도(0m)가 보이면 예전에는 차도를 골라 폰 높이가 15cm 크게 나왔다.
        var planes = new List<Sample> { At(0.15f, 0f), At(0f, 1.2f) };
        Assert.IsTrue(Pick(planes, out float y, out int usable));
        Assert.AreEqual(0.15f, y, 1e-5f);
        Assert.AreEqual(2, usable);
    }

    [Test]
    public void TableUnderCamera_FloorAround_PicksFloor()
    {
        // 탁자 바로 위에 폰이 있고(0m), 바닥 평면 가장자리가 0.3m 옆이면 둘 다 발밑으로 보고 더 낮은 바닥을 고른다.
        var planes = new List<Sample> { At(0.75f, 0f), At(0f, 0.3f) };
        Assert.IsTrue(Pick(planes, out float y, out _));
        Assert.AreEqual(0f, y, 1e-5f);
    }

    [Test]
    public void NoPlaneUnderfoot_UsesNearest()
    {
        // 발밑 평면이 아직 안 잡혔으면 3m 안에서 가장 가까운 평면을 쓴다(그보다 0.5m 넘게 먼 낮은 평면은 안 쓴다).
        var planes = new List<Sample> { At(-0.3f, 2.5f), At(0f, 1f) };
        Assert.IsTrue(Pick(planes, out float y, out _));
        Assert.AreEqual(0f, y, 1e-5f);
    }

    [Test]
    public void HorizontalDistance_InsideIsZero_OutsideIsEdgeDistance()
    {
        var square = new List<Vector2> { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, 2), new Vector2(0, 2) };
        Assert.AreEqual(0f, GroundHeightEstimator.HorizontalDistance(new Vector2(1f, 1f), square), 1e-5f);
        Assert.AreEqual(1f, GroundHeightEstimator.HorizontalDistance(new Vector2(3f, 1f), square), 1e-5f);
        Assert.AreEqual(Mathf.Sqrt(2f), GroundHeightEstimator.HorizontalDistance(new Vector2(3f, 3f), square), 1e-5f, "모서리 밖은 꼭짓점까지");
        Assert.AreEqual(float.PositiveInfinity, GroundHeightEstimator.HorizontalDistance(Vector2.zero, new List<Vector2> { Vector2.zero, Vector2.one }));
    }
}
