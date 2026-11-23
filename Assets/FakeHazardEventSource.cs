using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// [개발용] 폰·탐지기 없이 HazardPresenter를 테스트하는 가짜 위험 이벤트 발행기.
/// IHazardEventSource를 구현해서, B의 실제 판정 대신 정해진 시나리오대로 HazardEvent를 낸다.
///
/// 화면 왼쪽에 시나리오 버튼과 지금 상태(활성 위험, 1등, 마지막 음성)가 뜬다.
/// 개발자 모드(DevModeToggle)일 때만 보이고, 씬에 DevModeToggle이 없으면 항상 보인다.
/// 가짜 대상마다 원기둥을 하나씩 만들어 HazardView에 등록하므로 깜빡임도 같이 확인할 수 있다.
/// </summary>
public class FakeHazardEventSource : MonoBehaviour, IHazardEventSource
{
    [SerializeField] private Transform player; // 비우면 GeoAnchorController.PlayerTransform, 없으면 메인 카메라
    [SerializeField] private HazardPresenter presenter; // 화면에 1등·마지막 음성을 보여줄 때 쓴다. 비우면 씬에서 찾는다
    [SerializeField] private float updateInterval = 0.2f; // Updated 이벤트를 보내는 주기 (실제 판정 주기 흉내)
    [SerializeField] private float eyeHeight = 1.6f; // GeoAnchorController가 없을 때만 쓴다. 있으면 실제 폰 높이(CurrentEyeHeight, #181)를 따른다

    public event Action<HazardEvent> HazardChanged;
    public IReadOnlyCollection<HazardEvent> ActiveHazards => lastEvents.Values;

    private class FakeHazard
    {
        public int id;
        public string label;
        public bool isStatic;
        public float bearing;        // 도, 오른쪽 +
        public float distance;       // m
        public float closingSpeed;   // m/s, 다가오면 +
        public float bearingRate;    // 도/초, 옆으로 지나가는 물체
        public float minDistance;    // 이 거리까지만 다가온다
        public Func<FakeHazard, HazardLevel> levelRule;
        public float lifetime = -1f; // 이 시간이 지나면 Resolved로 해제. 음수면 버튼으로 해제할 때까지 유지
        public float lostAt = -1f;   // 이 시간부터 안 보임(Lost)
        public float expireAt = -1f; // 이 시간에 TrackExpired로 해제
        public float age;
        public HazardEvidence evidence = HazardEvidence.Observed;
        public float staleSince = -1f;
        public HazardLevel level = HazardLevel.None;
        public PathSide pathSide = PathSide.OnPath; // 걷는 길 위인지 옆인지 (C-42, B #266과 같은 칸)
        public StairsDirection stairsDirection = StairsDirection.Unknown; // 계단이면 위쪽·아래쪽 (C-44, B #277과 같은 칸)
        public GameObject visual;
    }

    private readonly List<FakeHazard> hazards = new List<FakeHazard>();
    private readonly Dictionary<int, HazardEvent> lastEvents = new Dictionary<int, HazardEvent>();
    private int nextId = 1000000; // 실제 트랙 id(WorldTracker)는 1부터 늘어나므로 겹치지 않게 크게 띄운다
    private float nextUpdateTime;

    private DevModeToggle devModeToggle;
    private AppModeController appStatus;
    private bool devModeSearched;
    private GeoAnchorController geoAnchor;
    private bool geoSearched;

    // ---------- 시나리오 ----------

    private void ScenarioCarApproaching()
    {
        // 14m 앞에서 3m/s로 다가와 1m에서 멈췄다가 지나간다. 8m 안쪽부터 위험.
        Add(new FakeHazard
        {
            label = DetectionLabels.Car, bearing = 0f, distance = 14f, closingSpeed = 3f, minDistance = 1f,
            levelRule = h => h.distance <= 8f ? HazardLevel.Imminent : HazardLevel.Caution,
            lifetime = (14f - 1f) / 3f + 1.5f
        });
    }

    private void ScenarioPersonStopped()
    {
        Add(new FakeHazard
        {
            label = DetectionLabels.Person, isStatic = true, bearing = -25f, distance = 4f,
            levelRule = h => HazardLevel.Imminent
        });
    }

    private void ScenarioBicyclePassing()
    {
        // 오른쪽 앞에서 옆으로 지나가는 자전거. 다가오지 않으니 주의만.
        Add(new FakeHazard
        {
            label = DetectionLabels.Bicycle, bearing = 30f, distance = 6f, bearingRate = 15f,
            levelRule = h => HazardLevel.Caution, lifetime = 4f
        });
    }

    private void ScenarioThreePeople()
    {
        // 비프는 가장 가까운 3m 한 명만, 음성도 "사람 주의" 한 번만 나와야 한다.
        float[,] spots = { { -10f, 3f }, { 5f, 4f }, { 20f, 5f } };
        for (int i = 0; i < spots.GetLength(0); i++)
        {
            Add(new FakeHazard
            {
                label = DetectionLabels.Person, isStatic = true, bearing = spots[i, 0], distance = spots[i, 1],
                levelRule = h => HazardLevel.Imminent
            });
        }
    }

    private void ScenarioCarLost()
    {
        // 위험한 차가 2초 뒤 안 보이게 되고(Lost, 경고 유지), 4초에 추적이 끝난다(TrackExpired).
        Add(new FakeHazard
        {
            label = DetectionLabels.Car, bearing = 5f, distance = 6f, closingSpeed = 1f, minDistance = 2f,
            levelRule = h => HazardLevel.Imminent, lostAt = 2f, expireAt = 4f
        });
    }

    private void ScenarioInputStale()
    {
        // 탐지 입력이 끊긴 상황. 모두 Stale이 되고(비프 멈춤), 3초 뒤 InputUnavailable로 해제된다.
        foreach (var h in hazards)
        {
            if (h.staleSince < 0f) h.staleSince = h.age;
            h.evidence = HazardEvidence.Stale;
        }
    }

    private void ScenarioCrosswalk()
    {
        // 정면 5m 횡단보도 (C-30). B처럼 "주의"로 한 번 보내고 4초 뒤 해제한다.
        // 음성 "정면 5미터 횡단보도"가 한 번만 나오고, 비프·배너·바닥 원은 없어야 한다.
        Add(new FakeHazard
        {
            label = DetectionLabels.Crosswalk, isStatic = true, bearing = 0f, distance = 5f,
            levelRule = h => HazardLevel.Caution, lifetime = 4f
        });
    }

    private void ScenarioBollard()
    {
        // 정면 3m 볼라드 (C-34 3D 모델 확인용). 멈춘 고정물이라 위험이다.
        Add(new FakeHazard
        {
            label = DetectionLabels.Bollard, isStatic = true, bearing = 8f, distance = 3f,
            levelRule = h => HazardLevel.Imminent
        });
    }

    private void ScenarioSideCar()
    {
        // 오른쪽 옆에서 다가오는 차 (C-42 옆 안내). 깔때기 밖·네모 안이라 B처럼 '주의' + PathSide.Right로 보낸다.
        // 각도는 10°라 폰 방향 기준이면 "정면"이 되지만, PathSide로 "오른쪽 옆 자동차"라고 한 번만 말해야 한다. 진동은 없다.
        // 8초 안에 다시 누르면 같은 옆 안내라 "(안 함)" 로그만 남는다.
        // C-45: 2.5m/s로 다가와 기준(2.0m/s)을 넘고, 0.4초 넘게 연속이어야 해서 누르고 약 0.4초 뒤에 말한다.
        Add(new FakeHazard
        {
            label = DetectionLabels.Car, bearing = 10f, distance = 9f, closingSpeed = 2.5f, minDistance = 4f,
            levelRule = h => HazardLevel.Caution, pathSide = PathSide.Right, lifetime = 3f
        });
    }

    private void ScenarioStairsClimb()
    {
        // 계단 오르기 (C-43). 정면 4m 계단에 걸어서 다가가고(1.2m/s) 1m 앞에 계속 남는다(오르는 동안 다음 칸이 늘 앞에 있음).
        // "정면 4미터 위쪽 계단" → "바로 앞 위쪽 계단" → 5초 조용(비프·진동·음성 없음) → "바로 앞 위쪽 계단" → … 처럼 5초에 한 번만 알려야 한다.
        Add(new FakeHazard
        {
            label = DetectionLabels.Stairs, isStatic = true, bearing = 0f, distance = 4f, closingSpeed = 1.2f, minDistance = 1f,
            levelRule = h => HazardLevel.Imminent, lifetime = 16f, stairsDirection = StairsDirection.Up
        });
    }

    private void ScenarioStairsDown()
    {
        // 아래쪽 계단 (C-44, 11/22 지하도). B처럼 발밑 아래쪽 계단을 1.5m 앞에 놓고 첫 관측부터 위험으로 보낸다.
        // "바로 앞 아래쪽 계단" → 5초 조용 → 다시 … 이어야 한다.
        // ⑪(위쪽 계단)을 누르고 "바로 앞 위쪽 계단" 뒤 5초 조용한 중에 이것을 누르면, 방향이 달라서 기다리지 않고 바로 알려야 한다(육교).
        Add(new FakeHazard
        {
            label = DetectionLabels.Stairs, isStatic = true, bearing = 0f, distance = 1.4f, closingSpeed = 0.2f, minDistance = 1f,
            levelRule = h => HazardLevel.Imminent, lifetime = 12f, stairsDirection = StairsDirection.Down
        });
    }

    private void ClearAll()
    {
        for (int i = hazards.Count - 1; i >= 0; i--) Remove(hazards[i], HazardClearReason.Resolved);
    }

    // ---------- 동작 ----------

    void Update()
    {
        UpdatePanel();
        float dt = Time.deltaTime;
        bool sendUpdates = Time.time >= nextUpdateTime;
        if (sendUpdates) nextUpdateTime = Time.time + updateInterval;

        Transform origin = ResolvePlayer();

        for (int i = hazards.Count - 1; i >= 0; i--)
        {
            var h = hazards[i];
            h.age += dt;

            if (h.evidence != HazardEvidence.Stale)
            {
                h.distance = Mathf.Max(h.minDistance, h.distance - h.closingSpeed * dt);
                h.bearing += h.bearingRate * dt;
                if (h.lostAt >= 0f && h.age >= h.lostAt) h.evidence = HazardEvidence.Lost;
            }

            if (h.expireAt >= 0f && h.age >= h.expireAt) { Remove(h, HazardClearReason.TrackExpired); continue; }
            if (h.staleSince >= 0f && h.age - h.staleSince >= 3f) { Remove(h, HazardClearReason.InputUnavailable); continue; }
            if (h.lifetime >= 0f && h.age >= h.lifetime) { Remove(h, HazardClearReason.Resolved); continue; }

            UpdateVisual(h, origin);

            HazardLevel previous = h.level;
            h.level = h.levelRule(h);
            if (sendUpdates || h.level != previous) Emit(h, HazardChange.Updated, previous, HazardClearReason.None, origin);
        }
    }

    private void Add(FakeHazard h)
    {
        h.id = nextId++;
        if (h.minDistance <= 0f) h.minDistance = h.distance;
        h.level = h.levelRule(h);

        Transform origin = ResolvePlayer();
        h.visual = CreateVisual(h);
        UpdateVisual(h, origin);
        HazardView.Register(h.id, h.visual);

        hazards.Add(h);
        Emit(h, HazardChange.Raised, HazardLevel.None, HazardClearReason.None, origin);
    }

    private void Remove(FakeHazard h, HazardClearReason reason)
    {
        hazards.Remove(h);
        HazardLevel previous = h.level;
        h.level = HazardLevel.None;
        Emit(h, HazardChange.Cleared, previous, reason, ResolvePlayer());

        HazardView.Unregister(h.id);
        if (h.visual != null) Destroy(h.visual);
    }

    private void Emit(FakeHazard h, HazardChange change, HazardLevel previous, HazardClearReason reason, Transform origin)
    {
        double now = Time.realtimeSinceStartupAsDouble;
        bool observed = h.evidence == HazardEvidence.Observed;

        var e = new HazardEvent(
            h.id, change, h.level, previous, h.evidence, reason, h.label, h.isStatic,
            h.distance, h.bearing, h.closingSpeed,
            origin != null ? GroundPosition(h, origin) : (Vector3?)null,
            observed ? now : now - 0.5, now, h.pathSide, h.stairsDirection);

        if (change == HazardChange.Cleared) lastEvents.Remove(h.id);
        else lastEvents[h.id] = e;

        HazardChanged?.Invoke(e);
    }

    private Vector3 GroundPosition(FakeHazard h, Transform origin)
    {
        Vector3 forward = origin.forward;
        forward.y = 0f;
        forward.Normalize();
        Vector3 dir = Quaternion.Euler(0f, h.bearing, 0f) * forward;
        Vector3 pos = origin.position + dir * h.distance;
        pos.y = origin.position.y - (geoAnchor != null ? geoAnchor.CurrentEyeHeight : eyeHeight); // 바닥 원(HazardFloorView)과 같은 높이 (C-27)
        return pos;
    }

    private GameObject CreateVisual(FakeHazard h)
    {
        var obj = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        obj.name = $"Fake_{h.label}_{h.id}";
        Destroy(obj.GetComponent<Collider>()); // 지형 레이캐스트에 걸리지 않게

        float height = h.label == DetectionLabels.Car ? 1.5f : h.label == DetectionLabels.Person ? 1.7f : h.label == DetectionLabels.Crosswalk ? 0.02f : 1.2f;
        float diameter = h.label == DetectionLabels.Car ? 1.8f : h.label == DetectionLabels.Crosswalk ? 3f : 0.6f; // 횡단보도는 바닥에 얇고 넓게
        obj.transform.localScale = new Vector3(diameter, height / 2f, diameter); // 기본 원기둥은 높이 2

        obj.GetComponent<Renderer>().material.color = new Color(0.2f, 0.4f, 1f); // 라벨 색 역할 (파랑)
        return obj;
    }

    private void UpdateVisual(FakeHazard h, Transform origin)
    {
        if (h.visual == null || origin == null) return;
        Vector3 ground = GroundPosition(h, origin);
        h.visual.transform.position = ground + Vector3.up * h.visual.transform.localScale.y; // 원기둥 바닥이 땅에 닿게
    }

    // 앵커링 전에는 메인 카메라를 쓰다가, 앵커링이 끝나면 GeoPlayer 기준으로 바뀐다 (대체값을 저장해두지 않음)
    private Transform ResolvePlayer()
    {
        if (player != null) return player;

        if (!geoSearched)
        {
            geoAnchor = FindAnyObjectByType<GeoAnchorController>();
            geoSearched = true;
        }
        if (geoAnchor != null && geoAnchor.IsAnchored) return geoAnchor.PlayerTransform;
        return Camera.main != null ? Camera.main.transform : null;
    }

    // ---------- 화면 ----------

    // A-26: OnGUI(회색 기본 버튼) 대신 uGUI 진회색 판. 처음 보일 때 한 번 만들고, 상태 글자는 초당 StatusRefreshHz번만 바꾼다.
    // 예전 OnGUI는 매 프레임 레이아웃을 두 번 돌고 상태 문자열을 매 프레임 새로 만들었다.
    private const float PanelLeft = 24f;
    private const float PanelWidth = 470f;
    private const float RowHeight = 72f;
    private const float RowGap = 10f;
    private const float PanelPadding = 18f;
    private const float StatusHeight = 250f;
    private const float StatusRefreshHz = 5f;

    private Canvas panelCanvas;
    private TMPro.TextMeshProUGUI statusText;
    private float nextStatusTime;
    private readonly System.Text.StringBuilder statusBuilder = new System.Text.StringBuilder(256);

    private void UpdatePanel()
    {
        bool show = ShouldShowPanel();
        if (show && panelCanvas == null) BuildPanel();
        if (panelCanvas == null) return;
        if (panelCanvas.gameObject.activeSelf != show) panelCanvas.gameObject.SetActive(show);
        if (!show || Time.unscaledTime < nextStatusTime) return;
        nextStatusTime = Time.unscaledTime + 1f / StatusRefreshHz;
        statusText.text = BuildStatus();
    }

    private void BuildPanel()
    {
        panelCanvas = DevPanelUi.CreateOverlayCanvas("DevScenarioPanel", transform, 5, interactive: true);
        var font = DarkUiTheme.FindKoreanFont();

        var rows = new (string number, string label, UnityEngine.Events.UnityAction action, bool outline)[]
        {
            ("1", "정면 자동차가 다가옴", ScenarioCarApproaching, false),
            ("2", "왼쪽 앞 사람이 멈춰 있음", ScenarioPersonStopped, false),
            ("3", "오른쪽 자전거가 지나감 (주의)", ScenarioBicyclePassing, false),
            ("4", "사람 3명이 동시에", ScenarioThreePeople, false),
            ("5", "차가 안 보이게 됨 → 추적 끝", ScenarioCarLost, false),
            ("6", "탐지 입력 끊김", ScenarioInputStale, false),
            ("8", "정면 횡단보도 (안내)", ScenarioCrosswalk, false),
            ("9", "정면 볼라드", ScenarioBollard, false),
            ("10", "옆에서 차가 다가옴 (옆 안내)", ScenarioSideCar, false), // 버튼 폭에 맞게 짧게. 음성은 "오른쪽 옆 자동차"
            ("11", "계단 오르기 (5초마다 안내)", ScenarioStairsClimb, false),
            ("12", "아래쪽 계단 (지하도)", ScenarioStairsDown, false),
            ("", "모두 해제", ClearAll, true),
        };

        const float titleHeight = 56f;
        float listHeight = rows.Length * (RowHeight + RowGap);
        float height = PanelPadding + titleHeight + listHeight + StatusHeight + PanelPadding;
        // 왼쪽 위 구석(개발자 모드 전환 영역)과 위 배너를 피해서, 화면 높이의 22% 아래에서 시작한다(예전과 같은 자리)
        float top = DevPanelUi.ReferenceResolution.y * 0.22f;
        var panel = DevPanelUi.CreatePanel("Panel", panelCanvas.transform, new Vector2(0f, 1f), new Vector2(PanelLeft, -top),
            new Vector2(PanelWidth, height));

        DevPanelUi.CreateTopText(panel.transform, font, "Title", PanelPadding, titleHeight, 26f, UiTheme.TextSecondary, PanelPadding + 6f)
            .text = "시나리오";

        float y = PanelPadding + titleHeight;
        foreach (var row in rows)
        {
            DevPanelUi.CreateRowButton(panel.transform, font, row.number, row.label, y, RowHeight, PanelPadding, row.outline, row.action);
            y += RowHeight + RowGap;
        }

        statusText = DevPanelUi.CreateTopText(panel.transform, font, "Status", y + 8f, StatusHeight - 8f, 24f, UiTheme.TextSecondary,
            PanelPadding + 6f);
        statusText.textWrappingMode = TMPro.TextWrappingModes.Normal;
        statusText.overflowMode = TMPro.TextOverflowModes.Truncate;
        statusText.lineSpacing = 4f;
        nextStatusTime = 0f;
    }

    private string BuildStatus()
    {
        if (presenter == null) presenter = FindAnyObjectByType<HazardPresenter>();
        HazardEvent? top = presenter != null ? presenter.CurrentTop : null;

        var sb = statusBuilder;
        sb.Clear();
        sb.Append("활성 위험 ").Append(hazards.Count).Append("개\n");
        foreach (var hz in hazards)
        {
            bool isTop = top.HasValue && top.Value.TrackId == hz.id;
            string level = hz.level == HazardLevel.Imminent ? "위험" : hz.level == HazardLevel.Caution ? "주의" : "없음";
            sb.Append(isTop ? "<color=#FAFAFA>> " : "   ") // 1등(지금 안내하는 대상)은 흰 글씨
              .Append(HazardPresenter.GetSpokenTarget(hz.label, hz.stairsDirection)).Append(' ').Append(level).Append(' ')
              .Append(hz.distance.ToString("F1")).Append("m ").Append(hz.bearing.ToString("F0")).Append("° ").Append(hz.evidence);
            if (hz.pathSide != PathSide.OnPath) sb.Append(hz.pathSide == PathSide.Left ? " 왼쪽 옆" : " 오른쪽 옆");
            if (isTop) sb.Append("</color>");
            sb.Append('\n');
        }
        sb.Append("마지막 음성: ").Append(presenter != null ? presenter.LastSpoken : "(HazardPresenter 없음)").Append('\n');
        if (presenter != null && top.HasValue)
            sb.Append("비프 좌우: ").Append(presenter.CurrentPan.ToString("+0.00;-0.00;0.00")).Append(" (- 왼쪽 / + 오른쪽)");
        return sb.ToString();
    }

    // 개발자 모드일 때만, 그리고 로딩이 끝난 뒤에만 보인다 (로딩 중에는 안내 글씨를 가리고, 가짜 위험을 만들어도 위치가 맞지 않음)
    private bool ShouldShowPanel()
    {
        if (!devModeSearched)
        {
            devModeToggle = FindAnyObjectByType<DevModeToggle>();
            appStatus = FindAnyObjectByType<AppModeController>();
            devModeSearched = true;
        }
        if (appStatus != null && !appStatus.IsLoadingDone) return false;
        return devModeToggle == null || DevModeToggle.IsOn;
    }
}
