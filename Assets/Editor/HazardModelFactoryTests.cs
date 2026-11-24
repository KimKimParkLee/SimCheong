using NUnit.Framework;
using UnityEngine;

// A-27: 코드로 만든 위험 대상 모델과 라벨 크기 확인
public class HazardModelFactoryTests
{
    private Material body, dark;

    [SetUp]
    public void SetUp()
    {
        var temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
        body = new Material(temp.GetComponent<Renderer>().sharedMaterial);
        dark = new Material(body);
        Object.DestroyImmediate(temp);
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(body);
        Object.DestroyImmediate(dark);
        HazardModelFactory.ClearCacheForTests();
    }

    [TestCase("person", 9, 3000)]
    [TestCase("car", 2, 4000)]
    [TestCase("truck", 2, 3000)]
    [TestCase("bicycle", 2, 4000)]
    [TestCase("kickboard", 2, 2000)]
    [TestCase("bollard", 2, 1000)]
    [TestCase("bus", 2, 3000)]
    [TestCase("motorcycle", 2, 4000)]
    [TestCase("stairs", 2, 1000)]
    [TestCase("pillar", 2, 1000)]
    [TestCase("curb", 2, 1000)]
    [TestCase("hole", 2, 1500)]
    public void Create_IsLight_AndStandsOnGroundAtItsHeight(string label, int maxRenderers, int maxTriangles)
    {
        GameObject model = HazardModelFactory.Create(label, body, dark);
        try
        {
            Assert.That(model, Is.Not.Null);
            var renderers = model.GetComponentsInChildren<MeshRenderer>();
            Assert.That(renderers.Length, Is.LessThanOrEqualTo(maxRenderers), "렌더러 수(그리는 횟수)");
            Assert.That(HazardModelFactory.TriangleCount(model), Is.LessThanOrEqualTo(maxTriangles), "삼각형 수");
            Assert.That(model.GetComponentsInChildren<Collider>().Length, Is.EqualTo(0), "콜라이더 없음 (지형 레이캐스트에 안 걸리게)");

            Bounds b = renderers[0].bounds;
            foreach (var r in renderers) b.Encapsulate(r.bounds);
            Assert.That(b.min.y, Is.EqualTo(0f).Within(0.05f), "바닥이 원점");
            Assert.That(b.size.y, Is.EqualTo(HazardModelFactory.HeightOf(label)).Within(HazardModelFactory.HeightOf(label) * 0.12f), "실제 높이");
            foreach (var r in renderers)
            {
                Assert.That(r.shadowCastingMode, Is.EqualTo(UnityEngine.Rendering.ShadowCastingMode.Off), "그림자 끔");
                Assert.That(r.sharedMaterial == body || r.sharedMaterial == dark, Is.True, "머티리얼 두 개만 같이 쓴다");
            }
        }
        finally
        {
            Object.DestroyImmediate(model);
        }
    }

    [Test]
    public void Meshes_AreSharedBetweenModels()
    {
        GameObject a = HazardModelFactory.Create("car", body, dark), b = HazardModelFactory.Create("car", body, dark);
        try
        {
            Assert.That(a.GetComponentInChildren<MeshFilter>().sharedMesh, Is.SameAs(b.GetComponentInChildren<MeshFilter>().sharedMesh));
        }
        finally
        {
            Object.DestroyImmediate(a);
            Object.DestroyImmediate(b);
        }
    }

    [Test]
    public void Supports_KnownLabelsOnly()
    {
        Assert.That(HazardModelFactory.Supports("Person"), Is.True, "대소문자 무시");
        Assert.That(HazardModelFactory.Supports("crosswalk"), Is.False, "횡단보도는 모델이 없다(바닥 표시)");
        Assert.That(HazardModelFactory.Supports(null), Is.False);
        Assert.That(HazardModelFactory.Create("tree", body, dark), Is.Null);
    }

    [Test]
    public void Car_FacesPlusZ()
    {
        // 앞유리(진회색)는 차 가운데보다 앞(+Z)에서 시작해 길게 눕는다: 진회색 부분의 가운데가 차 가운데보다 뒤쪽이 아니다
        GameObject car = HazardModelFactory.Create("car", body, dark);
        try
        {
            var bodyBounds = car.transform.Find("Body").GetComponent<MeshRenderer>().bounds;
            Assert.That(bodyBounds.size.z, Is.GreaterThan(bodyBounds.size.x * 2f), "길이 방향이 Z");
        }
        finally
        {
            Object.DestroyImmediate(car);
        }
    }

    [Test]
    public void PersonPose_WalkSwingsLegsOpposite_AndStandsStill()
    {
        GameObject person = HazardModelFactory.Create("person", body, dark);
        try
        {
            var pose = person.GetComponent<HazardPersonPose>();
            Assert.That(pose, Is.Not.Null);
            for (int i = 0; i < 20; i++) pose.Step(1.3f, 0.05f); // 1초 걷기
            float left = pose.leftHip.localEulerAngles.x, right = pose.rightHip.localEulerAngles.x;
            Assert.That(Mathf.DeltaAngle(left, 0f) * Mathf.DeltaAngle(right, 0f), Is.LessThan(0f), "걸을 때 두 다리는 반대로 흔든다");

            for (int i = 0; i < 40; i++) pose.Step(0f, 0.05f); // 멈춤
            Quaternion still = pose.leftHip.localRotation;
            pose.Step(0f, 0.05f);
            Assert.That(Quaternion.Angle(still, pose.leftHip.localRotation), Is.LessThan(0.01f), "멈추면 자세가 그대로다");
        }
        finally
        {
            Object.DestroyImmediate(person);
        }
    }

    [Test]
    public void MeshBuilder_ShapesFaceOutward()
    {
        var b = new MeshBuilder();
        b.AddRoundedBox(new Vector3(0f, 1f, 0f), new Vector3(0.4f, 0.6f, 0.2f), 0.02f, 2);
        b.AddLathe(new[] { new Vector2(0f, 0f), new Vector2(0.2f, 0f), new Vector2(0.2f, 0.5f), new Vector2(0f, 0.6f) }, 12, new Vector3(2f, 0f, 0f));
        b.AddCylinderX(new Vector3(-2f, 0.5f, 0f), 0.3f, 0.2f, 12);
        b.AddTorusX(new Vector3(0f, 0.5f, 3f), 0.3f, 0.03f, 16, 6);
        Mesh mesh = b.ToMesh("test", keepReadable: true);
        try
        {
            Vector3[] v = mesh.vertices, n = mesh.normals;
            int[] t = mesh.triangles;
            Assert.That(t.Length, Is.GreaterThan(0));
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 face = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                Vector3 avg = n[t[i]] + n[t[i + 1]] + n[t[i + 2]];
                Assert.That(Vector3.Dot(face, avg), Is.GreaterThanOrEqualTo(0f), $"삼각형 {i / 3}의 앞면이 법선 쪽");
            }
        }
        finally
        {
            Object.DestroyImmediate(mesh);
        }
    }

    // 11/23: 모형을 돌려주면(ReleaseModel) 상한 자리가 다시 비어야 한다. 11/22 정리 때 세는 수를 빼는 줄이 주석에 붙어 지워져서,
    // 모형 6개를 만든 뒤로는 새 위험에 원만 떴다(Buddy3 걷기 "중반부터 모형이 안 보임").
    [Test]
    public void ReleasedModels_FreeTheirSlots()
    {
        var go = new GameObject("floor");
        var models = new System.Collections.Generic.List<GameObject>();
        try
        {
            var view = go.AddComponent<HazardFloorView>();
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var markers = (System.Collections.IDictionary)typeof(HazardFloorView).GetField("markers", flags).GetValue(view);
            System.Type markerType = typeof(HazardFloorView).GetNestedType("Marker", System.Reflection.BindingFlags.NonPublic);
            var release = typeof(HazardFloorView).GetMethod("ReleaseModel", flags);
            var count = typeof(HazardFloorView).GetMethod("CountModels", flags);

            const int max = 6;
            var all = new System.Collections.Generic.List<object>();
            for (int i = 0; i < max; i++)
            {
                object marker = System.Activator.CreateInstance(markerType);
                var model = new GameObject("model" + i);
                models.Add(model);
                markerType.GetField("model").SetValue(marker, model);
                markerType.GetField("modelKey").SetValue(marker, "factory_car");
                markers[i] = marker;
                all.Add(marker);
            }
            Assert.That((int)count.Invoke(view, null), Is.EqualTo(max));
            Assert.That(HazardFloorView.HasModelSlot((int)count.Invoke(view, null), max), Is.False, "6개면 꽉 참");

            for (int round = 0; round < 3; round++) // 여러 번 돌려줘도 계속 빈다
            {
                release.Invoke(view, new[] { all[round] });
                Assert.That((int)count.Invoke(view, null), Is.EqualTo(max - 1 - round));
                Assert.That(HazardFloorView.HasModelSlot((int)count.Invoke(view, null), max), Is.True, "돌려준 만큼 다시 세울 수 있다");
            }
        }
        finally
        {
            foreach (var m in models) if (m != null) Object.DestroyImmediate(m);
            Object.DestroyImmediate(go);
        }
    }

    [Test]
    public void LabelScale_GrowsWithDistance_WithinLimits()
    {
        Assert.That(HazardFloorView.LabelScaleFor(10f), Is.EqualTo(1f).Within(1e-5f), "기준 거리에서 1");
        Assert.That(HazardFloorView.LabelScaleFor(5f), Is.EqualTo(0.5f).Within(1e-5f), "가까우면 작게 (화면에서는 같은 크기)");
        Assert.That(HazardFloorView.LabelScaleFor(0.5f), Is.EqualTo(0.2f).Within(1e-5f), "아주 가까워도 너무 작아지지 않게");
        Assert.That(HazardFloorView.LabelScaleFor(100f), Is.EqualTo(4f).Within(1e-5f), "아주 멀어도 너무 커지지 않게");
    }

    // A-31: 처음 나타날 때 0에서 1까지 끊김 없이 늘고, 처음엔 빠르게(절반 시간에 87.5%) 끝에서 천천히 멈춘다
    [Test]
    public void AppearProgress_EasesFromZeroToOne()
    {
        const float d = 0.35f;
        Assert.That(HazardFloorView.AppearProgress(0f, d), Is.EqualTo(0f));
        Assert.That(HazardFloorView.AppearProgress(d * 0.5f, d), Is.EqualTo(0.875f).Within(1e-4f));
        Assert.That(HazardFloorView.AppearProgress(d, d), Is.EqualTo(1f));
        Assert.That(HazardFloorView.AppearProgress(5f, d), Is.EqualTo(1f), "다 나타난 뒤엔 1");
        Assert.That(HazardFloorView.AppearProgress(0f, 0f), Is.EqualTo(1f), "0초면 예전처럼 바로");
        float last = 0f;
        for (int i = 1; i <= 35; i++)
        {
            float p = HazardFloorView.AppearProgress(i * 0.01f, d);
            Assert.That(p, Is.GreaterThanOrEqualTo(last), "줄어들지 않는다");
            last = p;
        }
    }

    // A-31: 사라질 때는 1에서 0으로 끊김 없이 줄고(처음엔 천천히), 줄어들던 크기에서 다시 커질 시작 시각을 되돌려 찾는다
    [Test]
    public void LeaveProgress_ShrinksToZero_AndAppearElapsedForInverts()
    {
        const float d = 0.35f;
        Assert.That(HazardFloorView.LeaveProgress(0f, d), Is.EqualTo(1f));
        Assert.That(HazardFloorView.LeaveProgress(d * 0.5f, d), Is.EqualTo(0.875f).Within(1e-4f), "절반 시간에 아직 크게 남는다");
        Assert.That(HazardFloorView.LeaveProgress(d, d), Is.EqualTo(0f));
        Assert.That(HazardFloorView.LeaveProgress(0f, 0f), Is.EqualTo(0f), "0초면 예전처럼 바로 사라진다");
        float last = 1f;
        for (int i = 1; i <= 35; i++)
        {
            float p = HazardFloorView.LeaveProgress(i * 0.01f, d);
            Assert.That(p, Is.LessThanOrEqualTo(last), "커지지 않는다");
            last = p;
        }
        foreach (float f in new[] { 0f, 0.2f, 0.5f, 0.9f, 1f })
            Assert.That(HazardFloorView.AppearProgress(HazardFloorView.AppearElapsedFor(f, d), d), Is.EqualTo(f).Within(1e-4f), $"크기 {f}에서 이어서 커진다");
    }

    // 11/22: 4m 안에서 차 모형을 통째로 숨기던 것을 거리에 따른 페이드로 바꿨다. 가까워도 사라지지 않는다.
    [Test]
    public void NearVehicleAlpha_FadesWithDistance_NeverDisappears()
    {
        Assert.That(HazardFloorView.NearVehicleAlpha(8f, 6f, 2.5f, 0.35f), Is.EqualTo(1f), "멀면 그대로");
        Assert.That(HazardFloorView.NearVehicleAlpha(6f, 6f, 2.5f, 0.35f), Is.EqualTo(1f).Within(1e-4f));
        float mid = HazardFloorView.NearVehicleAlpha(4.25f, 6f, 2.5f, 0.35f);
        Assert.That(mid, Is.EqualTo(0.675f).Within(1e-3f), "가운데는 반쯤");
        Assert.That(HazardFloorView.NearVehicleAlpha(1f, 6f, 2.5f, 0.35f), Is.EqualTo(0.35f), "아주 가까워도 사라지지 않는다");
        Assert.That(HazardFloorView.NearVehicleAlpha(3f, 6f, 2.5f, 0.35f), Is.LessThan(HazardFloorView.NearVehicleAlpha(5f, 6f, 2.5f, 0.35f)), "가까울수록 더 투명");
    }
}
