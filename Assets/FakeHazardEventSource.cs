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
        public GameObject visual;
    }

    private readonly List<FakeHazard> hazards = new List<FakeHazard>();
    private readonly Dictionary<int, HazardEvent> lastEvents = new Dictionary<int, HazardEvent>();
    private int nextId = 1000000; // 실제 트랙 id(WorldTracker)는 1부터 늘어나므로 겹치지 않게 크게 띄운다
    private float nextUpdateTime;

    private GUIStyle buttonStyle;
    private GUIStyle labelStyle;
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

    private void ClearAll()
    {
        for (int i = hazards.Count - 1; i >= 0; i--) Remove(hazards[i], HazardClearReason.Resolved);
    }

    // ---------- 동작 ----------

    void Update()
    {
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
            observed ? now : now - 0.5, now);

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

    void OnGUI()
    {
        if (!ShouldShowPanel()) return;

        if (buttonStyle == null)
        {
            buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 22 };
            labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, normal = { textColor = Color.white } };
        }

        // 왼쪽 위 구석(개발자 모드 전환 영역)을 피해서 조금 아래에서 시작한다
        float x = 20f, y = Screen.height * 0.22f, w = 420f, h = 52f, gap = 8f;
        GUI.Box(new Rect(x - 10f, y - 10f, w + 20f, 9 * (h + gap) + 250f), "");

        if (GUI.Button(new Rect(x, y, w, h), "① 정면 자동차가 다가옴", buttonStyle)) ScenarioCarApproaching(); y += h + gap;
        if (GUI.Button(new Rect(x, y, w, h), "② 왼쪽 앞 사람이 멈춰 있음", buttonStyle)) ScenarioPersonStopped(); y += h + gap;
        if (GUI.Button(new Rect(x, y, w, h), "③ 오른쪽 자전거가 지나감 (주의)", buttonStyle)) ScenarioBicyclePassing(); y += h + gap;
        if (GUI.Button(new Rect(x, y, w, h), "④ 사람 3명이 동시에", buttonStyle)) ScenarioThreePeople(); y += h + gap;
        if (GUI.Button(new Rect(x, y, w, h), "⑤ 차가 안 보이게 됨 → 추적 끝", buttonStyle)) ScenarioCarLost(); y += h + gap;
        if (GUI.Button(new Rect(x, y, w, h), "⑥ 탐지 입력 끊김", buttonStyle)) ScenarioInputStale(); y += h + gap;
        if (GUI.Button(new Rect(x, y, w, h), "⑦ 모두 해제", buttonStyle)) ClearAll(); y += h + gap;
        if (GUI.Button(new Rect(x, y, w, h), "⑧ 정면 횡단보도 (안내)", buttonStyle)) ScenarioCrosswalk(); y += h + gap;
        if (GUI.Button(new Rect(x, y, w, h), "⑨ 정면 볼라드", buttonStyle)) ScenarioBollard(); y += h + gap;

        if (presenter == null) presenter = FindAnyObjectByType<HazardPresenter>();
        HazardEvent? top = presenter != null ? presenter.CurrentTop : null;

        string status = $"활성 위험 {hazards.Count}개\n";
        foreach (var hz in hazards)
        {
            string star = top.HasValue && top.Value.TrackId == hz.id ? "★ " : "   ";
            string level = hz.level == HazardLevel.Imminent ? "위험" : hz.level == HazardLevel.Caution ? "주의" : "없음";
            status += $"{star}{HazardPresenter.GetSpokenLabel(hz.label)} {level} {hz.distance:F1}m {hz.bearing:F0}° {hz.evidence}\n";
        }
        status += $"마지막 음성: {(presenter != null ? presenter.LastSpoken : "(HazardPresenter 없음)")}\n";
        if (presenter != null && top.HasValue) status += $"비프 좌우: {presenter.CurrentPan:+0.00;-0.00;0.00} (- 왼쪽 / + 오른쪽)";
        GUI.Label(new Rect(x, y, w, 240f), status, labelStyle);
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
