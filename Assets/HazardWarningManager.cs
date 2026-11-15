using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// 매 프레임, 스폰된 모든 트랙의 위험을 판정해서 위험 이벤트(IHazardEventSource)로 내보낸다.
/// 소리·깜빡임·음성·복도 색은 이 이벤트를 받는 HazardPresenter가 맡는다.
/// 판정 기준은 HazardEvaluator, 이벤트를 보내는 규칙은 HazardEventPublisher를 본다.
/// </summary>
public class HazardWarningManager : MonoBehaviour, IHazardEventSource
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private OnDeviceDetector onDeviceDetector;

    // "복도" - 사용자 정면 기준, 앞으로 hallwayLength만큼, 좌우로 hallwayHalfWidth씩의 직사각형 영역.
    // 이 안에 들어온 물체만 "충돌 가능성이 있다"고 간주한다.
    [SerializeField] private float hallwayLength = 15f;
    [SerializeField] private float hallwayHalfWidth = 2f;

    [SerializeField] private float staticImminentDistance = 5f; // 정적 물체는 복도 안 + 이 거리 이내여야 긴박 판정
    [SerializeField] private float imminentReleaseHoldSeconds = 1f; // 긴박 판정이 풀릴 때 이 시간만큼 유지 (HazardEvaluator.ApplyImminentHold)

    // 탐지 → 지면 → 트랙 → 배치 → 위험 중 어디서 빠지는지 logcat에 남긴다(#114). 몇 초에 한 줄이라 부담은 거의 없다.
    [SerializeField] private bool logDiagnostics = true;
    [SerializeField] private float diagnosticsIntervalSeconds = 5f;
    private double nextDiagnosticsTime;
    private readonly StringBuilder diagnosticsText = new StringBuilder();

    // HazardPresenter가 이 컴포넌트의 Awake보다 먼저 구독할 수 있어서 처음부터 만들어 둔다.
    private readonly HazardEventPublisher publisher = new HazardEventPublisher();
    private WorldTracker worldTracker;

    public event Action<HazardEvent> HazardChanged
    {
        add => publisher.HazardChanged += value;
        remove => publisher.HazardChanged -= value;
    }

    public IReadOnlyCollection<HazardEvent> ActiveHazards => publisher.ActiveHazards;

    void Start()
    {
        worldTracker = onDeviceDetector.GetWorldTracker();
    }

    void Update()
    {
        double realtimeNow = Time.realtimeSinceStartupAsDouble;
        if (logDiagnostics && realtimeNow >= nextDiagnosticsTime)
        {
            nextDiagnosticsTime = realtimeNow + diagnosticsIntervalSeconds;
            LogDiagnostics();
        }

        if (!geoAnchorController.IsAnchored) return;

        publisher.ObservedMaxAgeSeconds = worldTracker.StillLostTimeoutSeconds;
        publisher.CustomObservedMaxAgeSeconds = worldTracker.CustomStillLostTimeoutSeconds;
        publisher.Tick(
            worldTracker.GetAllTracks(),
            geoAnchorController.PlayerTransform,
            hallwayLength,
            hallwayHalfWidth,
            staticImminentDistance,
            imminentReleaseHoldSeconds,
            (float)realtimeNow, // 트래커와 같은 실제 시간
            realtimeNow,
            onDeviceDetector.IsInputStale(realtimeNow),
            ArTrackingMonitor.IsTrackingLost);
    }

    // 예: [B 진단] 프레임 3(실패 0, 트래킹 끊김 0) 탐지 5 → 대상 2 → 크기 0, 지면 없음 2(샘플 벽 6·허공 2(가파름 1·평면 0)·광선 0), 엇갈림 0, 멂 0, 가까움 0 → 추적 0 | 트랙 임시 0·확정 0·Lost 0·배치 0 | 위험 0·주의 0·Stale 0
    // 배치된 트랙은 앞·옆 거리를 같이 남긴다. 복도는 앞 0~hallwayLength, 옆 ±hallwayHalfWidth다.
    private void LogDiagnostics()
    {
        if (onDeviceDetector == null || worldTracker == null) return;

        OnDeviceDetector.PipelineDiagnostics d = onDeviceDetector.TakeDiagnostics();
        DetectionFrameProcessor.StageCounts s = d.Stages;

        int tentative = 0, confirmed = 0, lost = 0, spawned = 0;
        foreach (WorldTrack t in worldTracker.GetAllTracks())
        {
            if (t.state == WorldTrackState.Tentative) tentative++;
            else if (t.state == WorldTrackState.Confirmed) confirmed++;
            else if (t.state == WorldTrackState.Lost) lost++;
            if (t.visualsSpawned) spawned++;
        }

        int imminent = 0, caution = 0, stale = 0;
        foreach (HazardEvent e in publisher.ActiveHazards)
        {
            if (e.Evidence == HazardEvidence.Stale) stale++;
            else if (e.Level == HazardLevel.Imminent) imminent++;
            else caution++;
        }

        StringBuilder sb = diagnosticsText;
        sb.Clear();
        sb.Append("[B 진단] ");
        if (!geoAnchorController.IsAnchored) sb.Append("위치 정렬 전이라 탐지 안 함 | ");
        sb.Append($"프레임 {d.Frames}(실패 {d.FailedFrames}, 트래킹 끊김 {d.TrackingLostFrames}) 탐지 {d.Results} → 대상 {s.Relevant}");
        // #155: 허공 중 "가파름"은 아래를 충분히 봤는데도 안 맞은 샘플이다. 많으면 지도 지형이 실제 땅과 어긋났다.
        // #155 2단계: 허공 중 "평면"은 지형 대신 바닥 높이 평면으로 위치를 찾은 샘플이다.
        sb.Append($" → 크기 {s.BoxSize}, 지면 없음 {s.NoGround}(샘플 벽 {d.WallSamples}·허공 {d.MissSamples}(가파름 {d.SteepMissSamples}·평면 {d.PlaneSamples})·광선 {d.NoRaySamples})");
        sb.Append($", 엇갈림 {s.Spread}, 멂 {s.TooFar}, 가까움 {s.TooNear} → 추적 {s.Accepted}");
        if (s.Accepted > 0) sb.Append($"(마지막 {s.LastAcceptedDistance:F1}m)");
        sb.Append($" | 트랙 임시 {tentative}·확정 {confirmed}·Lost {lost}·배치 {spawned}");
        sb.Append($" | 위험 {imminent}·주의 {caution}·Stale {stale}");
        sb.Append($" | Observed 기준 {worldTracker.StillLostTimeoutSeconds:F1}초·custom {worldTracker.CustomStillLostTimeoutSeconds:F1}초"); // #139

        Transform player = geoAnchorController.IsAnchored ? geoAnchorController.PlayerTransform : null;
        if (player != null)
        {
            // #155: 바닥 광선이 나가는 곳(Camera.main = GeoPlayer)에서 지도 지형까지 높이. 평평한 지형이면 늘 eyeHeight(약 1.5m)이고,
            // "없음"이면 발밑 지형이 비었다(범위 밖·타일 로딩). AR 카메라는 AR 세션 좌표라 지형과 높이를 비교할 수 없다(11/15 확인).
            // 실제 폰 높이는 AR 평면이 있을 때 "폰 높이(AR)"로 따로 남긴다. eyeHeight와 차이가 크면 그만큼 거리가 비율로 틀린다.
            float? terrainHeight = onDeviceDetector.HeightAboveTerrain(player.position);
            sb.Append(terrainHeight.HasValue ? $" | 발밑 지형 {terrainHeight.Value:F1}m" : " | 발밑 지형 없음");
            float? phoneHeight = onDeviceDetector.ArEyeHeight();
            sb.Append(phoneHeight.HasValue ? $" | 폰 높이(AR) {phoneHeight.Value:F2}m" : " | 폰 높이(AR) 없음");

            Vector3 forward = player.forward;
            forward.y = 0f;
            forward.Normalize();
            Vector3 right = player.right;
            right.y = 0f;
            right.Normalize();

            // 앞·옆은 폰 방향 기준이라 폰을 돌리면 바뀐다. 위험물이 제자리에 있는지는 월드 위치(x, z)로 본다(#72).
            // 위치는 스무딩된 트랙 위치이고, 측정은 스무딩 전 마지막 관측 위치다. 흔들림 크기는 측정으로 본다.
            sb.Append($" | 사용자 ({player.position.x:F1}, {player.position.z:F1}) 방향 {player.eulerAngles.y:F0}°");

            int listed = 0;
            foreach (WorldTrack t in worldTracker.GetAllTracks())
            {
                if (!t.visualsSpawned) continue;
                if (++listed > 3) break;
                Vector3 offset = t.position - player.position;
                sb.Append($" / {t.label}#{t.id} 앞 {Vector3.Dot(offset, forward):F1} 옆 {Vector3.Dot(offset, right):F1}m 위치 ({t.position.x:F1}, {t.position.z:F1}) 측정 ({t.lastMeasuredPosition.x:F1}, {t.lastMeasuredPosition.z:F1}) {(t.BehavesStatic ? "멈춤" : "이동")} 이력 {t.positionHistory.Count}");
            }
        }

        Debug.Log(sb.ToString());
    }

    void OnDisable()
    {
        publisher.ClearAll(HazardClearReason.SessionReset, Time.realtimeSinceStartupAsDouble);
    }
}
