using System.Collections;
using System.Reflection;
using Esri.ArcGISMapsSDK.Components;
using Esri.GameEngine.Geometry;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

// #24: GPS를 켜기 전에 PermissionGate 결과를 기다리는지 검증한다. useGps를 꺼서 실제 GPS는 실행하지 않는다.
public class GeoAnchorPermissionTests
{
    private GameObject controllerObject;
    private GeoAnchorController controller;
    private PermissionGate.Result originalState;

    [SetUp]
    public void SetUp()
    {
        originalState = PermissionGate.State;
        controllerObject = new GameObject("#24 Controller");
        controllerObject.SetActive(false);
        controller = controllerObject.AddComponent<GeoAnchorController>();
        typeof(GeoAnchorController)
            .GetField("useGps", BindingFlags.NonPublic | BindingFlags.Instance)
            .SetValue(controller, false);
        SetPermissionState(PermissionGate.Result.Pending);
    }

    [TearDown]
    public void TearDown()
    {
        SetPermissionState(originalState);
        UnityEngine.Object.DestroyImmediate(controllerObject);
    }

    [Test]
    public void WaitsWhilePermissionIsPending()
    {
        IEnumerator start = InvokeStart();

        Assert.IsTrue(start.MoveNext());
        Assert.IsInstanceOf<WaitUntil>(start.Current);
        Assert.IsTrue(((WaitUntil)start.Current).keepWaiting);
    }

    [TestCase(PermissionGate.Result.CameraDenied)]
    [TestCase(PermissionGate.Result.LocationDenied)]
    public void KeepsWaitingWithoutAnchoringWhileDenied(PermissionGate.Result denied)
    {
        IEnumerator start = InvokeStart();
        Assert.IsTrue(start.MoveNext());

        SetPermissionState(denied);

        Assert.IsTrue(((WaitUntil)start.Current).keepWaiting);
        Assert.IsFalse(controller.IsAnchored);
    }

    [Test]
    public void ContinuesToAnchoringWhenGranted()
    {
        AssertContinuesAfter(PermissionGate.Result.Granted);
    }

    // #49: 거부한 뒤 설정에서 허용하고 돌아오면 앱을 다시 켜지 않아도 이어서 시작한다.
    [TestCase(PermissionGate.Result.CameraDenied)]
    [TestCase(PermissionGate.Result.LocationDenied)]
    public void ContinuesToAnchoringWhenGrantedAfterDenied(PermissionGate.Result denied)
    {
        AssertContinuesAfter(denied, PermissionGate.Result.Granted);
    }

    // 위경도가 0인 위치 컴포넌트를 넣어, 관문을 지나 폴백 좌표 확인에서 멈추는지 로그로 확인한다.
    // 지도 초기화까지 가지 않으므로 ArcGIS 지도는 필요 없다.
    private void AssertContinuesAfter(params PermissionGate.Result[] states)
    {
        var locationObject = new GameObject("#24 Location");
        locationObject.SetActive(false);
        try
        {
            var location = locationObject.AddComponent<ArcGISLocationComponent>();
            location.Position = new ArcGISPoint(0, 0, 0, ArcGISSpatialReference.WGS84());
            typeof(GeoAnchorController)
                .GetField("playerLocation", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(controller, location);

            IEnumerator start = InvokeStart();
            Assert.IsTrue(start.MoveNext());
            var gate = (WaitUntil)start.Current;

            foreach (PermissionGate.Result state in states)
            {
                Assert.IsTrue(gate.keepWaiting, "허용되기 전에는 기다려야 한다.");
                SetPermissionState(state);
            }
            Assert.IsFalse(gate.keepWaiting);

            LogAssert.Expect(LogType.Log, "[GeoAnchor] GPS 미사용/실패 - Inspector 폴백 위치 사용");
            LogAssert.Expect(LogType.Error, "[GeoAnchor] 폴백 위경도가 설정 안 됨 - 중단");
            Assert.IsFalse(start.MoveNext());
            Assert.IsFalse(controller.IsAnchored);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(locationObject);
        }
    }

    private IEnumerator InvokeStart()
    {
        return (IEnumerator)typeof(GeoAnchorController)
            .GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(controller, null);
    }

    private static void SetPermissionState(PermissionGate.Result state)
    {
        typeof(PermissionGate).GetProperty("State").SetValue(null, state);
    }
}
