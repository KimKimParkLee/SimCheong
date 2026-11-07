using System;
using System.Collections.Generic;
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
        if (!geoAnchorController.IsAnchored) return;

        double realtimeNow = Time.realtimeSinceStartupAsDouble;
        publisher.ObservedMaxAgeSeconds = worldTracker.StillLostTimeoutSeconds;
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

    void OnDisable()
    {
        publisher.ClearAll(HazardClearReason.SessionReset, Time.realtimeSinceStartupAsDouble);
    }
}
