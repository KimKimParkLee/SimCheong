using System.Collections;
using System.Reflection;
using Esri.ArcGISMapsSDK.Components;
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
