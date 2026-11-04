using System;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

/// <summary>
/// AR 트래킹이 끊겼는지 판단한다. 계약(AppPhase.TrackingLost, C-1의 E3)에서 A가 맡기로 한 부분이다.
/// 안내는 AppModeController(C)가, 판정을 Stale로 처리하는 것은 B가 이 값을 보고 한다.
///
/// 앱 시작 때 스스로 생성되므로 씬을 수정할 필요가 없다.
/// 시야가 잠깐 가려져도 끊긴 것으로 치지 않도록 일정 시간 이어질 때만 끊긴 것으로 본다.
/// 트래킹이 약한 상태(Limited)는 위치를 계속 주므로 끊긴 것으로 보지 않는다.
/// </summary>
public class ArTrackingMonitor : MonoBehaviour
{
    // 임시 값이다. 폰에서 실제 끊김을 본 뒤에 정한다.
    private const float LostAfterSeconds = 3f;

    private static ArTrackingMonitor instance;

    /// <summary>지금 트래킹이 끊긴 상태인지. 처음 트래킹이 잡히기 전(로딩 중)에는 false다.</summary>
    public static bool IsTrackingLost => instance != null && instance.detector.IsLost;

    /// <summary>끊김 상태가 바뀔 때 호출된다. true면 끊김, false면 다시 잡힘.</summary>
    public static event Action<bool> TrackingLostChanged;

    private readonly TrackingLossDetector detector = new TrackingLossDetector(LostAfterSeconds);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void CreateOnStartup()
    {
        var host = new GameObject("ArTrackingMonitor");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<ArTrackingMonitor>();
    }

    void Update()
    {
        bool wasLost = detector.IsLost;
        bool lost = detector.Update(ARSession.state == ARSessionState.SessionTracking, Time.realtimeSinceStartup);
        if (lost == wasLost) return;

        // 폰 확인용: 끊긴 이유와 시간을 보고 LostAfterSeconds를 정한다.
        Debug.Log(lost ? $"[ArTrackingMonitor] 트래킹 끊김: {ARSession.notTrackingReason}" : "[ArTrackingMonitor] 트래킹 다시 잡힘");
        TrackingLostChanged?.Invoke(lost);
    }

    // 앱을 내렸다 올리면 멈춰 있던 시간이 끊긴 시간으로 잡히지 않게 다시 잰다. 돌아와서 계속 끊겨 있으면 그때부터 센다.
    void OnApplicationPause(bool paused)
    {
        if (!paused) detector.RestartTimer();
    }
}

/// <summary>트래킹 여부와 시각을 받아 끊김을 판단한다. AR과 시간을 밖에서 받으므로 폰 없이 테스트할 수 있다.</summary>
public sealed class TrackingLossDetector
{
    private readonly float lostAfterSeconds;
    private bool hasTracked;
    private float? notTrackingSince;

    public TrackingLossDetector(float lostAfterSeconds)
    {
        this.lostAfterSeconds = lostAfterSeconds;
    }

    public bool IsLost { get; private set; }

    public bool Update(bool tracking, float now)
    {
        if (tracking)
        {
            hasTracked = true;
            notTrackingSince = null;
            IsLost = false;
        }
        else if (hasTracked)
        {
            if (!notTrackingSince.HasValue) notTrackingSince = now;
            if (now - notTrackingSince.Value >= lostAfterSeconds) IsLost = true;
        }
        return IsLost;
    }

    /// <summary>끊긴 상태는 그대로 두고, 아직 끊겼다고 보기 전이면 시간을 처음부터 다시 잰다.</summary>
    public void RestartTimer()
    {
        notTrackingSince = null;
    }
}
