using UnityEngine;
using System.Text;
using System.Collections.Generic;

public class DetectionDebugOverlay : MonoBehaviour
{
    private class Entry
    {
        public string label;
        public float conf;
        public int trackId;
        public float distance;
        public bool raycastSuccess;
        public float timestamp;
    }

    private readonly List<Entry> recentEntries = new List<Entry>();
    private const float displayDuration = 3f;

    public void ReportDetection(string label, float conf, int trackId, float distance, bool raycastSuccess)
    {
        recentEntries.Add(new Entry
        {
            label = label,
            conf = conf,
            trackId = trackId,
            distance = distance,
            raycastSuccess = raycastSuccess,
            timestamp = Time.time
        });
    }

    void OnGUI()
    {
        recentEntries.RemoveAll(e => Time.time - e.timestamp > displayDuration);

        GUIStyle style = new GUIStyle { fontSize = 32, normal = { textColor = Color.yellow } };
        StringBuilder sb = new StringBuilder();

        foreach (var e in recentEntries)
        {
            string raycastTag = e.raycastSuccess ? "<color=green>OK</color>" : "<color=red>FAIL</color>";
            sb.AppendLine($"id={e.trackId} {e.label} conf={e.conf:F2} dist={e.distance:F1}m raycast={raycastTag}");
        }

        style.richText = true;
        GUI.Label(new Rect(20, 20, Screen.width - 40, Screen.height - 40), sb.ToString(), style);
    }
}