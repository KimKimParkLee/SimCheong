using NUnit.Framework;
using UnityEngine;

// #145: 위험이 시작되는 순간의 근거 한 줄. 판정은 바꾸지 않고 로그만 남긴다.
public class HazardWarningManagerTests
{
    private static HazardEvent Event(HazardChange change, HazardLevel level, HazardLevel previous)
    {
        return new HazardEvent(57, change, level, previous, HazardEvidence.Observed, HazardClearReason.None, "car", false,
            2.1f, -12f, 0.8f, Vector3.zero, 10.0, 10.0);
    }

    [TestCase(HazardChange.Raised, HazardLevel.Imminent, HazardLevel.None, true)]
    [TestCase(HazardChange.Updated, HazardLevel.Imminent, HazardLevel.Caution, true)]
    [TestCase(HazardChange.Updated, HazardLevel.Imminent, HazardLevel.Imminent, false)] // 위험이 이어지며 값만 바뀜
    [TestCase(HazardChange.Raised, HazardLevel.Caution, HazardLevel.None, false)]
    [TestCase(HazardChange.Cleared, HazardLevel.None, HazardLevel.Imminent, false)]
    public void ImminentStartIsOnlyTheMomentItBegins(HazardChange change, HazardLevel level, HazardLevel previous, bool expected)
    {
        Assert.AreEqual(expected, HazardWarningManager.IsImminentStart(Event(change, level, previous)));
    }

    [Test]
    public void LineHasEventValuesAndTrackEvidence()
    {
        var track = new WorldTrack
        {
            id = 57,
            label = "car",
            state = WorldTrackState.Confirmed,
            position = new Vector3(0f, 0f, 2f),
            lastMeasuredPosition = new Vector3(0f, 0f, 2.4f),
            velocity = new Vector3(0f, 0.5f, -1.8f), // 높이 변화는 속도에서 뺀다
            hitCount = 4,
            stillFrameCount = 0,
            lastUpdateTime = 9.7f,
        };
        track.positionHistory.Add(new Vector3(0f, 0f, 4.3f));
        track.positionHistory.Add(new Vector3(0f, 0f, 2f));

        string line = HazardWarningManager.FormatImminentStart(Event(HazardChange.Raised, HazardLevel.Imminent, HazardLevel.None), track, 10f);

        StringAssert.StartsWith("[B 위험 시작] car#57 근거 Observed 거리 2.1m 방향 -12° 다가옴 0.8m/s", line);
        StringAssert.Contains("트랙 Confirmed 속도 1.8m/s 멈춤 0회(정지 아님) 관측 4번 이력 2개 이동 2.3m", line);
        StringAssert.Contains("위치-측정 0.4m 마지막 관측 0.3초 전", line);
    }

    // #145: 차는 판정에 쓰인 관측 사이 속도·의심 상태·관측 위치를 같이 남긴다.
    [Test]
    public void VehicleLineHasMotionEvidence()
    {
        var track = new WorldTrack { id = 57, label = "car", state = WorldTrackState.Confirmed, lastUpdateTime = 9.7f };
        track.lastRawVelocity = new Vector3(0f, 0f, -5f);
        track.previousRawVelocity = new Vector3(0f, 0f, -4f);
        track.motionContradicted = true;
        track.measuredHistory.Add(new Vector3(1.8f, 0f, 12.5f));
        track.measuredHistoryTimes.Add(9.4f);
        track.measuredHistory.Add(new Vector3(1.8f, 0f, 10f));
        track.measuredHistoryTimes.Add(9.7f);

        string line = HazardWarningManager.FormatImminentStart(Event(HazardChange.Raised, HazardLevel.Imminent, HazardLevel.None), track, 10f);

        StringAssert.Contains("| 차 속도 직전 5.0·그전 4.0m/s 방향차 0° 의심 의심 주차자리 없음 시작 혼자 관측 (1.8,12.5,0.6초전) (1.8,10.0,0.3초전)", line);
    }

    // #145: 관측마다 탐지 상자와 바닥 광선 거리도 남긴다. 상자를 모르는 관측은 위치만 남긴다.
    [Test]
    public void VehicleLineHasBoxAndRangePerObservation()
    {
        var track = new WorldTrack { id = 440, label = "car", state = WorldTrackState.Confirmed, lastUpdateTime = 9.7f };
        track.measuredHistory.Add(new Vector3(-109.8f, 0f, -8.7f));
        track.measuredHistoryTimes.Add(9.0f);
        track.measuredHistoryBoxes.Add(new Rect(0.31f, 0.40f, 0.43f, 0.22f));
        track.measuredHistoryRanges.Add(12.5f);
        track.measuredHistory.Add(new Vector3(-102.6f, 0f, -11.2f));
        track.measuredHistoryTimes.Add(9.7f);
        track.measuredHistoryBoxes.Add(default);
        track.measuredHistoryRanges.Add(0f);

        string line = HazardWarningManager.FormatImminentStart(Event(HazardChange.Raised, HazardLevel.Imminent, HazardLevel.None), track, 9.7f);

        StringAssert.Contains("관측 (-109.8,-8.7,0.7초전 상자 x0.31~0.74 y0.40~0.62 거리 12.5m) (-102.6,-11.2,0.0초전)", line);
    }

    [Test]
    public void LineWithoutTrackStillHasEventValues()
    {
        string line = HazardWarningManager.FormatImminentStart(Event(HazardChange.Raised, HazardLevel.Imminent, HazardLevel.None), null, 10f);

        StringAssert.Contains("car#57", line);
        StringAssert.EndsWith("| 트랙 없음", line);
    }
}
