using NUnit.Framework;

// #38: 권한 답을 세는 부분과 최종 결과 판단을 확인한다. 실제 안드로이드 권한 창은 폰으로 확인해야 한다.
public class PermissionGateTests
{
    const string Camera = "android.permission.CAMERA";
    const string Location = "android.permission.ACCESS_FINE_LOCATION";

    [Test]
    public void Tracker_DoneOnlyAfterEveryPermissionAnswered()
    {
        var tracker = new PermissionGate.AnswerTracker(new[] { Camera, Location });

        Assert.That(tracker.Answer(Camera), Is.False);
        Assert.That(tracker.Answer(Location), Is.True);
    }

    [Test]
    public void Tracker_SamePermissionTwiceCountsOnce()
    {
        // "다시 묻지 않음"이 PermissionDenied와 PermissionDeniedAndDontAskAgain 둘 다로 와도 끝난 걸로 치면 안 된다.
        var tracker = new PermissionGate.AnswerTracker(new[] { Camera, Location });

        Assert.That(tracker.Answer(Camera), Is.False);
        Assert.That(tracker.Answer(Camera), Is.False);
        Assert.That(tracker.IsDone, Is.False);
    }

    [Test]
    public void Tracker_IgnoresUnrequestedPermission()
    {
        var tracker = new PermissionGate.AnswerTracker(new[] { Camera, Location });

        Assert.That(tracker.Answer("android.permission.RECORD_AUDIO"), Is.False);
        Assert.That(tracker.Answer(Camera), Is.False);
        Assert.That(tracker.Answer(Location), Is.True);
    }

    [TestCase(true, true, PermissionGate.Result.Granted)]
    [TestCase(false, true, PermissionGate.Result.CameraDenied)]
    [TestCase(true, false, PermissionGate.Result.LocationDenied)]
    [TestCase(false, false, PermissionGate.Result.CameraDenied)]
    public void Decide_UsesActualPermissionState(bool hasCamera, bool hasLocation, PermissionGate.Result expected)
    {
        Assert.That(PermissionGate.Decide(hasCamera, hasLocation), Is.EqualTo(expected));
    }
}
