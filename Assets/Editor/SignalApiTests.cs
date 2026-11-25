using System;
using NUnit.Framework;
using UnityEngine;

// A-36: 실시간 신호 API. 의심스러운 값으로 초록불을 말하지 않는지가 핵심이다.
public class SignalApiTests
{
    private const string Date = "Wed, 25 Nov 2026 13:53:08 GMT"; // 한국 시간 22:53:08

    private static SignalFeed.Intersection At(string state, string remaining, string totDt = "20261125225308", string drct = "nt", string region = "5211000000")
    {
        string json = "{\"body\":{\"items\":{\"item\":[{\"stdgCd\":\"" + region + "\",\"crsrdId\":\"10\",\"lclgvNm\":\"시험시\",\"totDt\":\"" + totDt + "\",\"" + drct + "PdsgSttsNm\":\"" + state + "\",\"" + drct + "PdsgRmndCs\":\"" + remaining + "\"}]}}}";
        return SignalFeed.Parse(json)[0];
    }

    [Test]
    public void Config_OffWithoutFileOrKey()
    {
        Assert.That(SignalApiConfig.Parse(null), Is.Null, "파일이 없으면 꺼짐");
        Assert.That(SignalApiConfig.Parse("not json"), Is.Null);
        Assert.That(SignalApiConfig.Parse("{}"), Is.Null, "전국 API는 키가 있어야 한다");
        Assert.That(SignalApiConfig.Parse("{\"baseUrl\":\"ftp://x\",\"serviceKey\":\"k\"}"), Is.Null);
        var c = SignalApiConfig.Parse("{\"serviceKey\":\" k \"}");
        Assert.That(c.baseUrl, Is.EqualTo(SignalApiConfig.NationalBaseUrl));
        Assert.That(c.serviceKey, Is.EqualTo("k"));
        Assert.That(c.pollSeconds, Is.EqualTo(2f));
        var local = SignalApiConfig.Parse("{\"baseUrl\":\"http://192.168.0.2:8080/B551982/rti/\",\"pollSeconds\":0.1}");
        Assert.That(local.baseUrl, Does.Not.EndWith("/"));
        Assert.That(local.pollSeconds, Is.EqualTo(1f), "1초보다 자주 부르지 않는다");
        Assert.That(SignalApiConfig.Parse("{\"serviceKey\":\"k\",\"pollSeconds\":60}").pollSeconds, Is.LessThan(SignalApi.MaxHoldSeconds), "값을 버리는 시간보다 자주 부른다");
    }

    [Test]
    public void Url_PagesAndEscapesKey()
    {
        var c = SignalApiConfig.Parse("{\"serviceKey\":\"a+b/c==\"}");
        string url = SignalApi.BuildUrl(c, "3100000000", 38, 1);
        Assert.That(url, Does.StartWith("https://apis.data.go.kr/B551982/rti/tl_drct_info?pageNo=38&numOfRows=1&type=json"));
        Assert.That(url, Does.Contain("stdgCd=3100000000"));
        Assert.That(url, Does.Contain("serviceKey=a%2Bb%2Fc%3D%3D"));
        Assert.That(SignalApi.BuildUrl(SignalApiConfig.Parse("{\"baseUrl\":\"http://x\"}"), null, 1, 100), Does.Not.Contain("serviceKey").And.Not.Contain("stdgCd"));
    }

    [Test]
    public void Extract_FreshGreen_SubtractsAge()
    {
        var s = SignalApi.Extract(At("protected-Movement-Allowed", "20000", "20261125225306"), "nt", Date);
        Assert.That(s.State, Is.EqualTo(VirtualSignal.PedState.Green));
        Assert.That(s.RemainingSeconds, Is.EqualTo(17f).Within(0.01f), "2초 전에 모은 값이면 2초, 시각 반올림만큼 1초 더 뺀다");
        var red = SignalApi.Extract(At("stop-And-Remain", "20000", "20261125225306"), "nt", Date);
        Assert.That(red.RemainingSeconds, Is.EqualTo(18f).Within(0.01f), "빨간불은 2초만 뺀다(더 빼면 초록불이 일찍 온다고 말한다)");
    }

    [Test]
    public void Extract_DoubtfulValues_AreUnknown()
    {
        var unknown = VirtualSignal.PedState.Unknown;
        Assert.That(SignalApi.Extract(At("protected-Movement-Allowed", "20000", "20261125225302"), "nt", Date).State, Is.EqualTo(unknown), "6초 전 값");
        Assert.That(SignalApi.Extract(At("protected-Movement-Allowed", "20000", "20261125225400"), "nt", Date).State, Is.EqualTo(unknown), "앞선 시각");
        Assert.That(SignalApi.Extract(At("protected-Movement-Allowed", "20000", ""), "nt", Date).State, Is.EqualTo(unknown), "모은 시각 모름");
        Assert.That(SignalApi.Extract(At("protected-Movement-Allowed", "20000"), "nt", null).State, Is.EqualTo(unknown), "서버 시각 모름");
        Assert.That(SignalApi.Extract(At("protected-Movement-Allowed", ""), "nt", Date).State, Is.EqualTo(unknown), "초록불인데 남은 시간 모름");
        Assert.That(SignalApi.Extract(At("protected-Movement-Allowed", "255000"), "nt", Date).State, Is.EqualTo(unknown), "255초는 모름");
        Assert.That(SignalApi.Extract(At("protected-Movement-Allowed", "1000", "20261125225306"), "nt", Date).State, Is.EqualTo(unknown), "늦은 만큼 빼면 끝난 초록불");
        Assert.That(SignalApi.Extract(At("dark", "20000"), "nt", Date).State, Is.EqualTo(unknown), "모르는 상태 이름");
        Assert.That(SignalApi.Extract(At("protected-Movement-Allowed", "20000"), "et", Date).State, Is.EqualTo(unknown), "다른 방향");
        Assert.That(SignalApi.Extract(null, "nt", Date).State, Is.EqualTo(unknown));
        Assert.That(SignalApi.Extract(At("stop-And-Remain", ""), "nt", Date).State, Is.EqualTo(VirtualSignal.PedState.Red), "빨간불은 남은 시간을 몰라도 말한다");
    }

    // 11/25 23:36:02 서울 교차로 2691 실제 응답(줄임). 남은 시간인지 끝나는 시각인지 확인 전이라 남은 시간을 쓰지 않는다
    [Test]
    public void Seoul_RemainingTimeIsUnknown_UntilVerified()
    {
        const string seoul = "1100000000";
        Assert.That(SignalFeed.SecondsOf("283", seoul), Is.EqualTo(-1f), "확인 전에는 모름");
        Assert.That(SignalFeed.SecondsOf("36001", seoul), Is.EqualTo(-1f), "J2735 TimeMark 모름");
        Assert.That(SignalFeed.SecondsOf("37000", "3100000000"), Is.EqualTo(37f).Within(1e-4f), "울산은 1/1000초");
        Assert.That(SignalFeed.SecondsOf("37000", "2800000000"), Is.EqualTo(-1f), "단위를 모르는 지자체는 남은 시간을 쓰지 않는다");
        Assert.That(SignalFeed.SecondsOf("37000", null), Is.EqualTo(-1f));

        var green = At("permissive-Movement-Allowed", "36001", drct: "wt", region: seoul);
        Assert.That(SignalApi.Extract(green, "wt", Date).State, Is.EqualTo(VirtualSignal.PedState.Unknown), "남은 시간을 모르는 초록불을 36초라고 읽지 않는다");
        var red = At("stop-And-Remain", "283", drct: "et", region: seoul);
        Assert.That(SignalApi.Extract(red, "et", Date).State, Is.EqualTo(VirtualSignal.PedState.Red), "빨간불은 색만 말한다");
        Assert.That(SignalApi.Extract(red, "et", Date).RemainingSeconds, Is.LessThan(0f));
        var seoulGreen = At("permissive-Movement-Allowed", "283", drct: "wt", region: seoul);
        Assert.That(SignalApi.Extract(seoulGreen, "wt", Date).State, Is.EqualTo(VirtualSignal.PedState.Unknown), "서울 초록불은 확인 전에는 말하지 않는다");
        var other = At("protected-Movement-Allowed", "20000", region: "2800000000");
        Assert.That(SignalApi.Extract(other, "nt", Date).State, Is.EqualTo(VirtualSignal.PedState.Unknown), "단위를 모르는 지자체의 초록불은 말하지 않는다");
    }

    [Test]
    public void SignalAt_CountsDown_AndNeverGuessesNextColour()
    {
        var r = new SignalApi.Reading { ReceivedAt = 100f, Signal = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Red, RemainingSeconds = 3f } };
        Assert.That(SignalApi.SignalAt(r, 101f).RemainingSeconds, Is.EqualTo(2f).Within(0.01f));
        Assert.That(SignalApi.SignalAt(r, 103.1f).State, Is.EqualTo(VirtualSignal.PedState.Unknown), "0초가 되면 초록불이라고 짐작하지 않는다");
        r.Signal = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Green, RemainingSeconds = 20f };
        Assert.That(SignalApi.SignalAt(r, 104f).State, Is.EqualTo(VirtualSignal.PedState.Green));
        Assert.That(SignalApi.SignalAt(r, 105.1f).State, Is.EqualTo(VirtualSignal.PedState.Unknown), "5초 넘게 새 값이 없으면 버린다");
        Assert.That(SignalApi.SignalAt(r, 99f).State, Is.EqualTo(VirtualSignal.PedState.Unknown));
        Assert.That(SignalApi.SignalAt(default, 1f).State, Is.EqualTo(VirtualSignal.PedState.Unknown), "받은 적 없음");
    }

    [Test]
    public void Usable_ApiNeedsVerifiedDirection()
    {
        var c = new VirtualSignal.Crossing { crsrdId = "10", drct = "nt", source = "api" };
        Assert.That(VirtualSignal.IsUsable(c), Is.False, "방향을 확인하지 않은 API 횡단보도는 쓰지 않는다");
        c.measured = true;
        Assert.That(VirtualSignal.IsUsable(c), Is.False, "measured로는 API를 켤 수 없다");
        c.verified = true;
        Assert.That(VirtualSignal.IsUsable(c), Is.True);
        c.drct = "north";
        Assert.That(VirtualSignal.IsUsable(c), Is.False);
        Assert.That(VirtualSignal.IsUsable(null), Is.False);

        // 주기로 계산하는 횡단보도는 예전 그대로: verified가 아니라 measured와 주기 값이 있어야 한다
        var own = new VirtualSignal.Crossing { crsrdId = "T", drct = "nt", verified = true, cycleSec = 120f, greenSec = 10f, flashSec = 20f, greenStartKst = "2026-11-22 14:00:00" };
        Assert.That(VirtualSignal.IsUsable(own), Is.False);
        own.measured = true;
        Assert.That(VirtualSignal.IsUsable(own), Is.True);
    }

    [Test]
    public void GreenAlert_SurvivesShortUnknownAfterRed()
    {
        var red = VirtualSignal.PedState.Red;
        var unknown = VirtualSignal.PedState.Unknown;
        Assert.That(VirtualSignal.NextPrevious("A", red, "A", unknown, 2f, 5f), Is.EqualTo(red), "응답을 기다리는 동안 빨간불을 기억한다");
        Assert.That(VirtualSignal.NextPrevious("A", red, "A", unknown, 6f, 5f), Is.EqualTo(unknown), "오래 모르면 잊는다");
        Assert.That(VirtualSignal.NextPrevious("A", red, "B", unknown, 1f, 5f), Is.EqualTo(unknown), "다른 횡단보도면 잊는다");
        Assert.That(VirtualSignal.NextPrevious("A", red, null, unknown, 1f, 5f), Is.EqualTo(unknown), "횡단보도를 벗어나면 잊는다");
        Assert.That(VirtualSignal.NextPrevious("A", red, "A", VirtualSignal.PedState.Green, 0f, 5f), Is.EqualTo(VirtualSignal.PedState.Green));
    }

    [Test]
    public void Backoff_GrowsToThirtySeconds()
    {
        Assert.That(SignalApi.BackoffSeconds(0), Is.EqualTo(0f));
        Assert.That(SignalApi.BackoffSeconds(1), Is.EqualTo(2f));
        Assert.That(SignalApi.BackoffSeconds(3), Is.EqualTo(8f));
        Assert.That(SignalApi.BackoffSeconds(50), Is.EqualTo(30f));
    }

    [Test]
    public void ShippedPlan_ApiCrossings_HaveRegionAndDirection()
    {
        var plan = VirtualSignal.Parse(Resources.Load<TextAsset>(CrosswalkSignalGuide.ResourcePath).text);
        foreach (var c in plan.crossings)
        {
            if (!VirtualSignal.IsApi(c)) continue;
            Assert.That(string.IsNullOrEmpty(c.stdgCd) && string.IsNullOrEmpty(plan.stdgCd), Is.False, c.crsrdId + " 지자체 코드");
            Assert.That(Array.IndexOf(SignalFeed.Directions, c.drct), Is.GreaterThanOrEqualTo(0), c.crsrdId + " 방향");
        }
    }
}
