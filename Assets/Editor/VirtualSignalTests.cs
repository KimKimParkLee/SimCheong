using System;
using NUnit.Framework;
using UnityEngine;

// A-32: 가상 신호(측정한 주기로 계산)와 전국 신호 API 응답 읽기
public class VirtualSignalTests
{
    // 14:00:00(한국 시간)에 초록불이 켜지고, 초록 10초 + 깜빡임 20초, 주기 120초
    private static VirtualSignal.Crossing Sample(bool measured = true) => new VirtualSignal.Crossing
    {
        crsrdId = "T1", name = "시험1", lat = 35.8469, lon = 127.1293, drct = "st", measured = measured,
        cycleSec = 120f, greenSec = 10f, flashSec = 20f, greenStartKst = "2026-11-22 14:00:00"
    };

    private static DateTime Kst(int h, int m, int s) => new DateTime(2026, 11, 22, h, m, s, DateTimeKind.Utc).AddHours(-9);

    [Test]
    public void StateAt_FollowsCycle()
    {
        var c = Sample();
        AssertState(VirtualSignal.StateAt(c, Kst(14, 0, 5)), VirtualSignal.PedState.Green, 25f, "초록 5초째: 빨간불까지 25초(깜빡임 포함)");
        AssertState(VirtualSignal.StateAt(c, Kst(14, 0, 15)), VirtualSignal.PedState.Flashing, 15f, "깜빡임");
        AssertState(VirtualSignal.StateAt(c, Kst(14, 1, 0)), VirtualSignal.PedState.Red, 60f, "빨간불: 다음 초록불까지");
        AssertState(VirtualSignal.StateAt(c, Kst(13, 59, 50)), VirtualSignal.PedState.Red, 10f, "기준 시각 전도 주기대로");
        AssertState(VirtualSignal.StateAt(c, Kst(16, 0, 3)), VirtualSignal.PedState.Green, 27f, "2시간 뒤(60주기)도 같은 자리");
    }

    [Test]
    public void StateAt_WrongValues_AreUnknown()
    {
        var c = Sample();
        c.greenSec = 100f; // 초록+깜빡임이 주기보다 길다
        Assert.That(VirtualSignal.StateAt(c, Kst(14, 0, 5)).State, Is.EqualTo(VirtualSignal.PedState.Unknown));
        c = Sample();
        c.greenStartKst = "11/22 14:00";
        Assert.That(VirtualSignal.StateAt(c, Kst(14, 0, 5)).State, Is.EqualTo(VirtualSignal.PedState.Unknown));
        Assert.That(VirtualSignal.StateAt(null, Kst(14, 0, 5)).State, Is.EqualTo(VirtualSignal.PedState.Unknown));
    }

    [Test]
    public void Phrase_NeverSaysGoNearTheEnd()
    {
        var red = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Red, RemainingSeconds = 23.4f };
        Assert.That(VirtualSignal.Phrase(red), Is.EqualTo("빨간불, 23초 뒤 초록불"));
        var green = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Green, RemainingSeconds = 18f };
        Assert.That(VirtualSignal.Phrase(green), Is.EqualTo("초록불, 18초 남음"));
        var greenEnding = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Green, RemainingSeconds = 5f };
        Assert.That(VirtualSignal.Phrase(greenEnding), Does.Contain("다음 신호"), "곧 바뀌는 초록불에 건너라고 하지 않는다");
        var flash = new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Flashing, RemainingSeconds = 15f };
        Assert.That(VirtualSignal.Phrase(flash), Does.Contain("다음 신호"));
        Assert.That(VirtualSignal.Phrase(new VirtualSignal.PedSignal { State = VirtualSignal.PedState.Unknown }), Is.Null);
    }

    [Test]
    public void FindNearest_OnlyMeasured_AheadOrVeryClose()
    {
        var plan = new VirtualSignal.Plan { crossings = new[] { Sample(), Sample(false) } };
        plan.crossings[1].crsrdId = "T2";
        // 남쪽 20m에서 북쪽을 보면 앞에 있다
        double lat = 35.8469 - 20.0 / 111320.0, lon = 127.1293;
        Assert.That(VirtualSignal.FindNearest(plan, lat, lon, 0f, 30f, 12f, 60f)?.crsrdId, Is.EqualTo("T1"));
        Assert.That(VirtualSignal.FindNearest(plan, lat, lon, 180f, 30f, 12f, 60f), Is.Null, "등지고 20m면 아니다");
        double closeLat = 35.8469 - 8.0 / 111320.0;
        Assert.That(VirtualSignal.FindNearest(plan, closeLat, lon, 180f, 30f, 12f, 60f)?.crsrdId, Is.EqualTo("T1"), "12m 안이면 방향은 안 본다(GPS 오차)");
        Assert.That(VirtualSignal.FindNearest(plan, 35.8469 - 50.0 / 111320.0, lon, 0f, 30f, 12f, 60f), Is.Null, "30m 밖");
        plan.crossings[0].measured = false;
        Assert.That(VirtualSignal.FindNearest(plan, lat, lon, 0f, 30f, 12f, 60f), Is.Null, "측정 안 한 횡단보도는 쓰지 않는다");
    }

    [Test]
    public void ShippedPlan_ParsesAndHasNoUnmeasuredColour()
    {
        var asset = Resources.Load<TextAsset>(CrosswalkSignalGuide.ResourcePath);
        Assert.That(asset, Is.Not.Null, "Resources/Maps/signals_jeonju.json");
        VirtualSignal.Plan plan = VirtualSignal.Parse(asset.text);
        Assert.That(plan.crossings.Length, Is.GreaterThan(0));
        foreach (var c in plan.crossings)
        {
            Assert.That(c.crsrdId, Is.Not.Empty);
            Assert.That(Array.IndexOf(SignalFeed.Directions, c.drct), Is.GreaterThanOrEqualTo(0), c.crsrdId + " 방향");
            if (c.measured) Assert.That(VirtualSignal.IsValid(c), Is.True, c.crsrdId + " 측정값이 말이 된다");
        }
    }

    // 가상 신호 서버(tools/signal/virtual_signal_server.py --print-at 2026-11-22T14:00:15)가 준 응답에서 필요한 칸만 남김
    private const string ServerJson = "{\"header\":{\"resultCode\":\"K0\",\"resultMsg\":\"NORMAL_SERVICE\",\"service\":\"virtual-tl_drct_info\"},"
        + "\"body\":{\"totalCount\":1,\"pageNo\":1,\"numOfRows\":10,\"items\":{\"item\":[{\"stdgCd\":\"5211000000\",\"lclgvNm\":\"전북특별자치도 전주시\","
        + "\"crsrdId\":\"T1\",\"regId\":\"virtual\",\"ntPdsgRmndCs\":\"\",\"ntPdsgSttsNm\":\"\",\"stPdsgRmndCs\":\"15000\",\"stPdsgSttsNm\":\"protected-clearance\","
        + "\"stStsgRmndCs\":\"\",\"totDt\":\"20261122140015\"}]}}}";

    // 11/21 울산 실제 응답 첫 줄(줄임). 보행 신호 칸이 비어 있다
    private const string UlsanJson = "{\"header\":{\"resultCode\":\"K0\",\"resultMsg\":\"NORMAL_SERVICE\"},\"body\":{\"totalCount\":399,\"pageNo\":1,\"numOfRows\":2,"
        + "\"items\":{\"item\":[{\"stdgCd\":\"3100000000\",\"lclgvNm\":\"울산광역시\",\"crsrdId\":\"1\",\"ntPdsgRmndCs\":\"\",\"ntStsgRmndCs\":\"37000\","
        + "\"ntPdsgSttsNm\":\"\",\"ntStsgSttsNm\":\"stop-And-Remain\",\"etPdsgRmndCs\":\"\",\"etPdsgSttsNm\":\"\",\"totDt\":\"20261121210554\"}]}}}";

    [Test]
    public void Feed_ReadsServerResponse_SameAsPlan()
    {
        var list = SignalFeed.Parse(ServerJson);
        Assert.That(list.Count, Is.EqualTo(1));
        Assert.That(list[0].Id, Is.EqualTo("T1"));
        Assert.That(list[0].Pedestrian.ContainsKey("nt"), Is.False, "빈 방향은 없다");
        var s = list[0].Pedestrian["st"];
        var expected = VirtualSignal.StateAt(Sample(), Kst(14, 0, 15));
        Assert.That(s.State, Is.EqualTo(expected.State));
        Assert.That(s.RemainingSeconds, Is.EqualTo(expected.RemainingSeconds).Within(0.01f));
    }

    [Test]
    public void Feed_ReadsRealNationalResponse()
    {
        var list = SignalFeed.Parse(UlsanJson);
        Assert.That(list.Count, Is.EqualTo(1));
        Assert.That(list[0].Region, Is.EqualTo("울산광역시"));
        Assert.That(list[0].Pedestrian.Count, Is.EqualTo(0), "울산 이 교차로는 보행 신호 칸이 비었다");
        Assert.That(SignalFeed.Parse("not json").Count, Is.EqualTo(0));
        Assert.That(SignalFeed.Parse(null).Count, Is.EqualTo(0));
    }

    [Test]
    public void Feed_StateNamesAndUnits()
    {
        Assert.That(SignalFeed.StateOf("protected-Movement-Allowed"), Is.EqualTo(VirtualSignal.PedState.Green));
        Assert.That(SignalFeed.StateOf("permissive-Movement-Allowed"), Is.EqualTo(VirtualSignal.PedState.Green));
        Assert.That(SignalFeed.StateOf("stop-And-Remain"), Is.EqualTo(VirtualSignal.PedState.Red));
        Assert.That(SignalFeed.StateOf("protected-clearance"), Is.EqualTo(VirtualSignal.PedState.Flashing));
        Assert.That(SignalFeed.StateOf("dark"), Is.EqualTo(VirtualSignal.PedState.Unknown));
        Assert.That(SignalFeed.SecondsOf("37000"), Is.EqualTo(37f).Within(1e-4f), "1/1000초");
        Assert.That(SignalFeed.SecondsOf("255000"), Is.EqualTo(-1f), "255초는 모름");
        Assert.That(SignalFeed.SecondsOf("230000"), Is.EqualTo(230f).Within(1e-3f), "긴 빨간불은 그대로");
        Assert.That(SignalFeed.SecondsOf(""), Is.EqualTo(-1f));
    }

    private static void AssertState(VirtualSignal.PedSignal s, VirtualSignal.PedState state, float remaining, string message)
    {
        Assert.That(s.State, Is.EqualTo(state), message);
        Assert.That(s.RemainingSeconds, Is.EqualTo(remaining).Within(0.01f), message);
    }
}
