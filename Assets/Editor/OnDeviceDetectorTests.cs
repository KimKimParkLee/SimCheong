using System.Reflection;
using System.Text.RegularExpressions;
using Esri.ArcGISMapsSDK.Components;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

// B-1: FakeDetector를 실제 경로에 연결해 검증한다. 지면 raycast와 카메라 광선(예전 경로)은 진짜를 쓴다.
// 사용자와 카메라는 눈높이 1.5m에서 +Z를 본다. 동기·비동기 탐지기를 둘 다 견뎌야 한다 (#67 리뷰).
public class OnDeviceDetectorTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private GameObject root;
    private GameObject ground;
    private GameObject cameraObject;
    private GameObject sceneCamera;
    private GameObject prefab;
    private OnDeviceDetector component;
    private FakeDetector fake;
    private double captureClock;

    [SetUp]
    public void SetUp()
    {
        root = new GameObject("#B1 Root");
        root.SetActive(false);
        root.transform.position = new Vector3(0f, 1.5f, 0f);

        var location = root.AddComponent<ArcGISLocationComponent>();
        var anchor = root.AddComponent<GeoAnchorController>();
        Set(anchor, "playerLocation", location);
        Set(anchor, "anchored", true);

        // 테스트 씬의 기본 Main Camera(0, 1, -10)가 잡히지 않게 잠깐 끈다.
        sceneCamera = Camera.main != null ? Camera.main.gameObject : null;
        if (sceneCamera != null) sceneCamera.SetActive(false);

        cameraObject = new GameObject("#B1 Camera") { tag = "MainCamera" };
        cameraObject.transform.position = root.transform.position;
        Camera camera = cameraObject.AddComponent<Camera>();
        camera.fieldOfView = 60f;
        // 비율을 정하지 않으면 실행 환경의 화면(Game 창) 비율을 따라, 화면이 넓으면 광선이 옆으로 더 벌어져 결과가 달라진다(#119).
        // 앱과 같은 세로 폰 비율로 고정한다.
        camera.aspect = 1080f / 2400f;

        ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.transform.localScale = new Vector3(20f, 1f, 20f);
        Physics.SyncTransforms();

        prefab = new GameObject("#B1 Prefab");
        captureClock = 100.0;
        fake = new FakeDetector(() => captureClock);

        component = root.AddComponent<OnDeviceDetector>();
        Set(component, "detector", fake);
        Set(component, "cylinderPrefab", prefab);
        Set(component, "geoAnchorController", anchor);
        Set(component, "inferInterval", 0f);
        Set(component, "terrainLayerMask", (LayerMask)~0);
        Set(component, "removalDistance", 30f);
        Invoke("Awake");
        Invoke("OnEnable");
    }

    [TearDown]
    public void TearDown()
    {
        Invoke("OnDisable");
        foreach (WorldTrack track in component.GetWorldTracker().GetAllTracks())
        {
            HazardView.Unregister(track.id);
            if (track.instance != null) Object.DestroyImmediate(track.instance);
        }
        Object.DestroyImmediate(root);
        Object.DestroyImmediate(ground);
        Object.DestroyImmediate(cameraObject);
        Object.DestroyImmediate(prefab);
        if (sceneCamera != null) sceneCamera.SetActive(true);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CarAheadBecomesATrackOnTheGround(bool respondImmediately)
    {
        DetectCar(new Rect(0.4f, 0.55f, 0.2f, 0.2f), respondImmediately);

        WorldTrack track = component.GetWorldTracker().GetAllTracks()[0];
        Assert.AreEqual(1, component.GetWorldTracker().GetAllTracks().Count);
        Assert.AreEqual(DetectionLabels.Car, track.label);
        Assert.That(track.position.z, Is.InRange(3f, 8f), "화면 아래쪽 상자는 앞쪽 바닥에 놓여야 한다.");
        Assert.AreEqual(0f, track.position.y, 0.01f);
        Assert.AreEqual(0f, track.position.x, 0.5f);
    }

    // 좌우가 뒤집히면 반대쪽으로 위험을 알리게 된다.
    [TestCase(0.65f, true)]
    [TestCase(0.15f, false)]
    public void ObjectStaysOnTheSameSide(float boundsX, bool expectRight)
    {
        DetectCar(new Rect(boundsX, 0.55f, 0.2f, 0.2f), true);

        float x = component.GetWorldTracker().GetAllTracks()[0].position.x;
        Assert.AreEqual(expectRight, x > 0f, $"x={x}");
        Assert.That(Mathf.Abs(x), Is.GreaterThan(0.3f));
    }

    [Test]
    public void BollardFromCustomModelIsTrackedAsStatic()
    {
        fake.RespondImmediately = true;
        fake.ImmediateResults = new[]
        {
            new DetectionResult(ModelKeys.Custom, 1, DetectionLabels.Bollard, 0.9f, new Rect(0.45f, 0.72f, 0.1f, 0.2f)),
        };

        Invoke("Update");

        WorldTrack track = component.GetWorldTracker().GetAllTracks()[0];
        Assert.AreEqual(DetectionLabels.Bollard, track.label);
        Assert.IsTrue(track.isStatic);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FailedFrameAddsNothing(bool respondImmediately)
    {
        fake.RespondImmediately = respondImmediately;
        fake.ImmediateStatus = DetectionStatus.Failed;

        Invoke("Update");
        if (!respondImmediately) fake.Complete(DetectionStatus.Failed);

        CollectionAssert.IsEmpty(component.GetWorldTracker().GetAllTracks());
    }

    [Test]
    public void DoesNotRequestWhileDetectorIsNotReady()
    {
        int frames = 0;
        fake.OnFrame += _ => frames++;
        fake.RespondImmediately = true;
        fake.IsReady = false;

        Invoke("Update");

        Assert.AreEqual(0, frames);
    }

    [Test]
    public void DoesNotRequestBeforeAnchoring()
    {
        int frames = 0;
        fake.OnFrame += _ => frames++;
        fake.RespondImmediately = true;
        Set(root.GetComponent<GeoAnchorController>(), "anchored", false);

        Invoke("Update");

        Assert.AreEqual(0, frames);
    }

    [Test]
    public void BusyDetectorOnlySkipsThisCycle()
    {
        fake.ImmediateResults = new DetectionResult[0];

        Invoke("Update");
        Invoke("Update"); // 이전 요청이 안 끝나서 TryRequest가 false다

        Assert.DoesNotThrow(() => fake.Complete(DetectionStatus.Success));
        Assert.Throws<System.InvalidOperationException>(() => fake.Complete(DetectionStatus.Success), "요청은 한 번만 들어가야 한다.");
    }

    // #125: 탐지기가 바빠 거절된 틱을 써 버리면 끝난 뒤 다음 틱까지 쉬었다. 끝나자마자 다음 요청이 나가야 한다.
    [Test]
    public void RequestsAgainAsSoonAsBusyDetectorFinishes()
    {
        float now = 10f;
        Set(component, "clock", (System.Func<float>)(() => now));
        Set(component, "inferInterval", 0.5f);

        Invoke("Update"); // 10.0초: 첫 요청
        now = 10.5f;
        Invoke("Update"); // 아직 바빠서 거절된다
        now = 10.6f;
        fake.Complete(DetectionStatus.Success);
        Invoke("Update"); // 끝나자마자 다음 요청

        Assert.AreEqual(2, fake.RequestCount);
    }

    // #172 실험 스위치: 탐지를 끄면 요청을 보내지 않는다(AR·화면만의 발열을 잰다).
    [Test]
    public void BenchNoDetectSendsNoRequests()
    {
        float now = 10f;
        Set(component, "clock", (System.Func<float>)(() => now));
        Set(component, "benchNoDetect", true);

        for (int i = 0; i < 5; i++)
        {
            Invoke("Update");
            now += 1f;
        }

        Assert.AreEqual(0, fake.RequestCount);
    }

    [Test]
    public void KeepsMinimumIntervalBetweenRequests()
    {
        float now = 10f;
        Set(component, "clock", (System.Func<float>)(() => now));
        Set(component, "inferInterval", 0.5f);
        fake.RespondImmediately = true;

        Invoke("Update"); // 10.0초: 요청하고 바로 끝난다
        now = 10.3f;
        Invoke("Update");
        Assert.AreEqual(1, fake.RequestCount, "0.5초가 지나기 전에는 요청하지 않는다.");

        now = 10.5f;
        Invoke("Update");
        Assert.AreEqual(2, fake.RequestCount);
    }

    // #135: 화면이 자동으로 꺼지면 앱이 멈춰 경고가 끊긴다. 탐지가 도는 동안은 화면을 켜 두고, 꺼지면 시스템 설정으로 돌린다.
    [Test]
    public void KeepsScreenOnWhileEnabled()
    {
        Assert.AreEqual(SleepTimeout.NeverSleep, Screen.sleepTimeout);

        Invoke("OnDisable");
        Assert.AreEqual(SleepTimeout.SystemSetting, Screen.sleepTimeout);

        Invoke("OnEnable");
        Assert.AreEqual(SleepTimeout.NeverSleep, Screen.sleepTimeout);
    }

    // 탐지가 끊겨도 오래된 트랙 정리는 계속돼야 한다.
    [Test]
    public void TracksAreStillCleanedUpWhenDetectorFails()
    {
        fake.RespondImmediately = true;
        fake.ImmediateStatus = DetectionStatus.Failed;
        component.GetWorldTracker().Update(DetectionLabels.Car, new Vector3(0f, 0f, 500f), false, root.transform.position);

        Invoke("Update");

        CollectionAssert.IsEmpty(component.GetWorldTracker().GetAllTracks());
    }

    [Test]
    public void DisabledComponentIgnoresLateFrames()
    {
        Invoke("Update");
        Invoke("OnDisable");

        fake.Complete(DetectionStatus.Success, CarResult(new Rect(0.4f, 0.55f, 0.2f, 0.2f)));

        CollectionAssert.IsEmpty(component.GetWorldTracker().GetAllTracks());
        Invoke("OnEnable");
    }

    [Test]
    public void RecordingAndPreviewUseDetectorTexture()
    {
        var texture = new Texture2D(4, 4);
        var previewObject = new GameObject("#B1 Preview");
        try
        {
            var preview = previewObject.AddComponent<RawImage>();
            Set(component, "previewImage", preview);
            fake.LatestRotatedTexture = texture;

            Invoke("Update");

            Assert.AreSame(texture, preview.texture);
            Assert.AreSame(texture, component.GetLatestRotatedTex());
        }
        finally
        {
            Object.DestroyImmediate(previewObject);
            Object.DestroyImmediate(texture);
        }
    }

    [Test]
    public void FindsDetectorOnTheSameObject()
    {
        var host = new GameObject("#B1 Host");
        host.SetActive(false);
        try
        {
            var detector = host.AddComponent<CameraObjectDetector>();
            var found = host.AddComponent<OnDeviceDetector>();

            typeof(OnDeviceDetector).GetMethod("Awake", Private).Invoke(found, null);

            Assert.AreSame(detector, typeof(OnDeviceDetector).GetField("detector", Private).GetValue(found));
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }

    // 조용히 넘어가면 앱은 켜져 있는데 위험 경고가 하나도 나오지 않는다.
    [Test]
    public void MissingDetectorIsLoggedAsError()
    {
        var host = new GameObject("#B1 Host");
        host.SetActive(false);
        try
        {
            var found = host.AddComponent<OnDeviceDetector>();
            LogAssert.Expect(LogType.Error, new Regex("탐지기\\(IObjectDetector\\)를 찾지 못해"));

            typeof(OnDeviceDetector).GetMethod("Awake", Private).Invoke(found, null);
        }
        finally
        {
            Object.DestroyImmediate(host);
        }
    }

    // #85: 입력 경과 시간은 마지막 성공 프레임의 캡처 시각으로 잰다.
    [Test]
    public void InputAgeIsZeroBeforeDetectionStarts()
    {
        Assert.AreEqual(0.0, component.GetInputAgeSeconds(1000.0));
    }

    [TestCase(DetectionStatus.Success)]
    [TestCase(DetectionStatus.PartialFailure)]
    public void UsableFrameResetsInputAge(DetectionStatus status)
    {
        fake.RespondImmediately = true;
        fake.ImmediateStatus = status;

        Invoke("Update");

        Assert.AreEqual(3.0, component.GetInputAgeSeconds(103.0), 0.0001);
    }

    // 결과가 0개인 성공 프레임은 입력이 살아 있는 것이다. 위험이 없는 길에서 Stale이 되면 안 된다.
    [Test]
    public void EmptySuccessFrameCountsAsAliveInput()
    {
        fake.RespondImmediately = true;
        fake.ImmediateResults = new DetectionResult[0];

        Invoke("Update");

        Assert.AreEqual(1.0, component.GetInputAgeSeconds(101.0), 0.0001);
    }

    [Test]
    public void FailedFrameDoesNotResetInputAge()
    {
        fake.RespondImmediately = true;
        Invoke("Update");

        captureClock = 105.0;
        fake.ImmediateStatus = DetectionStatus.Failed;
        Invoke("Update");

        Assert.AreEqual(6.0, component.GetInputAgeSeconds(106.0), 0.0001);
    }

    // 탐지기가 한 번도 응답하지 않아도 입력이 끊긴 것으로 잡혀야 한다.
    [Test]
    public void InputAgeGrowsWhenDetectorNeverResponds()
    {
        fake.IsReady = false;

        Invoke("Update");

        double now = Time.realtimeSinceStartupAsDouble;
        Assert.AreEqual(5.0, component.GetInputAgeSeconds(now + 5.0), 0.5);
    }

    [Test]
    public void MarkInputAliveResetsInputAge()
    {
        component.MarkInputAlive();

        double now = Time.realtimeSinceStartupAsDouble;
        Assert.AreEqual(0.0, component.GetInputAgeSeconds(now), 0.5);
    }

    // 트래킹이 끊긴 동안 온 결과로 트랙을 만들면 엉뚱한 곳에 경고가 난다.
    [TestCase(true)]
    [TestCase(false)]
    public void FramesAreIgnoredWhileTrackingIsLost(bool respondImmediately)
    {
        Set(component, "isTrackingLost", (System.Func<bool>)(() => true));

        DetectCar(new Rect(0.4f, 0.55f, 0.2f, 0.2f), respondImmediately);

        CollectionAssert.IsEmpty(component.GetWorldTracker().GetAllTracks());
    }

    [Test]
    public void IgnoredFrameDoesNotCountAsAliveInput()
    {
        fake.RespondImmediately = true;
        Invoke("Update");
        Set(component, "isTrackingLost", (System.Func<bool>)(() => true));

        captureClock = 105.0;
        Invoke("Update");

        Assert.AreEqual(6.0, component.GetInputAgeSeconds(106.0), 0.0001);
    }

    [Test]
    public void DetectionResumesWhenTrackingRecovers()
    {
        bool lost = true;
        Set(component, "isTrackingLost", (System.Func<bool>)(() => lost));
        DetectCar(new Rect(0.4f, 0.55f, 0.2f, 0.2f), true);

        lost = false;
        Invoke("Update");

        Assert.AreEqual(1, component.GetWorldTracker().GetAllTracks().Count);
    }

    // #110: 폰처럼 탐지가 2초에 한 번이어도 결과가 계속 오면 끊긴 것이 아니다.
    [Test]
    public void SlowButSteadyDetectorIsNotStale()
    {
        RespondEvery(2.0, 4);

        Assert.AreEqual(3.0, component.GetInputStaleAfterSeconds(), 0.0001);
        Assert.IsFalse(component.IsInputStale(captureClock + 1.9), "다음 결과를 기다리는 동안 끊김이 되면 안 된다.");
    }

    [Test]
    public void StoppedDetectorBecomesStale()
    {
        RespondEvery(2.0, 4);

        Assert.IsTrue(component.IsInputStale(captureClock + 3.1));
    }

    // 실패가 이어지면 간격은 그대로이고 성공 시각만 멀어진다. 간격이 늘어나 끊김을 감추면 안 된다.
    [Test]
    public void RepeatedFailuresStillBecomeStale()
    {
        RespondEvery(2.0, 2);
        fake.ImmediateStatus = DetectionStatus.Failed;
        RespondEvery(2.0, 3);

        Assert.AreEqual(3.0, component.GetInputStaleAfterSeconds(), 0.0001);
        Assert.IsTrue(component.IsInputStale(captureClock + 0.1));
    }

    [TestCase(0.3, 1.5)]
    [TestCase(10.0, 5.0)]
    public void StaleThresholdStaysWithinLimits(double interval, double expected)
    {
        RespondEvery(interval, 3);

        Assert.AreEqual(expected, component.GetInputStaleAfterSeconds(), 0.0001);
    }

    [Test]
    public void ThresholdIsMinimumBeforeIntervalIsKnown()
    {
        RespondEvery(2.0, 1);

        Assert.AreEqual(OnDeviceDetector.MinInputStaleSeconds, component.GetInputStaleAfterSeconds(), 0.0001);
    }

    // 결과가 도착한 시각으로 잰다. 캡처부터 도착까지 1.75초가 걸려도 도착 직후는 끊김이 아니다.
    [Test]
    public void InputAgeStartsWhenResultArrives()
    {
        fake.RespondImmediately = false;
        Invoke("Update");
        captureClock = 101.75;
        fake.Complete(DetectionStatus.Success);

        Assert.AreEqual(0.0, component.GetInputAgeSeconds(101.75), 0.0001);
        Assert.IsFalse(component.IsInputStale(101.75));
    }

    // #112: 탐지가 느리면 추적기의 시간 기준도 그만큼 늘어나야 한다.
    [Test]
    public void TrackerFollowsDetectionInterval()
    {
        RespondEvery(2.0, 3);

        Assert.AreEqual(4f, component.GetWorldTracker().IntervalScale, 0.0001f);
    }

    // #139: custom이 2번에 1번만 돌면(쉰 프레임은 Skipped) 볼라드·계단 기준은 custom이 성공한 결과 사이 간격으로 잰다.
    // custom만 실패한 프레임(PartialFailure)도 custom 결과가 없으니 똑같이 세지 않는다.
    [TestCase(true)]
    [TestCase(false)]
    public void CustomTimeoutFollowsCustomSuccessInterval(bool skipCustom)
    {
        fake.RespondImmediately = true;
        if (skipCustom) fake.CustomEveryCycles = 2;
        for (int i = 0; i < 6; i++)
        {
            if (!skipCustom) fake.ImmediateStatus = i % 2 == 0 ? DetectionStatus.Success : DetectionStatus.PartialFailure;
            captureClock += 1.0;
            Invoke("Update");
        }

        WorldTracker tracker = component.GetWorldTracker();
        Assert.AreEqual(3f, tracker.StillLostTimeoutSeconds, 0.0001f, "탐지 간격 1초 기준은 그대로다.");
        Assert.AreEqual(6f, tracker.CustomStillLostTimeoutSeconds, 0.0001f, "custom 간격 2초의 3배까지 기다린다.");
    }

    // #202: 횡단보도 모델이 4주기에 한 번(1·5번째 응답) 돌면, 두 번 연속 본 횡단보도가 고정물 트랙으로 확정된다.
    // "연속"의 기준은 횡단보도 모델이 성공한 결과 사이 간격으로 잰다(0.3초 × 4 = 1.2초, 창은 그 1.5배).
    [Test]
    public void CrosswalkSeenInTwoCrosswalkCyclesBecomesConfirmedStaticTrack()
    {
        fake.RespondImmediately = true;
        fake.CrosswalkEveryCycles = 4;
        fake.ImmediateResults = new[]
        {
            new DetectionResult(ModelKeys.Crosswalk, 0, DetectionLabels.Crosswalk, 0.8f, new Rect(0.1f, 0.55f, 0.8f, 0.2f)),
        };
        for (int i = 0; i < 6; i++)
        {
            captureClock += 0.3;
            Invoke("Update");
        }

        WorldTracker tracker = component.GetWorldTracker();
        Assert.AreEqual(1, tracker.GetAllTracks().Count);
        WorldTrack track = tracker.GetAllTracks()[0];
        Assert.AreEqual(DetectionLabels.Crosswalk, track.label);
        Assert.IsTrue(track.isStatic);
        Assert.AreEqual(2, track.hitCount, "횡단보도 모델이 쉰 응답에는 횡단보도가 없다.");
        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
        Assert.That(track.position.z, Is.InRange(3f, 8f), "앞쪽 끝의 바닥 지점에 놓인다.");
        Assert.AreEqual(1.8f, tracker.CrosswalkConsecutiveWindowSeconds, 0.0001f);
    }

    // #205: 멀리서(5m 밖) 확정된 횡단보도는 다시 관측되지 않아도, 다가가서 5m 안이 되면 배치되어 위험 판정 대상이 된다.
    // 11/18 걷기에서 6.8m에서 확정된 횡단보도가 그 뒤 안 잡혀서 끝내 안내되지 않았다.
    [Test]
    public void ConfirmedCrosswalkIsPlacedWhenApproachedWithoutNewSighting()
    {
        fake.RespondImmediately = true;
        fake.CrosswalkEveryCycles = 4;
        fake.ImmediateResults = new[]
        {
            new DetectionResult(ModelKeys.Crosswalk, 0, DetectionLabels.Crosswalk, 0.8f, new Rect(0.1f, 0.5f, 0.8f, 0.2f)),
        };
        for (int i = 0; i < 6; i++)
        {
            captureClock += 0.3;
            Invoke("Update");
        }
        WorldTrack track = component.GetWorldTracker().GetAllTracks()[0];
        Assert.AreEqual(WorldTrackState.Confirmed, track.state);
        Assert.That(track.position.z, Is.GreaterThan(5.5f), "5m 밖에서 확정됐다.");
        Assert.IsFalse(track.visualsSpawned, "아직 멀어서 배치되지 않았다.");

        fake.ImmediateResults = new DetectionResult[0]; // 더는 안 잡힌다
        root.transform.position = new Vector3(0f, 1.5f, track.position.z - 3f);
        captureClock += 0.3;
        Invoke("Update");

        Assert.AreEqual(2, track.hitCount, "새 관측은 없었다.");
        Assert.IsTrue(track.visualsSpawned, "3m 앞까지 다가가면 배치된다.");
    }

    // #155: 발밑 지형 높이. 정상이면 눈높이, 지형이 위에 깔리면 음수, 없으면 null.
    [Test]
    public void HeightAboveTerrainMeasuresFromTheGround()
    {
        Assert.AreEqual(1.5f, component.HeightAboveTerrain(new Vector3(0f, 1.5f, 0f)).Value, 0.01f);

        ground.transform.position = new Vector3(0f, 3f, 0f);
        Physics.SyncTransforms();
        Assert.AreEqual(-1.5f, component.HeightAboveTerrain(new Vector3(0f, 1.5f, 0f)).Value, 0.01f, "지형이 사용자보다 위에 있어도 잡혀야 한다.");

        Assert.IsNull(component.HeightAboveTerrain(new Vector3(500f, 1.5f, 0f)), "지형 밖이면 높이가 없다.");
    }

    [TestCase(10f, true)]
    [TestCase(3f, false)]
    [TestCase(-10f, false)]
    public void SteepRayLooksFarEnoughDown(float degreesDown, bool expected)
    {
        Vector3 direction = Quaternion.Euler(degreesDown, 0f, 0f) * Vector3.forward;
        Assert.AreEqual(expected, OnDeviceDetector.IsSteepRay(new Ray(Vector3.zero, direction)));
    }

    // #155: 땅이 실제보다 한참 낮게 깔리면, 아래를 본 광선도 허공으로 빠지고 "가파름"으로 센다.
    [Test]
    public void SunkenTerrainCountsSteepMisses()
    {
        component.TakeDiagnostics();
        ground.transform.position = new Vector3(0f, -30f, 0f);
        Physics.SyncTransforms();

        DetectCar(new Rect(0.4f, 0.7f, 0.2f, 0.2f), true);

        OnDeviceDetector.PipelineDiagnostics d = component.TakeDiagnostics();
        Assert.AreEqual(0, component.GetWorldTracker().GetAllTracks().Count);
        Assert.That(d.MissSamples, Is.GreaterThan(0));
        Assert.AreEqual(d.MissSamples, d.SteepMissSamples, "화면 아래쪽 상자 광선은 모두 충분히 아래를 본다.");
    }

    // #155 2단계: 걷다가 지도 범위 밖으로 나가거나 타일이 비면 지형이 사라진다. 최근 지형 높이의 평면으로 계속 위치를 찾는다.
    [Test]
    public void PlaneFallbackKeepsTrackWhenTerrainDisappears()
    {
        DetectCar(new Rect(0.4f, 0.55f, 0.2f, 0.2f), true);
        WorldTrack track = component.GetWorldTracker().GetAllTracks()[0];
        Vector3 before = track.position;
        component.TakeDiagnostics();

        ground.transform.position = new Vector3(1000f, 0f, 0f);
        Physics.SyncTransforms();
        captureClock += 0.3;
        DetectCar(new Rect(0.4f, 0.55f, 0.2f, 0.2f), true);

        OnDeviceDetector.PipelineDiagnostics d = component.TakeDiagnostics();
        Assert.AreEqual(1, component.GetWorldTracker().GetAllTracks().Count, "같은 차로 이어져야 한다.");
        Assert.AreEqual(2, track.hitCount);
        Assert.That(d.PlaneSamples, Is.GreaterThan(0));
        Assert.AreEqual(d.MissSamples, d.PlaneSamples, "지형이 없을 뿐 아래를 본 광선은 모두 평면에서 찾는다.");
        Assert.AreEqual(before.z, track.position.z, 0.1f, "지형이 있을 때와 같은 자리다.");
        Assert.AreEqual(0f, track.position.y, 0.01f);
    }

    // 지형에 한 번도 안 맞았으면 AR 평면으로 잰 폰 높이만큼 광선 출발점(GeoPlayer) 아래를 바닥으로 본다.
    // AR 평면 높이 자체는 AR 세션 좌표라 그대로 쓰면 안 된다(11/15 확인).
    [TestCase(1.5f, 0f)]
    [TestCase(1.0f, 0.5f)]
    public void ArEyeHeightSetsGroundBelowRayOriginBeforeAnyTerrainHit(float eyeHeight, float expectedGroundY)
    {
        Set(component, "arEyeHeight", (System.Func<float?>)(() => eyeHeight));
        ground.transform.position = new Vector3(1000f, 0f, 0f);
        Physics.SyncTransforms();

        DetectCar(new Rect(0.4f, 0.55f, 0.2f, 0.2f), true);

        WorldTrack track = component.GetWorldTracker().GetAllTracks()[0];
        Assert.AreEqual(expectedGroundY, track.position.y, 0.01f);
        Assert.That(track.position.z, Is.InRange(1.5f, 8f));
    }

    [TestCase(10f, true)]
    [TestCase(3f, false)] // 1.5m 높이에서 3°면 약 28.7m라 17m 밖
    [TestCase(-5f, false)] // 위를 봄
    public void GroundPlaneIntersectionRespectsDirectionAndRange(float degreesDown, bool expected)
    {
        Ray ray = new Ray(new Vector3(0f, 1.5f, 0f), Quaternion.Euler(degreesDown, 0f, 0f) * Vector3.forward);

        bool hit = OnDeviceDetector.TryIntersectGroundPlane(ray, 0f, 17f, out Vector3 point, out float distance);

        Assert.AreEqual(expected, hit);
        if (hit)
        {
            Assert.AreEqual(0f, point.y, 1e-4f);
            Assert.AreEqual(1.5f / Mathf.Sin(degreesDown * Mathf.Deg2Rad), distance, 1e-3f);
        }
    }

    private void RespondEvery(double interval, int count)
    {
        fake.RespondImmediately = true;
        for (int i = 0; i < count; i++)
        {
            captureClock += interval;
            Invoke("Update");
        }
    }

    private void DetectCar(Rect bounds, bool respondImmediately)
    {
        fake.RespondImmediately = respondImmediately;
        fake.ImmediateResults = new[] { CarResult(bounds) };

        Invoke("Update");
        if (!respondImmediately) fake.Complete(DetectionStatus.Success, CarResult(bounds));
    }

    private static DetectionResult CarResult(Rect bounds)
    {
        return new DetectionResult(ModelKeys.Stock, 2, DetectionLabels.Car, 0.9f, bounds);
    }

    private void Invoke(string method)
    {
        typeof(OnDeviceDetector).GetMethod(method, Private).Invoke(component, null);
    }

    private static void Set(object target, string field, object value)
    {
        target.GetType().GetField(field, Private).SetValue(target, value);
    }
}
