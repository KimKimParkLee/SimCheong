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
        // #123: "가까움"으로 버린 관측 중 사람 수와, 가장 짧은 바닥 광선 길이(m)·그때 사용자와 수평 거리(m). 0이면 없음.
        // 기준(MinDistanceMeters 1.5m)은 광선 길이라 폰 높이 1.3m면 수평 약 0.75m 안이다. 바로 앞 사람이 실제로 버려지는지 걷기에서 본다.
        public int TooNearPerson;
        public float TooNearMinRange;
        public float TooNearMinHorizontal;
        public int Accepted; // 모든 기준을 지나 트래커에 넣음
        public float LastAcceptedDistance; // 마지막으로 넣은 관측의 거리(m)
        public int StairsRightAhead; // 11/23: 바닥을 못 찾은 아래쪽 계단을 바로 앞에 놓은 수(NearStairsDistance)
        public int CrosswalkOnStairs; // 11/23: 최근 계단 자리 근처라 버린 횡단보도 관측 수(계단 줄무늬)
        public float MaxCameraTurn; // #229: 프레임마다 잰 폰 회전(CameraTurnMeter) 중 가장 큰 값(도)
        public int FastTurnFrames; // #229: 폰 회전이 WorldTracker.FastTurnDegrees를 넘은 프레임 수. 걸을 때 흔들림이 기준에 걸리는지 본다
    }

    private StageCounts counts;

    private readonly WorldTracker tracker;
    private readonly GroundRaycast raycast;
    private readonly Action<WorldTrack> onObserved;
    private readonly List<Vector3> hits = new List<Vector3>();
    private readonly List<float> distances = new List<float>();
    private readonly CameraTurnMeter turnMeter = new CameraTurnMeter();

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
        // #229: 이 프레임을 찍기 전 잠깐 동안 폰이 얼마나 돌았는지. 결과가 없는 프레임도 회전 기록에는 넣는다.
        // 캡처 시점 카메라를 모르면(테스트·예전 경로) 0으로 둬서 예전처럼 판정한다.
        float cameraTurn = frame.Projection.HasValue ? turnMeter.Record(frame.CapturedAtSeconds, frame.Projection.Value.rotation) : 0f;
        counts.MaxCameraTurn = Mathf.Max(counts.MaxCameraTurn, cameraTurn);
        if (cameraTurn > WorldTracker.FastTurnDegrees) counts.FastTurnFrames++;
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
            bool grounded = TryPickGroundPoint(result.Label, playerPosition, out Vector3 ground);

            bool isStairs = result.Label == DetectionLabels.Stairs;
            StairsDirection stairsDirection = isStairs ? ClassifyStairs(result.Bounds) : StairsDirection.Unknown;
            bool downStairsAtFeet = isStairs && IsDownStairsAtFeet(result, stairsDirection);
            if (downStairsAtFeet && (!grounded || HorizontalDistanceFromCamera(frame, ground) > NearStairsMaxGroundDistance)
                && TryPlaceRightAhead(frame, out Vector3 ahead))
            {
                ground = ahead;
                grounded = true;
                counts.StairsRightAhead++;
            }
            if (!grounded) continue;

            if (result.Label == DetectionLabels.Crosswalk && tracker.HasRecentStairsNear(ground, CrosswalkStairsRadius, CrosswalkStairsSeconds, CrosswalkStairsMinConfidence))
            {
                counts.CrosswalkOnStairs++;
                continue;
            }

            var (track, isNew) = tracker.Update(result.Label, ground, ObstaclePlacer.IsStaticClass(result.Label), playerPosition, observationAge,
                result.Bounds, counts.LastAcceptedDistance, result.Confidence, cameraTurn);
            if (isStairs)
            {
                // 걸으면 같은 계단이 새 트랙으로 다시 잡힌다. 바로 전 계단(StairsInheritRadius·StairsInheritSeconds 안)의 방향을 물려받는다.
                // 단, 새 계단의 첫 관측이 발밑 아래쪽 계단이면 물려받지 않고 바로 아래쪽이다(#277 규민 리뷰: 육교처럼 위쪽 계단을 다 올라가자마자
                // 아래쪽 계단이면 "위쪽"을 물려받아 약 1.8초 "바로 앞 위쪽 계단"이 된다. 내려가는 계단이 가장 위험하다).
                if (isNew && !downStairsAtFeet) InheritStairsDirection(track, tracker.FindRecentStairsNear(ground, StairsInheritRadius, StairsInheritSeconds, track));
                UpdateStairsDirection(track, stairsDirection);
            }
            // 11/23: 발밑 아래쪽 계단은 첫 관측으로 확정한다. 고정물은 두 번 봐야 확정인데, 11/22 지하도 계단은 두 번째 관측이 계단 끝 약 1m 전이었다.
            if (downStairsAtFeet) tracker.ConfirmNow(track);
            onObserved?.Invoke(track);
        }
    }

    // 11/23 내려가는 계단(11/22 걷기 지하도 입구 16:39:25). custom 모델이 계단을 conf 0.83~0.91로 잡았는데, 상자 아래 끝이 화면 바닥(0.90~1.00)이라
    // 바닥 광선이 "가까움"(1.5m 안)이거나 지하도라 AR 바닥·지도 바닥을 못 찾아(벽 40·허공 27) 모두 버려졌다. 경고 없이 계단을 내려갔다.
    // 처음 잡았을 때 계단 끝까지 약 3m(영상), 1.3m/s로 2~3초였고 두 번째(0.83)는 약 1m 전이라, 첫 관측 한 번으로 알려야 한다.
    // 그래서 아래쪽 계단이 발밑(상자 아래 끝 NearStairsMinBottom 이상)부터 정면을 덮고 있는데 바닥을 못 찾거나 너무 멀게(계단 아래층) 나오면,
    // 지도·AR 바닥 없이 카메라 방향으로 NearStairsDistance 앞에 놓는다. 그러면 계단은 네모 복도 5m 안 정적 물체라 바로 위험이다.
    // 이 모델은 줄무늬 보도블록도 계단으로 잡는다(11/22 16:32:34 stairs#201은 인도, 16:32~16:34 conf 0.70~0.84 가짜 다섯 번).
    // 그래서 이 배치는 conf NearStairsMinConfidence 이상만 한다(진짜 0.83~0.91, 가짜 중 0.8 이상은 두 번이고 그중 아래쪽 모양은 없었다).
    public const float StairsDownMinTop = 0.66f;
    public const float StairsUpMaxTop = 0.58f;
    public const float NearStairsMinBottom = 0.9f;
    public const float NearStairsMinConfidence = 0.8f;
    public const float NearStairsDistance = 1.5f;
    public const float NearStairsMaxGroundDistance = 3f;
    private const float NearStairsEyeHeight = 1.4f; // 카메라에서 바닥까지(놓는 점의 높이만 정한다. 판정은 수평 거리라 영향 없음)

    // 11/23: 계단 줄무늬가 횡단보도로 두 번 잡혀 계단 앞에서 "정면 횡단보도"가 났다(crosswalk#550, 계단 끝 1.8m). 최근 계단 자리 근처 횡단보도는 버린다.
    // 계단이 확정됐거나 신뢰도가 이 이상일 때만 거른다(#277 성운 리뷰: 횡단보도 줄무늬가 계단으로 한 번 잡혀 진짜 횡단보도 안내가 사라지지 않게).
    public const float CrosswalkStairsRadius = 3f;
    public const float CrosswalkStairsSeconds = 3f;
    public const float CrosswalkStairsMinConfidence = 0.8f;

    /// <summary>
    /// 11/23: 계단 상자 모양으로 위쪽(올라가는)·아래쪽(내려가는) 계단을 가른다. 상자 위쪽 끝(yMin, 위가 0)이 StairsDownMinTop 이상이면 아래쪽,
    /// StairsUpMaxTop 이하면 위쪽, 그 사이는 모른다(Unknown, C는 그냥 "계단"으로 말한다 — #277 규민 리뷰).
    /// 11/22 걷기: 내려가는 계단은 화면 아래에 얇은 띠(높이 0.13~0.29, 위쪽 끝 0.71~0.87), 올라가는 계단은 위로 높게(높이 0.34~0.87, 위쪽 끝 0.13~0.53).
    /// 내려가는 계단은 디딤판이 바닥보다 낮아 화면 아래쪽에만 보이고, 올라가는 계단은 챌판이 눈높이 쪽으로 올라오기 때문이다.
    /// 폰을 많이 숙이거나 들면 틀릴 수 있어서, 트랙 방향은 다른 방향이 연속으로 보여야 바뀐다(UpdateStairsDirection).
    /// </summary>
    public static StairsDirection ClassifyStairs(Rect bounds)
    {
        if (bounds.width <= 0f || bounds.height <= 0f) return StairsDirection.Unknown;
        if (bounds.yMin >= StairsDownMinTop) return StairsDirection.Down;
        return bounds.yMin <= StairsUpMaxTop ? StairsDirection.Up : StairsDirection.Unknown;
    }

    // 11/23(#277 규민 리뷰): 같은 계단을 "위쪽" → "아래쪽"으로 바꿔 말하면 헷갈린다(올라가다 발밑 계단을 내려다보면 아래쪽 모양일 수 있다).
    // 트랙 방향은 처음 정해진 방향(첫 관측 또는 바로 전 계단)을 유지하고, 다른 방향이 이만큼 연속으로 보여야 바꾼다(custom 약 0.6초 간격이라 약 1.8초).
    // 모르는 관측(Unknown)은 세지 않는다. 처음 보는 아래쪽 계단은 첫 관측으로 바로 아래쪽이다(지하도 계단은 첫 관측이 계단 끝 약 3m 전).
    public const int StairsDirectionSwitchCount = 3;
    public const float StairsInheritRadius = 4f;
    public const float StairsInheritSeconds = 5f;

    /// <summary>계단 트랙 방향에 관측 하나를 반영한다(StairsDirectionSwitchCount 참고).</summary>
    public static void UpdateStairsDirection(WorldTrack track, StairsDirection observed)
    {
        if (observed == StairsDirection.Unknown) return;
        if (track.stairsDirection == StairsDirection.Unknown || observed == track.stairsDirection)
        {
            track.stairsDirection = observed;
            track.stairsSwitchCount = 0;
            return;
        }
        track.stairsSwitchCount = track.stairsSwitchTo == observed ? track.stairsSwitchCount + 1 : 1;
        track.stairsSwitchTo = observed;
        if (track.stairsSwitchCount < StairsDirectionSwitchCount) return;
        track.stairsDirection = observed;
        track.stairsSwitchCount = 0;
    }

    private static void InheritStairsDirection(WorldTrack track, WorldTrack previous)
    {
        if (previous == null) return;
        track.stairsDirection = previous.stairsDirection;
        track.stairsSwitchTo = previous.stairsSwitchTo;
        track.stairsSwitchCount = previous.stairsSwitchCount;
    }

    // 아래쪽 모양 계단 관측이 발밑부터 정면을 덮고 있는지(상자 아래 끝이 화면 바닥 근처, 가로로 화면 가운데를 덮음, 신뢰도 충분).
    // 관측 하나의 모양으로 본다. 올라가는 계단 위에서 발밑을 내려다본 관측이어도 계단이 바로 앞인 건 맞아서 배치한다(방향은 트랙 방향을 유지).
    private static bool IsDownStairsAtFeet(DetectionResult result, StairsDirection direction)
    {
        Rect b = result.Bounds;
        return direction == StairsDirection.Down && result.Confidence >= NearStairsMinConfidence
            && b.yMax >= NearStairsMinBottom && b.xMin <= 0.5f && b.xMax >= 0.5f;
    }

    // 캡처 시점 카메라의 수평 정면으로 NearStairsDistance 앞(높이는 카메라 - NearStairsEyeHeight). 카메라를 모르거나 바로 아래를 보면 false.
    private static bool TryPlaceRightAhead(in DetectionFrame frame, out Vector3 point)
    {
        point = default;
        if (!frame.Projection.HasValue) return false;
        CameraProjection camera = frame.Projection.Value;
        Vector3 forward = camera.rotation * Vector3.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.01f) return false;
        point = camera.position + forward.normalized * NearStairsDistance + Vector3.down * NearStairsEyeHeight;
        return true;
    }

    private static float HorizontalDistanceFromCamera(in DetectionFrame frame, Vector3 point)
    {
        if (!frame.Projection.HasValue) return 0f;
        Vector3 offset = point - frame.Projection.Value.position;
        offset.y = 0f;
        return offset.magnitude;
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
    private bool TryPickGroundPoint(string label, Vector3 playerPosition, out Vector3 ground)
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
            if (label == DetectionLabels.Person) counts.TooNearPerson++;
            if (counts.TooNearMinRange <= 0f || distance < counts.TooNearMinRange)
            {
                counts.TooNearMinRange = distance;
                Vector3 offset = hits[median] - playerPosition;
                offset.y = 0f;
                counts.TooNearMinHorizontal = offset.magnitude;
            }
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

/// <summary>
/// #229: 탐지 프레임을 찍을 때 폰이 빨리 돌고 있었는지 잰다. 캡처 시각과 그때의 카메라 회전을 차례로 넣으면,
/// 이 프레임 전 WindowSeconds 안에 찍은 프레임들과 카메라 정면 방향이 가장 크게 다른 각도(도)를 돌려준다.
///
/// 11/19 12:58 캠퍼스 테스트에서 안내가 시작되자마자 제자리에서 약 4초에 207°(평균 초당 약 50°)를 돌았는데,
/// 그 사이 길 건너·길가 주차 차로 "다가오는 차" 위험이 4번 시작됐다(car#7~#10).
///   - 돌 때는 탐지마다 화면에 보이는 차가 바뀌어서, 줄지어 선 주차 차 중 먼 차 → 가까운 차가 한 트랙에 이어졌다.
///   - 새로 들어오는 차는 화면 가장자리에 잘린 상자라 크기 검사(#220)를 건너뛴다.
///   - 8~15m 차는 상자 아래 끝이 화면 높이의 2~4%만 달라져도 거리가 3~5m 바뀐다.
/// 걸을 때 폰 흔들림은 같은 날 저장된 화면(약 1.2초 간격) 사이 이동으로 재면 90%가 초당 13° 이하였다. 0.7초로 치면 약 9°다.
/// 0.3초 단위의 순간 흔들림은 재지 못했으니 다음 걷기 로그(관측마다 "폰 회전")로 기준을 확인한다.
/// 위아래로 숙이는 것도 바닥 거리를 바꾸므로 좌우만이 아니라 정면 방향 전체의 각도로 잰다.
/// </summary>
public class CameraTurnMeter
{
    public const float WindowSeconds = 0.7f; // 0.3초 간격이면 앞 프레임 두 개, 느린 폰(약 0.45초)이면 한 개를 본다
    private const int Capacity = 16;

    private readonly double[] times = new double[Capacity];
    private readonly Vector3[] forwards = new Vector3[Capacity];
    private int count;
    private int next;

    /// <summary>이 프레임을 기록하고, 직전 WindowSeconds 안의 프레임들과 정면 방향이 가장 크게 다른 각도(도)를 돌려준다.</summary>
    public float Record(double capturedAtSeconds, Quaternion rotation)
    {
        Vector3 forward = rotation * Vector3.forward;
        float turn = 0f;
        for (int i = 1; i <= count; i++)
        {
            int k = (next - i + Capacity) % Capacity;
            double age = capturedAtSeconds - times[k];
            if (age > WindowSeconds) break; // 최근 것부터 보므로 여기서부터는 모두 더 오래됐다
            if (age < 0.0) continue;
            turn = Mathf.Max(turn, Vector3.Angle(forwards[k], forward));
        }

        times[next] = capturedAtSeconds;
        forwards[next] = forward;
        next = (next + 1) % Capacity;
        count = Mathf.Min(count + 1, Capacity);
        return turn;
    }
}
