using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A-27: 단순한 도형(모서리가 둥근 상자, 회전체, 단면을 이어 만든 몸체, 원통, 관, 도넛)을 하나의 메시로 합쳐 만든다.
/// HazardModelFactory가 위험 대상 모델을 파일 없이 만들 때 쓴다. 법선은 도형마다 계산해서 넣는다.
/// 삼각형 방향은 법선과 맞춰 자동으로 정한다(바깥에서 보이는 면). 텍스처를 쓰지 않아 UV는 없다.
/// </summary>
public class MeshBuilder
{
    public struct Section
    {
        public float z, w, y, h; // 단면 위치(Z), 폭, 가운데 높이, 높이

        public Section(float z, float w, float y, float h)
        {
            this.z = z; this.w = w; this.y = y; this.h = h;
        }
    }

    private readonly List<Vector3> vertices = new List<Vector3>();
    private readonly List<Vector3> normals = new List<Vector3>();
    private readonly List<int> triangles = new List<int>();

    public int VertexCount => vertices.Count;

    private int AddVertex(Vector3 p, Vector3 n)
    {
        vertices.Add(p);
        normals.Add(n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up);
        return vertices.Count - 1;
    }

    // Unity 앞면의 법선은 Cross(b - a, c - a)다. 꼭짓점 법선(바깥)과 반대면 순서를 바꾼다.
    private void AddTri(int a, int b, int c)
    {
        Vector3 face = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
        if (face.sqrMagnitude < 1e-14f) return; // 넓이 0
        Vector3 expected = normals[a] + normals[b] + normals[c];
        if (Vector3.Dot(face, expected) < 0f) { triangles.Add(a); triangles.Add(c); triangles.Add(b); }
        else { triangles.Add(a); triangles.Add(b); triangles.Add(c); }
    }

    private void AddQuad(int a, int b, int c, int d) // a-b-c-d 둘레 순서
    {
        AddTri(a, b, c);
        AddTri(a, c, d);
    }

    /// <summary>
    /// 모서리를 radius만큼 둥글린 상자. 면 가운데는 평평하고(법선 하나), 가장자리 radius 폭만 bevelSteps칸으로 둥글린다.
    /// 그래서 radius가 작으면 각진 상자처럼 또렷하고, 크면 장난감처럼 둥글다.
    /// </summary>
    public void AddRoundedBox(Vector3 center, Vector3 size, float radius, int bevelSteps)
    {
        Vector3 half = size * 0.5f;
        float r = Mathf.Min(radius, Mathf.Min(half.x, Mathf.Min(half.y, half.z)) * 0.999f);
        Vector3 inner = half - new Vector3(r, r, r);
        Vector3[] faceN = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        foreach (var n in faceN)
        {
            Vector3 u = Mathf.Abs(n.y) > 0.5f ? Vector3.right : Vector3.up;
            Vector3 v = Vector3.Cross(n, u);
            float[] us = BevelCoords(Mathf.Abs(Vector3.Dot(half, u)), r, bevelSteps);
            float[] vs = BevelCoords(Mathf.Abs(Vector3.Dot(half, v)), r, bevelSteps);
            int start = vertices.Count;
            int cols = us.Length;
            for (int j = 0; j < vs.Length; j++)
            {
                for (int i = 0; i < cols; i++)
                {
                    float a = us[i], b = vs[j];
                    Vector3 p = Vector3.Scale(n + u * a + v * b, half);
                    Vector3 c = new Vector3(Mathf.Clamp(p.x, -inner.x, inner.x), Mathf.Clamp(p.y, -inner.y, inner.y), Mathf.Clamp(p.z, -inner.z, inner.z));
                    Vector3 o = p - c;
                    Vector3 normal = n;
                    if (o.sqrMagnitude > 1e-12f)
                    {
                        normal = o.normalized;
                        p = c + normal * r;
                    }
                    AddVertex(center + p, normal);
                }
            }
            for (int j = 0; j < vs.Length - 1; j++)
            {
                for (int i = 0; i < cols - 1; i++)
                {
                    int a = start + j * cols + i;
                    AddQuad(a, a + 1, a + cols + 1, a + cols);
                }
            }
        }
    }

    // 한 축의 격자 좌표(-1~1). 가장자리 radius 폭 안에만 칸을 두고 가운데는 한 칸이다.
    private static float[] BevelCoords(float halfLength, float r, int steps)
    {
        steps = Mathf.Max(1, steps);
        float f = halfLength > 0f ? r / halfLength : 0f; // 가장자리 둥근 부분의 비율
        var list = new List<float>(steps * 2 + 2);
        for (int s = 0; s <= steps; s++) list.Add(-1f + f * s / steps);
        for (int s = steps; s >= 0; s--) list.Add(1f - f * s / steps);
        return list.ToArray();
    }

    /// <summary>
    /// Z축을 따라 놓인 단면들을 이어 만든 몸체(자동차 차체 등). 단면은 초타원(exponent가 클수록 네모에 가깝다).
    /// caps면 앞뒤 끝을 막는다.
    /// </summary>
    public void AddLoft(IList<Section> sections, float exponent, int ringSegments, bool caps, Matrix4x4 m)
    {
        int n = ringSegments;
        int start = vertices.Count;
        var ring = new Vector3[sections.Count * n];
        for (int s = 0; s < sections.Count; s++)
        {
            for (int k = 0; k < n; k++)
            {
                float ang = 2f * Mathf.PI * k / n;
                float c = Mathf.Cos(ang), sn = Mathf.Sin(ang);
                float x = sections[s].w * 0.5f * Mathf.Sign(c) * Mathf.Pow(Mathf.Abs(c), 2f / exponent);
                float y = sections[s].y + sections[s].h * 0.5f * Mathf.Sign(sn) * Mathf.Pow(Mathf.Abs(sn), 2f / exponent);
                ring[s * n + k] = new Vector3(x, y, sections[s].z);
            }
        }
        // 법선: 둘레 방향과 길이 방향 접선의 외적, 바깥(단면 가운데에서 먼 쪽)을 향하게
        for (int s = 0; s < sections.Count; s++)
        {
            for (int k = 0; k < n; k++)
            {
                Vector3 p = ring[s * n + k];
                Vector3 along = ring[Mathf.Min(s + 1, sections.Count - 1) * n + k] - ring[Mathf.Max(s - 1, 0) * n + k];
                Vector3 around = ring[s * n + (k + 1) % n] - ring[s * n + (k + n - 1) % n];
                Vector3 normal = Vector3.Cross(around, along);
                Vector3 outward = new Vector3(p.x, p.y - sections[s].y, 0f);
                if (Vector3.Dot(normal, outward) < 0f) normal = -normal;
                AddVertex(m.MultiplyPoint3x4(p), m.MultiplyVector(normal));
            }
        }
        for (int s = 0; s < sections.Count - 1; s++)
        {
            for (int k = 0; k < n; k++)
            {
                int a = start + s * n + k, b = start + s * n + (k + 1) % n;
                AddQuad(a, b, b + n, a + n);
            }
        }
        if (!caps) return;
        for (int end = 0; end < 2; end++)
        {
            int s = end == 0 ? 0 : sections.Count - 1;
            Vector3 capN = end == 0 ? Vector3.back : Vector3.forward;
            int center = AddVertex(m.MultiplyPoint3x4(new Vector3(0f, sections[s].y, sections[s].z)), m.MultiplyVector(capN));
            int first = vertices.Count;
            for (int k = 0; k < n; k++) AddVertex(m.MultiplyPoint3x4(ring[s * n + k]), m.MultiplyVector(capN));
            for (int k = 0; k < n; k++) AddTri(center, first + k, first + (k + 1) % n);
        }
    }

    /// <summary>Y축 둘레로 돌린 회전체. profile은 (반지름, 높이) 점, 아래에서 위로.</summary>
    public void AddLathe(IList<Vector2> profile, int segments, Vector3 offset)
    {
        int start = vertices.Count;
        int count = profile.Count;
        for (int i = 0; i < count; i++)
        {
            Vector2 prev = profile[Mathf.Max(i - 1, 0)], next = profile[Mathf.Min(i + 1, count - 1)];
            Vector2 t = next - prev;
            Vector2 n2 = new Vector2(t.y, -t.x); // 아래에서 위로 갈 때 바깥쪽
            for (int k = 0; k < segments; k++)
            {
                float ang = 2f * Mathf.PI * k / segments;
                float c = Mathf.Cos(ang), s = Mathf.Sin(ang);
                AddVertex(offset + new Vector3(profile[i].x * c, profile[i].y, profile[i].x * s), new Vector3(n2.x * c, n2.y, n2.x * s));
            }
        }
        for (int i = 0; i < count - 1; i++)
        {
            for (int k = 0; k < segments; k++)
            {
                int a = start + i * segments + k, b = start + i * segments + (k + 1) % segments;
                AddQuad(a, b, b + segments, a + segments);
            }
        }
    }

    /// <summary>X축을 따라 누운 원통(바퀴). center는 가운데, width는 두께.</summary>
    public void AddCylinderX(Vector3 center, float radius, float width, int segments)
    {
        int side = vertices.Count;
        for (int e = 0; e < 2; e++)
        {
            float x = (e == 0 ? -0.5f : 0.5f) * width;
            for (int k = 0; k < segments; k++)
            {
                float ang = 2f * Mathf.PI * k / segments;
                Vector3 radial = new Vector3(0f, Mathf.Cos(ang), Mathf.Sin(ang));
                AddVertex(center + new Vector3(x, 0f, 0f) + radial * radius, radial);
            }
        }
        for (int k = 0; k < segments; k++)
        {
            int a = side + k, b = side + (k + 1) % segments;
            AddQuad(a, b, b + segments, a + segments);
        }
        for (int e = 0; e < 2; e++)
        {
            float x = (e == 0 ? -0.5f : 0.5f) * width;
            Vector3 capN = e == 0 ? Vector3.left : Vector3.right;
            int c0 = AddVertex(center + new Vector3(x, 0f, 0f), capN);
            int first = vertices.Count;
            for (int k = 0; k < segments; k++)
            {
                float ang = 2f * Mathf.PI * k / segments;
                AddVertex(center + new Vector3(x, Mathf.Cos(ang) * radius, Mathf.Sin(ang) * radius), capN);
            }
            for (int k = 0; k < segments; k++) AddTri(c0, first + k, first + (k + 1) % segments);
        }
    }

    /// <summary>a에서 b까지 가는 관(자전거 프레임). 끝은 막지 않는다(가늘어서 보이지 않는다).</summary>
    public void AddTube(Vector3 a, Vector3 b, float radius, int segments)
    {
        Vector3 axis = b - a;
        if (axis.sqrMagnitude < 1e-10f) return;
        Vector3 dir = axis.normalized;
        Vector3 side1 = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        Vector3 side2 = Vector3.Cross(dir, side1);
        int start = vertices.Count;
        for (int e = 0; e < 2; e++)
        {
            Vector3 c = e == 0 ? a : b;
            for (int k = 0; k < segments; k++)
            {
                float ang = 2f * Mathf.PI * k / segments;
                Vector3 radial = side1 * Mathf.Cos(ang) + side2 * Mathf.Sin(ang);
                AddVertex(c + radial * radius, radial);
            }
        }
        for (int k = 0; k < segments; k++)
        {
            int i0 = start + k, i1 = start + (k + 1) % segments;
            AddQuad(i0, i1, i1 + segments, i0 + segments);
        }
    }

    /// <summary>X축을 축으로 서 있는 도넛(자전거 타이어). majorRadius는 바퀴 반지름, minorRadius는 고무 굵기.</summary>
    public void AddTorusX(Vector3 center, float majorRadius, float minorRadius, int majorSegments, int minorSegments)
    {
        int start = vertices.Count;
        for (int i = 0; i < majorSegments; i++)
        {
            float u = 2f * Mathf.PI * i / majorSegments;
            Vector3 ringDir = new Vector3(0f, Mathf.Cos(u), Mathf.Sin(u));
            Vector3 ringCenter = center + ringDir * majorRadius;
            for (int j = 0; j < minorSegments; j++)
            {
                float v = 2f * Mathf.PI * j / minorSegments;
                Vector3 normal = ringDir * Mathf.Cos(v) + Vector3.right * Mathf.Sin(v);
                AddVertex(ringCenter + normal * minorRadius, normal);
            }
        }
        for (int i = 0; i < majorSegments; i++)
        {
            for (int j = 0; j < minorSegments; j++)
            {
                int a = start + i * minorSegments + j;
                int b = start + i * minorSegments + (j + 1) % minorSegments;
                int c = start + ((i + 1) % majorSegments) * minorSegments + (j + 1) % minorSegments;
                int d = start + ((i + 1) % majorSegments) * minorSegments + j;
                AddQuad(a, b, c, d);
            }
        }
    }

    /// <summary>메시로 만든다. keepReadable이 false면 GPU로 올리고 CPU 사본은 버린다(메모리 절약, 테스트만 true).</summary>
    /// <summary>바닥에 누운(Y축 둘레) 도넛. 구멍 테두리 등.</summary>
    public void AddTorusY(Vector3 center, float majorRadius, float minorRadius, int majorSegments, int minorSegments)
    {
        int start = vertices.Count;
        for (int i = 0; i < majorSegments; i++)
        {
            float u = 2f * Mathf.PI * i / majorSegments;
            Vector3 ringDir = new Vector3(Mathf.Cos(u), 0f, Mathf.Sin(u));
            Vector3 ringCenter = center + ringDir * majorRadius;
            for (int j = 0; j < minorSegments; j++)
            {
                float v = 2f * Mathf.PI * j / minorSegments;
                Vector3 normal = ringDir * Mathf.Cos(v) + Vector3.up * Mathf.Sin(v);
                AddVertex(ringCenter + normal * minorRadius, normal);
            }
        }
        for (int i = 0; i < majorSegments; i++)
        {
            for (int j = 0; j < minorSegments; j++)
            {
                int a = start + i * minorSegments + j;
                int b = start + i * minorSegments + (j + 1) % minorSegments;
                int c = start + ((i + 1) % majorSegments) * minorSegments + (j + 1) % minorSegments;
                int d = start + ((i + 1) % majorSegments) * minorSegments + j;
                AddQuad(a, b, c, d);
            }
        }
    }

    public Mesh ToMesh(string name, bool keepReadable = false)
    {
        var mesh = new Mesh { name = name };
        if (vertices.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        if (!keepReadable) mesh.UploadMeshData(true);
        return mesh;
    }
}
