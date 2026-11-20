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
        Assert.That(HazardHeading.IsFixedLabel("car"), Is.False);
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
        // 처음 움직임은 바로 맞추므로(FirstMovement_SnapsFromGuessedHeading), 북쪽(+Z)으로 한 번 움직였다가 완전히 멈춘 뒤 돌기를 본다
        for (int i = 0; i < 60; i++) h.Step(new Vector3(0f, 0f, 1.5f), Dt);
        Assert.That(h.IsMoving, Is.True);
        for (int i = 0; i < 300; i++) h.Step(Vector3.zero, Dt);
        Assert.That(h.IsMoving, Is.False);
        Assert.That(h.Yaw, Is.EqualTo(0f).Within(1f));
        float maxStep = 0f, last = h.Yaw;
        for (int i = 0; i < 120; i++) // 그다음 4초 동안 동쪽(+X)으로 1.5m/s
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

    // 11/21 찬빈: 서 있는 차가 사용자를 보고 서서 달려오는 것처럼 보였다. 탈것은 처음에 등지고 선다.
    [Test]
    public void InitialYaw_VehiclesFaceAway_OthersFaceUser()
    {
        Assert.That(HazardHeading.InitialYaw("car", 30f), Is.EqualTo(-150f).Within(1e-3f));
        Assert.That(HazardHeading.InitialYaw("Truck", -170f), Is.EqualTo(10f).Within(1e-3f));
        Assert.That(HazardHeading.InitialYaw("bus", 0f), Is.EqualTo(180f).Within(1e-3f));
        foreach (string label in new[] { "motorcycle", "bicycle", "kickboard" })
            Assert.That(HazardHeading.FacesAwayAtFirst(label), Is.True, label);
        Assert.That(HazardHeading.InitialYaw("person", 30f), Is.EqualTo(30f), "사람은 예전처럼 사용자 쪽");
        Assert.That(HazardHeading.InitialYaw("bollard", 30f), Is.EqualTo(30f), "고정물도 사용자 쪽");
        Assert.That(HazardHeading.InitialYaw(null, 30f), Is.EqualTo(30f));
    }

    // 등지고 선 차가 정말 다가오면, 처음 움직임을 확인하는 순간 바로 사용자 쪽(가는 방향)을 본다. 천천히 돌며 후진하는 것처럼 보이지 않게.
    [Test]
    public void FirstMovement_SnapsFromGuessedHeading()
    {
        var h = new HazardHeading(HazardHeading.InitialYaw("car", 0f), false); // 사용자는 북쪽(+Z), 차는 남쪽을 보고 서 있다
        var toUser = new Vector3(0f, 0f, 3f); // 3m/s로 사용자 쪽으로
        bool wasMoving = false;
        for (int i = 0; i < 90; i++)
        {
            h.Step(toUser, Dt);
            if (!h.IsMoving) Assert.That(Mathf.Abs(Mathf.DeltaAngle(h.Yaw, 180f)), Is.LessThan(0.01f), "움직임 확인 전에는 돌지 않는다");
            else if (!wasMoving) Assert.That(Mathf.Abs(Mathf.DeltaAngle(h.Yaw, 0f)), Is.LessThan(1f), "확인되는 순간 바로 가는 방향");
            wasMoving = h.IsMoving;
        }
        Assert.That(wasMoving, Is.True);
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
