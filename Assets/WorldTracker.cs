using UnityEngine;
using System.Collections.Generic;
using System.Linq;

public enum WorldTrackState { Tentative, Confirmed, Lost, Deleted }

public class WorldTrack
{
    public int id;
    public string label;
    public Vector3 position;
    public float lastUpdateTime;
    public bool isStatic; // 라벨 자체가 "절대 안 움직임"으로 확정된 것만 (볼라드 등)
    public bool positionConfirmed;
    public int hitCount;
    public GameObject instance;
    public GameObject labelObj;
    public TextMesh labelText;
    public TextMesh shadowLabelText;
    public bool sizeStabilized;
    public WorldTrackState state = WorldTrackState.Tentative;
    public float lostSince = -1f;
    public bool visualsSpawned = false;
    public List<Vector3> recentPositions = new List<Vector3>();

    // 새로 추가 - "행동으로 판단하는 정적 여부"
    public int stillFrameCount = 0;
    public bool BehavesStatic => isStatic || stillFrameCount >= 3;
    public bool everSpawned = false; // "확신 통과해서 스폰된 적 있는지"
    public List<float> observedDistances = new List<float>(); // 관측된 거리들 기록
}

public class WorldTracker
{
    private readonly List<WorldTrack> tracks = new List<WorldTrack>();
    private int nextId = 1;

    private const float staticGating = 2.0f;
    private const float dynamicGating = 1.2f;
    private const int confirmHitCount = 2;
    private const float stillThreshold = 0.3f; // 이 이하로 움직이면 "가만히 있었다"로 판정

    public (WorldTrack track, bool isNew) Update(string label, Vector3 measuredPos, bool isStatic, Vector3 playerPos)
    {
        float now = Time.time;
        float gate = isStatic ? staticGating : dynamicGating;

        WorldTrack best = null;
        float bestDist = float.MaxValue;

        foreach (var t in tracks)
        {
            if (t.label != label) continue;

            float dist = Vector3.Distance(t.position, measuredPos);

            // 이미 확정되어 얼어붙은 트랙은, 방향 일치 보너스 없이 순수 거리로만 비교
            bool alreadyLocked = t.isStatic && t.positionConfirmed;

            bool withinGate = dist < gate;
            bool sameDirection = false;

            if (!alreadyLocked)
            {
                Vector3 dirToExisting = (t.position - playerPos).normalized;
                Vector3 dirToMeasured = (measuredPos - playerPos).normalized;
                float angleDiff = Vector3.Angle(dirToExisting, dirToMeasured);
                sameDirection = angleDiff < 5f;
            }

            if ((withinGate || sameDirection) && dist < bestDist)
            {
                bestDist = dist;
                best = t;
            }
        }

        if (best != null)
        {
            float movedSinceLastUpdate = Vector3.Distance(best.position, measuredPos);
            if (movedSinceLastUpdate < stillThreshold)
            {
                best.stillFrameCount++;
            }
            else
            {
                best.stillFrameCount = 0;
            }

            if (!(best.isStatic && best.positionConfirmed) && !best.BehavesStatic)
            {
                if (isStatic)
                {
                    best.recentPositions.Add(measuredPos);
                    if (best.recentPositions.Count > 3) best.recentPositions.RemoveAt(0);
                    best.position = new Vector3(
                        MedianOf(best.recentPositions, v => v.x),
                        measuredPos.y,
                        MedianOf(best.recentPositions, v => v.z)
                    );
                }
                else
                {
                    best.position = Vector3.Lerp(best.position, measuredPos, 0.5f);
                }
            }
            // BehavesStatic이면 위치를 안 건드림 - 자동으로 얼어붙음

            best.lastUpdateTime = now;
            best.hitCount++;

            if (best.state == WorldTrackState.Tentative && best.hitCount >= confirmHitCount)
                best.state = WorldTrackState.Confirmed;
            if (best.state == WorldTrackState.Lost)
            {
                best.state = WorldTrackState.Confirmed;
                best.lostSince = -1f;
            }

            return (best, false);
        }

        var newTrack = new WorldTrack
        {
            id = nextId++,
            label = label,
            position = measuredPos,
            lastUpdateTime = now,
            isStatic = isStatic,
            hitCount = 1,
            state = WorldTrackState.Tentative
        };
        tracks.Add(newTrack);
        return (newTrack, true);
    }

    private float MedianOf(List<Vector3> list, System.Func<Vector3, float> selector)
    {
        var sorted = list.Select(selector).OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2f : sorted[mid];
    }

    public void UpdateStatesAndRemove(float removalDistance, Vector3 playerPos, System.Action<WorldTrack> onRemove)
    {
        foreach (var t in tracks)
        {
            if (t.isStatic) continue; // 라벨 자체가 확정 정적인 건 시간으로 절대 안 지움

            // 행동상 정적으로 판정된 것들은 여유 있게, 진짜 움직이는 건 빠르게
            float lostTimeout = t.BehavesStatic ? 3.0f : 0.5f;
            float deleteTimeout = t.BehavesStatic ? 5.0f : 1.0f;

            float sinceLastSeen = Time.time - t.lastUpdateTime;
            if (t.state == WorldTrackState.Confirmed && sinceLastSeen > lostTimeout)
            {
                t.state = WorldTrackState.Lost;
                t.lostSince = Time.time;
            }
        }

        for (int i = tracks.Count - 1; i >= 0; i--)
        {
            var t = tracks[i];
            bool tooFar = Vector3.Distance(t.position, playerPos) > removalDistance;

            float deleteTimeout = t.BehavesStatic ? 5.0f : 1.0f;
            bool timedOut = !t.isStatic && t.state == WorldTrackState.Lost && Time.time - t.lostSince > deleteTimeout;

            if (timedOut || tooFar)
            {
                onRemove?.Invoke(t);
                tracks.RemoveAt(i);
            }
        }
    }

    public List<WorldTrack> GetAllTracks() => tracks;

    public void RemoveTrack(WorldTrack track)
    {
        tracks.Remove(track);
    }
}