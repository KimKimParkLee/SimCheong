using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 위험 대상(트랙 id)별 화면 표현을 맡는다. 지금은 원기둥 깜빡임만 한다 (C-9에서 바닥 원 + 아이콘으로 바꿀 예정).
///
/// 위험 이벤트(HazardEvent)에는 GameObject를 넣지 않기로 계약했기 때문에(B-1), 모습을 만든 쪽이
/// Register로 "이 트랙 id의 모습은 이 오브젝트"라고 알려준다. HazardPresenter는 트랙 id와 단계만 넘긴다.
/// 지금 등록하는 곳은 FakeHazardEventSource뿐이고, 실제 원기둥(ObstaclePlacer) 등록은 B-2 때 연결한다.
/// </summary>
public static class HazardView
{
    private static readonly Color ImminentColor = Color.red;
    private static readonly Color CautionColor = new Color(1f, 0.6f, 0f); // HazardWarningManager와 같은 주황

    private static readonly Dictionary<int, BlinkWarning> blinks = new Dictionary<int, BlinkWarning>();
    private static bool visualsVisible = true;

    public static void Register(int trackId, GameObject visual)
    {
        if (visual == null) return;
        var blink = visual.GetComponent<BlinkWarning>();
        if (blink == null) blink = visual.AddComponent<BlinkWarning>();
        blinks[trackId] = blink;
        SetRenderersEnabled(visual, visualsVisible);
    }

    // 등록된 모습(원기둥)을 보이거나 숨긴다. 사용자 모드에서는 바닥 위험 원(HazardFloorView)이 대신하므로
    // 원기둥은 개발자 모드에서만 보인다 (C-9). 나중에 등록되는 모습에도 같은 상태가 적용된다.
    public static void SetVisualsVisible(bool visible)
    {
        visualsVisible = visible;
        foreach (var blink in blinks.Values)
        {
            if (blink != null) SetRenderersEnabled(blink.gameObject, visible);
        }
    }

    private static void SetRenderersEnabled(GameObject visual, bool enabled)
    {
        foreach (var r in visual.GetComponentsInChildren<Renderer>(true)) r.enabled = enabled;
    }

    public static void Unregister(int trackId)
    {
        Show(trackId, HazardLevel.None);
        blinks.Remove(trackId);
    }

    // 위험은 빨강, 주의는 주황으로 깜빡이고, 그 외에는 원래 색으로 돌린다
    public static void Show(int trackId, HazardLevel level)
    {
        if (!blinks.TryGetValue(trackId, out var blink) || blink == null) return;

        switch (level)
        {
            case HazardLevel.Imminent: blink.StartBlinking(ImminentColor); break;
            case HazardLevel.Caution: blink.StartBlinking(CautionColor); break;
            default: blink.StopBlinking(); break;
        }
    }
}
