using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// 실제 Transform 계층으로 B-5를 검증한다. 씬이나 ArcGIS/GPS 초기화는 실행하지 않는다.
public class GeoAnchorControllerTests
{
    private GameObject controllerObject;
    private GameObject originObject;
    private GameObject externalTrackerObject;
    private GeoAnchorController controller;
    private Transform origin;
    private Transform cameraOffset;
    private Transform tracker;

    [SetUp]
    public void SetUp()
    {
        controllerObject = new GameObject("B5 Controller");
        controllerObject.SetActive(false);
        controller = controllerObject.AddComponent<GeoAnchorController>();
        originObject = new GameObject("B5 XR Origin");
        origin = originObject.transform;
        cameraOffset = new GameObject("Camera Offset").transform;
        cameraOffset.SetParent(origin, false);
        tracker = new GameObject("AR Camera").transform;
        tracker.SetParent(cameraOffset, false);
        tracker.localPosition = new Vector3(0f, 1.6f, 0f);
        SetField("xrOrigin", origin);
        SetField("arTracker", tracker);
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(controllerObject);
        Object.DestroyImmediate(originObject);
        if (externalTrackerObject != null) Object.DestroyImmediate(externalTrackerObject);
    }

    [TestCase(0f)]
    [TestCase(90f)]
    [TestCase(-90f)]
    [TestCase(180f)]
    public void ForwardMovementAppliesHeadingOnce(float originYaw)
    {
        origin.SetPositionAndRotation(new Vector3(120f, 5f, -70f), Quaternion.Euler(0f, originYaw, 0f));
        SetField("yawOffsetDegrees", 90f);
        SetField("arStartPosition", Read<Vector3>("GetArTrackingPosition"));
        tracker.localPosition += Vector3.forward * 3f;

        AssertVector(Vector3.right * 3f, Read<Vector3>("GetMappedArDisplacement"));
    }

    [TestCase(0f)]
    [TestCase(90f)]
    [TestCase(-90f)]
    [TestCase(180f)]
    public void CameraForwardAppliesHeadingOnce(float originYaw)
    {
        origin.rotation = Quaternion.Euler(0f, originYaw, 0f);
        SetField("yawOffsetDegrees", 90f);

        AssertVector(Vector3.right, Read<Quaternion>("GetMappedArRotation") * Vector3.forward);
    }

    [Test]
    public void InitialHeadingIgnoresExistingOriginRotation()
    {
        origin.rotation = Quaternion.Euler(0f, 60f, 0f);
        tracker.localRotation = Quaternion.Euler(-15f, 30f, 0f);

        Assert.That(Mathf.Abs(Mathf.DeltaAngle(30f, Read<Quaternion>("GetArTrackingRotation").eulerAngles.y)),
            Is.LessThan(0.001f));
    }

    [Test]
    public void OriginTranslationAndRotationDoNotCreateWalking()
    {
        SetField("yawOffsetDegrees", 90f);
        SetField("arStartPosition", Read<Vector3>("GetArTrackingPosition"));
        origin.SetPositionAndRotation(new Vector3(-40f, 8f, 30f), Quaternion.Euler(0f, -90f, 0f));

        AssertVector(Vector3.zero, Read<Vector3>("GetMappedArDisplacement"));
        AssertVector(Vector3.right, Read<Quaternion>("GetMappedArRotation") * Vector3.forward);
    }

    [Test]
    public void IntermediateCameraOffsetIsIncludedInTrackingPose()
    {
        origin.SetPositionAndRotation(new Vector3(10f, 2f, 20f), Quaternion.Euler(0f, 90f, 0f));
        cameraOffset.localPosition = new Vector3(2f, 1f, 3f);
        cameraOffset.localRotation = Quaternion.Euler(0f, 30f, 0f);
        tracker.localPosition = Vector3.zero;
        SetField("yawOffsetDegrees", 90f);

        AssertVector(new Vector3(2f, 1f, 3f), Read<Vector3>("GetArTrackingPosition"));
        Assert.That(Quaternion.Angle(Quaternion.Euler(0f, 120f, 0f), Read<Quaternion>("GetMappedArRotation")),
            Is.LessThan(0.001f));
    }

    [Test]
    public void CameraPitchIsPreservedAndTurningDoesNotCreateMovement()
    {
        origin.rotation = Quaternion.Euler(0f, 90f, 0f);
        SetField("yawOffsetDegrees", 90f);
        SetField("arStartPosition", Read<Vector3>("GetArTrackingPosition"));
        tracker.localRotation = Quaternion.Euler(-20f, 35f, 0f);
        Quaternion expected = Quaternion.Euler(0f, 90f, 0f) * Quaternion.Euler(-20f, 35f, 0f);

        AssertVector(Vector3.zero, Read<Vector3>("GetMappedArDisplacement"));
        Assert.That(Quaternion.Angle(expected, Read<Quaternion>("GetMappedArRotation")), Is.LessThan(0.001f));
    }

    [Test]
    public void HeadingCorrectionUsesTheSameTrackingDisplacement()
    {
        origin.rotation = Quaternion.Euler(0f, 90f, 0f);
        SetField("yawOffsetDegrees", 90f);
        SetField("arStartPosition", Read<Vector3>("GetArTrackingPosition"));
        tracker.localPosition += Vector3.forward * 4f;
        Vector3 movement = Read<Vector3>("GetMappedArDisplacement");
        float arHeading = Mathf.Atan2(movement.x, movement.z) * Mathf.Rad2Deg;

        // GPS도 동쪽(90도)으로 이동했다면 추가 보정은 0도여야 한다.
        Assert.That(Mathf.Abs(Mathf.DeltaAngle(arHeading, 90f)), Is.LessThan(0.001f));
        SetField("yawOffsetDegrees", 180f);
        AssertVector(Vector3.back * 4f, Read<Vector3>("GetMappedArDisplacement"));
        AssertVector(Vector3.back, Read<Quaternion>("GetMappedArRotation") * Vector3.forward);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ExternalTrackerPreservesExistingWorldPose(bool hasOrigin)
    {
        origin.rotation = Quaternion.Euler(0f, 90f, 0f);
        externalTrackerObject = new GameObject("Independent tracker");
        Transform externalTracker = externalTrackerObject.transform;
        externalTracker.SetPositionAndRotation(new Vector3(3f, 1f, 5f), Quaternion.Euler(0f, 30f, 0f));
        SetField("arTracker", externalTracker);
        SetField("xrOrigin", hasOrigin ? origin : null);
        SetField("yawOffsetDegrees", 90f);
        SetField("arStartPosition", externalTracker.position);
        externalTracker.position += Vector3.forward * 2f;

        AssertVector(externalTracker.position, Read<Vector3>("GetArTrackingPosition"));
        AssertVector(Vector3.right * 2f, Read<Vector3>("GetMappedArDisplacement"));
        Assert.That(Quaternion.Angle(Quaternion.Euler(0f, 120f, 0f), Read<Quaternion>("GetMappedArRotation")),
            Is.LessThan(0.001f));
    }

    [TestCase(0f)]
    [TestCase(90f)]
    [TestCase(-90f)]
    [TestCase(180f)]
    public void ManualHeadingResetPreservesOriginDirection(float originYaw)
    {
        origin.rotation = Quaternion.Euler(0f, originYaw, 0f);
        tracker.localRotation = Quaternion.Euler(-10f, 30f, 0f);
        Quaternion expectedRotation = tracker.rotation;
        Vector3 expectedMovement = origin.forward * 2f;
        SetField("yawOffsetDegrees", 45f);
        SetField("arStartPosition", Read<Vector3>("GetArTrackingPosition"));
        tracker.localPosition += Vector3.forward * 2f;

        controller.ManualConfirmHeadingToCurrentDirection();

        AssertVector(expectedMovement, Read<Vector3>("GetMappedArDisplacement"));
        Assert.That(Quaternion.Angle(expectedRotation, Read<Quaternion>("GetMappedArRotation")),
            Is.LessThan(0.001f));
        Assert.That(controller.IsFullyReady, Is.False); // 방향 확정이 앵커링까지 완료시키지는 않는다.
    }

    [Test]
    public void ManualHeadingResetPreservesExternalTrackerDirection()
    {
        origin.rotation = Quaternion.Euler(0f, 90f, 0f);
        externalTrackerObject = new GameObject("Independent tracker");
        Transform externalTracker = externalTrackerObject.transform;
        externalTracker.rotation = Quaternion.Euler(0f, 30f, 0f);
        SetField("arTracker", externalTracker);
        SetField("yawOffsetDegrees", 90f);
        SetField("arStartPosition", externalTracker.position);
        externalTracker.position += Vector3.forward * 2f;

        controller.ManualConfirmHeadingToCurrentDirection();

        AssertVector(Vector3.forward * 2f, Read<Vector3>("GetMappedArDisplacement"));
        Assert.That(Quaternion.Angle(externalTracker.rotation, Read<Quaternion>("GetMappedArRotation")),
            Is.LessThan(0.001f));
    }

    private void SetField(string name, object value)
    {
        typeof(GeoAnchorController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(controller, value);
    }

    private T Read<T>(string method)
    {
        return (T)typeof(GeoAnchorController).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(controller, null);
    }

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.That(Vector3.Distance(expected, actual), Is.LessThan(0.001f), $"expected {expected}, actual {actual}");
    }
}
