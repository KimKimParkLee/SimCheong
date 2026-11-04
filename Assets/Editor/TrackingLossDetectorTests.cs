using NUnit.Framework;

// 트래킹 끊김 판단을 확인한다. 실제로 언제 끊기는지와 기준 시간은 폰으로 봐야 한다.
public class TrackingLossDetectorTests
{
    private const float LostAfter = 3f;

    private TrackingLossDetector detector;

    [SetUp]
    public void SetUp()
    {
        detector = new TrackingLossDetector(LostAfter);
    }

    [Test]
    public void NotLostWhileLoadingBeforeFirstTracking()
    {
        Assert.That(detector.Update(false, 0f), Is.False);
        Assert.That(detector.Update(false, 100f), Is.False, "처음 잡히기 전은 로딩 중이지 끊긴 게 아니다");
    }

    [Test]
    public void ShortGapIsNotLost()
    {
        detector.Update(true, 0f);
        detector.Update(false, 1f);

        Assert.That(detector.Update(false, 1f + LostAfter - 0.01f), Is.False);
    }

    [Test]
    public void LongGapIsLost()
    {
        detector.Update(true, 0f);
        detector.Update(false, 1f);

        Assert.That(detector.Update(false, 1f + LostAfter), Is.True);
        Assert.That(detector.IsLost, Is.True);
    }

    [Test]
    public void TrackingAgainClearsLost()
    {
        detector.Update(true, 0f);
        detector.Update(false, 1f);
        detector.Update(false, 10f);

        Assert.That(detector.Update(true, 11f), Is.False);
    }

    [Test]
    public void ShortGapsDoNotAddUp()
    {
        detector.Update(true, 0f);
        detector.Update(false, 1f);
        detector.Update(true, 3f);
        detector.Update(false, 4f);

        Assert.That(detector.Update(false, 6f), Is.False, "2초씩 두 번 끊긴 것은 4초 끊긴 것이 아니다");
    }

    [Test]
    public void RestartTimerIgnoresPausedTime()
    {
        detector.Update(true, 0f);
        detector.Update(false, 1f);

        detector.RestartTimer(); // 앱을 내렸다가 100초 뒤에 돌아옴

        Assert.That(detector.Update(false, 101f), Is.False);
        Assert.That(detector.Update(false, 101f + LostAfter), Is.True, "돌아와서도 계속 끊겨 있으면 끊긴 것이다");
    }

    [Test]
    public void RestartTimerKeepsLostState()
    {
        detector.Update(true, 0f);
        detector.Update(false, 1f);
        detector.Update(false, 10f);

        detector.RestartTimer();

        Assert.That(detector.Update(false, 11f), Is.True);
    }
}
