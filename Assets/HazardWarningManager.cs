using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// SimCheong의 "결정 엔진" - 매 프레임, 스폰된 모든 트랙에 대해 위험도를 판단하고
/// 그에 맞는 경고(깜빡임/비프음/TTS)를 켜고 끄는 역할.
///
/// 핵심 원칙: "복도 안에 있다"는 사실 자체는 위험 신호가 아니다.
///   - 정적 물체는 복도 안 + 가까움(5m 이내)일 때만 진짜 위험.
///   - 동적 물체는 복도 안에 있어도, 나에게 다가오는 중일 때만 진짜 위험.
///     그냥 스쳐 지나가는 차까지 매번 강하게 경고하면 사용자 피로도만 커진다는 판단에서
///     나온 구조 - "복도 안" + "다가옴" 두 조건을 모두 만족해야 비로소 긴박 상태(HandleImminent)가 된다.
///   - 다가오지 않는 동적 물체(스쳐 지나가거나, 복도로 다가올 궤적이지만 아직 안 들어옴)는
///     낮은 톤(HandleLowTone)으로 "존재만 알림" 수준으로 처리한다.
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

            bool inHallway = IsInHallway(track.position, player);
            bool isStatic = ObstaclePlacer.IsStaticClass(track.label);

            if (isStatic)
            {
                // 정적 물체: "복도 안 + 가까움" 두 조건이 곧 위험 판정. 다가오는지 따질 필요가 없다
                // (안 움직이니까) - 대신 사용자가 그 자리로 다가가고 있는 셈이므로 거리로만 판단.
                float dist = Vector3.Distance(track.position, player.position);
                bool isImminent = inHallway && dist <= staticImminentDistance;

                if (isImminent)
                {
                    anyImminentNow = true;
                    stillImminentIds.Add(track.id);
                    HandleImminent(track, player, isNewlyImminent: !currentlyImminentIds.Contains(track.id));
                }
                else
                {
                    StopAll(track);
                }
            }
            else // 동적
            {
                bool approaching = IsApproaching(track, player);
                bool nearHallway = inHallway || IsApproachingHallway(track, player);

                if (inHallway && approaching)
                {
                    // "복도 안"이면서 "나에게 다가오는 중"일 때만 진짜 위험 - 두 조건 다 필요
                    anyImminentNow = true;
                    stillImminentIds.Add(track.id);
                    HandleImminent(track, player, isNewlyImminent: !currentlyImminentIds.Contains(track.id));
                }
                else if (nearHallway)
                {
                    // 복도 안이지만 안 다가옴(스쳐 지나감) / 복도 밖이지만 궤적상 다가올 수 있음
                    // - 두 경우 모두 "낮은 톤으로 존재만 알림" 수준으로 통일 처리
                    HandleLowTone(track, player);
                }
                else
                {
                    StopAll(track);
                }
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

    // 최근 위치 이력(최대 5개, WorldTracker가 관리) 중 가장 오래된 것과 가장 최신 것을 비교해,
    // 플레이어와의 거리가 실제로 줄어들고 있는지를 판단한다. 0.2m의 여유값은 관측 노이즈로
    // 인한 미세한 거리 변화를 "다가옴"으로 오판하지 않기 위한 완충.
    private bool IsApproaching(WorldTrack track, Transform player)
    {
        if (track.positionHistory.Count < 2) return false;

        Vector3 oldest = track.positionHistory[0];
        Vector3 newest = track.positionHistory[track.positionHistory.Count - 1];

        float distOld = Vector3.Distance(oldest, player.position);
        float distNew = Vector3.Distance(newest, player.position);

        return distNew < distOld - 0.2f;
    }

    // 지금은 복도 밖에 있는 동적 물체가, 최근 이동 방향을 그대로 5m 더 연장했을 때
    // 복도 안에 들어오는지를 미리 내다본다. 이걸로 "아직 안 보이지만 곧 다가올 차"를
    // 복도 진입 전에 미리 낮은 톤으로 알릴 수 있다.
    private bool IsApproachingHallway(WorldTrack track, Transform player)
    {
        if (track.positionHistory.Count < 2) return false;

        Vector3 oldest = track.positionHistory[0];
        Vector3 newest = track.positionHistory[track.positionHistory.Count - 1];
        Vector3 movement = newest - oldest;

        if (movement.magnitude < 0.3f) return false; // 거의 안 움직였으면 방향 자체가 무의미

        Vector3 dir = movement.normalized;
        Vector3 projectedPos = newest + dir * 5f;

        return IsInHallway(projectedPos, player);
    }

    // 월드 좌표 하나가, 사용자 정면 기준 복도(사각형) 안에 있는지 판정.
    // 사용자의 forward/right를 기준 축으로 삼아, 그 좌표를 "앞으로 얼마나, 옆으로 얼마나"인지로
    // 투영(Dot product)한 뒤, 그 값이 복도의 길이/폭 범위 안인지 확인하는 방식.
    private bool IsInHallway(Vector3 worldPos, Transform player)
    {
        Vector3 offset = worldPos - player.position;

        Vector3 forward = player.forward;
        forward.y = 0f; // 위아래 기울기는 무시 - 평면상의 복도이므로
        forward.Normalize();

        Vector3 right = player.right;
        right.y = 0f;
        right.Normalize();

        float forwardDist = Vector3.Dot(offset, forward);
        float sideDist = Vector3.Dot(offset, right);

        if (forwardDist < 0f || forwardDist > hallwayLength) return false; // 뒤에 있거나 너무 멀면 제외
        if (Mathf.Abs(sideDist) > hallwayHalfWidth) return false; // 좌우 폭을 벗어나면 제외

        return true;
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