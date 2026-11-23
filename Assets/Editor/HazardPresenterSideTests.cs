using NUnit.Framework;

// C-42: 옆 안내(깔때기 밖·네모 안에서 움직이며 다가오는 대상) 조건과 문장.
public class HazardPresenterSideTests
{
    private static HazardEvent Make(HazardLevel level, PathSide side, bool isStatic = false, float? closing = 2f,
        HazardEvidence evidence = HazardEvidence.Observed, string label = DetectionLabels.Car)
    {
        return new HazardEvent(1, HazardChange.Updated, level, HazardLevel.None, evidence, HazardClearReason.None,
            label, isStatic, 6f, 10f, closing, null, 1.0, 1.0, side);
    }

    [Test]
    public void MovingApproachBesidePathIsSideGuide()
    {
        Assert.IsTrue(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Right), 0.5f));
        Assert.IsTrue(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Left), 0.5f));
    }

    [Test]
    public void OthersAreNotSideGuide()
    {
        Assert.IsFalse(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.OnPath), 0.5f), "길 위 주의는 비프만");
        Assert.IsFalse(HazardPresenter.IsSideApproach(Make(HazardLevel.Imminent, PathSide.Right), 0.5f), "위험은 위험 음성");
        Assert.IsFalse(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Right, isStatic: true), 0.5f), "서 있는 차·볼라드는 비프만");
        Assert.IsFalse(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Right, closing: 0.2f), 0.5f), "천천히 다가오면 안 말함");
        Assert.IsFalse(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Right, closing: -1f), 0.5f), "멀어지면 안 말함");
        Assert.IsFalse(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Right, closing: null), 0.5f), "속도를 모르면 안 말함");
        Assert.IsFalse(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Right, evidence: HazardEvidence.Lost), 0.5f), "안 보이면 늦은 안내라 안 말함");
    }

    // C-45: 기준 2.0m/s. 11/23 걷기에서 0.6~1.4m/s 옆 안내는 주차 차 흔들림이었다
    [Test]
    public void ParkedCarJitterIsBelowSideThreshold()
    {
        Assert.IsFalse(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Left, closing: 1.4f), 2.0f));
        Assert.IsTrue(HazardPresenter.IsSideApproach(Make(HazardLevel.Caution, PathSide.Left, closing: 2.3f), 2.0f));
    }

    [Test]
    public void SidePhraseUsesPathSideNotBearing()
    {
        // 각도는 10°(폰 기준이면 "정면")지만 PathSide로 좌우를 말한다
        Assert.AreEqual("오른쪽 옆 자동차", HazardPresenter.BuildSidePhrase(Make(HazardLevel.Caution, PathSide.Right)));
        Assert.AreEqual("왼쪽 옆 사람", HazardPresenter.BuildSidePhrase(Make(HazardLevel.Caution, PathSide.Left, label: DetectionLabels.Person)));
    }
}
