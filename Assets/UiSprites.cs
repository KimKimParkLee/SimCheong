using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 화면 UI에 쓰는 단순한 흰색 이미지(둥근 사각형·원·선 아이콘·고리·그라데이션)를 파일 없이 코드로 만든다 (C-31, C-33).
/// 이미지 파일을 따로 두지 않아 해상도·색을 코드에서 바로 바꿀 수 있고, 색은 Image.color로 입힌다(흰색 × 색).
/// 같은 이미지는 한 번만 만들어 이름으로 캐시한다. 모두 64~256px이라 메모리는 무시할 만하고,
/// 만든 뒤 CPU 사본은 버린다(GPU에만 남김).
/// </summary>
public static class UiSprites
{
    private static readonly Dictionary<string, Sprite> cache = new Dictionary<string, Sprite>();

    /// <summary>가장자리를 1px 부드럽게(softness 0) 또는 softness px만큼 흐리게 칠한 흰 둥근 사각형. sliced면 9-slice 테두리를 둔다.</summary>
    public static Sprite RoundedRect(int size, float radius, float softness = 0f, bool sliced = true)
    {
        string key = $"rect{size}_{radius}_{softness}_{sliced}";
        if (cache.TryGetValue(key, out Sprite cached)) return cached;

        var pixels = new Color32[size * size];
        float half = size * 0.5f;
        float inner = half - softness; // 흐림 영역만큼 안쪽에 실제 사각형을 둔다
        float r = Mathf.Min(radius, inner);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float px = Mathf.Abs(x + 0.5f - half) - (inner - r);
                float py = Mathf.Abs(y + 0.5f - half) - (inner - r);
                float outside = new Vector2(Mathf.Max(px, 0f), Mathf.Max(py, 0f)).magnitude + Mathf.Min(Mathf.Max(px, py), 0f) - r;
                float a = softness > 0f ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((outside + 1f) / softness)) : Mathf.Clamp01(0.5f - outside);
                pixels[y * size + x] = White(a);
            }
        }
        float border = sliced ? radius + softness : 0f;
        return Store(key, pixels, size, size, new Vector4(border, border, border, border));
    }

    /// <summary>꽉 찬 흰 원.</summary>
    public static Sprite Circle(int size) => RoundedRect(size, size * 0.5f, 0f, sliced: false);

    /// <summary>둥근 끝을 가진 선분들(x1, y1, x2, y2, 아래가 0)로 그린 흰 아이콘. key는 캐시 이름이다.</summary>
    public static Sprite Strokes(string key, int size, float thickness, IList<Vector4> strokes)
    {
        key = "strokes_" + key;
        if (cache.TryGetValue(key, out Sprite cached)) return cached;

        var pixels = new Color32[size * size];
        float halfT = thickness * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                float d = float.MaxValue;
                for (int i = 0; i < strokes.Count; i++)
                {
                    Vector4 s = strokes[i];
                    d = Mathf.Min(d, DistanceToSegment(p, new Vector2(s.x, s.y), new Vector2(s.z, s.w)));
                }
                pixels[y * size + x] = White(Mathf.Clamp01(halfT + 0.5f - d));
            }
        }
        return Store(key, pixels, size, size, Vector4.zero);
    }

    /// <summary>원호를 선분 여러 개로 나눈 목록. 각도는 도, 0이 오른쪽, 반시계가 +.</summary>
    public static List<Vector4> Arc(Vector2 center, float radius, float fromDeg, float toDeg, int segments)
    {
        var list = new List<Vector4>(segments);
        for (int i = 0; i < segments; i++)
        {
            float a0 = Mathf.Lerp(fromDeg, toDeg, i / (float)segments) * Mathf.Deg2Rad;
            float a1 = Mathf.Lerp(fromDeg, toDeg, (i + 1) / (float)segments) * Mathf.Deg2Rad;
            list.Add(new Vector4(center.x + Mathf.Cos(a0) * radius, center.y + Mathf.Sin(a0) * radius,
                                 center.x + Mathf.Cos(a1) * radius, center.y + Mathf.Sin(a1) * radius));
        }
        return list;
    }

    /// <summary>위(top)에서 아래(bottom)로 바뀌는 세로 그라데이션. 화면 전체 바탕에 늘려 쓴다.</summary>
    public static Sprite VerticalGradient(Color top, Color bottom)
    {
        string key = $"grad{(Color32)top}{(Color32)bottom}";
        if (cache.TryGetValue(key, out Sprite cached)) return cached;

        const int height = 64;
        var pixels = new Color32[height];
        for (int y = 0; y < height; y++) pixels[y] = Color.Lerp(bottom, top, y / (float)(height - 1));
        return Store(key, pixels, 1, height, Vector4.zero);
    }

    private static Color32 White(float alpha) => new Color32(255, 255, 255, (byte)(Mathf.Clamp01(alpha) * 255f));

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float len = ab.sqrMagnitude;
        float t = len > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / len) : 0f;
        return Vector2.Distance(p, a + ab * t);
    }

    private static Sprite Store(string key, Color32[] pixels, int width, int height, Vector4 border)
    {
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            name = "UiSprites_" + key,
        };
        tex.SetPixels32(pixels);
        tex.Apply(false, true); // GPU로 올리고 CPU 사본은 버린다
        var sprite = Sprite.Create(tex, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
        sprite.name = key;
        cache[key] = sprite;
        return sprite;
    }
}
