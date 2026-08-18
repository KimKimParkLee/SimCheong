using UnityEngine;
using System.Collections.Generic;

public class IOUTracker
{
    private class Track2D
    {
        public int id;
        public Rect lastBox;
        public string label;
        public float lastSeenTime;
        public int hitCount;
    }

    private readonly List<Track2D> tracks = new List<Track2D>();
    private int nextId = 1;
    private readonly float iouThreshold;
    private readonly float trackTimeout;
    private readonly float recentReattachWindow = 0.5f; // 이 시간 이내면, IOU 안 맞아도 재사용 후보

    public IOUTracker(float iouThreshold = 0.15f, float trackTimeout = 1.0f)
    {
        this.iouThreshold = iouThreshold;
        this.trackTimeout = trackTimeout;
    }

    public int GetOrAssignId(Rect box, string label, out int hitCount)
    {
        Track2D best = null;
        float bestIou = 0f;

        foreach (var t in tracks)
        {
            if (t.label != label) continue;
            float iou = ComputeIOU(t.lastBox, box);
            if (iou > bestIou)
            {
                bestIou = iou;
                best = t;
            }
        }

        if (best != null && bestIou >= iouThreshold)
        {
            best.lastBox = box;
            best.lastSeenTime = Time.time;
            best.hitCount++;
            hitCount = best.hitCount;
            return best.id;
        }

        // IOU로 못 찾았어도, 같은 라벨의 "방금까지 있었고 화면상 위치도 가까운" 트랙이 있으면 재사용
        Track2D reattachCandidate = null;
        float bestRecency = -1f;

        foreach (var t in tracks)
        {
            if (t.label != label) continue;
            if (t == best) continue;
            if (Time.time - t.lastSeenTime > recentReattachWindow) continue;

            float centerDist = Vector2.Distance(
                new Vector2(t.lastBox.x + t.lastBox.width / 2f, t.lastBox.y + t.lastBox.height / 2f),
                new Vector2(box.x + box.width / 2f, box.y + box.height / 2f)
            );
            float allowedDist = (t.lastBox.width + t.lastBox.height + box.width + box.height) * 0.5f; // 박스 크기 감안한 느슨한 허용 범위

            if (centerDist < allowedDist && t.lastSeenTime > bestRecency)
            {
                bestRecency = t.lastSeenTime;
                reattachCandidate = t;
            }
        }

        if (reattachCandidate != null)
        {
            reattachCandidate.lastBox = box;
            reattachCandidate.lastSeenTime = Time.time;
            reattachCandidate.hitCount++;
            hitCount = reattachCandidate.hitCount;
            return reattachCandidate.id;
        }

        Track2D newTrack = new Track2D
        {
            id = nextId++,
            lastBox = box,
            label = label,
            lastSeenTime = Time.time,
            hitCount = 1
        };
        tracks.Add(newTrack);
        hitCount = 1;
        return newTrack.id;
    }

    public void RemoveStaleTracks()
    {
        tracks.RemoveAll(t => Time.time - t.lastSeenTime > trackTimeout);
    }

    private float ComputeIOU(Rect a, Rect b)
    {
        float x1 = Mathf.Max(a.xMin, b.xMin);
        float y1 = Mathf.Max(a.yMin, b.yMin);
        float x2 = Mathf.Min(a.xMax, b.xMax);
        float y2 = Mathf.Min(a.yMax, b.yMax);

        float interArea = Mathf.Max(0, x2 - x1) * Mathf.Max(0, y2 - y1);
        float unionArea = a.width * a.height + b.width * b.height - interArea;

        return unionArea <= 0 ? 0 : interArea / unionArea;
    }
}