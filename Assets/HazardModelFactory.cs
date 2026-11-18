using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A-27: 위험 대상 3D 모델을 파일 없이 코드로 만든다 (테슬라 내비 화면처럼 밝은 회색 단색 + 진회색 부분).
///   - 사람: 각진 상자(모서리만 살짝 둥근 상자)로 만든 실제 비율의 사람. 몸통 1개 + 팔다리 8개 = 렌더러 9개.
///     팔다리를 따로 둔 것은 움직일 때 걷는 동작을 주기 위해서다(HazardPersonPose). 키 1.7m.
///   - 자동차: 둥근 한 덩어리 차체(밝은 회색) + 유리 지붕·바퀴(진회색) = 렌더러 2개. 길이 4.6m.
///   - 트럭: 운전석 + 짐칸(밝은 회색) + 창·바퀴(진회색) = 렌더러 2개. 높이 2.9m.
///   - 자전거·킥보드: 가는 관 프레임(밝은 회색) + 바퀴·손잡이·안장(진회색) = 렌더러 2개.
///   - 볼라드: 둥근 머리 기둥(밝은 회색) + 반사 띠(진회색) = 렌더러 2개.
/// 성능: 메시는 종류마다 처음 한 번만 만들어 모든 모델이 같이 쓴다. 부품을 메시 하나로 합쳐 렌더러 수를 줄였다.
/// 머티리얼은 두 개(밝은 회색, 진회색)만 받아서 같이 쓴다(SRP Batcher가 묶어 그린다). 콜라이더·그림자는 없다.
/// 모든 모델은 바닥 가운데가 원점, 앞쪽이 +Z다.
/// </summary>
public static class HazardModelFactory
{
    public const float PersonHeight = 1.7f;
    public const float CarHeight = 1.45f;
    public const float TruckHeight = 2.9f;
    public const float BicycleHeight = 1.05f;
    public const float KickboardHeight = 1.1f;
    public const float BollardHeight = 0.95f;

    private const float BoxRadius = 0.012f; // 사람 상자 모서리 (각진 상자, 시안 E)
    private const int PersonBevel = 1;      // 모서리를 한 칸으로만 깎는다(각진 모양이라 충분). 상자 하나에 삼각형 108개

    private static readonly Dictionary<string, Mesh> meshes = new Dictionary<string, Mesh>();

    /// <summary>코드로 만든 모델이 있는 라벨인지 (소문자 탐지 라벨)</summary>
    public static bool Supports(string label)
    {
        switch (Normalize(label))
        {
            case DetectionLabels.Person:
            case DetectionLabels.Car:
            case "truck":
            case "bus":
            case DetectionLabels.Bicycle:
            case "motorcycle":
            case "kickboard":
            case DetectionLabels.Bollard:
                return true;
            default:
                return false;
        }
    }

    /// <summary>라벨에 맞는 실제 높이(m). 라벨 글자를 모델 위에 띄울 때 쓴다.</summary>
    public static float HeightOf(string label)
    {
        switch (Normalize(label))
        {
            case DetectionLabels.Person: return PersonHeight;
            case DetectionLabels.Car: return CarHeight;
            case "truck":
            case "bus": return TruckHeight;
            case DetectionLabels.Bicycle:
            case "motorcycle": return BicycleHeight;
            case "kickboard": return KickboardHeight;
            case DetectionLabels.Bollard: return BollardHeight;
            default: return 1f;
        }
    }

    /// <summary>모델을 새로 만든다. body = 밝은 회색, dark = 진회색 머티리얼. 지원하지 않는 라벨이면 null.</summary>
    public static GameObject Create(string label, Material body, Material dark)
    {
        string key = Normalize(label);
        switch (key)
        {
            case DetectionLabels.Person: return CreatePerson(body);
            case DetectionLabels.Car: return Assemble("HazardModel_car", body, dark, CarBody(), CarDark());
            case "truck":
            case "bus": return Assemble("HazardModel_truck", body, dark, TruckBody(), TruckDark());
            case DetectionLabels.Bicycle:
            case "motorcycle": return Assemble("HazardModel_bicycle", body, dark, BikeBody(), BikeDark());
            case "kickboard": return Assemble("HazardModel_kickboard", body, dark, KickBody(), KickDark());
            case DetectionLabels.Bollard: return Assemble("HazardModel_bollard", body, dark, BollardBody(), BollardDark());
            default: return null;
        }
    }

    private static string Normalize(string label) => string.IsNullOrEmpty(label) ? "" : label.ToLowerInvariant();

    private static GameObject Assemble(string name, Material body, Material dark, Mesh bodyMesh, Mesh darkMesh)
    {
        var root = new GameObject(name);
        AddRenderer(root.transform, "Body", bodyMesh, body);
        AddRenderer(root.transform, "Dark", darkMesh, dark);
        return root;
    }

    private static Transform AddRenderer(Transform parent, string name, Mesh mesh, Material mat)
    {
        var obj = new GameObject(name);
        obj.transform.SetParent(parent, false);
        obj.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = obj.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        return obj.transform;
    }

    // ---------- 사람 (시안 E: 각진 상자) ----------

    private static GameObject CreatePerson(Material body)
    {
        var root = new GameObject("HazardModel_person");
        Transform t = root.transform;
        AddRenderer(t, "Body", Cached("person_body", PersonTrunk), body);

        var pose = root.AddComponent<HazardPersonPose>();
        for (int side = 0; side < 2; side++)
        {
            float k = side == 0 ? -1f : 1f;
            // 다리: 골반 관절 → 허벅지, 무릎 관절 → 정강이 + 발
            Transform hip = Joint(t, "Hip", new Vector3(k * 0.08f, 0.84f, 0f));
            AddRenderer(hip, "Thigh", Cached("person_thigh", () => Box(new Vector3(0f, -0.215f, 0f), new Vector3(0.125f, 0.43f, 0.14f))), body);
            Transform knee = Joint(hip, "Knee", new Vector3(0f, -0.43f, 0f));
            AddRenderer(knee, "Shin", Cached("person_shin", PersonShin), body);

            // 팔: 어깨 관절 → 위팔, 팔꿈치 관절 → 아래팔 + 손
            Transform shoulder = Joint(t, "Shoulder", new Vector3(k * 0.215f, 1.41f, 0f));
            AddRenderer(shoulder, "UpperArm", Cached("person_upperarm", () => Box(new Vector3(0f, -0.145f, 0f), new Vector3(0.085f, 0.29f, 0.095f))), body);
            Transform elbow = Joint(shoulder, "Elbow", new Vector3(0f, -0.29f, 0f));
            AddRenderer(elbow, "Forearm", Cached("person_forearm", PersonForearm), body);

            if (side == 0) { pose.leftHip = hip; pose.leftKnee = knee; pose.leftShoulder = shoulder; pose.leftElbow = elbow; }
            else { pose.rightHip = hip; pose.rightKnee = knee; pose.rightShoulder = shoulder; pose.rightElbow = elbow; }
        }
        pose.Step(0f, 0f); // 서 있는 자세로 시작
        return root;
    }

    private static Transform Joint(Transform parent, string name, Vector3 localPos)
    {
        var j = new GameObject(name).transform;
        j.SetParent(parent, false);
        j.localPosition = localPos;
        return j;
    }

    private static Mesh PersonTrunk()
    {
        var b = new MeshBuilder();
        b.AddRoundedBox(new Vector3(0f, 1.19f, 0f), new Vector3(0.34f, 0.5f, 0.2f), BoxRadius, PersonBevel);  // 가슴·배
        b.AddRoundedBox(new Vector3(0f, 0.88f, 0f), new Vector3(0.3f, 0.17f, 0.19f), BoxRadius, PersonBevel); // 골반
        b.AddRoundedBox(new Vector3(0f, 1.475f, 0f), new Vector3(0.08f, 0.07f, 0.08f), BoxRadius, PersonBevel); // 목
        b.AddRoundedBox(new Vector3(0f, 1.62f, 0f), new Vector3(0.19f, 0.23f, 0.21f), BoxRadius * 1.4f, PersonBevel); // 머리
        return b.ToMesh("HazardPersonTrunk");
    }

    private static Mesh PersonShin()
    {
        var b = new MeshBuilder();
        b.AddRoundedBox(new Vector3(0f, -0.2f, 0f), new Vector3(0.105f, 0.4f, 0.12f), BoxRadius, PersonBevel);
        b.AddRoundedBox(new Vector3(0f, -0.39f, 0.04f), new Vector3(0.1f, 0.06f, 0.22f), BoxRadius, PersonBevel); // 발
        return b.ToMesh("HazardPersonShin");
    }

    private static Mesh PersonForearm()
    {
        var b = new MeshBuilder();
        b.AddRoundedBox(new Vector3(0f, -0.13f, 0f), new Vector3(0.075f, 0.26f, 0.085f), BoxRadius, PersonBevel);
        b.AddRoundedBox(new Vector3(0f, -0.3f, 0f), new Vector3(0.07f, 0.09f, 0.05f), BoxRadius, PersonBevel); // 손
        return b.ToMesh("HazardPersonForearm");
    }

    private static Mesh Box(Vector3 center, Vector3 size)
    {
        var b = new MeshBuilder();
        b.AddRoundedBox(center, size, BoxRadius, PersonBevel);
        return b.ToMesh("HazardPersonPart");
    }

    // ---------- 자동차 ----------

    private static Mesh CarBody() => Cached("car_body", () =>
    {
        float[] zs = { -2.3f, -2.25f, -2.1f, -1.8f, -1.2f, -0.4f, 0.4f, 1.2f, 1.7f, 2.05f, 2.25f, 2.3f };
        float[] top = { 0.55f, 0.72f, 0.8f, 0.86f, 0.9f, 0.92f, 0.92f, 0.9f, 0.86f, 0.8f, 0.7f, 0.55f };
        float[] wid = { 1.3f, 1.62f, 1.76f, 1.82f, 1.84f, 1.84f, 1.84f, 1.84f, 1.82f, 1.76f, 1.6f, 1.3f };
        var sections = new List<MeshBuilder.Section>();
        for (int i = 0; i < zs.Length; i++)
            sections.Add(new MeshBuilder.Section(zs[i], wid[i], (top[i] + 0.24f) * 0.5f, top[i] - 0.24f));
        var b = new MeshBuilder();
        b.AddLoft(sections, 6f, 32, true, Matrix4x4.identity);
        return b.ToMesh("HazardCarBody");
    });

    private static Mesh CarDark() => Cached("car_dark", () =>
    {
        // 유리 지붕: 앞유리(+Z 쪽)는 길게 눕고 뒤유리는 짧게 선다
        float[] cz = { 1.35f, 1.25f, 0.9f, 0.3f, -0.3f, -0.75f, -1.05f, -1.15f };
        float[] ct = { 0.9f, 0.98f, 1.28f, 1.42f, 1.43f, 1.36f, 1.08f, 0.92f };
        float[] cw = { 1.6f, 1.58f, 1.42f, 1.32f, 1.32f, 1.4f, 1.55f, 1.58f };
        var sections = new List<MeshBuilder.Section>();
        for (int i = cz.Length - 1; i >= 0; i--) // Z가 커지는 순서로
            sections.Add(new MeshBuilder.Section(cz[i], cw[i], (ct[i] + 0.8f) * 0.5f, ct[i] - 0.8f));
        var b = new MeshBuilder();
        b.AddLoft(sections, 5f, 28, true, Matrix4x4.identity);
        foreach (var p in new[] { new Vector2(-0.83f, 1.38f), new Vector2(0.83f, 1.38f), new Vector2(-0.83f, -1.42f), new Vector2(0.83f, -1.42f) })
            b.AddCylinderX(new Vector3(p.x, 0.34f, p.y), 0.34f, 0.24f, 20);
        return b.ToMesh("HazardCarDark");
    });

    // ---------- 트럭 ----------

    private static Mesh TruckBody() => Cached("truck_body", () =>
    {
        var b = new MeshBuilder();
        b.AddRoundedBox(new Vector3(0f, 1.25f, 2.3f), new Vector3(2.2f, 1.9f, 1.8f), 0.18f, 3);   // 운전석
        b.AddRoundedBox(new Vector3(0f, 1.65f, -1.1f), new Vector3(2.4f, 2.5f, 4.8f), 0.08f, 2);  // 짐칸
        return b.ToMesh("HazardTruckBody");
    });

    private static Mesh TruckDark() => Cached("truck_dark", () =>
    {
        var b = new MeshBuilder();
        b.AddRoundedBox(new Vector3(0f, 1.75f, 3.17f), new Vector3(1.9f, 0.6f, 0.08f), 0.03f, 2); // 앞유리
        foreach (var z in new[] { 2.3f, -0.6f, -2.6f })
            foreach (var x in new[] { -1.0f, 1.0f })
                b.AddCylinderX(new Vector3(x, 0.45f, z), 0.45f, 0.32f, 20);
        return b.ToMesh("HazardTruckDark");
    });

    // ---------- 자전거 ----------

    private static Mesh BikeBody() => Cached("bike_body", () =>
    {
        var b = new MeshBuilder();
        Vector3 rear = new Vector3(0f, 0.34f, -0.52f), front = new Vector3(0f, 0.34f, 0.52f);
        Vector3 crank = new Vector3(0f, 0.33f, -0.05f), seat = new Vector3(0f, 0.82f, -0.2f), head = new Vector3(0f, 0.86f, 0.38f);
        foreach (var seg in new[] { (rear, crank), (crank, seat), (seat, rear), (crank, head), (seat, head), (head, front) })
            b.AddTube(seg.Item1, seg.Item2, 0.022f, 10);
        b.AddTube(head, new Vector3(0f, 1.0f, 0.33f), 0.02f, 10);       // 핸들 기둥
        b.AddTube(seat, new Vector3(0f, 0.86f, -0.22f), 0.018f, 8);     // 안장 기둥
        b.AddTorusX(rear, 0.31f, 0.008f, 32, 6);                         // 바퀴살 테
        b.AddTorusX(front, 0.31f, 0.008f, 32, 6);
        return b.ToMesh("HazardBikeBody");
    });

    private static Mesh BikeDark() => Cached("bike_dark", () =>
    {
        var b = new MeshBuilder();
        b.AddTorusX(new Vector3(0f, 0.34f, -0.52f), 0.34f, 0.028f, 36, 10); // 타이어
        b.AddTorusX(new Vector3(0f, 0.34f, 0.52f), 0.34f, 0.028f, 36, 10);
        b.AddTube(new Vector3(-0.24f, 1.0f, 0.33f), new Vector3(0.24f, 1.0f, 0.33f), 0.016f, 8); // 손잡이
        b.AddRoundedBox(new Vector3(0f, 0.87f, -0.22f), new Vector3(0.12f, 0.05f, 0.26f), 0.02f, 2); // 안장
        return b.ToMesh("HazardBikeDark");
    });

    // ---------- 킥보드 ----------

    private static Mesh KickBody() => Cached("kick_body", () =>
    {
        var b = new MeshBuilder();
        b.AddRoundedBox(new Vector3(0f, 0.12f, -0.05f), new Vector3(0.16f, 0.05f, 0.82f), 0.02f, 2); // 발판
        b.AddTube(new Vector3(0f, 0.12f, 0.38f), new Vector3(0f, 1.02f, 0.44f), 0.022f, 10);       // 기둥
        return b.ToMesh("HazardKickBody");
    });

    private static Mesh KickDark() => Cached("kick_dark", () =>
    {
        var b = new MeshBuilder();
        b.AddCylinderX(new Vector3(0f, 0.09f, 0.44f), 0.09f, 0.05f, 16);
        b.AddCylinderX(new Vector3(0f, 0.09f, -0.48f), 0.09f, 0.05f, 16);
        b.AddTube(new Vector3(-0.22f, 1.02f, 0.44f), new Vector3(0.22f, 1.02f, 0.44f), 0.018f, 8); // 손잡이
        return b.ToMesh("HazardKickDark");
    });

    // ---------- 볼라드 ----------

    private static Mesh BollardBody() => Cached("bollard_body", () =>
    {
        var b = new MeshBuilder();
        b.AddLathe(new[]
        {
            new Vector2(0f, 0f), new Vector2(0.12f, 0f), new Vector2(0.12f, 0.03f), new Vector2(0.1f, 0.06f),
            new Vector2(0.1f, 0.8f), new Vector2(0.098f, 0.86f), new Vector2(0.085f, 0.91f), new Vector2(0.05f, 0.945f), new Vector2(0f, 0.955f),
        }, 24, Vector3.zero);
        return b.ToMesh("HazardBollardBody");
    });

    private static Mesh BollardDark() => Cached("bollard_dark", () =>
    {
        var b = new MeshBuilder();
        b.AddLathe(new[] { new Vector2(0.103f, 0.67f), new Vector2(0.103f, 0.73f) }, 24, Vector3.zero); // 반사 띠
        return b.ToMesh("HazardBollardDark");
    });

    private static Mesh Cached(string key, System.Func<Mesh> make)
    {
        if (!meshes.TryGetValue(key, out Mesh m) || m == null)
        {
            m = make();
            meshes[key] = m;
        }
        return m;
    }

    /// <summary>테스트용: 만든 메시를 모두 지운다.</summary>
    public static void ClearCacheForTests()
    {
        foreach (var m in meshes.Values) if (m != null) Object.DestroyImmediate(m);
        meshes.Clear();
    }

    /// <summary>모델 전체 삼각형 수 (테스트·성능 확인용)</summary>
    public static int TriangleCount(GameObject model)
    {
        int n = 0;
        foreach (var f in model.GetComponentsInChildren<MeshFilter>(true))
            if (f.sharedMesh != null) n += (int)(f.sharedMesh.GetIndexCount(0) / 3);
        return n;
    }
}

/// <summary>
/// 코드로 만든 사람 모델의 자세. 따로 Update를 돌지 않고 HazardFloorView가 모델을 옮길 때 Step을 부른다.
/// 0.4m/s보다 느리면 한쪽 다리에 무게를 둔 서 있는 자세, 빠르면 속도에 맞춰 걷는다(보폭 주기).
/// </summary>
public class HazardPersonPose : MonoBehaviour
{
    public Transform leftHip, rightHip, leftKnee, rightKnee, leftShoulder, rightShoulder, leftElbow, rightElbow;

    private const float WalkSpeed = 0.4f;
    private float phase;
    private float walk; // 0 서 있음 ~ 1 걷는 중 (부드럽게 바뀐다)

    public void Step(float speed, float dt)
    {
        float target = speed > WalkSpeed ? 1f : 0f;
        walk = dt > 0f ? Mathf.MoveTowards(walk, target, dt * 3f) : target;
        phase += dt * Mathf.Clamp(speed, 0.6f, 2.2f) * 3.2f; // 빠를수록 걸음이 잦다
        float s = Mathf.Sin(phase) * walk;

        // 서 있는 자세: 오른발을 살짝 앞에, 팔은 조금 굽힘. 걷기: 다리와 팔을 반대로 흔든다(라디안 → 도)
        float stand = 1f - walk;
        Set(leftHip, (-0.16f * stand + 0.42f * s));
        Set(rightHip, (0.16f * stand - 0.42f * s));
        // 무릎은 뒤로(-), 팔꿈치는 앞으로(+) 굽는다
        Set(leftKnee, -(0.02f * stand + Mathf.Max(0f, -s) * 0.55f));
        Set(rightKnee, -(0.12f * stand + Mathf.Max(0f, s) * 0.55f));
        Set(leftShoulder, (0.14f * stand - 0.32f * s), -0.07f); // 팔을 몸 바깥쪽으로 살짝 벌린다
        Set(rightShoulder, (-0.14f * stand + 0.32f * s), 0.07f);
        Set(leftElbow, 0.18f * stand + 0.28f * walk);
        Set(rightElbow, 0.18f * stand + 0.28f * walk);
    }

    // x축(앞뒤) 회전, 선택으로 z축(옆) 회전. 값은 라디안. 양수 x = 아래로 늘어진 팔다리 끝이 앞(+Z)으로 나간다.
    private static void Set(Transform t, float xRad, float zRad = 0f)
    {
        if (t == null) return;
        t.localRotation = Quaternion.Euler(-xRad * Mathf.Rad2Deg, 0f, zRad * Mathf.Rad2Deg);
    }
}
