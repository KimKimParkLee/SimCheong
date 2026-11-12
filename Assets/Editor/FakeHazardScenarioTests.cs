using System;
using NUnit.Framework;
using UnityEngine;

// #53(B-3): 가짜 시나리오를 실제 WorldTracker와 HazardEvaluator에 넣어, 에디터에서 볼 경고가 의도와 같은지 검증한다.
// 키보드와 화면(FakeHazardDriver)은 여기서 실행하지 않는다. 플레이어는 처음에 원점에서 +Z를 본다.
public class FakeHazardScenarioTests
{
    private const float ObservationInterval = 0.3f;
    private const float WalkSpeed = 1.4f;

    private float now;
    private WorldTracker tracker;
    private GameObject playerObject;
    private Transform player;
    private WorldTrack lastTrack;

    [SetUp]
    public void SetUp()
    {
        now = 10f;
        tracker = new WorldTracker(() => now);
        playerObject = new GameObject("#53 Player");
        player = playerObject.transform;
        lastTrack = null;
    }

    [TearDown]
    public void TearDown()
    {
        UnityEngine.Object.DestroyImmediate(playerObject);
    }

    [Test]
    public void ApproachingCarBecomesImminentAndKeepsOneTrack()
    {
        Run(FakeHazardScenario.ApproachingCar(player.position, player.forward), toEnd: true);

        Assert.AreEqual(1, tracker.GetAllTracks().Count);
        Assert.AreEqual(HazardDecision.Imminent, Decide());
    }

    [Test]
    public void StoppedCarIsLowToneFarAndImminentAfterWalkingClose()
    {
        FakeHazardScenario scenario = FakeHazardScenario.StoppedCar(player.position, player.forward);

        Run(scenario, observations: 5);
        Assert.AreEqual(HazardDecision.LowTone, Decide(), "8m 앞이면 아직 낮은 톤이어야 한다.");

        Run(scenario, observations: 8, walking: true);
        Assert.That(Vector3.Distance(player.position, lastTrack.position), Is.LessThan(5f));
        Assert.AreEqual(HazardDecision.Imminent, Decide());
    }

    [Test]
    public void SidePassingCarIsNeverWarned()
    {
        FakeHazardScenario scenario = FakeHazardScenario.SidePassingCar(player.position, player.forward);

        Run(scenario, toEnd: true, eachStep: () => Assert.AreEqual(HazardDecision.None, Decide()));
    }

    [Test]
    public void StoppedPersonBecomesImminent()
    {
        Run(FakeHazardScenario.StoppedPerson(player.position, player.forward), observations: 5);

        Assert.IsTrue(lastTrack.BehavesStatic);
        Assert.AreEqual(HazardDecision.Imminent, Decide());
    }

    [Test]
    public void BollardIsImminentWithoutWaiting()
    {
        Run(FakeHazardScenario.Bollard(player.position, player.forward), observations: 2);

        Assert.IsTrue(lastTrack.isStatic, "지금 판정 코드가 정적 물체로 인식하는 라벨이어야 한다.");
        Assert.AreEqual(HazardDecision.Imminent, Decide());
    }

    [Test]
    public void ScenariosFollowPlayerPositionAndHeading()
    {
        player.SetPositionAndRotation(new Vector3(100f, 0f, 50f), Quaternion.Euler(0f, 90f, 0f));

        FakeHazardScenario person = FakeHazardScenario.StoppedPerson(player.position, player.forward);

        Assert.That(Vector3.Distance(new Vector3(104f, 0f, 50f), person.PositionAt(0f)), Is.LessThan(0.001f));
    }

    [Test]
    public void SidePassingCarStartsOnPlayersRight()
    {
        FakeHazardScenario car = FakeHazardScenario.SidePassingCar(Vector3.zero, Vector3.forward);

        Assert.AreEqual(3.5f, car.PositionAt(0f).x, 0.001f);
    }

    [Test]
    public void MovingScenariosFinish()
    {
        FakeHazardScenario car = FakeHazardScenario.ApproachingCar(Vector3.zero, Vector3.forward);

        Assert.IsFalse(car.IsFinished(1f));
        Assert.IsTrue(car.IsFinished(10f));
        Assert.AreEqual(2f, car.PositionAt(12f / 5.5f).z, 0.01f);
    }

    private void Run(FakeHazardScenario scenario, int observations = 0, bool toEnd = false, bool walking = false, Action eachStep = null)
    {
        for (int i = 0; toEnd || i < observations; i++)
        {
            float elapsed = i * ObservationInterval;
            if (toEnd && scenario.IsFinished(elapsed)) break;

            now += ObservationInterval;
            tracker.ExtrapolateMovingTracks(ObservationInterval);
            if (walking) player.position += Vector3.forward * (WalkSpeed * ObservationInterval);

            string label = scenario.Label;
            var (track, _) = tracker.Update(label, scenario.PositionAt(elapsed), ObstaclePlacer.IsStaticClass(label), player.position);
            tracker.UpdateStatesAndRemove(30f, player.position, null);
            lastTrack = track;
            eachStep?.Invoke();
        }
    }

    private HazardDecision Decide()
    {
        return HazardEvaluator.Evaluate(lastTrack, player, 15f, 2f, 5f);
    }
}
