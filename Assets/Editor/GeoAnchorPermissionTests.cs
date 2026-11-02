using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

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
    public void StopsWithoutAnchoringWhenDenied(PermissionGate.Result denied)
    {
        IEnumerator start = InvokeStart();
        Assert.IsTrue(start.MoveNext());

        SetPermissionState(denied);

        Assert.IsFalse(((WaitUntil)start.Current).keepWaiting);
        Assert.IsFalse(start.MoveNext());
        Assert.IsFalse(controller.IsAnchored);
    }

    [Test]
    public void ContinuesToAnchoringWhenGranted()
    {
        IEnumerator start = InvokeStart();
        Assert.IsTrue(start.MoveNext());

        SetPermissionState(PermissionGate.Result.Granted);

        Assert.IsFalse(((WaitUntil)start.Current).keepWaiting);
        // 지도 컴포넌트를 붙이지 않았으므로, 관문을 지나 폴백 좌표를 읽는 지점에서 예외가 난다.
        // 거부 경로는 예외 없이 끝나므로 이 예외가 관문을 통과했다는 증거다.
        Assert.Catch<Exception>(() => start.MoveNext());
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
