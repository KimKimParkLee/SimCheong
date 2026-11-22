using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

// 11/23 계단(11/22 카페 가는 길 걷기): 처리기 → 트래커 → 위험 판정 흐름을 걸으면서 잰다.
//   - 내려가는 계단(지하도 입구 16:39:25~): 바닥 광선이 모두 실패해 경고가 없었다. 로그의 상자·신뢰도·시각 그대로 넣는다.
//   - 같은 계단을 반복해서 말하는 것(11/22 올라가는 계단 12번)은 C가 한 번 말하면 5초 조용히 해서 B는 건드리지 않는다(찬빈 11/23).
public class StairsTests
{
    private const float HallwayLength = 15f;
    private const float HallwayHalfWidth = 1.25f; // 씬 값
    private const float StaticImminentDistance = 5f;
    private const float HoldSeconds = 1f;
    private const float WalkSpeed = 1.28f; // 11/22 16:39:24~29 위치 기록
    private const float FrameTime = 1f / 30f;

    private float now;
    private WorldTracker tracker;
    private DetectionFrameProcessor processor;
    private HazardEventPublisher publisher;
    private GameObject playerObject;
    private Transform player;
    private List<HazardEvent> events;

    [SetUp]
    public void SetUp()
    {
        now = 0f;
        tracker = new WorldTracker(() => now);
        tracker.SetDetectionInterval(0.3f);
        processor = new DetectionFrameProcessor(tracker, Raycast, t =>
        {
            if (t.state == WorldTrackState.Confirmed) t.visualsSpawned = true;
        });
        publisher = new HazardEventPublisher();
        publisher.ObservedMaxAgeSeconds = tracker.StillLostTimeoutSeconds;
        publisher.CustomObservedMaxAgeSeconds = tracker.CustomStillLostTimeoutSeconds;
        events = new List<HazardEvent>();
        publisher.HazardChanged += events.Add;
        playerObject = new GameObject("Stairs Player");
        player = playerObject.transform;
        player.position = new Vector3(0f, 1.4f, 0f);
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(playerObject);
    }

    // 지하도 입구에서 바닥을 못 찾았다(로그: 지면 없음 벽 40·허공 27, 가까움). 광선이 모두 실패한다.
    private static bool Raycast(in DetectionFrame frame, Vector2 boundsPoint, out Vector3 hit, out float distance)
    {
        hit = default;
        distance = 0f;
        return false;
    }

    // 11/22 16:39:25.6~37.7 custom 프레임 중 계단이 신뢰도 0.7 이상(모델 기준)으로 잡힌 것: (시각, 신뢰도, 상자 폭, 높이, 아래 끝).
    private static readonly (float time, float confidence, float width, float height, float bottom)[] DownStairsFrames =
    {
        (25.651f, 0.911f, 0.99f, 0.27f, 1.00f),
        (28.023f, 0.830f, 0.96f, 0.22f, 0.90f),
        (29.855f, 0.888f, 0.76f, 0.20f, 1.00f),
        (30.426f, 0.852f, 0.75f, 0.18f, 1.00f),
        (31.026f, 0.864f, 0.76f, 0.18f, 1.00f),
        (35.858f, 0.725f, 0.98f, 0.26f, 1.00f),
        (36.454f, 0.716f, 0.96f, 0.23f, 1.00f),
        (37.056f, 0.795f, 0.80f, 0.17f, 1.00f),
        (37.728f, 0.733f, 0.92f, 0.17f, 1.00f),
    };

    // 내려가는 계단: 첫 관측(16:39:25.6, 계단 끝 약 3m 전)에 바로 "아래쪽 계단" 위험이 시작된다.
    // 내려가는 동안 계단이 다시 보이면 새 위험이 될 수 있다(반복 음성은 C가 5초 조용히로 막는다). 횟수는 로그로만 남긴다.
    [Test]
    public void DownStairsAtUnderpassWarnsOnFirstSighting()
    {
        RunFrames(DownStairsFrames.Select(f => (f.time, f.confidence, Rect.MinMaxRect(0.5f - f.width / 2f, f.bottom - f.height, 0.5f + f.width / 2f, f.bottom))).ToArray(), 40f);

        List<HazardEvent> starts = ImminentStarts();
        Debug.Log($"[내려가는 계단] 위험 시작 {starts.Count}번, 첫 위험 {(starts.Count > 0 ? (starts[0].EmittedAtSeconds - 0.0).ToString("F1") : "-")}초(첫 관측 25.7초), " +
            $"방향 {(starts.Count > 0 ? starts[0].StairsDirection.ToString() : "-")}");
        Assert.That(starts.Count, Is.GreaterThanOrEqualTo(1));
        Assert.That(starts[0].EmittedAtSeconds, Is.LessThan(25.7));
        Assert.AreEqual(StairsDirection.Down, starts[0].StairsDirection);
    }

    private List<HazardEvent> ImminentStarts()
    {
        return events.Where(e => e.Change != HazardChange.Cleared && e.Level == HazardLevel.Imminent && e.PreviousLevel != HazardLevel.Imminent).ToList();
    }

    // 사용자는 +Z로 WalkSpeed로 걷고, 프레임마다 판정한다. 관측 시각이 되면 그 상자 하나를 처리기에 넣는다.
    private void RunFrames((float time, float confidence, Rect box)[] frames, float until, System.Action beforeObservation = null)
    {
        int next = 0;
        while (now < until)
        {
            now += FrameTime;
            player.position += Vector3.forward * (WalkSpeed * FrameTime);
            player.rotation = Quaternion.identity;
            while (next < frames.Length && frames[next].time <= now)
            {
                beforeObservation?.Invoke();
                var result = new DetectionResult(ModelKeys.Custom, 0, DetectionLabels.Stairs, frames[next].confidence, frames[next].box);
                var projection = new CameraProjection(player.position, player.rotation, Matrix4x4.identity, null, legacyViewport: true);
                var frame = new DetectionFrame(next, now, now, new Vector2Int(480, 640), DetectionStatus.Success, new[] { result },
                    new Dictionary<string, ModelRunStatus>(), projection);
                processor.Process(frame, player.position);
                next++;
            }
            tracker.UpdateStatesAndRemove(30f, player.position, null);
            publisher.Tick(tracker.GetAllTracks(), player, HallwayLength, HallwayHalfWidth, StaticImminentDistance, HoldSeconds, now, now, false, false);
        }
    }
}
