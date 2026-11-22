using System;
using System.Collections.Generic;
using UnityEngine;

// B-1 파트 간 계약. 변경은 A·B·C 세 파트 합의 후에 한다.
//   A 탐지기 -> B 위험 판정 : IObjectDetector
//   B 위험 판정 -> C 표현    : IHazardEventSource
//   앱 상태 -> C 안내        : IAppStatusSource
//   A 음성·진동 -> C 표현    : 기존 TTSBridge, HapticsBridge의 public API를 그대로 계약으로 삼는다
//
// 공통 규약
//   - 콜백과 이벤트는 항상 메인 스레드에서 호출한다.
//   - 시간은 Time.realtimeSinceStartupAsDouble 기준 초, 거리는 m, 속도는 m/s, 각도는 도다.
//   - float?, Vector3?의 null은 "값을 모름"이다. 0과 다르다. 임의의 값으로 채우지 않는다.

// ---------- A 탐지기 -> B 위험 판정 ----------

/// <summary>DetectionResult.ModelKey 값. 모델마다 classId가 겹치므로 함께 구분한다.</summary>
public static class ModelKeys
{
    public const string Stock = "stock";
    public const string Custom = "custom";
    // A-20: 횡단보도만 잡는 세 번째 모델(찬빈 11/17 (5) 제안, 팀 합의). 몇 주기에 한 번만 돌고, iOS와 모델 파일이 없을 때는 NotConfigured다.
    public const string Crosswalk = "crosswalk";
}

/// <summary>
/// 탐지 라벨. A가 소문자로 통일해서 보낸다. 어떤 라벨을 경고까지 보낼지는 B가 정한다.
/// </summary>
public static class DetectionLabels
{
    public const string Person = "person";
    public const string Bicycle = "bicycle";
    public const string Car = "car";
    public const string Motorcycle = "motorcycle";
    public const string Bus = "bus";
    public const string Truck = "truck";
    public const string Bollard = "bollard";
    public const string Stairs = "stairs";
    public const string Kickboard = "kickboard";
    public const string Pillar = "pillar";
    public const string Hole = "hole";
    public const string Curb = "curb";
    public const string Crosswalk = "crosswalk"; // A-20: 줄무늬 횡단보도. 신호 색은 모른다
}

public enum DetectionStatus
{
    Success,        // 결과가 0개여도 추론이 끝났으면 성공이다
    PartialFailure, // 일부 모델만 실패했다. 성공한 모델의 결과는 Results에 있다
    Failed          // 쓸 수 있는 결과가 없다. 빈 성공 프레임으로 대신하지 않는다
}

public enum ModelRunStatus
{
    NotConfigured, // 선택 모델이 없다. 실패가 아니다
    Succeeded,
    Failed,
    Skipped        // 이번 주기에는 일부러 돌리지 않았다(B-11, custom을 몇 주기에 한 번만 돌림). 실패가 아니고, 이 모델의 물체가 없다는 뜻도 아니다
}

/// <summary>물체 하나의 탐지 결과.</summary>
public readonly struct DetectionResult
{
    public readonly string ModelKey;
    public readonly int ClassId;
    public readonly string Label;
    public readonly float Confidence; // 0~1

    /// <summary>
    /// 정규화 좌표(0~1). 왼쪽 위가 (0,0)이고 yMax가 물체 아래쪽이다.
    /// 앱은 세로 고정이 전제이며, 세로 화면 방향의 전체 카메라 영상 기준이다(잘려서 보이지 않는 영역 포함).
    /// 카메라 텍스처 UV와 축이 다르므로 TryTextureToWorldRay에 바로 넣지 않는다. 월드 광선은 A가 제공하는 DetectionRays.TryCreate로 만든다.
    /// A가 회전·패딩·미러링을 되돌려서 보낸다. 화면 밖 값은 0~1로 자르고, NaN·역전된 상자는 보내지 않는다.
    /// </summary>
    public readonly Rect Bounds;

    public DetectionResult(string modelKey, int classId, string label, float confidence, Rect bounds)
    {
        ModelKey = modelKey;
        ClassId = classId;
        Label = label;
        Confidence = confidence;
        Bounds = bounds;
    }
}

/// <summary>탐지 요청 하나의 결과. Failed여도 CapturedAtSeconds와 Projection은 채운다. B가 입력이 끊긴 시간을 잴 때 쓴다.</summary>
public readonly struct DetectionFrame
{
    public readonly long FrameId;
    public readonly double CapturedAtSeconds;
    public readonly double CompletedAtSeconds;

    /// <summary>세로 화면 방향의 영상 픽셀 크기. B의 픽셀 기준 필터는 Bounds에 이 값을 곱해서 계산한다.</summary>
    public readonly Vector2Int ImageSize;

    public readonly DetectionStatus Status;

    /// <summary>OnFrame 안에서만 읽는다. 받는 쪽은 목록을 저장하지 않으며, 보내는 쪽은 재사용해도 된다.</summary>
    public readonly IReadOnlyList<DetectionResult> Results;

    /// <summary>ModelKeys별 실행 결과.</summary>
    public readonly IReadOnlyDictionary<string, ModelRunStatus> ModelStatuses;

    /// <summary>캡처 시점의 카메라. 쓸 수 없으면 null이고, DetectionRays.TryCreate가 예전 경로로 계산한다.</summary>
    public readonly CameraProjection? Projection;

    public DetectionFrame(
        long frameId,
        double capturedAtSeconds,
        double completedAtSeconds,
        Vector2Int imageSize,
        DetectionStatus status,
        IReadOnlyList<DetectionResult> results,
        IReadOnlyDictionary<string, ModelRunStatus> modelStatuses,
        CameraProjection? projection)
    {
        FrameId = frameId;
        CapturedAtSeconds = capturedAtSeconds;
        CompletedAtSeconds = completedAtSeconds;
        ImageSize = imageSize;
        Status = status;
        Results = results;
        ModelStatuses = modelStatuses;
        Projection = projection;
    }
}

/// <summary>
/// A가 구현하고 B가 쓴다.
/// A: 카메라 캡처, 회전, 추론, 신뢰도 필터(모델별 기준), NMS, bbox 복원, 월드 광선 생성 함수.
/// B: 경고할 라벨 선택, 라벨별 최소 크기와 거리 판정, raycast, 추적, 위험 판정.
/// </summary>
public interface IObjectDetector
{
    /// <summary>B가 탐지 주기마다 확인한다.</summary>
    bool IsReady { get; }

    /// <summary>탐지를 요청한다. 이전 요청이 끝나기 전이면 false를 돌려주고, B는 이번 주기를 건너뛴다.</summary>
    bool TryRequest(long frameId);

    /// <summary>TryRequest가 true였던 요청마다 한 번 호출한다.</summary>
    event Action<DetectionFrame> OnFrame;

    /// <summary>
    /// 녹화와 미리보기에 쓰는 최신 회전 영상. 첫 캡처 전에는 null이다.
    /// A가 캡처마다 덮어쓴다. 받는 쪽은 Destroy하지 않고, 내용이 유지된다고 가정하지 않는다.
    /// </summary>
    Texture2D LatestRotatedTexture { get; }
}

// ---------- B 위험 판정 -> C 표현 ----------

public enum HazardChange
{
    Raised,  // 위험이 처음 생겼다
    Updated, // 단계나 값이 바뀌었다. 단계 변화는 Level과 PreviousLevel로 구분한다
    Cleared  // 더 이상 추적하지 않는다. 이유는 ClearReason에 있다
}

public enum HazardLevel
{
    None,
    Caution,
    Imminent
}

public enum HazardEvidence
{
    Observed,  // 이번 판정에 쓴 위치를 실제로 관측했다
    Lost,      // 지금은 안 보인다. 안전하다는 뜻이 아니다
    Predicted, // 안 보여서 마지막 속도로 위치를 예측했다
    Stale      // 탐지 입력 자체가 오래됐다
}

public enum HazardClearReason
{
    None,
    Resolved,         // 판정 기준에서 벗어났다
    TrackExpired,     // 오래 안 보여서 추적을 끝냈다. 안전이 확인된 것은 아니다
    InputUnavailable, // 탐지 입력이 끊겼다. 안전이 확인된 것은 아니다
    SessionReset
}

/// <summary>
/// 11/22(깔때기 복도, 세 파트 합의): 대상이 걷는 길 위인지, 걷는 길 왼쪽·오른쪽 옆인지. 걷는 방향 기준이다.
/// BearingDegrees는 폰 기준이라 폰을 돌리면 걷는 방향과 좌우가 어긋날 수 있어서 B가 걷는 방향 복도로 정해 넘긴다.
/// OnPath: 깔때기 복도(HazardEvaluator.HallwayHalfWidthAt) 안, 또는 네모 복도 밖(궤적상 복도로 들어올 것 같은 주의).
/// Left·Right: 네모 복도(앞 15m, 좌우 1.25m) 안이면서 깔때기 밖인 왼쪽·오른쪽 옆. 네모 밖 대상에는 붙지 않는다.
/// 옆 대상은 '위험'(Imminent)이 아니라 '주의'(Caution)로 온다.
/// </summary>
public enum PathSide
{
    OnPath,
    Left,
    Right
}

/// <summary>
/// 11/23(찬빈·규민): 계단이 위쪽(올라가는) 계단인지 아래쪽(내려가는) 계단인지. C는 "위쪽 계단"·"아래쪽 계단"으로 말한다.
/// B가 탐지 상자 모양으로 정한다(DetectionFrameProcessor.ClassifyStairs). 계단이 아니거나 모르면 Unknown이다.
/// </summary>
public enum StairsDirection
{
    Unknown,
    Up,
    Down
}

/// <summary>
/// 위험 대상 하나의 상태 변화. B는 판정만 하고 문구, 비프, 색, 진동은 C가 정한다.
/// GameObject나 WorldTrack처럼 바뀌는 참조는 넣지 않는다.
/// </summary>
public readonly struct HazardEvent
{
    public readonly int TrackId;
    public readonly HazardChange Change;
    public readonly HazardLevel Level;
    public readonly HazardLevel PreviousLevel;
    public readonly HazardEvidence Evidence;
    public readonly HazardClearReason ClearReason;
    public readonly string Label;

    /// <summary>움직이지 않는 물체면 true. 볼라드 같은 고정물과 멈춰 있는 차·사람을 포함한다.</summary>
    public readonly bool IsStatic;

    public readonly float? DistanceMeters;

    /// <summary>사용자 정면 기준 수평 각도. 오른쪽이 양수다(-180~180).</summary>
    public readonly float? BearingDegrees;

    /// <summary>다가오면 양수다.</summary>
    public readonly float? ClosingSpeedMetersPerSecond;

    /// <summary>확인된 바닥 위치. 확인되지 않았으면 null이고, 임의의 높이로 채우지 않는다.</summary>
    public readonly Vector3? GroundPositionWorld;

    public readonly double ObservedAtSeconds;
    public readonly double EmittedAtSeconds;

    /// <summary>걷는 길 위인지, 왼쪽·오른쪽 옆인지(걷는 방향 기준). 기본은 OnPath다.</summary>
    public readonly PathSide PathSide;

    /// <summary>계단이면 위쪽·아래쪽. 계단이 아니거나 모르면 Unknown(기본)이다.</summary>
    public readonly StairsDirection StairsDirection;

    public HazardEvent(
        int trackId,
        HazardChange change,
        HazardLevel level,
        HazardLevel previousLevel,
        HazardEvidence evidence,
        HazardClearReason clearReason,
        string label,
        bool isStatic,
        float? distanceMeters,
        float? bearingDegrees,
        float? closingSpeedMetersPerSecond,
        Vector3? groundPositionWorld,
        double observedAtSeconds,
        double emittedAtSeconds,
        PathSide pathSide = PathSide.OnPath,
        StairsDirection stairsDirection = StairsDirection.Unknown)
    {
        TrackId = trackId;
        Change = change;
        Level = level;
        PreviousLevel = previousLevel;
        Evidence = evidence;
        ClearReason = clearReason;
        Label = label;
        IsStatic = isStatic;
        DistanceMeters = distanceMeters;
        BearingDegrees = bearingDegrees;
        ClosingSpeedMetersPerSecond = closingSpeedMetersPerSecond;
        GroundPositionWorld = groundPositionWorld;
        ObservedAtSeconds = observedAtSeconds;
        EmittedAtSeconds = emittedAtSeconds;
        PathSide = pathSide;
        StairsDirection = stairsDirection;
    }
}

/// <summary>B가 구현하고 C가 쓴다. 가짜 이벤트를 넣으면 C는 폰 없이 표현을 테스트할 수 있다.</summary>
public interface IHazardEventSource
{
    event Action<HazardEvent> HazardChanged;

    /// <summary>지금 활성인 위험. 늦게 구독한 쪽이 현재 상태를 받을 때 쓴다.</summary>
    IReadOnlyCollection<HazardEvent> ActiveHazards { get; }
}

// ---------- 앱 상태 -> C 안내 ----------

/// <summary>사용자에게 안내할 앱 상태. 이름 옆 코드는 C-1 설계서 3장의 상태다.</summary>
public enum AppPhase
{
    Starting,             // S0
    CheckingPermission,   // S1
    LocatingGps,          // S2
    HoldingStill,         // S3
    WalkingToAlign,       // S4
    Guiding,              // S5
    PermissionDenied,     // E1
    GpsFailed,            // E2
    TrackingLost,         // E3. A가 AR 세션 상태를 보고 정한다
    DetectionUnavailable  // C-1에 없음. 탐지기가 준비되지 않았거나 입력이 끊겼다
}

public interface IAppStatusSource
{
    AppPhase CurrentPhase { get; }
    event Action<AppPhase> PhaseChanged;
}
