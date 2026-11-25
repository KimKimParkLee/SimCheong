using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A-32: 전국 통합 실시간 신호 API(tl_drct_info) 응답 모양을 읽는다.
/// 가상 신호 서버(tools/signal/virtual_signal_server.py)도 같은 모양으로 준다.
///
/// - 값은 모두 문자열이고 빈 문자열("")이면 그 방향에 신호가 없다.
/// - 남은 시간: 명세에는 "센티초"라고 쓰여 있지만, 11/21 울산 실제 응답을 6초 간격으로 두 번 받아 보니
///   1초에 1000씩 줄었다(8000 → 2000). 그래서 1/1000초로 읽는다.
/// - 255초 이상(255000, 명세 예시의 36001 등)은 "모름"으로 본다. 11/21 울산 교차로 10이 잠깐 모든 방향 255000이었다
///   (1바이트 최댓값 255를 "모름"으로 쓰는 것으로 보인다).
/// - 상태 이름은 SAE J2735: "...Movement-Allowed"는 초록, "stop-..."는 빨강, "...clearance"는 깜빡임.
/// </summary>
public static class SignalFeed
{
    public static readonly string[] Directions = { "nt", "et", "st", "wt", "ne", "se", "sw", "nw" };
    public const float UnknownFromSeconds = 255f;

    [Serializable]
    private class Response { public Body body; }

    [Serializable]
    private class Body { public Items items; }

    [Serializable]
    private class Items { public Item[] item; }

    [Serializable]
    private class Item
    {
        public string stdgCd, lclgvNm, crsrdId, totDt;
        public string ntPdsgRmndCs, etPdsgRmndCs, stPdsgRmndCs, wtPdsgRmndCs, nePdsgRmndCs, sePdsgRmndCs, swPdsgRmndCs, nwPdsgRmndCs;
        public string ntPdsgSttsNm, etPdsgSttsNm, stPdsgSttsNm, wtPdsgSttsNm, nePdsgSttsNm, sePdsgSttsNm, swPdsgSttsNm, nwPdsgSttsNm;
    }

    /// <summary>교차로 하나의 보행 신호. 키는 방향(nt, et …). 신호가 없는 방향은 들어 있지 않다.</summary>
    public class Intersection
    {
        public string Id;
        public string Region;
        /// <summary>신호를 모은 시각(totDt, 한국 시간 "yyyyMMddHHmmss"). 없으면 빈 문자열.</summary>
        public string CollectedAt;
        public readonly Dictionary<string, VirtualSignal.PedSignal> Pedestrian = new Dictionary<string, VirtualSignal.PedSignal>();
    }

    public static List<Intersection> Parse(string json)
    {
        var list = new List<Intersection>();
        if (string.IsNullOrEmpty(json)) return list;
        Response r;
        try { r = JsonUtility.FromJson<Response>(json); }
        catch (ArgumentException) { return list; }
        if (r == null || r.body == null || r.body.items == null || r.body.items.item == null) return list;
        foreach (Item it in r.body.items.item)
        {
            if (it == null) continue;
            var x = new Intersection { Id = it.crsrdId, Region = it.lclgvNm, CollectedAt = it.totDt };
            Add(x, "nt", it.ntPdsgSttsNm, it.ntPdsgRmndCs);
            Add(x, "et", it.etPdsgSttsNm, it.etPdsgRmndCs);
            Add(x, "st", it.stPdsgSttsNm, it.stPdsgRmndCs);
            Add(x, "wt", it.wtPdsgSttsNm, it.wtPdsgRmndCs);
            Add(x, "ne", it.nePdsgSttsNm, it.nePdsgRmndCs);
            Add(x, "se", it.sePdsgSttsNm, it.sePdsgRmndCs);
            Add(x, "sw", it.swPdsgSttsNm, it.swPdsgRmndCs);
            Add(x, "nw", it.nwPdsgSttsNm, it.nwPdsgRmndCs);
            list.Add(x);
        }
        return list;
    }

    private static void Add(Intersection x, string drct, string state, string remaining)
    {
        if (string.IsNullOrEmpty(state)) return;
        x.Pedestrian[drct] = new VirtualSignal.PedSignal { State = StateOf(state), RemainingSeconds = SecondsOf(remaining) };
    }

    public static VirtualSignal.PedState StateOf(string name)
    {
        if (string.IsNullOrEmpty(name)) return VirtualSignal.PedState.Unknown;
        if (name.IndexOf("clearance", StringComparison.OrdinalIgnoreCase) >= 0) return VirtualSignal.PedState.Flashing;
        if (name.IndexOf("Movement-Allowed", StringComparison.OrdinalIgnoreCase) >= 0) return VirtualSignal.PedState.Green;
        if (name.StartsWith("stop", StringComparison.OrdinalIgnoreCase)) return VirtualSignal.PedState.Red;
        return VirtualSignal.PedState.Unknown;
    }

    /// <summary>남은 시간 문자열(1/1000초)을 초로. 비었거나 255초 이상이면 -1(모름).</summary>
    public static float SecondsOf(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return -1f;
        if (!float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v)) return -1f;
        float seconds = v / 1000f;
        return seconds < 0f || seconds >= UnknownFromSeconds ? -1f : seconds;
    }
}
