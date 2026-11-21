using UnityEngine;

/// <summary>
/// A-32: 측정한 가상 신호로 "앞 횡단보도 신호가 지금 무엇인지"를 1초마다 정한다.
/// 말은 직접 하지 않는다. C의 횡단보도 안내(HazardPresenter)가 CurrentPhrase를 문장 뒤에 붙인다.
/// 그래서 카메라가 횡단보도를 봤을 때만 신호를 말하고(지도·GPS만으로 엉뚱한 횡단보도 신호를 말하지 않게),
/// 안내 문장도 하나로 끝난다. 예: "정면 5미터 횡단보도, 빨간불, 23초 뒤 초록불"
///
/// CrosswalkMapProbe가 앱 시작 때 같이 만든다. 위치는 CrosswalkMapProbe가 1초마다 읽은 값을 쓴다.
/// 로그: [A 신호] 예선-1 앞 12m 빨간불 23초 (가상, 측정값)
/// </summary>
public class CrosswalkSignalGuide : MonoBehaviour
{
    public const string ResourcePath = "Maps/signals_jeonju";
    public const float MaxMeters = 30f;   // GPS 오차(6~12m) + 카메라가 횡단보도를 보는 거리(5m 안팎)
    public const float NearMeters = 12f;  // 이 안이면 보는 방향은 안 본다
    public const float HalfAngle = 60f;
    private const float CheckSeconds = 1f;

    /// <summary>지금 앞 횡단보도 신호를 말로. 모르거나 측정된 횡단보도가 근처에 없으면 null.</summary>
    public static string CurrentPhrase { get; private set; }

    private VirtualSignal.Plan plan;
    private float nextCheck;
    private string lastLogKey;

    void Start()
    {
        var asset = Resources.Load<TextAsset>(ResourcePath);
        plan = VirtualSignal.Parse(asset != null ? asset.text : null);
        int measured = 0;
        foreach (var c in plan.crossings) if (c != null && c.measured && VirtualSignal.IsValid(c)) measured++;
        Debug.Log($"[A 신호] 가상 신호 횡단보도 {plan.crossings.Length}개 읽음, 측정값 {measured}개");
        if (measured == 0) enabled = false; // 잰 횡단보도가 없으면 아무 말도 붙이지 않는다
    }

    void OnDisable()
    {
        CurrentPhrase = null;
    }

    void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextCheck) return;
        nextCheck = now + CheckSeconds;

        if (!CrosswalkMapProbe.HasUserPosition) { Set(null, null, 0f, default); return; }
        double lat = CrosswalkMapProbe.UserLat, lon = CrosswalkMapProbe.UserLon;
        VirtualSignal.Crossing c = VirtualSignal.FindNearest(plan, lat, lon, CrosswalkMapProbe.UserHeading, MaxMeters, NearMeters, HalfAngle);
        if (c == null) { Set(null, null, 0f, default); return; }
        CrosswalkMap.Offset(lat, lon, c.lat, c.lon, out float meters, out _);
        VirtualSignal.PedSignal s = VirtualSignal.StateAt(c, System.DateTime.UtcNow);
        Set(c, VirtualSignal.Phrase(s), meters, s);
    }

    private void Set(VirtualSignal.Crossing c, string phrase, float meters, VirtualSignal.PedSignal s)
    {
        CurrentPhrase = phrase;
        // 상태가 바뀔 때만 한 줄 남긴다(1초마다 남기면 로그가 너무 많다)
        string key = c == null ? null : c.crsrdId + "/" + s.State;
        if (key == lastLogKey) return;
        lastLogKey = key;
        if (c == null) return;
        Debug.Log($"[A 신호] {c.name} 앞 {meters:F0}m {phrase ?? s.State.ToString()} (가상, 측정값)");
    }
}
