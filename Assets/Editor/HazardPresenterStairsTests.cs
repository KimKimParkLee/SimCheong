using NUnit.Framework;

// C-44: 계단 이름은 B의 StairsDirection(#277)으로 정한다. 음성·배너·바닥 라벨이 모두 GetSpokenTarget을 쓴다.
public class HazardPresenterStairsTests
{
    private static HazardEvent Stairs(StairsDirection direction)
    {
        return new HazardEvent(1, HazardChange.Raised, HazardLevel.Imminent, HazardLevel.None, HazardEvidence.Observed, HazardClearReason.None,
            DetectionLabels.Stairs, true, 1.4f, 0f, 0f, null, 1.0, 1.0, PathSide.OnPath, direction);
    }

    [Test]
    public void StairsNameFollowsDirection()
    {
        Assert.AreEqual("위쪽 계단", HazardPresenter.GetSpokenTarget(Stairs(StairsDirection.Up)));
        Assert.AreEqual("아래쪽 계단", HazardPresenter.GetSpokenTarget(Stairs(StairsDirection.Down)));
        Assert.AreEqual("계단", HazardPresenter.GetSpokenTarget(Stairs(StairsDirection.Unknown)), "방향을 모르면 위쪽이라고 단정하지 않는다");
    }

    [Test]
    public void OtherLabelsIgnoreStairsDirection()
    {
        Assert.AreEqual("자동차", HazardPresenter.GetSpokenTarget(DetectionLabels.Car, StairsDirection.Down));
        Assert.AreEqual("계단", HazardPresenter.GetSpokenLabel(DetectionLabels.Stairs), "라벨만으로는 방향을 모른다");
    }
}
