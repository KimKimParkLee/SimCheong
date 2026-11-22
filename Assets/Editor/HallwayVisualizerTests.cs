using NUnit.Framework;
using UnityEngine;

// C-41: 화면 복도 메시가 판정 깔때기(HazardEvaluator.HallwayHalfWidthAt)와 같은 폭인지 확인한다.
public class HallwayVisualizerTests
{
    [Test]
    public void FunnelMeshMatchesJudgedHalfWidth()
    {
        Mesh mesh = HallwayVisualizer.BuildLaneMesh(15f, 0.5f, HazardEvaluator.HallwayHalfWidthAt);
        try
        {
            Vector3[] v = mesh.vertices;
            Assert.AreEqual(31 * 2, v.Length, "0.5m 간격 줄 31개, 줄마다 왼쪽·오른쪽 점");
            Assert.AreEqual(30 * 6, mesh.triangles.Length);

            foreach (float forward in new[] { 0f, 2.5f, 5f, 6.5f, 8f, 15f })
            {
                int row = Mathf.RoundToInt(forward / 0.5f);
                float expected = HazardEvaluator.HallwayHalfWidthAt(forward);
                Assert.AreEqual(forward, v[row * 2].y, 1e-4f, $"{forward}m 줄 위치");
                Assert.AreEqual(-expected, v[row * 2].x, 1e-4f, $"{forward}m 왼쪽 가장자리");
                Assert.AreEqual(expected, v[row * 2 + 1].x, 1e-4f, $"{forward}m 오른쪽 가장자리");
            }

            Vector2[] uv = mesh.uv;
            Assert.AreEqual(0f, uv[0].x, 1e-5f, "왼쪽 가장자리 u = 0");
            Assert.AreEqual(1f, uv[1].x, 1e-5f, "오른쪽 가장자리 u = 1");
            Assert.AreEqual(1f, uv[v.Length - 1].y, 1e-5f, "먼 끝 v = 1");
        }
        finally
        {
            Object.DestroyImmediate(mesh);
        }
    }

    [Test]
    public void RectangleMeshKeepsConstantWidth()
    {
        Mesh mesh = HallwayVisualizer.BuildLaneMesh(15f, 0.5f, _ => 1.25f);
        try
        {
            foreach (Vector3 p in mesh.vertices)
                Assert.AreEqual(1.25f, Mathf.Abs(p.x), 1e-5f);
        }
        finally
        {
            Object.DestroyImmediate(mesh);
        }
    }
}
