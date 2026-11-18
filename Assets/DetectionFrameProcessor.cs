using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// B-1: 탐지 결과 한 프레임을 3D 위치로 바꿔 WorldTracker에 넣는다. 카메라와 모델은 모른다 (A의 IObjectDetector).
/// 순서: 경고할 라벨인지 -> 상자 크기 -> 발밑 4곳 raycast의 중앙값 -> 거리 판정 -> 추적.
/// MonoBehaviour가 아니고 raycast를 밖에서 받아서 폰 없이 테스트할 수 있다.
/// </summary>
public class DetectionFrameProcessor
{
    /// <summary>Bounds 좌표의 한 점에서 지면까지 raycast한다.</summary>
    public delegate bool GroundRaycast(in DetectionFrame frame, Vector2 boundsPoint, out Vector3 hitPosition, out float distance);

    // 모델이 잡는 클래스 중 보행 안전과 관련된 라벨만 경고까지 보낸다 (A-9). 고정물은 길에 너무 많아 경고 피로를 만든다.
    private static readonly HashSet<string> relevantStockLabels = new HashSet<string>
    {
        DetectionLabels.Person, DetectionLabels.Bicycle, DetectionLabels.Car,
        DetectionLabels.Motorcycle, DetectionLabels.Truck, DetectionLabels.Bus,
    };
    private static readonly HashSet<string> relevantCustomLabels = new HashSet<string>
    {
        DetectionLabels.Bollard, DetectionLabels.Stairs,
    };

    // 상자가 폭·높이 모두 화면의 이 비율 넘게 덮으면 발밑이 화면 밖이라 위치를 알 수 없어 버린다(#162).
    private const float FullFrameCoverage = 0.95f;

    // #202: 횡단보도 상자 아래 끝이 이보다 아래(화면 바닥)면 횡단보도 앞쪽 끝이 화면 밖이다. 거리는 화면 아래 끝까지라 실제보다 멀 수도,
    // 이미 횡단보도 위일 수도 있다. 바닥 지점이 사용자를 따라와 새 트랙이 생기면 건너는 중에 또 안내한다. 그래서 이 관측은 버린다.
    // 5m 안내는 앞쪽 끝이 보이는 먼 관측으로 이미 정해진다. 11/17 걷기 사진에서 바로 앞 횡단보도 상자는 아래 끝이 0.95~1.0이었다.
    public const float CrosswalkBottomEdge = 0.97f;

    // #204 리뷰(성운): 횡단보도는 길 폭만큼 넓다. 상자 아래 끝 20·50·80% 샘플의 중앙값을 쓰면, 정면 횡단보도도 가운데가 가장 가깝고
    // 양옆이 멀어서 옆 샘플이 뽑힌다. 화면 폭 80% 상자면 6m 앞에서 옆으로 약 1.4m라 씬의 복도 반폭(1.25m)을 넘어 "복도 밖"이 된다.
    // 그래서 횡단보도는 상자 아래 끝에서 화면 가운데(정면)에 가장 가까운 곳과 그 양옆(화면 폭 5%)만 본다.
    private const float CrosswalkSampleSpread = 0.05f;
    private const float MinDistanceMeters = 1.5f; // 안전 마진보다 가까우면 계산 오류일 가능성이 더 높다고 보고 버린다
    private const float MaxSpreadRatio = 1.5f;
    private const float ExtendedSampleRatio = 0.08f; // 물체 발밑을 더 안정적으로 잡으려고 상자 아래로 조금 더 본다
    private const float MaxExtendedSamplePixels = 20f;
    private static readonly float[] BottomSampleFractions = { 0.2f, 0.5f, 0.8f };

    /// <summary>탐지 결과가 어느 단계에서 빠졌는지 센 값. 폰에서 "탐지는 되는데 경고가 없다"의 원인을 찾을 때 쓴다(#114).</summary>
    public struct StageCounts
    {
        public int Relevant; // 경고할 라벨
        public int BoxSize; // 상자가 너무 작거나 화면을 꽉 채워서 버림
        public int EdgeHidden; // 횡단보도 상자 아래 끝이 화면 바닥에 닿아 버림(#202)
        public int NoGround; // 발밑 샘플이 하나도 지면에 안 맞음
        public int Spread; // 샘플 거리가 크게 엇갈려 버림
        public int TooFar;
        public int TooNear;
        public int Accepted; // 모든 기준을 지나 트래커에 넣음
        public float LastAcceptedDistance; // 마지막으로 넣은 관측의 거리(m)
    }

    private StageCounts counts;

    private readonly WorldTracker tracker;
    private readonly GroundRaycast raycast;
    private readonly Action<WorldTrack> onObserved;
    private readonly List<Vector3> hits = new List<Vector3>();
    private readonly List<float> distances = new List<float>();

    public DetectionFrameProcessor(WorldTracker tracker, GroundRaycast raycast, Action<WorldTrack> onObserved = null)
    {
        this.tracker = tracker;
        this.raycast = raycast;
        this.onObserved = onObserved;
    }

    public static bool IsRelevant(string modelKey, string label)
    {
        if (modelKey == ModelKeys.Stock) return relevantStockLabels.Contains(label);
        if (modelKey == ModelKeys.Custom) return relevantCustomLabels.Contains(label);
        // #202: 횡단보도 모델(A-20, #200)은 한 종류만 잡는다. 위험물이 아니라 안내라서 판정은 따로 한다(HazardEvaluator).
        if (modelKey == ModelKeys.Crosswalk) return label == DetectionLabels.Crosswalk;
        return false;
    }

    /// <summary>custom 모델에서만 오는 경고 라벨인지(볼라드·계단). custom을 번갈아 돌리면 custom이 돈 프레임에만 관측된다(#139).</summary>
    public static bool IsCustomModelLabel(string label) => label != null && relevantCustomLabels.Contains(label);

    /// <summary>
    /// 라벨별 최소 상자 대각선(픽셀). 이보다 작으면 너무 멀리서 잡힌 것이라 믿지 않는다.
    /// 차량류는 물리적으로 커서 멀어도 크게 잡히므로 기준을 낮춘다.
    /// </summary>
    private static float GetMinBoxDiagonalPixels(string label)
    {
        if (label == DetectionLabels.Car || label == DetectionLabels.Truck || label == DetectionLabels.Bus) return 15f;
        if (label == DetectionLabels.Person || label == DetectionLabels.Bicycle) return 20f;
        return 30f;
    }

    /// <summary>지금까지 센 값을 돌려주고 0부터 다시 센다.</summary>
    public StageCounts TakeCounts()
    {
        StageCounts taken = counts;
        counts = default;
        return taken;
    }

    /// <summary>frame.Results는 OnFrame 안에서만 유효하므로 저장하지 않고 이 호출 안에서 모두 처리한다.</summary>
    public void Process(in DetectionFrame frame, Vector3 playerPosition)
    {
        if (frame.Results == null || frame.ImageSize.x <= 0 || frame.ImageSize.y <= 0) return;

        // 결과는 캡처 시점의 위치다. 탐지에 걸린 시간만큼 추적기가 움직이는 물체를 앞당겨 쓴다(#143).
        // 결과는 탐지가 끝난 프레임에 바로 들어오므로 완료 시각 - 캡처 시각이 지금까지 걸린 시간이다.
        float observationAge = Mathf.Max(0f, (float)(frame.CompletedAtSeconds - frame.CapturedAtSeconds));

        for (int i = 0; i < frame.Results.Count; i++)
        {
            DetectionResult result = frame.Results[i];
            if (!IsRelevant(result.ModelKey, result.Label)) continue;
            counts.Relevant++;

            float widthPixels = result.Bounds.width * frame.ImageSize.x;
            float heightPixels = result.Bounds.height * frame.ImageSize.y;
            float diagonal = Mathf.Sqrt(widthPixels * widthPixels + heightPixels * heightPixels);
            // #162: 예전에는 대각선 900px보다 큰 상자를 "화면 대부분을 덮어 위치를 못 믿음"으로 버렸다(1학기부터).
            // 픽셀 고정이라 Flip5(480x640, 화면 전체 800px)에서는 한 번도 안 걸렸고, 아이폰(1440x1920 추정)에서는 약 3m 안 사람이 버려졌다.
            // 그래서 화면 비율로 본다. 화면을 꽉 채운 상자만 버리고, 가까운 사람·차처럼 크게 잡힌 상자는 남긴다.
            bool fillsFrame = result.Bounds.width >= FullFrameCoverage && result.Bounds.height >= FullFrameCoverage;
            if (diagonal < GetMinBoxDiagonalPixels(result.Label) || fillsFrame)
            {
                counts.BoxSize++;
                continue;
            }
            if (result.Label == DetectionLabels.Crosswalk && result.Bounds.yMax >= CrosswalkBottomEdge)
            {
                counts.EdgeHidden++;
                continue;
            }

            SampleGround(frame, result.Bounds, heightPixels, result.Label == DetectionLabels.Crosswalk);
            if (!TryPickGroundPoint(result.Label, out Vector3 ground)) continue;

            var (track, _) = tracker.Update(result.Label, ground, ObstaclePlacer.IsStaticClass(result.Label), playerPosition, observationAge,
                result.Bounds, counts.LastAcceptedDistance, result.Confidence);
            onObserved?.Invoke(track);
        }
    }

    // 상자 아래쪽 세 곳과 그보다 조금 아래 한 곳을 raycast한다. 한 곳만 쓰면 지형 경계나 물체 가장자리에서 결과가 튄다.
    // 횡단보도는 아래쪽 세 곳을 상자 전체가 아니라 정면(화면 가운데)에 가장 가까운 곳 주변으로 잡는다(#204 리뷰).
    private void SampleGround(in DetectionFrame frame, Rect bounds, float heightPixels, bool aroundAhead)
    {
        hits.Clear();
        distances.Clear();

        float centerX = bounds.center.x;
        if (aroundAhead)
        {
            centerX = Mathf.Clamp(0.5f, bounds.xMin, bounds.xMax);
            AddSample(frame, new Vector2(Mathf.Clamp(centerX - CrosswalkSampleSpread, bounds.xMin, bounds.xMax), bounds.yMax));
            AddSample(frame, new Vector2(centerX, bounds.yMax));
            AddSample(frame, new Vector2(Mathf.Clamp(centerX + CrosswalkSampleSpread, bounds.xMin, bounds.xMax), bounds.yMax));
        }
        else
        {
            foreach (float fraction in BottomSampleFractions)
            {
                AddSample(frame, new Vector2(bounds.xMin + bounds.width * fraction, bounds.yMax));
            }
        }

        float extendedPixels = Mathf.Min(heightPixels * ExtendedSampleRatio, MaxExtendedSamplePixels);
        AddSample(frame, new Vector2(centerX, bounds.yMax + extendedPixels / frame.ImageSize.y));
    }

    private void AddSample(in DetectionFrame frame, Vector2 boundsPoint)
    {
        if (raycast(frame, boundsPoint, out Vector3 hit, out float distance))
        {
            hits.Add(hit);
            distances.Add(distance);
        }
    }

    // 거리의 중앙값을 고른다. 샘플끼리 거리가 크게 엇갈리면 이 관측 자체를 믿을 수 없다고 보고 버린다.
    private bool TryPickGroundPoint(string label, out Vector3 ground)
    {
        ground = default;
        if (hits.Count == 0) // 모두 지형에 안 맞았다 (허공 등)
        {
            counts.NoGround++;
            return false;
        }

        float nearest = float.MaxValue, farthest = float.MinValue;
        for (int i = 0; i < distances.Count; i++)
        {
            nearest = Mathf.Min(nearest, distances[i]);
            farthest = Mathf.Max(farthest, distances[i]);
        }

        int median = MedianIndex();
        float distance = distances[median];
        if (hits.Count >= 2 && (farthest - nearest) / Mathf.Max(distance, 0.5f) > MaxSpreadRatio)
        {
            counts.Spread++;
            return false;
        }

        if (distance > ObstaclePlacer.GetMaxDistanceForLabel(label, ObstaclePlacer.IsStaticClass(label)))
        {
            counts.TooFar++;
            return false;
        }
        if (distance < MinDistanceMeters)
        {
            counts.TooNear++;
            return false;
        }

        counts.Accepted++;
        counts.LastAcceptedDistance = distance;
        ground = hits[median];
        return true;
    }

    // 짝수 개면 둘 중 먼 쪽이다. 정렬하지 않고 순위를 세서, 탐지마다 할당이 생기지 않게 한다.
    private int MedianIndex()
    {
        int targetRank = distances.Count / 2;
        for (int i = 0; i < distances.Count; i++)
        {
            int rank = 0;
            for (int j = 0; j < distances.Count; j++)
            {
                if (distances[j] < distances[i] || (distances[j] == distances[i] && j < i)) rank++;
            }
            if (rank == targetRank) return i;
        }
        return 0;
    }
}
