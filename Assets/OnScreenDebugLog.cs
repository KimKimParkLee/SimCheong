using UnityEngine;
using System.Text;
using System.Collections.Generic;

public class OnScreenDebugLog : MonoBehaviour
{
    [SerializeField] private int fontSize = 40;
    [SerializeField] private int maxLines = 8;

    private readonly List<string> lines = new List<string>();
    private string displayText = "";

    void OnEnable()
    {
        Application.logMessageReceived += HandleLog;
    }

    void OnDisable()
    {
        Application.logMessageReceived -= HandleLog;
    }

    private void HandleLog(string logString, string stackTrace, LogType type)
    {
        lines.Add(logString);
        if (lines.Count > maxLines)
        {
            lines.RemoveAt(0);
        }

        StringBuilder sb = new StringBuilder();
        foreach (string line in lines)
        {
            sb.AppendLine(line);
        }
        displayText = sb.ToString();
    }

    void OnGUI()
    {
        GUIStyle style = new GUIStyle
        {
            fontSize = fontSize,
            normal = { textColor = Color.yellow }
        };
        GUI.Label(new Rect(20, 20, Screen.width - 40, Screen.height - 40), displayText, style);
    }
}