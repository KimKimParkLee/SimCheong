using NUnit.Framework;
using UnityEngine;

// A-28: 위험 모델 방향이 흔들리지 않는지, 횡단보도·지도 표시 모양
public class HazardHeadingTests
{
    private const float Dt = 1f / 30f;

    [Test]
    public void FixedLabels_NeverTurn()
    {
        var h = new HazardHeading(30f, HazardHeading.IsFixedLabel("bollard"));
        for (int i = 0; i < 300; i++) h.Step(new Vector3(2f, 0f, 0f), Dt);
        Assert.That(h.Yaw, Is.EqualTo(30f), "볼라드는 빨리 움직이는 것처럼 보여도 처음 방향 그대로");
        Assert.That(HazardHeading.IsFixedLabel("Stairs"), Is.True);
        Assert.That(HazardHeading.IsFixedLabel("person"), Is.True, "11/22부터 사람도 고정");
    }

    [Test]
    public void JitteringSpeedAroundOldThreshold_DoesNotTurn()
    {
        // 예전 기준(0.5m/s) 근처를 오르내리며 방향이 마구 바뀌는 속도 (주차된 차의 거리 흔들림)
        var h = new HazardHeading(180f, false);
        var rnd = new System.Random(7);
        for (int i = 0; i < 300; i++)
        {
            float ang = (float)(rnd.NextDouble() * 360.0) * Mathf.Deg2Rad;
            float speed = 0.3f + (float)rnd.NextDouble() * 0.5f;
            h.Step(new Vector3(Mathf.Sin(ang), 0f, Mathf.Cos(ang)) * speed, Dt);
        }
        Assert.That(h.IsMoving, Is.False);
        Assert.That(h.Yaw, Is.EqualTo(180f).Within(0.01f), "흔들리는 속도로는 돌지 않는다");
    }

    [Test]
    public void SteadyMovement_TurnsSmoothly_ThenHoldsWhenStopped()
    {
        var h = new HazardHeading(0f, false);
        float maxStep = 0f, last = 0f;
        for (int i = 0; i < 120; i++) // 4초 동안 동쪽(+X)으로 1.5m/s
        {
            float y = h.Step(new Vector3(1.5f, 0f, 0f), Dt);
            maxStep = Mathf.Max(maxStep, Mathf.Abs(Mathf.DeltaAngle(last, y)));
            last = y;
        }
        Assert.That(h.IsMoving, Is.True);
        Assert.That(h.Yaw, Is.EqualTo(90f).Within(1f), "가는 방향(동쪽)을 본다");
        Assert.That(maxStep, Is.LessThanOrEqualTo(HazardHeading.TurnDegreesPerSecond * Dt + 0.01f), "초당 90도보다 빨리 돌지 않는다");

        for (int i = 0; i < 150; i++) h.Step(Vector3.zero, Dt); // 멈춤
        Assert.That(h.IsMoving, Is.False);
        Assert.That(h.Yaw, Is.EqualTo(90f).Within(1f), "멈추면 사용자 쪽으로 돌지 않고 마지막 방향을 유지");
    }

    [Test]
    public void ReportedStatic_IgnoresVelocity()
    {
        var h = new HazardHeading(0f, false);
        for (int i = 0; i < 120; i++) h.Step(new Vector3(2f, 0f, 0f), Dt, reportedStatic: true);
        Assert.That(h.Yaw, Is.EqualTo(0f), "B가 멈춤이라고 하면 돌지 않는다");
        Assert.That(h.DisplaySpeed, Is.EqualTo(0f));
    }

    [Test]
    public void ShortBurst_DoesNotStartMoving()
    {
        var h = new HazardHeading(0f, false);
        for (int i = 0; i < 9; i++) h.Step(new Vector3(3f, 0f, 0f), Dt); // 0.3초만 튐
        for (int i = 0; i < 60; i++) h.Step(Vector3.zero, Dt);
        Assert.That(h.Yaw, Is.EqualTo(0f).Within(0.01f), "잠깐 튄 값으로는 돌지 않는다");
    }

    // 11/21: 탈것 모형은 처음에 사용자를 보고 다시는 안 돈다. 차 방향은 알 수 없고, 움직임 판단이 흔들릴 때 돌거나 휙 도는 문제가 있었다.
    [Test]
    public void Vehicles_FaceUser_AndNeverTurn()
    {
        foreach (string label in new[] { "car", "Truck", "bus", "motorcycle", "bicycle", "kickboard", "person" })
        {
            Assert.That(HazardHeading.IsFixedLabel(label), Is.True, label);
            Assert.That(HazardHeading.InitialYaw(label, 30f), Is.EqualTo(30f), label + "는 사용자 쪽을 본다");
            var h = new HazardHeading(HazardHeading.InitialYaw(label, 30f), HazardHeading.IsFixedLabel(label));
            for (int i = 0; i < 300; i++) h.Step(new Vector3(0f, 0f, -3f), Dt); // 10초 동안 3m/s로 움직여도
            Assert.That(h.Yaw, Is.EqualTo(30f), label + "는 돌지 않는다");
            Assert.That(h.DisplaySpeed, Is.EqualTo(0f), label + "는 걷는 동작도 하지 않는다");
        }
        Assert.That(HazardHeading.InitialYaw("person", 30f), Is.EqualTo(30f));
        Assert.That(HazardHeading.InitialYaw(null, 30f), Is.EqualTo(30f));
    }

    [Test]
    public void YawOf_UsesNorthClockwise()
    {
        Assert.That(HazardHeading.YawOf(Vector3.forward).Value, Is.EqualTo(0f).Within(1e-4f));
        Assert.That(HazardHeading.YawOf(Vector3.right).Value, Is.EqualTo(90f).Within(1e-4f));
        Assert.That(HazardHeading.YawOf(Vector3.up), Is.Null);
    }

    [Test]
    public void CrosswalkTexture_StripesChevronsAndLine()
    {
        // 줄은 걷는 방향 기준 가로: 같은 깊이(y)면 좌우 어디든 줄이고, 앞으로 가면 줄·틈이 번갈아 나온다
        Assert.That(HazardFloorView.CrosswalkPixel(0f, 1.6f).a, Is.GreaterThan(0.6f), "첫 줄 가운데");
        Assert.That(HazardFloorView.CrosswalkPixel(-1.4f, 1.6f).a, Is.GreaterThan(0.6f), "첫 줄 왼쪽 (가로 줄)");
        Assert.That(HazardFloorView.CrosswalkPixel(0f, 1.98f).a, Is.EqualTo(0f), "첫 틈");
        Assert.That(HazardFloorView.CrosswalkPixel(0f, 3f).a, Is.GreaterThan(0.6f), "가운데 줄 (5개 중 3번째)");
        Color line = HazardFloorView.CrosswalkPixel(0.5f, 1.4f);
        Assert.That(line.a, Is.GreaterThan(0.9f), "가까운 쪽 주황 선");
        Assert.That(line.r, Is.GreaterThan(line.b), "주황색");
        Assert.That(HazardFloorView.CrosswalkPixel(0f, 1.1f).a, Is.GreaterThan(0.8f), "앞 꺾쇠 꼭짓점");
        Assert.That(HazardFloorView.CrosswalkPixel(1.4f, 0.3f).a, Is.EqualTo(0f), "꺾쇠 밖은 투명");
        Assert.That(HazardFloorView.CrosswalkPixel(0f, 4.59f).a, Is.LessThan(0.4f), "먼 끝 줄은 흐리게");
    }

    [Test]
    public void MapCrosswalkIcon_RingAndBars()
    {
        Assert.That(CrosswalkMapView.IconAlpha(0f, 0f), Is.EqualTo(0.9f).Within(0.01f), "가운데 줄");
        Assert.That(CrosswalkMapView.IconAlpha(0.3f, 0f), Is.EqualTo(0.9f).Within(0.01f), "가로 줄이라 옆으로 가도 줄");
        Assert.That(CrosswalkMapView.IconAlpha(0f, 0.125f), Is.LessThan(0.15f), "앞뒤로 줄 사이는 옅게");
        Assert.That(CrosswalkMapView.IconAlpha(0.95f, 0f), Is.GreaterThan(0.8f), "테두리 링");
        Assert.That(CrosswalkMapView.IconAlpha(0.6f, 0.6f), Is.LessThan(0.15f), "링 안쪽 빈 곳은 옅게");
        Assert.That(CrosswalkMapView.IconAlpha(1.2f, 0f), Is.EqualTo(0f).Within(1e-4f), "원 밖은 투명");
    }

    [Test]
    public void Presenter_KeepsActiveCrosswalkGuides()
    {
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var obj = new GameObject("guide test");
        try
        {
            var presenter = obj.AddComponent<HazardPresenter>();
            var apply = typeof(HazardPresenter).GetMethod("Apply", Private);
            HazardEvent Make(HazardChange change, HazardLevel level) => new HazardEvent(7, change, level, HazardLevel.None,
                HazardEvidence.Observed, HazardClearReason.None, DetectionLabels.Crosswalk, true, 5f, 0f, null, null, 1.0, 1.0);

            apply.Invoke(presenter, new object[] { Make(HazardChange.Raised, HazardLevel.Caution) });
            Assert.That(presenter.ActiveGuides.Count, Is.EqualTo(1), "횡단보도 안내는 화면 표시용으로 남는다");
            Assert.That(presenter.ActiveHazards.Count, Is.EqualTo(0), "위험 목록에는 넣지 않는다");

            apply.Invoke(presenter, new object[] { Make(HazardChange.Cleared, HazardLevel.None) });
            Assert.That(presenter.ActiveGuides.Count, Is.EqualTo(0), "해제되면 지운다");
        }
        finally
        {
            Object.DestroyImmediate(obj);
        }
    }
}
