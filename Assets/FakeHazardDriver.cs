#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;

/// <summary>
/// B-3: 에디터 재생 중에 키보드로 가짜 위험을 만들고 사용자를 움직인다. 씬을 고치지 않도록 스스로 생성된다.
///   1 다가오는 차 / 2 멈춘 차 / 3 옆으로 지나가는 차 / 4 서 있는 사람 / 5 볼라드 / 0 전부 지우기
///   W·S 앞뒤 이동, A·D 회전, Shift 빠르게
/// 모델과 raycast를 건너뛰고 WorldTracker에 위치를 바로 넣는다. 그 뒤의 판정과 경고는 실제 코드 그대로 돈다.
/// </summary>
public class FakeHazardDriver : MonoBehaviour
{
    private const float ObservationInterval = 0.3f; // OnDeviceDetector.inferInterval과 같은 주기
    private const float WalkSpeed = 1.4f;
    private const float SprintMultiplier = 3f;
    private const float TurnDegreesPerSecond = 60f;
    private const float FallbackEyeHeight = 1.6f;

    private class Running
    {
        public FakeHazardScenario Scenario;
        public float StartTime;
    }

    private readonly List<Running> running = new List<Running>();
    private OnDeviceDetector detector;
    private GeoAnchorController anchor;
    private float nextObservationTime;
    private bool announced;
    private bool trackedPoseDisabled;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateOnPlay()
    {
        OnDeviceDetector found = FindAnyObjectByType<OnDeviceDetector>(FindObjectsInactive.Include);
        if (found == null) return;

        var host = new GameObject("FakeHazardDriver");
        var driver = host.AddComponent<FakeHazardDriver>();
        driver.detector = found;
        driver.anchor = FindAnyObjectByType<GeoAnchorController>(FindObjectsInactive.Include);
    }

    void Update()
    {
        if (detector == null || anchor == null || !anchor.IsAnchored) return;

        if (!announced)
        {
            announced = true;
            Debug.Log("[FakeHazardDriver] 1 다가오는 차, 2 멈춘 차, 3 옆으로 지나가는 차, 4 서 있는 사람, 5 볼라드, 0 지우기 / W·S 이동, A·D 회전, Shift 빠르게");
        }

        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            HandleScenarioKeys(keyboard);
            HandleMovement(keyboard);
        }

        if (Time.time >= nextObservationTime)
        {
            nextObservationTime = Time.time + ObservationInterval;
            FeedObservations();
        }
    }

    private void HandleScenarioKeys(Keyboard keyboard)
    {
        if (keyboard.digit1Key.wasPressedThisFrame) StartScenario(FakeHazardScenario.ApproachingCar);
        if (keyboard.digit2Key.wasPressedThisFrame) StartScenario(FakeHazardScenario.StoppedCar);
        if (keyboard.digit3Key.wasPressedThisFrame) StartScenario(FakeHazardScenario.SidePassingCar);
        if (keyboard.digit4Key.wasPressedThisFrame) StartScenario(FakeHazardScenario.StoppedPerson);
        if (keyboard.digit5Key.wasPressedThisFrame) StartScenario(FakeHazardScenario.Bollard);
        if (keyboard.digit0Key.wasPressedThisFrame) ClearAll();
    }

    private void StartScenario(Func<Vector3, Vector3, FakeHazardScenario> create)
    {
        Transform player = anchor.PlayerTransform;
        Vector3 forward = Vector3.ProjectOnPlane(player.forward, Vector3.up).normalized;
        FakeHazardScenario scenario = create(player.position, forward);

        running.Add(new Running { Scenario = scenario, StartTime = Time.time });
        Debug.Log($"[FakeHazardDriver] 시작: {scenario.Name}");
    }

    private void FeedObservations()
    {
        Transform player = anchor.PlayerTransform;
        WorldTracker tracker = detector.GetWorldTracker();

        for (int i = running.Count - 1; i >= 0; i--)
        {
            Running item = running[i];
            float elapsed = Time.time - item.StartTime;
            if (item.Scenario.IsFinished(elapsed))
            {
                running.RemoveAt(i);
                continue;
            }

            string label = item.Scenario.Label;
            Vector3 position = OnGround(item.Scenario.PositionAt(elapsed), player);
            detector.MarkInputAlive(); // 탐지기를 거치지 않으므로 입력이 끊긴 것으로 보이지 않게 한다
            var (track, _) = tracker.Update(label, position, ObstaclePlacer.IsStaticClass(label), player.position);
            ObstaclePlacer.ApplyTrackVisuals(track, label, detector.CylinderPrefab, player);
        }
    }

    // 실제 탐지처럼 바닥 위치를 넣는다. 지도 지면이 아직 없으면 눈높이만큼 내린 값을 쓴다.
    private static Vector3 OnGround(Vector3 position, Transform player)
    {
        int mask = ~LayerMask.GetMask("SpawnedHazards");
        Vector3 above = new Vector3(position.x, player.position.y + 50f, position.z);
        if (Physics.Raycast(above, Vector3.down, out RaycastHit hit, 100f, mask)) return hit.point;

        position.y = player.position.y - FallbackEyeHeight;
        return position;
    }

    private void ClearAll()
    {
        running.Clear();

        WorldTracker tracker = detector.GetWorldTracker();
        foreach (WorldTrack track in new List<WorldTrack>(tracker.GetAllTracks()))
        {
            HazardView.Unregister(track.id);
            if (track.instance != null) Destroy(track.instance);
            if (track.labelObj != null) Destroy(track.labelObj);
            tracker.RemoveTrack(track);
        }
        Debug.Log("[FakeHazardDriver] 전부 지움");
    }

    // AR 카메라를 직접 움직이면 GeoAnchorController가 폰을 들고 걸을 때와 같은 경로로 사용자를 옮긴다.
    private void HandleMovement(Keyboard keyboard)
    {
        Transform tracker = anchor.ArTracker;
        if (tracker == null) return;

        float move = (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f);
        float turn = (keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f);
        if (move == 0f && turn == 0f) return;

        DisableTrackedPoseOnce(tracker);

        float speed = WalkSpeed * (keyboard.leftShiftKey.isPressed ? SprintMultiplier : 1f);
        Vector3 forward = Vector3.ProjectOnPlane(tracker.forward, Vector3.up).normalized;
        tracker.position += forward * (move * speed * Time.deltaTime);
        tracker.Rotate(Vector3.up, turn * TurnDegreesPerSecond * Time.deltaTime, Space.World);
    }

    // 에디터에는 AR 입력이 없는데 TrackedPoseDriver가 위치를 덮어쓸 수 있어서, 처음 움직일 때 끈다.
    private void DisableTrackedPoseOnce(Transform tracker)
    {
        if (trackedPoseDisabled) return;
        trackedPoseDisabled = true;

        TrackedPoseDriver driver = tracker.GetComponent<TrackedPoseDriver>();
        if (driver != null) driver.enabled = false;
    }
}
#endif
