using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// 매 프레임, 스폰된 모든 트랙의 위험 판정을 HazardEvaluator에서 받아
/// 그에 맞는 경고(깜빡임/비프음/TTS)를 켜고 끄는 역할. 판정 기준은 HazardEvaluator를 본다.
/// </summary>
public class HazardWarningManager : MonoBehaviour
{
    [SerializeField] private HallwayVisualizer hallwayVisualizer;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private OnDeviceDetector onDeviceDetector;

    // "복도" - 사용자 정면 기준, 앞으로 hallwayLength만큼, 좌우로 hallwayHalfWidth씩의 직사각형 영역.
    // 이 안에 들어온 물체만 "충돌 가능성이 있다"고 간주한다.
    [SerializeField] private float hallwayLength = 15f;
    [SerializeField] private float hallwayHalfWidth = 2f;

    [SerializeField] private float staticImminentDistance = 5f; // 정적 물체는 복도 안 + 이 거리 이내여야 긴박 판정
    [SerializeField] private float imminentReleaseHoldSeconds = 1f; // 긴박 판정이 풀릴 때 이 시간만큼 유지 (HazardEvaluator.ApplyImminentHold)

    private WorldTracker worldTracker;

    // 이번 프레임에 "긴박(빨강)" 상태인 트랙 id 집합. 매 프레임 갱신해서, 지난 프레임엔
    // 긴박했는데 이번엔 아닌 트랙을 찾아 깜빡임을 꺼주는 데 쓰인다.
    private HashSet<int> currentlyImminentIds = new HashSet<int>();

    // 같은 라벨의 TTS가 너무 자주 반복되지 않도록 하는 쿨다운. 트랙 id가 아니라 라벨
    // 단위로 관리하는 이유는, 게이팅 실패로 트랙 id가 자주 바뀌는 상황에서도 안정적으로
    // 작동해야 하기 때문 (id 기반이면 새 트랙이 생길 때마다 쿨다운이 무의미해짐).
    private Dictionary<string, float> lastTtsTimeByLabel = new Dictionary<string, float>();
    private const float ttsGlobalCooldown = 4f;

    void Start()
    {
        worldTracker = onDeviceDetector.GetWorldTracker();
    }

    void Update()
    {
        if (!geoAnchorController.IsAnchored) return;

        Transform player = geoAnchorController.PlayerTransform;
        bool anyImminentNow = false;
        HashSet<int> stillImminentIds = new HashSet<int>();

        foreach (var track in worldTracker.GetAllTracks())
        {
            if (track.instance == null) continue; // 아직 화면에 안 나타난(확신 후 배치 대기 중인) 트랙은 판단 대상 아님

            HazardDecision evaluated = HazardEvaluator.Evaluate(track, player, hallwayLength, hallwayHalfWidth, staticImminentDistance);
            switch (HazardEvaluator.ApplyImminentHold(track, evaluated, Time.time, imminentReleaseHoldSeconds))
            {
                case HazardDecision.Imminent:
                    anyImminentNow = true;
                    stillImminentIds.Add(track.id);
                    HandleImminent(track, player, isNewlyImminent: !currentlyImminentIds.Contains(track.id));
                    break;
                case HazardDecision.LowTone:
                    HandleLowTone(track, player);
                    break;
                default:
                    StopAll(track);
                    break;
            }
        }

        // 지난 프레임엔 긴박 상태였는데 이번 프레임엔 그 집합에서 빠진 트랙들 -> 깜빡임 해제
        // (HandleLowTone/StopAll이 알아서 각자 상태를 갱신하므로, 여기서는 "긴박 -> 비긴박"
        //  전환 시점의 깜빡임 정지만 별도로 처리한다)
        foreach (var id in currentlyImminentIds)
        {
            if (!stillImminentIds.Contains(id))
            {
                var t = worldTracker.GetAllTracks().Find(x => x.id == id);
                if (t != null && t.instance != null)
                {
                    var blink = t.instance.GetComponent<BlinkWarning>();
                    if (blink != null) blink.StopBlinking();
                }
            }
        }

        currentlyImminentIds = stillImminentIds;

        // 복도 자체의 색(평소 노랑 / 경고 시 주황)도, "지금 긴박한 게 하나라도 있는지"로 결정
        if (hallwayVisualizer != null)
        {
            hallwayVisualizer.SetWarningState(anyImminentNow);
        }
    }

    // 긴박(빨강) 상태 처리: 새로 진입한 순간에만 TTS + 깜빡임 시작을 트리거하고,
    // 매 프레임 비프음은 계속 갱신한다 (거리에 따라 간격이 촘촘해지는 효과를 위해).
    private void HandleImminent(WorldTrack track, Transform player, bool isNewlyImminent)
    {
        if (isNewlyImminent)
        {
            var blink = track.instance.GetComponent<BlinkWarning>();
            if (blink != null) blink.StartBlinking(); // 인자 없이 호출 시 기본 빨강

            bool canSpeak = !lastTtsTimeByLabel.ContainsKey(track.label) ||
                             Time.time - lastTtsTimeByLabel[track.label] > ttsGlobalCooldown;
            if (canSpeak)
            {
                string spokenLabel = GetSpokenLabel(track.label);
                TTSBridge.Speak($"{spokenLabel} 주의");
                lastTtsTimeByLabel[track.label] = Time.time;
            }
        }

        var beeper = track.instance.GetComponent<HazardBeeper>();
        if (beeper == null) beeper = track.instance.AddComponent<HazardBeeper>();
        float dist = Vector3.Distance(track.instance.transform.position, player.position);
        beeper.UpdateBeeping(dist, inHallway: true); // true = 후진 비프음 스타일(거리 따라 촘촘해짐)
    }

    // 낮은 톤(주황) 상태 처리: TTS나 강한 깜빡임 없이, 존재감만 은은하게 전달한다.
    private void HandleLowTone(WorldTrack track, Transform player)
    {
        var blink = track.instance.GetComponent<BlinkWarning>();
        if (blink != null) blink.StartBlinking(new Color(1f, 0.6f, 0f)); // 빨강과 명확히 구분되는 주황

        var beeper = track.instance.GetComponent<HazardBeeper>();
        if (beeper == null) beeper = track.instance.AddComponent<HazardBeeper>();
        float dist = Vector3.Distance(track.instance.transform.position, player.position);
        beeper.UpdateBeeping(dist, inHallway: false); // false = 느긋한 고정 간격의 저음
    }

    private void StopAll(WorldTrack track)
    {
        var beeper = track.instance.GetComponent<HazardBeeper>();
        if (beeper != null) beeper.StopBeeping();

        var blink = track.instance.GetComponent<BlinkWarning>();
        if (blink != null) blink.StopBlinking();
    }

    // TTS 출력 시, AI 라벨을 한국어로 변환. (라벨은 영어지만, TTS는 한국어로 안내)
    private string GetSpokenLabel(string label)
    {
        switch (label)
        {
            case "car": return "자동차";
            case "truck": return "트럭";
            case "bus": return "버스";
            case "person": return "사람";
            case "bicycle": case "Bike": case "motorcycle": return "자전거";
            case "Bollard": return "볼라드";
            case "Stairs": return "계단";
            default: return "장애물";
        }
    }
}