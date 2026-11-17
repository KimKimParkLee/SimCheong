using System.Collections;
using System.Reflection;
using Esri.ArcGISMapsSDK.Components;
using Esri.ArcGISMapsSDK.Utils;
using Esri.GameEngine.Geometry;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

// #74: 위치 쪽 앱 단계와 폴백 좌표 사용 여부를 검증한다. useGps를 꺼서 실제 GPS는 실행하지 않는다.
// LocatingGps(S2)는 실제 GPS를 기다릴 때만 머무는 단계라 폰에서 확인한다.
public class GeoAnchorPhaseTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private GameObject root;
    private GeoAnchorController controller;
    private ArcGISLocationComponent location;
    private PermissionGate.Result originalState;

    [SetUp]
    public void SetUp()
    {
        originalState = PermissionGate.State;

        root = new GameObject("#74 Root");
        root.SetActive(false);
        controller = root.AddComponent<GeoAnchorController>();
        location = root.AddComponent<ArcGISLocationComponent>();

        var xrOrigin = new GameObject("#74 XR Origin").transform;
        xrOrigin.SetParent(root.transform, false);
        var arTracker = new GameObject("#74 AR Camera").transform;
        arTracker.SetParent(xrOrigin, false);

        SetField("useGps", false);
        SetField("playerLocation", location);
        SetField("arcGISMap", root.AddComponent<ArcGISMapComponent>());
        SetField("xrOrigin", xrOrigin);
        SetField("arTracker", arTracker);
        SetPermissionState(PermissionGate.Result.Pending);
    }

    [TearDown]
    public void TearDown()
    {
        SetPermissionState(originalState);
        Object.DestroyImmediate(root);
    }

    [Test]
    public void StaysAtCheckingPermissionWhileWaiting()
    {
        IEnumerator start = InvokeStart();

        Assert.IsTrue(start.MoveNext());

        Assert.AreEqual(AppPhase.CheckingPermission, controller.AnchorPhase);
        Assert.IsFalse(controller.IsUsingFallbackLocation);
    }

    [Test]
    public void GivingUpWithoutAnyLocationReportsGpsFailed()
    {
        location.Position = new ArcGISPoint(0, 0, 0, ArcGISSpatialReference.WGS84());
        IEnumerator start = InvokeStart();
        Assert.IsTrue(start.MoveNext());
        SetPermissionState(PermissionGate.Result.Granted);

        LogAssert.Expect(LogType.Log, "[GeoAnchor] GPS 미사용/실패 - Inspector 폴백 위치 사용");
        LogAssert.Expect(LogType.Error, "[GeoAnchor] 폴백 위경도가 설정 안 됨 - 중단");
        Assert.IsFalse(start.MoveNext(), "앵커링을 포기하고 끝나야 한다.");

        Assert.AreEqual(AppPhase.GpsFailed, controller.AnchorPhase);
        Assert.IsFalse(controller.IsAnchored);
        Assert.IsFalse(controller.IsUsingFallbackLocation, "쓸 좌표가 없으니 폴백으로 진행 중이 아니다.");
    }

    [Test]
    public void FallbackLocationGoesThroughEachPhase()
    {
        location.Position = new ArcGISPoint(127.0, 36.0, 0, ArcGISSpatialReference.WGS84());
        IEnumerator start = InvokeStart();
        Assert.IsTrue(start.MoveNext());
        SetPermissionState(PermissionGate.Result.Granted);

        Assert.IsTrue(start.MoveNext(), "지도 로딩을 기다린다.");
        Assert.AreEqual(AppPhase.HoldingStill, controller.AnchorPhase);
        Assert.IsTrue(controller.IsUsingFallbackLocation);
        Assert.IsFalse(controller.IsAnchored);

        while (start.MoveNext())
        {
            Assert.AreEqual(AppPhase.HoldingStill, controller.AnchorPhase);
        }

        Assert.IsTrue(controller.IsAnchored);
        Assert.AreEqual(AppPhase.WalkingToAlign, controller.AnchorPhase);
        Assert.IsTrue(controller.IsUsingFallbackLocation, "앵커링 뒤에도 실제 위치가 아니라는 사실은 남아야 한다.");

        controller.ManualConfirmHeadingToCurrentDirection();

        Assert.AreEqual(AppPhase.Guiding, controller.AnchorPhase);
        Assert.IsTrue(controller.IsFullyReady);
    }

    // #75: 실제 사용자 빌드에서는 저장된 좌표로 안내를 시작하면 안 된다.
    [TestCase(false, true, false, false, false)] // 실제 폰, 사용자 빌드
    [TestCase(true, true, false, false, true)] // 실제 폰, 시연 설정
    [TestCase(false, false, false, false, true)] // GPS를 끈 설정
    [TestCase(false, true, true, false, true)] // 에디터
    [TestCase(true, true, true, true, false)] // 에디터에서 GPS 실패 안내 확인 중
    public void FallbackIsAllowedOnlyOutsideUserBuilds(bool allowFallback, bool useGps, bool isEditor, bool simulating, bool expected)
    {
        Assert.AreEqual(expected, GeoAnchorController.CanUseFallback(allowFallback, useGps, isEditor, simulating));
    }

    [Test]
    public void GpsFailureDoesNotStartGuidance()
    {
        IEnumerator start = StartWithGpsFailure();

        for (int retry = 0; retry < 5; retry++)
        {
            Assert.IsTrue(start.MoveNext(), "포기하지 않고 계속 다시 시도해야 한다.");
            Assert.IsInstanceOf<WaitForSeconds>(start.Current);
            Assert.AreEqual(AppPhase.GpsFailed, controller.AnchorPhase);
            Assert.IsFalse(controller.IsUsingFallbackLocation);
            Assert.IsFalse(controller.IsAnchored);
        }
    }

    [Test]
    public void GpsRecoveryContinuesWithRealLocation()
    {
        IEnumerator start = StartWithGpsFailure();
        Assert.IsTrue(start.MoveNext());
        Assert.AreEqual(AppPhase.GpsFailed, controller.AnchorPhase);

        SetField("gpsFix", ((double, double, double)?)(127.5, 36.5, 90.0));

        Assert.IsTrue(start.MoveNext(), "지도 로딩을 기다린다.");
        Assert.AreEqual(AppPhase.HoldingStill, controller.AnchorPhase);
        Assert.IsFalse(controller.IsUsingFallbackLocation, "GPS로 복구했으니 폴백이 아니다.");

        while (start.MoveNext()) { }

        Assert.IsTrue(controller.IsAnchored);
        Assert.IsFalse(controller.IsUsingFallbackLocation);
        Assert.AreEqual(127.5, (double)typeof(GeoAnchorController).GetField("startLon", Private).GetValue(controller));
        Assert.AreEqual(36.5, (double)typeof(GeoAnchorController).GetField("startLat", Private).GetValue(controller));
    }

    // 에디터에서 안내를 확인한 뒤 끄면 앱을 다시 켜지 않아도 이어서 진행한다.
    [Test]
    public void StoppingEditorSimulationContinuesWithFallback()
    {
        IEnumerator start = StartWithGpsFailure();
        Assert.IsTrue(start.MoveNext());

        SetField("editorSimulateGpsFailure", false);

        for (int step = 0; step < 50 && controller.AnchorPhase == AppPhase.GpsFailed; step++)
        {
            Assert.IsTrue(start.MoveNext());
        }

        Assert.AreEqual(AppPhase.HoldingStill, controller.AnchorPhase);
        Assert.IsTrue(controller.IsUsingFallbackLocation);
    }

    // 위치 서비스가 꺼져 있으면 하늘이 트인 곳으로 가도 해결되지 않으니 안내를 나눌 수 있어야 한다.
    [Test]
    public void LocationServiceOffIsReportedAsGpsFailure()
    {
        SetField("useGps", true);
        SetField("editorSimulateLocationServiceOff", true);
        location.Position = new ArcGISPoint(127.0, 36.0, 0, ArcGISSpatialReference.WGS84());
        IEnumerator start = InvokeStart();
        Assert.IsTrue(start.MoveNext());
        SetPermissionState(PermissionGate.Result.Granted);

        Assert.IsTrue(start.MoveNext());

        Assert.AreEqual(AppPhase.GpsFailed, controller.AnchorPhase);
        Assert.IsTrue(controller.IsLocationServiceOff);
        Assert.IsFalse(controller.IsUsingFallbackLocation, "사용자 빌드처럼 저장된 좌표로 넘어가면 안 된다.");
    }

    // 에디터에서는 두 시뮬레이션을 따로 확인할 수 있어야 한다. 실제 위치 서비스 값은 폰에서 확인한다.
    [Test]
    public void GpsFailureSimulationIsNotReportedAsLocationServiceOff()
    {
        SetField("useGps", true);
        SetField("editorSimulateGpsFailure", true);

        Assert.IsFalse(controller.IsLocationServiceOff);
    }

    // GPS를 끈 설정에서는 위치 서비스를 켜라고 안내할 이유가 없다.
    [Test]
    public void LocationServiceIsNotReportedWhenGpsIsNotUsed()
    {
        SetField("useGps", false);
        SetField("editorSimulateLocationServiceOff", true);

        Assert.IsFalse(controller.IsLocationServiceOff);
    }

    // #160: 지도 범위(원)의 중심은 시작점이고, 사용자가 반경의 30%를 벗어나면 사용자 위치로 옮긴다.
    // 예전에는 Extent에서 받은 객체를 고쳐 다시 넣어 SDK가 무시했고, 시작점에서 멀어지면 지형이 없어 탐지가 전부 버려졌다.
    [Test]
    public void MapExtentStartsAtAnchorAndFollowsUser()
    {
        const double radius = 500.0;
        SetField("extentRadiusMeters", radius);
        AnchorWithFallback();
        ArcGISMapComponent map = (ArcGISMapComponent)typeof(GeoAnchorController).GetField("arcGISMap", Private).GetValue(controller);
        Transform tracker = (Transform)typeof(GeoAnchorController).GetField("arTracker", Private).GetValue(controller);

        Assert.IsFalse(map.Extent.UseOriginAsCenter);
        Assert.AreEqual(radius, map.Extent.ShapeDimensions.x, 0.001);
        ArcGISPoint start = map.Extent.GeographicCenter.FromInstanceData();
        Assert.AreEqual(127.0, start.X, 1e-6);
        Assert.AreEqual(36.0, start.Y, 1e-6);

        tracker.localPosition = new Vector3(0f, 0f, 140f); // 반경의 30%(150m) 안
        InvokeLateUpdate();
        Assert.AreEqual(36.0, map.Extent.GeographicCenter.FromInstanceData().Y, 1e-6, "조금 걸어서는 옮기지 않는다.");

        tracker.localPosition = new Vector3(0f, 0f, 160f);
        LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("지도 범위 중심을 사용자 위치로 옮김"));
        InvokeLateUpdate();
        ArcGISPoint moved = map.Extent.GeographicCenter.FromInstanceData();
        Assert.AreEqual(36.0 + 160.0 / 111320.0, moved.Y, 1e-6, "북쪽으로 160m 걸었으면 중심도 그만큼 옮긴다.");
        Assert.AreEqual(127.0, moved.X, 1e-6);
        Assert.AreEqual(radius, map.Extent.ShapeDimensions.x, 0.001);
    }

    [TestCase(149.0, 0.0, false)]
    [TestCase(151.0, 0.0, true)]
    [TestCase(110.0, 110.0, true)] // 약 156m
    [TestCase(-100.0, -100.0, false)] // 약 141m
    public void ExtentRecentersAfterThirtyPercentOfRadius(double east, double north, bool expected)
    {
        Assert.AreEqual(expected, GeoAnchorController.ShouldRecenterExtent(east, north, 500.0));
    }

    // #180: AR 평면으로 잰 폰 높이가 들어오면 GeoPlayer 높이를 그쪽으로 옮기고, 범위 밖이거나 없으면 마지막 값을 유지한다.
    [Test]
    public void EyeHeightFollowsMeasuredPhoneHeight()
    {
        SetField("eyeHeight", 1.5f);
        float? phone = null;
        SetField("phoneHeightSource", (System.Func<float?>)(() => phone));
        AnchorWithFallback();
        MethodInfo step = typeof(GeoAnchorController).GetMethod("StepEyeHeight", Private);

        step.Invoke(controller, new object[] { 1f });
        Assert.AreEqual(1.5f, controller.CurrentEyeHeight, 1e-4f, "폰 높이를 모르면 기본값이다.");

        phone = 1.3f;
        step.Invoke(controller, new object[] { 30f });
        Assert.AreEqual(1.3f, controller.CurrentEyeHeight, 0.01f);

        phone = 3.0f; // 범위 밖(잘못 잡힌 평면)
        step.Invoke(controller, new object[] { 30f });
        Assert.AreEqual(1.3f, controller.CurrentEyeHeight, 0.01f);

        phone = 2.1f; // #185: 11/17 걷기에서 오르막 아래쪽 옛 평면이 뽑혔을 때 값. 손에 든 폰으로는 너무 높다
        step.Invoke(controller, new object[] { 30f });
        Assert.AreEqual(1.3f, controller.CurrentEyeHeight, 0.01f, "높게 틀린 값은 거리를 길게 만들어 쓰지 않는다.");

        phone = null; // 평면이 잠깐 안 보임
        step.Invoke(controller, new object[] { 30f });
        Assert.AreEqual(1.3f, controller.CurrentEyeHeight, 0.01f, "한 번 잰 폰 높이는 유지한다.");

        phone = 1.65f; // 키 큰 사람이 눈높이로 든 폰
        step.Invoke(controller, new object[] { 30f });
        Assert.AreEqual(1.65f, controller.CurrentEyeHeight, 0.01f);
    }

    [Test]
    public void EyeHeightMovesSlowly()
    {
        float oneSecond = GeoAnchorController.SmoothEyeHeight(1.5f, 1.3f, 1f);
        Assert.That(oneSecond, Is.InRange(1.4f, 1.47f), "1초에 다 옮기지 않는다(시간 상수 3초).");
        Assert.AreEqual(1.3f, GeoAnchorController.SmoothEyeHeight(1.5f, 1.3f, 30f), 0.001f);
        Assert.AreEqual(1.5f, GeoAnchorController.SmoothEyeHeight(1.5f, 1.3f, 0f), 1e-6f);
    }

    private void AnchorWithFallback()
    {
        location.Position = new ArcGISPoint(127.0, 36.0, 0, ArcGISSpatialReference.WGS84());
        IEnumerator start = InvokeStart();
        Assert.IsTrue(start.MoveNext());
        SetPermissionState(PermissionGate.Result.Granted);
        while (start.MoveNext()) { }
        Assert.IsTrue(controller.IsAnchored);
        controller.ManualConfirmHeadingToCurrentDirection();
    }

    private void InvokeLateUpdate()
    {
        typeof(GeoAnchorController).GetMethod("LateUpdate", Private).Invoke(controller, null);
    }

    private IEnumerator StartWithGpsFailure()
    {
        location.Position = new ArcGISPoint(127.0, 36.0, 0, ArcGISSpatialReference.WGS84());
        SetField("useGps", true);
        SetField("editorSimulateGpsFailure", true);
        IEnumerator start = InvokeStart();
        Assert.IsTrue(start.MoveNext());
        SetPermissionState(PermissionGate.Result.Granted);
        return start;
    }

    private IEnumerator InvokeStart()
    {
        return (IEnumerator)typeof(GeoAnchorController).GetMethod("Start", Private).Invoke(controller, null);
    }

    private void SetField(string name, object value)
    {
        typeof(GeoAnchorController).GetField(name, Private).SetValue(controller, value);
    }

    private static void SetPermissionState(PermissionGate.Result state)
    {
        typeof(PermissionGate).GetProperty("State").SetValue(null, state);
    }
}
