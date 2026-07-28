using UnityEngine;
using System.Collections.Generic;
using System.Text;

public class SimpleLogOverlay : MonoBehaviour
{
    private readonly Queue<string> lines = new Queue<string>();
    [SerializeField] private int maxLines = 5;

    public void AddLine(string text)
    {
        lines.Enqueue($"{Time.time:F1}s: {text}");
        while (lines.Count > maxLines) lines.Dequeue();
    }

    void OnGUI()
    {
        GUIStyle style = new GUIStyle
        {
            fontSize = 24,
            normal = { textColor = Color.white }
        };

        StringBuilder sb = new StringBuilder();
        foreach (var line in lines) sb.AppendLine(line);

        // 반투명 검은 배경 (글자가 뭘 배경으로 하든 잘 보이게)
        GUI.Box(new Rect(10, 10, Screen.width - 20, 400), "");
        GUI.Label(new Rect(20, 20, Screen.width - 40, 400), sb.ToString(), style);
    }
}