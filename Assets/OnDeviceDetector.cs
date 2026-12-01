using UnityEngine;

/// <summary>
/// 탐지 결과를 위험 판정으로 넘기는 B 쪽 파이프라인. 캡처와 추론은 A의 탐지기(IObjectDetector)가 맡는다.
///
/// inferInterval마다 다음 순서로 동작한다:
///   1. 탐지기에 요청한다.
///   2. 결과가 오면 DetectionFrameProcessor가 라벨을 고르고 3D 위치를 구해 WorldTracker에 넣는다.
///   3. 상태(Confirmed 등) 판단은 WorldTracker, 시각화는 ObstaclePlacer의 몫이다.
///
/// 지금 탐지기는 동기라 요청 안에서 결과가 온다. 비동기로 바뀌어도(B-11) 동작하도록 요청 뒤의 상태에 기대지 않는다.
/// </summary>
public class OnDeviceDetector : MonoBehaviour
{
    [SerializeField] private MonoBehaviour objectDetector; // IObjectDetector를 구현한 컴포넌트. 비우면 같은 오브젝트에서 찾는다
    [SerializeField] private GameObject cylinderPrefab; // 스폰될 장애물의 기본 3D 모델 (원기둥)
    // 요청 사이 최소 간격이자 트랙 정리 주기(초). 너무 짧으면 발열/배터리 부담, 너무 길면 반응이 느림.
    // 탐지기가 이보다 느리면 결과가 오자마자 다음 요청을 보낸다(#125).
    [SerializeField] private float inferInterval = 0.3f;
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private UnityEngine.UI.RawImage previewImage; // YOLO가 실제로 보는 화면을 그대로 보여주는 디버그용 미리보기
    [SerializeField] private LayerMask terrainLayerMask = ~0; // Raycast가 "지면"으로 인식할 레이어 (ArcGIS 지형)
    [SerializeField] private float removalDistance = 30f; // 이보다 멀어진 트랙은 WorldTracker가 완전히 삭제
    // #202: 횡단보도 관측마다 [B 횡단보도] 한 줄. 몇 m에서 처음 잡고 언제 확정되는지 걷기 로그로 본다. 횡단보도가 보일 때만 남는다.
    [SerializeField] private bool logCrosswalkObservations = true;

    private const float maxRaycastDistance = 17f; // 광선이 지형을 찾는 최대 거리

    // #155 진단: 땅이 눈높이(약 1.5m) 아래 제대로 있으면, 이 각도보다 아래를 본 광선은 17m 안에서 맞아야 한다(atan(1.5/17) ≈ 5°).
    // 그런데도 아무것도 안 맞으면 지형이 없거나(지도 범위 밖, #160) 카메라가 지형 아래로 내려간 것이다(HeightAboveTerrain이 음수).
    public const float SteepMissDegrees = 6f;
    // 발밑 지형 높이를 잴 때 이만큼 위에서부터 아래로 쏜다. 지형이 사용자보다 위에 깔려 있어도 잡힌다.
    private const float terrainProbeUp = 50f;
    private const float terrainProbeDown = 100f;

    // #155 2단계: 지형에 아무것도 안 맞으면(허공) 바닥 높이의 수평면과 만나게 한다.
    // 씬 지형은 ExaggerationFactor 0이라 평평한 판이고, 지도 범위 밖(#160)이나 타일이 아직 안 올라온 순간에는 비어 있다.
    // 바닥 높이는 최근 지형에 맞은 높이를 먼저 쓴다. 같은 물체가 지형과 평면에 번갈아 맞아도 거리가 튀지 않게 하려는 것이다.
    // 지형에 한 번도 안 맞았으면 AR 평면으로 잰 폰 높이(ArEyeHeight)만큼 광선 출발점 아래를 바닥으로 본다. 둘 다 없으면 예전처럼 버린다.
    // 벽(3D 건물 등)에 막힌 광선은 그대로 버리고, 17m 제한도 같다.
    //
    // 좌표 주의(11/15 확인): 바닥 광선은 Camera.main에서 나가는데, 씬에서 MainCamera 태그는 GeoPlayer(지도 위 사용자, eyeHeight 고정)에 있다.
    // AR 카메라(GeoAnchorController.ArTracker)와 AR 평면은 AR 세션 좌표라 높이 기준이 다르다. 그래서 AR 평면 높이를 그대로 쓰지 않고
    // "AR 카메라 - AR 평면" 높이 차(폰 높이)만 가져와 광선 출발점에서 뺀다.
    private float? lastTerrainY;
    private System.Func<float?> arEyeHeight;
    // 지형에 맞은 점이 광선 출발점보다 이만큼은 아래여야 바닥 높이로 기억한다. 낮은 구조물 위에 맞은 것을 바닥으로 삼지 않게 한다.
    private const float minEyeHeightForGround = 0.5f;

    private readonly WorldTracker worldTracker = new WorldTracker();
    private DetectionFrameProcessor processor;
    private IObjectDetector detector;
    private float nextInferTime; // 다음 트랙 정리 시각
    private float nextRequestTime; // 다음 요청을 보내도 되는 시각. 요청이 받아들여졌을 때만 미룬다
    private System.Func<float> clock = () => Time.time; // 테스트에서 바꿀 수 있게 분리
    private long nextFrameId = 1;
    // 탐지 입력 끊김은 결과가 마지막으로 도착한 뒤 지난 시간을 최근 탐지 간격과 비교해서 정한다.
    // 폰에서는 탐지 한 번이 2초 가까이 걸려(B-9), 캡처 시각과 고정 기준으로 재면 결과가 계속 와도 끊김이 된다.
    public const double MinInputStaleSeconds = 1.5;
    public const double MaxInputStaleSeconds = 5.0;
    private const double StaleIntervalFactor = 1.5; // 결과가 한 번 늦거나 빠져도 끊김으로 보지 않는다
    private const double IntervalSmoothing = 0.3; // 간격 이동 평균에서 새 간격의 비중

    private double? lastInputSeconds; // 마지막 성공 결과가 도착한 시각. 탐지를 시작하기 전에는 비어 있다
    private double? lastArrivalSeconds; // 실패를 포함해 마지막 결과가 도착한 시각
    private double? typicalIntervalSeconds; // 결과 사이 간격의 이동 평균. 실패도 넣어서, 실패가 이어질 때 간격이 늘어나 끊김을 감추지 않게 한다
    // custom 모델이 성공한 결과 사이 간격(#139). custom을 번갈아 돌리거나 custom만 실패하면 위 간격보다 길다.
    private double? lastCustomArrivalSeconds;
    private double? typicalCustomIntervalSeconds;
    // #202: 횡단보도 모델이 성공한 결과 사이 간격. 4주기에 한 번 돌아서 탐지 간격의 약 4배다.
    private double? lastCrosswalkArrivalSeconds;
    private double? typicalCrosswalkIntervalSeconds;
    private double? lastFrameRealtime; // 지난 프레임의 실제 시각. Lost 트랙 위치 예측에 쓴다
    private System.Func<bool> isTrackingLost = () => ArTrackingMonitor.IsTrackingLost; // 테스트에서 바꿀 수 있게 분리

    /// <summary>진단 로그용으로 센 값(#114). 탐지 결과가 어느 단계에서 빠지는지 본다.</summary>
    public struct PipelineDiagnostics
    {
        public int Frames; // 받은 결과 프레임
        public int FailedFrames;
        public int TrackingLostFrames; // 트래킹이 끊겨 버린 프레임
        public int Results; // 모든 라벨의 탐지 수
        public int WallSamples; // 지면 대신 벽처럼 가파른 면에 맞은 발밑 샘플
        public int MissSamples; // 아무것도 안 맞은 발밑 샘플
        public int SteepMissSamples; // 그중 SteepMissDegrees보다 아래를 봤는데도 안 맞은 샘플(#155). 많으면 지형이 어긋났다
        public int PlaneSamples; // 허공 중 바닥 높이 평면으로 위치를 찾은 샘플(#155 2단계)
        public int NoRaySamples; // 광선을 만들지 못한 샘플 (카메라 없음)
        public DetectionFrameProcessor.StageCounts Stages;
    }

    private PipelineDiagnostics diagnostics;

    public WorldTracker GetWorldTracker() => worldTracker; // HazardWarningManager가 트랙 목록을 읽어갈 때 사용
    public GameObject CylinderPrefab => cylinderPrefab;    // 에디터에서 가짜 위험을 띄울 때 FakeHazardDriver가 쓴다
    public Texture2D GetLatestRotatedTex() => detector?.LatestRotatedTexture; // RecordingManager가 "현실 카메라 프레임" 녹화용으로 읽어감

    /// <summary>마지막 성공 결과가 도착한 뒤 지난 시간(초). 탐지를 시작하기 전에는 0이다. 결과가 0개인 성공 프레임도 입력이 살아 있는 것이다.</summary>
    public double GetInputAgeSeconds(double realtimeNow) => lastInputSeconds.HasValue ? realtimeNow - lastInputSeconds.Value : 0.0;

    /// <summary>입력이 이 시간보다 오래되면 끊긴 것으로 본다. 최근 탐지 간격의 1.5배이고, 1.5초~5초로 제한한다.</summary>
    public double GetInputStaleAfterSeconds()
    {
        if (!typicalIntervalSeconds.HasValue) return MinInputStaleSeconds;
        double scaled = typicalIntervalSeconds.Value * StaleIntervalFactor;
        return scaled < MinInputStaleSeconds ? MinInputStaleSeconds : scaled > MaxInputStaleSeconds ? MaxInputStaleSeconds : scaled;
    }

    /// <summary>탐지 입력이 끊겼는지. 느리지만 결과가 계속 오면 끊긴 것이 아니다.</summary>
    public bool IsInputStale(double realtimeNow) => GetInputAgeSeconds(realtimeNow) > GetInputStaleAfterSeconds();

    /// <summary>지금까지 센 값을 돌려주고 0부터 다시 센다.</summary>
    public PipelineDiagnostics TakeDiagnostics()
    {
        PipelineDiagnostics taken = diagnostics;
        taken.Stages = processor != null ? processor.TakeCounts() : default;
        diagnostics = default;
        return taken;
    }

    /// <summary>탐지기를 거치지 않고 트래커에 위치를 넣는 쪽(FakeHazardDriver)이 입력이 살아 있다고 알린다.</summary>
    public void MarkInputAlive() => lastInputSeconds = Time.realtimeSinceStartupAsDouble;

    bool benchWithoutAnchor;
    // 실험(#172): 앱 저장 폴더에 bench_no_detect 파일이 있으면 탐지 요청을 아예 안 보낸다. AR 추적·카메라·화면만 돌 때
    // 발열을 재서, 열이 탐지에서 나는지 나머지에서 나는지 나눈다. 배포 전에 지운다(#129).
    bool benchNoDetect;
    // 실험(#172): bench_fps15 파일이 있으면 화면을 1초에 15번만 그린다. 탐지·자동 초점·밝기를 바꿔도 발열이 같아서(11/16~17),
    // GPU 렌더링(카메라 배경·지도·미니맵)이 원인인지 가린다. AR 세션의 MatchFrameRate가 30fps로 되돌리므로 그것도 끈다. 배포 전에 지운다(#129).
    public const int BenchFrameRate = 15;

    private static void ApplyBenchFrameRate()
    {
        var session = FindFirstObjectByType<UnityEngine.XR.ARFoundation.ARSession>(FindObjectsInactive.Include);
        if (session != null) session.matchFrameRateRequested = false;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = BenchFrameRate;
        Debug.Log($"[OnDeviceDetector] 실험: 화면을 1초에 {BenchFrameRate}번만 그림(bench_fps15), AR MatchFrameRate {(session != null ? "끔" : "못 찾음")}");
    }

    // 실험 스위치 파일(앱 저장 폴더)이 있는지. 파일을 못 읽으면 꺼진 것으로 본다.
    private static bool BenchSwitchExists(string name)
    {
        try { return System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, name)); }
        catch (System.Exception) { return false; }
    }

    void Awake()
    {
        if (arEyeHeight == null) arEyeHeight = ArEyeHeight;
        processor = new DetectionFrameProcessor(worldTracker, CastToGround, ApplyVisuals);
        try { benchWithoutAnchor = System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, "bench_no_anchor")); }
        catch (System.Exception) { benchWithoutAnchor = false; }
        if (benchWithoutAnchor) Debug.Log("[OnDeviceDetector] 실험: 위치 정렬 전에도 탐지만 돌림(bench_no_anchor)");
        benchNoDetect = BenchSwitchExists("bench_no_detect");
        if (BenchSwitchExists("bench_fps15")) ApplyBenchFrameRate();
        if (benchNoDetect) Debug.Log("[OnDeviceDetector] 실험: 탐지를 끄고 AR·화면만 돌림(bench_no_detect)");

        if (detector == null) detector = objectDetector as IObjectDetector ?? GetComponent<IObjectDetector>();
        if (detector == null)
        {
            // 조용히 넘어가면 앱은 켜져 있는데 위험 경고가 하나도 나오지 않는다.
            Debug.LogError("[OnDeviceDetector] 탐지기(IObjectDetector)를 찾지 못해 탐지하지 않음 - 씬의 CameraObjectDetector를 확인");
        }
    }

    /// <summary>11/24: 위치 정렬 컨트롤러. HazardWarningManager가 GPS 보정(WorldShifted)을 받을 때 쓴다.</summary>
    public GeoAnchorController GeoAnchor => geoAnchorController;

    // 11/24: GPS 보정으로 사용자를 옮긴 만큼 트랙도 옮긴다(GeoAnchorController.WorldShifted).
    private void ShiftTracks(Vector3 delta) => worldTracker.Shift(delta);

    // 11/25: 걷는 동안 방향을 고치면 사용자 위치 중심으로 트랙도 같이 돌린다(GeoAnchorController.WorldRotated).
    private void RotateTracks(Vector3 pivot, float degrees) => worldTracker.Rotate(pivot, degrees);

    void OnEnable()
    {
        if (detector != null) detector.OnFrame += HandleFrame;
        if (geoAnchorController != null)
        {
            geoAnchorController.WorldShifted += ShiftTracks;
            geoAnchorController.WorldRotated += RotateTracks;
        }

        // 화면이 자동으로 꺼지면 앱이 일시정지되어 카메라·탐지·경고가 모두 멈춘다(#135).
        // 사용자는 화면을 보지 않으므로 꺼진 줄 모르고 걷게 된다. 탐지가 도는 동안은 화면을 켜 둔다.
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
    }

    void OnDisable()
    {
        if (detector != null) detector.OnFrame -= HandleFrame;
        if (geoAnchorController != null)
        {
            geoAnchorController.WorldShifted -= ShiftTracks;
            geoAnchorController.WorldRotated -= RotateTracks;
        }
        Screen.sleepTimeout = SleepTimeout.SystemSetting;
    }

    void Update()
    {
        // Time.deltaTime은 긴 프레임에서 0.333초로 잘린다. 추적기와 같은 실제 시간으로 잰다.
        double realtimeNow = Time.realtimeSinceStartupAsDouble;
        float realDelta = lastFrameRealtime.HasValue ? (float)(realtimeNow - lastFrameRealtime.Value) : 0f;
        lastFrameRealtime = realtimeNow;

        if (!geoAnchorController.IsAnchored) // GPS/방향 정렬이 끝나기 전엔 return
        {
            // 실험(A-13): 앱 저장 폴더에 bench_no_anchor 파일이 있으면 정렬 전에도 탐지만 돌려 추론 시간을 잰다. 결과는 버린다.
            if (benchWithoutAnchor) RequestDetectionWhenFree();
            return;
        }

        if (!lastInputSeconds.HasValue) MarkInputAlive(); // 지금부터 입력이 끊긴 시간을 잰다

        // 라벨에 표시되는 거리 숫자는, 추론 주기와 무관하게 매 프레임 갱신해서
        // 걸을 때 숫자가 부드럽게 줄어드는 것처럼 보이게 한다.
        UpdateAllDistances();
        worldTracker.ExtrapolateMovingTracks(realDelta); // 매 프레임, 움직이는 동적 트랙 위치 예측(#143)
        PlaceApproachedCrosswalks();

        RequestDetectionWhenFree();

        if (clock() < nextInferTime) return;
        nextInferTime = clock() + inferInterval;

        UpdatePreview();

        // 매 추론 사이클마다, 오래되거나 너무 멀어진 트랙을 정리한다. 탐지가 실패해도 정리는 계속한다.
        worldTracker.UpdateStatesAndRemove(
            removalDistance: removalDistance,
            playerPos: geoAnchorController.PlayerTransform.position,
            onRemove: t =>
            {
                HazardView.Unregister(t.id);
                if (t.instance != null) Destroy(t.instance);
                if (t.labelObj != null) Destroy(t.labelObj);
            }
        );
    }

    // 탐지기가 비면 바로 다음 요청을 보낸다(#125). 바빠서 거절된 틱까지 써 버리면, 빠른 폰에서는 결과가 온 뒤
    // 다음 틱까지 약 0.4초를 쉬었다(#124 측정: 한 주기 0.6초인데 간격 1.03초). 요청 사이는 inferInterval만큼 띄운다.
    // 대신 빠른 폰은 쉬는 시간이 줄어 GPU를 더 오래 쓴다. 발열은 오래 돌려 보며 확인한다(B-13).
    private void RequestDetectionWhenFree()
    {
        if (benchNoDetect) return;
        if (detector == null || !detector.IsReady || clock() < nextRequestTime) return;
        if (!detector.TryRequest(nextFrameId)) return; // 이전 요청이 안 끝났다. 다음 프레임에 다시 본다

        nextFrameId++;
        nextRequestTime = clock() + inferInterval;
    }

    private void HandleFrame(DetectionFrame frame)
    {
        // 트래킹이 끊기면 카메라 위치를 믿을 수 없어 광선이 엉뚱한 곳을 가리킨다. 잘못된 트랙을 만들지 않게 버린다.
        if (!geoAnchorController.IsAnchored) return; // 실험(A-13) 정렬 전 탐지: 시간만 재고 결과는 버린다

        // 트래킹이 끊겨도 탐지기는 동작 중이니 간격은 잰다.
        RecordArrival(frame.CompletedAtSeconds);
        RecordCustomArrival(frame);
        RecordCrosswalkArrival(frame);
        diagnostics.Frames++;
        if (frame.Status == DetectionStatus.Failed) diagnostics.FailedFrames++;
        if (isTrackingLost())
        {
            diagnostics.TrackingLostFrames++;
            return;
        }
        diagnostics.Results += frame.Results != null ? frame.Results.Count : 0;

        if (frame.Status != DetectionStatus.Failed) lastInputSeconds = frame.CompletedAtSeconds;
        processor.Process(frame, geoAnchorController.PlayerTransform.position);
    }

    private void RecordArrival(double arrivedAt)
    {
        if (lastArrivalSeconds.HasValue)
        {
            double interval = arrivedAt - lastArrivalSeconds.Value;
            if (interval > 0.0)
            {
                typicalIntervalSeconds = Smooth(typicalIntervalSeconds, interval);
                worldTracker.SetDetectionInterval((float)typicalIntervalSeconds.Value); // 탐지가 느리면 추적 시간 기준을 늘린다
            }
        }
        lastArrivalSeconds = arrivedAt;
    }

    // 볼라드·계단은 custom 모델에서만 온다. custom이 쉬었거나 실패한 결과에는 이 라벨이 없을 수밖에 없으므로,
    // custom이 성공한 결과 사이 간격을 따로 재서 이 라벨을 놓쳤다고 보는 시간을 늘린다(#139).
    private void RecordCustomArrival(in DetectionFrame frame)
    {
        if (TryRecordModelArrival(frame, ModelKeys.Custom, ref lastCustomArrivalSeconds, ref typicalCustomIntervalSeconds))
            worldTracker.SetCustomDetectionInterval((float)typicalCustomIntervalSeconds.Value);
    }

    // #202: 횡단보도도 같은 방식이다. 횡단보도 모델이 쉰 결과에는 횡단보도가 없을 수밖에 없어서, 성공한 결과 사이 간격으로
    // "두 번 연속"과 Observed 기준을 정한다.
    private void RecordCrosswalkArrival(in DetectionFrame frame)
    {
        if (TryRecordModelArrival(frame, ModelKeys.Crosswalk, ref lastCrosswalkArrivalSeconds, ref typicalCrosswalkIntervalSeconds))
            worldTracker.SetCrosswalkDetectionInterval((float)typicalCrosswalkIntervalSeconds.Value);
    }

    // 이 모델이 성공한 결과면 도착 시각을 남긴다. 지난 성공과의 간격으로 이동 평균을 고쳤으면 true다.
    private static bool TryRecordModelArrival(in DetectionFrame frame, string modelKey, ref double? lastArrival, ref double? typicalInterval)
    {
        if (frame.ModelStatuses == null
            || !frame.ModelStatuses.TryGetValue(modelKey, out ModelRunStatus status)
            || status != ModelRunStatus.Succeeded) return false;

        double arrivedAt = frame.CompletedAtSeconds;
        bool updated = false;
        if (lastArrival.HasValue)
        {
            double interval = arrivedAt - lastArrival.Value;
            if (interval > 0.0)
            {
                typicalInterval = Smooth(typicalInterval, interval);
                updated = true;
            }
        }
        lastArrival = arrivedAt;
        return updated;
    }

    private static double Smooth(double? average, double sample) =>
        average.HasValue ? average.Value + (sample - average.Value) * IntervalSmoothing : sample;

    private bool CastToGround(in DetectionFrame frame, Vector2 boundsPoint, out Vector3 hitPosition, out float distance)
    {
        hitPosition = default;
        distance = 0f;
        if (!DetectionRays.TryCreate(frame, boundsPoint, out Ray ray))
        {
            diagnostics.NoRaySamples++;
            return false;
        }
        if (TouchPlacer.TryPlaceAlongRay(ray, terrainLayerMask, maxRaycastDistance, out hitPosition, out distance))
        {
            if (ray.origin.y - hitPosition.y >= minEyeHeightForGround) lastTerrainY = hitPosition.y;
            return true;
        }

        // 진단용: 실패가 벽(3D 건물 등)에 막힌 것인지, 아무것도 없는 것인지 나눈다. 실패할 때만 한 번 더 쏜다.
        if (Physics.Raycast(ray, maxRaycastDistance, terrainLayerMask))
        {
            diagnostics.WallSamples++;
            return false;
        }

        diagnostics.MissSamples++;
        if (IsSteepRay(ray)) diagnostics.SteepMissSamples++;

        float? groundY = lastTerrainY;
        if (!groundY.HasValue)
        {
            // 광선 출발점은 카메라 앞 근평면이라 카메라보다 조금 낮다. 바닥은 카메라(캡처 시점 위치) 기준으로 뺀다.
            float? eyeHeight = arEyeHeight?.Invoke();
            if (eyeHeight.HasValue) groundY = CameraHeight(frame, ray) - eyeHeight.Value;
        }
        if (groundY.HasValue && TryIntersectGroundPlane(ray, groundY.Value, maxRaycastDistance, out hitPosition, out distance))
        {
            diagnostics.PlaneSamples++;
            return true;
        }
        return false;
    }

    // 탐지 프레임을 캡처한 카메라 높이. 없으면 지금 Camera.main, 그것도 없으면 광선 출발점.
    private static float CameraHeight(in DetectionFrame frame, Ray ray)
    {
        if (frame.Projection.HasValue) return frame.Projection.Value.position.y;
        Camera camera = Camera.main;
        return camera != null ? camera.transform.position.y : ray.origin.y;
    }

    /// <summary>
    /// AR 평면으로 잰 폰 높이(m): AR 카메라와 AR 바닥 평면(GroundPlaneHeight, #157)의 높이 차. 둘 다 AR 세션 좌표라 바로 뺄 수 있다.
    /// 평면이 없거나 AR 카메라를 모르면 null이다. 진단 로그에도 남긴다.
    /// </summary>
    public float? ArEyeHeight()
    {
        if (!GroundPlaneHeight.TryGetGroundHeight(out float floorY)) return null;
        Transform arCamera = geoAnchorController != null ? geoAnchorController.ArTracker : null;
        if (arCamera == null) return null;
        float height = arCamera.position.y - floorY;
        return height > 0f ? height : (float?)null;
    }

    /// <summary>광선이 높이 groundY의 수평면과 maxDistance 안에서 만나는 점(#155 2단계). 위를 보거나 출발점이 평면 아래면 false.</summary>
    public static bool TryIntersectGroundPlane(Ray ray, float groundY, float maxDistance, out Vector3 point, out float distance)
    {
        point = default;
        distance = 0f;
        Vector3 direction = ray.direction.normalized;
        float height = ray.origin.y - groundY;
        if (direction.y >= -1e-4f || height <= 0f) return false;

        distance = height / -direction.y;
        if (distance > maxDistance) return false;
        point = ray.origin + direction * distance;
        return true;
    }

    /// <summary>광선이 SteepMissDegrees보다 아래를 보는지(#155).</summary>
    public static bool IsSteepRay(Ray ray)
    {
        return -ray.direction.normalized.y >= Mathf.Sin(SteepMissDegrees * Mathf.Deg2Rad);
    }

    /// <summary>
    /// #155 진단: 이 위치에서 지도 지형까지의 높이(m). 지형이 아래에 있으면 양수, 위에 깔려 있으면 음수다.
    /// 지형이 없으면 null이다. AR 카메라 위치를 넣으면 지형 위 폰 높이가 나온다(정상이면 약 1.2~1.6m).
    /// 지형 레이어에 건물도 있으면 지붕에 맞아 큰 음수가 나온다. 그것도 지도가 어긋났다는 뜻이다.
    /// </summary>
    public float? HeightAboveTerrain(Vector3 position)
    {
        Vector3 start = position + Vector3.up * terrainProbeUp;
        if (Physics.Raycast(start, Vector3.down, out RaycastHit hit, terrainProbeUp + terrainProbeDown, terrainLayerMask, QueryTriggerInteraction.Ignore))
            return position.y - hit.point.y;
        return null;
    }

    // #205: 배치(visualsSpawned)는 ApplyTrackVisuals가 정하는데, 원래는 새 관측이 들어올 때만 부른다.
    // 횡단보도는 가까워지면 상자 아래 끝이 화면 바닥에 닿아 버려지고(#202) 신뢰도도 흔들려서 5m 안에서 다시 안 잡히곤 한다.
    // 11/18 걷기에서 6.8m에서 확정된 횡단보도를 끝내 안내하지 않았고, 안내한 것도 대부분 2~3m였다.
    // 그래서 확정된 횡단보도는 관측이 없어도 매 프레임 거리를 보고 배치한다. 다른 라벨은 예전처럼 관측 때만 본다.
    private void PlaceApproachedCrosswalks()
    {
        Transform player = geoAnchorController.PlayerTransform;
        foreach (WorldTrack track in worldTracker.GetAllTracks())
        {
            if (NeedsPlacementWithoutObservation(track))
                ObstaclePlacer.ApplyTrackVisuals(track, track.label, cylinderPrefab, player);
        }
    }

    /// <summary>관측이 없어도 다가가면 배치할 트랙인지. 확정됐지만 아직 배치되지 않은 횡단보도다(#205).</summary>
    public static bool NeedsPlacementWithoutObservation(WorldTrack track)
    {
        return track.label == DetectionLabels.Crosswalk && track.state == WorldTrackState.Confirmed && !track.visualsSpawned;
    }

    private void ApplyVisuals(WorldTrack track)
    {
        ObstaclePlacer.ApplyTrackVisuals(track, track.label, cylinderPrefab, geoAnchorController.PlayerTransform);
        if (logCrosswalkObservations && track.label == DetectionLabels.Crosswalk)
        {
            Transform player = geoAnchorController.PlayerTransform;
            Debug.Log(FormatCrosswalkObservation(track, player.position, player.forward));
        }
    }

    // 예: [B 횡단보도] crosswalk#41 관측 2번 Confirmed 거리 7.6m(측정 7.9m) 앞 7.5 옆 0.8m
    // 거리는 트랙 위치(최근 관측 3개 중앙값), 측정은 이번 관측까지 수평 거리다. 앞·옆은 사용자 정면 기준이다(#202).
    public static string FormatCrosswalkObservation(WorldTrack t, Vector3 playerPosition, Vector3 playerForward)
    {
        Vector3 forward = playerForward;
        forward.y = 0f;
        forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
        Vector3 right = new Vector3(forward.z, 0f, -forward.x);
        Vector3 offset = t.position - playerPosition;
        offset.y = 0f;
        Vector3 measured = t.lastMeasuredPosition - playerPosition;
        measured.y = 0f;
        return $"[B 횡단보도] {t.label}#{t.id} 관측 {t.hitCount}번 {t.state} 거리 {offset.magnitude:F1}m(측정 {measured.magnitude:F1}m)"
            + $" 앞 {Vector3.Dot(offset, forward):F1} 옆 {Vector3.Dot(offset, right):F1}m"
            + HazardWarningManager.FormatLastDetection(t); // #205
    }

    // 탐지기는 첫 캡처 때 영상을 만들고 크기가 바뀌면 새로 만들 수 있어서, 주기마다 확인한다.
    private void UpdatePreview()
    {
        if (previewImage == null || detector == null) return;

        Texture2D latest = detector.LatestRotatedTexture;
        if (latest != null && previewImage.texture != latest) previewImage.texture = latest;
    }

    private void UpdateAllDistances()
    {
        Vector3 playerPos = geoAnchorController.PlayerTransform.position;
        foreach (var track in worldTracker.GetAllTracks())
        {
            if (track.instance == null) continue;

            // Lost 상태의 동적 트랙은, 예측된 위치로 오브젝트 자체를 매 프레임 이동시킨다
            if (track.state == WorldTrackState.Lost && !track.isStatic)
            {
                float height = ObstaclePlacer.GetFixedHeightForLabel(track.label);
                float diameter = ObstaclePlacer.GetFixedDiameterForLabel(track.label);
                Vector3 rayDir = (track.position - playerPos).normalized;
                float pushDist = ObstaclePlacer.GetPushDistance(track.label, diameter);
                Vector3 adjustedCenter = track.position + rayDir * pushDist;
                track.instance.transform.position = adjustedCenter + Vector3.up * (height / 2f);
            }

            float dist = Vector3.Distance(track.instance.transform.position, playerPos);
            string text = $"{track.label}\nid: {track.id}, {dist:F1}m";
            track.labelText.text = text;
            if (track.shadowLabelText != null) track.shadowLabelText.text = text;
        }
    }
}
