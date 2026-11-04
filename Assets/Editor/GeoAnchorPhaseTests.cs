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
