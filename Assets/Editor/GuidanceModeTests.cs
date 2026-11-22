using NUnit.Framework;
using UnityEngine;

// A-33: 짧은 음성(C-39 UserModes.ShortVoice)일 때 신호 말, 초록불로 바뀜 알림, 시연 화면
public class GuidanceModeTests
{
    [Test]
    public void BriefSignal_HasNoNumbers_ButStillWarnsNearTheEnd()
    {
        var red = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Red, RemainingSeconds = 23f };
        var green = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Green, RemainingSeconds = 18f };
        var ending = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Green, RemainingSeconds = 5f };
        var flash = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Flashing, RemainingSeconds = 12f };
        Assert.That(VirtualSignal.BriefPhrase(red), Is.EqualTo("빨간불"));
        Assert.That(VirtualSignal.BriefPhrase(green), Is.EqualTo("초록불"));
        Assert.That(VirtualSignal.BriefPhrase(ending), Does.Contain("기다리세요"));
        Assert.That(VirtualSignal.BriefPhrase(flash), Does.Contain("기다리세요"));
        Assert.That(VirtualSignal.BriefPhrase(new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Unknown }), Is.Null);
    }

    [Test]
    public void GreenStarted_OnlyAfterRedAtTheCrossingWeSpokeAbout()
    {
        var green = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Green, RemainingSeconds = 27f };
        var red = VirtualSignal.PedState.Red;
        Assert.That(VirtualSignal.ShouldAnnounceGreen("A", red, "A", green, "A", 40f, 150f), Is.True);
        Assert.That(VirtualSignal.GreenStartedPhrase(green, brief: false), Is.EqualTo("초록불로 바뀌었습니다, 27초 남음"));
        Assert.That(VirtualSignal.GreenStartedPhrase(green, brief: true), Is.EqualTo("초록불"));

        Assert.That(VirtualSignal.ShouldAnnounceGreen("A", VirtualSignal.PedState.Green, "A", green, "A", 40f, 150f), Is.False, "이미 초록불이었다");
        Assert.That(VirtualSignal.ShouldAnnounceGreen("B", red, "A", green, "A", 40f, 150f), Is.False, "방금 다른 횡단보도 앞이었다");
        Assert.That(VirtualSignal.ShouldAnnounceGreen("A", red, "A", green, "B", 40f, 150f), Is.False, "카메라 안내로 말한 횡단보도가 아니다");
        Assert.That(VirtualSignal.ShouldAnnounceGreen("A", red, "A", green, null, 40f, 150f), Is.False, "신호를 말한 적이 없다");
        Assert.That(VirtualSignal.ShouldAnnounceGreen("A", red, "A", green, "A", 200f, 150f), Is.False, "말한 지 오래됐다");

        var shortGreen = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Green, RemainingSeconds = 6f };
        Assert.That(VirtualSignal.ShouldAnnounceGreen("A", red, "A", shortGreen, "A", 40f, 150f), Is.False, "건널 시간이 모자라면 말하지 않는다");
        Assert.That(VirtualSignal.GreenStartedPhrase(shortGreen, brief: false), Is.Null);
    }

    [Test]
    public void DemoView_StartsOnWhenSavedOrUnlockFile()
    {
        Assert.That(DemoSplitView.ShouldStartOn(savedOn: false, unlockFile: false), Is.False, "기본은 꺼짐");
        Assert.That(DemoSplitView.ShouldStartOn(savedOn: true, unlockFile: false), Is.True, "지난번에 왼쪽 아래 3번으로 켜 둠");
        Assert.That(DemoSplitView.ShouldStartOn(savedOn: false, unlockFile: true), Is.True, "a_demo_view 파일");
    }

    [Test]
    public void DemoView_CropsWithoutStretching()
    {
        // 세로 480x640 영상을 1080x1200 칸에: 영상이 더 길어서 위아래를 자른다
        Vector2 crop = DemoSplitView.FillCrop(480f, 640f, 1080f, 1200f);
        Assert.That(crop.x, Is.EqualTo(1f));
        Assert.That(crop.y, Is.EqualTo((480f / 640f) / (1080f / 1200f)).Within(1e-4f));
        // 영상보다 더 길쭉한 칸이면 좌우를 자른다
        Vector2 narrow = DemoSplitView.FillCrop(480f, 640f, 600f, 1200f);
        Assert.That(narrow.y, Is.EqualTo(1f));
        Assert.That(narrow.x, Is.EqualTo(0.5f / 0.75f).Within(1e-4f));

        // 3D는 아래 절반 칸에 전체 화면 텍스처의 절반 높이만 보여 줘서 비율이 그대로다
        Rect uv = DemoSplitView.ThreeDUv(0.5f);
        Assert.That(uv.height, Is.EqualTo(0.5f).Within(1e-4f));
        Assert.That(uv.yMin, Is.GreaterThanOrEqualTo(0f));
        Assert.That(uv.yMax, Is.LessThanOrEqualTo(1f));
    }
}
