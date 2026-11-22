using System.Collections.Generic;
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

    // #132: 1초마다 남기는 사람 줄은 사용자에게 가장 가까운 사람 트랙 하나다. 다른 라벨과 먼 사람은 고르지 않는다.
    [Test]
    public void NearestPersonIgnoresOtherLabelsAndFarPeople()
    {
        var tracks = new List<WorldTrack>
        {
            new WorldTrack { id = 1, label = "car", position = new Vector3(0f, 0f, 1f) },
            new WorldTrack { id = 2, label = "person", position = new Vector3(0f, 0f, 4f) },
            new WorldTrack { id = 3, label = "person", position = new Vector3(1f, 0f, 2f) },
            new WorldTrack { id = 4, label = "person", position = new Vector3(0f, 0f, 9f) },
        };

        Assert.AreEqual(3, HazardWarningManager.FindNearestPerson(tracks, Vector3.zero, 8f).id);
        tracks.RemoveAt(2);
        Assert.AreEqual(2, HazardWarningManager.FindNearestPerson(tracks, Vector3.zero, 8f).id);
        Assert.IsNull(HazardWarningManager.FindNearestPerson(tracks, Vector3.zero, 3f), "8m보다 먼 사람만 있으면 남기지 않는다");
    }

    [Test]
    public void NearestPersonLineHasDistanceStillnessAndLevel()
    {
        var track = new WorldTrack
        {
            id = 110, label = "person", state = WorldTrackState.Confirmed, lastUpdateTime = 9.7f,
            position = new Vector3(0.5f, 0f, 4.3f), lastMeasuredPosition = new Vector3(0.2f, 0f, 4.5f),
            velocity = new Vector3(0f, 0f, 0.2f), stillFrameCount = 3,
        };

        string line = HazardWarningManager.FormatNearestPerson(track, Vector3.zero, Vector3.forward, HazardLevel.Caution, 10f);

        Assert.AreEqual("[B 사람] person#110 거리 4.3m(측정 4.5m) 앞 4.3 옆 0.5m 측정 위치 (0.2, 4.5) 상태 Confirmed 멈춤 3회(정지) 속도 0.2m/s 마지막 관측 0.3초 전 경고 Caution", line);
    }

    // #123: [B 진단]의 "가까움"은 예전처럼 개수로 시작하고, 버린 게 있으면 사람 수와 가장 가까운 거리를 붙인다.
    [Test]
    public void TooNearTextKeepsCountFirst()
    {
        var none = new DetectionFrameProcessor.StageCounts();
        var some = new DetectionFrameProcessor.StageCounts { TooNear = 3, TooNearPerson = 2, TooNearMinRange = 1.23f, TooNearMinHorizontal = 0.61f };

        Assert.AreEqual("가까움 0", HazardWarningManager.FormatTooNear(none));
        Assert.AreEqual("가까움 3(사람 2, 가장 가까운 광선 1.2m·수평 0.6m)", HazardWarningManager.FormatTooNear(some));
    }

    // 11/20: 위험 시작 줄 끝에 그때 복도 방향을 남긴다. 걷기에서 걷는 방향 복도가 맞게 동작했는지 본다.
    [TestCase(true, true, 12f, "복도 걷는 방향(폰 +12°)")]
    [TestCase(true, false, -40f, "복도 폰 방향(걷는 방향과 -40°)")]
    [TestCase(true, false, null, "복도 폰 방향(서 있음)")]
    [TestCase(false, false, null, "복도 폰 방향(스위치)")]
    public void HallwayTextSaysWhichDirection(bool useWalking, bool followsWalking, float? phoneAngle, string expected)
    {
        Assert.AreEqual(expected, HazardWarningManager.FormatHallway(useWalking, followsWalking, phoneAngle));
    }

    // 11/20 규민: 대상의 복도 기준 각도도 남긴다. 폰이 걷는 방향보다 12° 오른쪽이면 폰 기준 -12°인 대상이 복도 기준으로는 정면(0°)이다.
    [Test]
    public void HallwayTextHasTargetBearingFromHallway()
    {
        Vector3 phone = Quaternion.Euler(0f, 12f, 0f) * Vector3.forward;
        Vector3 target = Quaternion.Euler(0f, -12f, 0f) * phone * 6f;

        float? bearing = HazardWarningManager.HallwayBearing(Vector3.forward, Vector3.zero, target);

        Assert.That(bearing.Value, Is.EqualTo(0f).Within(0.01f));
        Assert.AreEqual("복도 걷는 방향(폰 +12°) 대상 복도 기준 -3°", HazardWarningManager.FormatHallway(true, true, 12f, -3f));
        Assert.IsNull(HazardWarningManager.HallwayBearing(Vector3.zero, Vector3.zero, target), "복도 방향을 모르면 없음");
    }

    // 11/22 깔때기 복도: 옆에서 움직이며 다가오는 대상의 주의만 옆 안내로 남긴다. 서 있는 옆 대상(비프)과 길 위 주의는 아니다.
    [Test]
    public void SideGuidanceIsMovingApproachingSideCaution()
    {
        HazardEvent side = Side(PathSide.Right, false, 3.1f);

        Assert.IsTrue(HazardWarningManager.IsSideGuidanceStart(side));
        Assert.AreEqual("[B 옆 안내] car#251 오른쪽 옆 거리 7.3m 방향 6° 다가옴 3.1m/s 근거 Observed", HazardWarningManager.FormatSideGuidance(side));
        Assert.IsFalse(HazardWarningManager.IsSideGuidanceStart(Side(PathSide.Right, true, 0f)), "서 있는 옆 차는 비프만");
        Assert.IsFalse(HazardWarningManager.IsSideGuidanceStart(Side(PathSide.Left, false, -1f)), "멀어지는 옆 대상");
        Assert.IsFalse(HazardWarningManager.IsSideGuidanceStart(Side(PathSide.OnPath, false, 3f)), "길 위 주의");
    }

    private static HazardEvent Side(PathSide pathSide, bool isStatic, float closing)
    {
        return new HazardEvent(251, HazardChange.Raised, HazardLevel.Caution, HazardLevel.None, HazardEvidence.Observed, HazardClearReason.None,
            DetectionLabels.Car, isStatic, 7.3f, 6f, closing, null, 1.0, 1.0, pathSide);
    }
}
