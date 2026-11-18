using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// A-4: 탐지 계약(IObjectDetector)의 구현. 카메라 캡처, 회전, 레터박스, 추론, 신뢰도 필터, bbox 복원까지 맡는다.
/// 추론은 CoreMLBridge가 플랫폼에 맞게 고른다 (iOS는 CoreML, 그 밖에는 Sentis).
/// yolo26은 모델 안에서 중복을 제거해서 NMS를 따로 하지 않는다.
///
/// 추론은 비동기다(B-11). TryRequest는 캡처와 전처리만 하고 바로 돌아오며, 추론이 끝난 뒤 다음 프레임들 중에 OnFrame이 불린다.
/// 동기 추론은 폰에서 탐지마다 화면·소리·AR을 1초 넘게 멈췄다(A-5). asyncInference를 끄면 예전처럼 TryRequest 안에서 끝낸다.
/// 결과가 늦게 오므로 프레임에 캡처 시점 카메라를 담는다. 받는 쪽은 DetectionRays.TryCreate로 광선을 만들면 된다.
/// </summary>
public class CameraObjectDetector : MonoBehaviour, IObjectDetector
{
    // 모델 입력 한 변. 모델 파일에서 읽어서 640/416/320 등이 된다(B-11).
    private static int ModelInputSize => CoreMLBridge.InputSize;

    // COCO 학습 순서 그대로. 모델 출력의 classId가 인덱스다.
    private static readonly string[] stockLabels = {
        "person", "bicycle", "car", "motorcycle", "airplane", "bus", "train", "truck", "boat",
        "traffic light", "fire hydrant", "stop sign", "parking meter", "bench", "bird", "cat",
        "dog", "horse", "sheep", "cow", "elephant", "bear", "zebra", "giraffe", "backpack",
        "umbrella", "handbag", "tie", "suitcase", "frisbee", "skis", "snowboard", "sports ball",
        "kite", "baseball bat", "baseball glove", "skateboard", "surfboard", "tennis racket",
        "bottle", "wine glass", "cup", "fork", "knife", "spoon", "bowl", "banana", "apple",
        "sandwich", "orange", "broccoli", "carrot", "hot dog", "pizza", "donut", "cake", "chair",
        "couch", "potted plant", "bed", "dining table", "toilet", "tv", "laptop", "mouse",
        "remote", "keyboard", "cell phone", "microwave", "oven", "toaster", "sink", "refrigerator",
        "book", "clock", "vase", "scissors", "teddy bear", "hair drier", "toothbrush"
    };

    // 커스텀 모델 학습 순서 그대로.
    private static readonly string[] customLabels = {
        "Bike", "Bollard", "Car", "Curb", "Hole",
        "Kickboard", "Person", "Pillar", "Stairs"
    };

    // A-20: 횡단보도 모델은 한 종류만 학습했다.
    private static readonly string[] crosswalkLabels = { "Crosswalk" };
    // A-20: tools/ml/crosswalk/evaluate.py로 ONNX(앱과 같은 416 정사각형 레터박스)를 평가해서 정했다. 근거는 docs/A-20_횡단보도.md.
    // 씬(SceneSimCheong)에는 이 값이 저장돼 있지 않아서 이 기본값을 그대로 쓴다.
    public const float DefaultCrosswalkConfThreshold = 0.4f;

    [SerializeField] private ARCameraManager cameraManager;
    [SerializeField] private float stockConfThreshold = 0.7f;
    [SerializeField] private float customConfThreshold = 0.5f;
    [SerializeField] private float crosswalkConfThreshold = DefaultCrosswalkConfThreshold;

    [Header("B-11 비동기 추론")]
    [SerializeField] private bool asyncInference = true; // 끄면 예전처럼 TryRequest 안에서 추론까지 끝낸다 (탐지마다 앱이 멈춘다)

    // custom 모델은 몇 주기에 한 번만 돌린다. 1이면 매 주기.
    // 두 모델을 차례로 돌려서 Buddy3에서 한 주기가 1.6초(stock 0.83 + custom 0.76)였다. custom만 잡는 것은 볼라드·계단·턱·구멍·기둥·킥보드이고
    // 킥보드 말고는 움직이지 않는다. 계단·구멍은 놓치면 위험해서 2보다 늘리지 않기로 했다(찬빈 11/9 공지). 사람·차는 stock이 매 주기 잡는다.
    // 건너뛴 주기의 custom 상태는 Skipped다. B는 custom 물체를 custom이 돈 주기 기준으로 기다린다.
    [SerializeField, Min(1)] private int customEveryCycles = 2;

    // A-20: 횡단보도 모델은 custom이 쉬는 주기(offset 1)에 돌려서 한 주기에 모델이 셋 다 돌지 않게 한다. 셋이 같이 돌면 그 주기의 차 경고가 가장 늦어진다.
    // A-21: 4 → 2. B는 횡단보도 주기로 두 번 연속 봐야 확정한다(#204). 4주기면 Buddy3에서 간격이 약 1.75초라 처음 본 뒤 약 2.4m를 더 걸어야 확정됐다.
    // 11/18 걷기에서 처음 잡는 거리가 대부분 1.6~5m여서 안내가 2~3m로 늦었다. 2주기면 custom이 0·2·4…, 횡단보도가 1·3·5…라 안 겹친다.
    [SerializeField, Min(1)] private int crosswalkEveryCycles = 2;
    private const int CrosswalkCycleOffset = 1;
    private int crosswalkRuns; // 로그를 처음 몇 번과 가끔만 남기려고 센다
    private float lastCrosswalkBest; // 이번 주기 횡단보도 최고 conf(기준값 아래 포함). 화면 저장 파일 이름에 쓴다(A-21)

    [Header("A-8 캡처 시점 투영 (폰 확인 전까지 꺼 둠)")]
    [SerializeField] private bool useCapturedProjection = false;
    [SerializeField] private CameraProjectionTracker projectionTracker;

    private readonly List<DetectionResult> results = new List<DetectionResult>();
    private readonly Dictionary<string, ModelRunStatus> modelStatuses = new Dictionary<string, ModelRunStatus>();

    private Texture2D captureTex;
    private Texture2D rotatedTex;
    private NativeArray<byte> convertBuffer;
    private NativeArray<Color32> rotateDstBuffer;
    private bool modelsLoaded;
    private bool requesting;
    private Coroutine cycleRoutine;
    private bool warnedProjectionFallback;
    private bool loggedCpuImageSize;

    // 이번 주기의 단계별 시각. 추론까지 간 주기만 보고한다 (OnDeviceDetector도 캡처 실패 때는 보고하지 않았다).
    private bool warmUpDone;
    private bool ranModels;
    private float cycleStart, preprocessEnd, stockEnd, customEnd, crosswalkEnd;
    private int modelCycleCount; // 모델까지 돈 주기 수. custom을 돌릴 차례를 정한다

    // 워밍업 중에 같은 Worker로 추론하면 안 되므로 끝날 때까지 준비되지 않은 것으로 본다.
    public bool IsReady => cameraManager != null && modelsLoaded && warmUpDone;

    public event Action<DetectionFrame> OnFrame;

    public Texture2D LatestRotatedTexture => rotatedTex;

    // 걷는 중에 멈추지 않도록 시작할 때 미리 불러 둔다. 실패하면 다시 시도하지 않고 Failed 프레임을 보낸다.
    void Start()
    {
        ApplyBenchSwitches();
        modelsLoaded = CoreMLBridge.EnsureModelsLoaded();
        if (modelsLoaded) StartCoroutine(WarmUpModels());
    }

    // A-22: stock과 그 주기의 둘째 모델(custom 또는 횡단보도)을 같은 프레임에 넘겨 동시에 돌린다.
    // 11/18 Buddy3 로그에서 모델 전체(레이어 297개)를 한 프레임에 넘기고, 205ms는 작업 스레드 계산을 기다리는 시간이었다.
    // 11/19 Buddy3 책상 측정: 탐지 간격 494 → 403ms, 575 → 449ms(약 20% 빠름). FPS 28.6 → 27.8, 가장 긴 프레임 중앙값 50 → 67ms, 예외 0.
    // 작업 스레드 수는 Buddy3에서 기본 2개·최대 2개라 늘릴 수 없었다(실험 스위치는 뺐다).
    // 비교용: 앱 저장 폴더에 bench_serial_models 파일이 있으면 예전처럼 차례로 돌린다. 다시 빌드하지 않고 같은 APK로 비교한다.
    // iOS 네이티브 브리지는 폰에서 확인하지 않아서 예전처럼 차례로 돌린다.
    public const string SerialSwitchFileName = "bench_serial_models";
    [Header("A-22 두 모델 동시 실행")]
    [SerializeField] private bool parallelModels = true;

    // A-28: 지도(오픈스트리트맵) 50m 안에 횡단보도가 없으면 횡단보도 모델을 SparseCrosswalkEveryCycles주기마다만 돌린다.
    // 횡단보도 모델은 주기의 절반에서 돌아 탐지 간격을 늘리는데, 횡단보도가 없는 곳에서는 대부분 헛일이다.
    // 지도에 없는 횡단보도를 놓치지 않게 완전히 끄지는 않는다. 위치를 모르면(정렬 전·지도 없음) 평소대로 돌린다.
    // 8은 짝수라 offset 1 주기(1, 9, 17…)는 custom(짝수 주기)과 겹치지 않는다.
    // 비교용: 앱 저장 폴더에 bench_crosswalk_always 파일이 있으면 지도와 상관없이 평소대로 돌린다.
    public const int SparseCrosswalkEveryCycles = 8;
    public const string CrosswalkAlwaysSwitchFileName = "bench_crosswalk_always";
    private bool crosswalkMapGate = true;
    private bool? loggedCrosswalkNearby;

    private int CurrentCrosswalkEveryCycles()
    {
        bool? nearby = crosswalkMapGate ? CrosswalkMapProbe.CrosswalkNearby : null;
        if (nearby != loggedCrosswalkNearby && nearby.HasValue)
        {
            Debug.Log(nearby.Value
                ? $"[A 횡단보도 모델] 지도 {CrosswalkMapProbe.NearbyMeters:F0}m 안에 횡단보도 있음 → {crosswalkEveryCycles}주기마다"
                : $"[A 횡단보도 모델] 지도 {CrosswalkMapProbe.NearbyMeters:F0}m 안에 횡단보도 없음 → {SparseCrosswalkEveryCycles}주기마다");
        }
        loggedCrosswalkNearby = nearby;
        return EffectiveCrosswalkEvery(crosswalkEveryCycles, nearby);
    }

    /// <summary>지도 근처 횡단보도 여부(nearby: null = 모름)에 따른 횡단보도 모델 주기.</summary>
    public static int EffectiveCrosswalkEvery(int normalEvery, bool? nearby)
    {
        return nearby == false ? Mathf.Max(normalEvery, SparseCrosswalkEveryCycles) : normalEvery;
    }

    private void ApplyBenchSwitches()
    {
        // IsOnIosNativeBridge는 "iOS라면 네이티브로 가는 모델인지"만 알려 줘서(안드로이드에서도 true), 플랫폼으로 가른다.
        if (Application.platform == RuntimePlatform.IPhonePlayer) parallelModels = false;
        try
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, SerialSwitchFileName)))
            {
                parallelModels = false;
                Debug.Log("[A 실험] 모델을 차례로 돌림(bench_serial_models)");
            }
            if (System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, CrosswalkAlwaysSwitchFileName)))
            {
                crosswalkMapGate = false;
                Debug.Log("[A 실험] 지도와 상관없이 횡단보도 모델을 평소대로 돌림(bench_crosswalk_always)");
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[A 실험] 스위치를 못 읽음: {e.Message}");
        }
        Debug.Log($"[CameraObjectDetector] 두 모델 동시 실행 {(parallelModels ? "켬" : "끔")}");
    }

    private IEnumerator WarmUpModels()
    {
        IEnumerator warmUp = CoreMLBridge.WarmUp();
        while (true)
        {
            // 워밍업이 실패해도 탐지는 막지 않는다. 진짜 추론이 실패하면 그때 Failed 프레임으로 알린다.
            bool more;
            try
            {
                more = warmUp.MoveNext();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[CameraObjectDetector] 워밍업 실패: {e.Message}");
                break;
            }
            if (!more) break;
            yield return null;
        }
        warmUpDone = true;
    }

    public bool TryRequest(long frameId)
    {
        if (requesting) return false;

        if (asyncInference)
        {
            // 꺼진 오브젝트에서는 코루틴을 시작할 수 없다. 받아들이지 않아야 OnFrame 약속(요청마다 한 번)을 지킨다.
            if (!isActiveAndEnabled) return false;
            requesting = true;
            cycleRoutine = StartCoroutine(RunCycleAsync(frameId));
            return true;
        }

        requesting = true;
        try
        {
            OnFrame?.Invoke(RunCycle(frameId));
            ReportTimings();
        }
        finally
        {
            requesting = false;
        }
        return true;
    }

    // 꺼지면 진행 중인 주기를 멈춘다. 그 요청의 OnFrame은 오지 않고, 받는 쪽의 입력 끊김 판정이 맡는다.
    // 멈춘 코루틴은 finally를 실행하지 않으므로 여기서 다음 요청을 받을 수 있게 풀어 준다.
    void OnDisable()
    {
        if (cycleRoutine != null)
        {
            StopCoroutine(cycleRoutine);
            cycleRoutine = null;
        }
        requesting = false;
    }

    // 후처리는 OnFrame에서 받는 쪽이 한 일(raycast, 추적, 판정)까지 포함한다.
    // 비동기일 때 stock·custom 시간은 요청부터 결과까지 걸린 실제 시간이다. 그동안 앱은 멈추지 않고 다른 프레임을 그린다.
    // 동기일 때는 그 시간 동안 메인 스레드가 멈춰 있었다.
    private void ReportTimings()
    {
        if (!ranModels) return;

        float end = Time.realtimeSinceStartup;
        float preprocess = (preprocessEnd - cycleStart) * 1000f;
        float stock = (stockEnd - preprocessEnd) * 1000f;
        float custom = (customEnd - stockEnd) * 1000f;
        // A-20: 횡단보도 추론 시간은 후처리에 넣지 않는다(최적화 전후 비교표가 이 칸을 읽는다). 따로 [A 횡단보도] 로그로 남긴다.
        float postprocess = (end - crosswalkEnd) * 1000f;
        float total = (end - cycleStart) * 1000f;
        PerformanceHUD.Instance?.ReportTiming(preprocess, stock, custom, postprocess, total);
        MetricsLogger.ReportDetection(preprocess, stock, custom, postprocess, total);
    }

    // 한 주기의 캡처 결과. 동기·비동기 주기가 같이 쓴다.
    private struct CycleInput
    {
        public double CapturedAt;
        public CameraProjection? Projection;
        public byte[] Input; // 캡처에 실패하면 null
        public float Scale;
        public int PadX, PadY;
        public Vector2Int ImageSize;
    }

    // 동기 주기: 캡처부터 추론까지 이 호출 안에서 끝낸다 (asyncInference를 껐을 때).
    private DetectionFrame RunCycle(long frameId)
    {
        CycleInput cycle = BeginCycle();
        if (cycle.Input != null && modelsLoaded)
        {
            ranModels = true;
            preprocessEnd = Time.realtimeSinceStartup;
            int cycleIndex = modelCycleCount++;
            bool runCustom = ShouldRunCustom(cycleIndex, customEveryCycles);
            bool runCrosswalk = ShouldRunEvery(cycleIndex, CurrentCrosswalkEveryCycles(), CrosswalkCycleOffset);
            RunModel(cycle, ModelKeys.Stock, stockLabels, stockConfThreshold, ModelSlot.Stock);
            stockEnd = Time.realtimeSinceStartup;
            if (runCustom) RunModel(cycle, ModelKeys.Custom, customLabels, customConfThreshold, ModelSlot.Custom);
            else modelStatuses[ModelKeys.Custom] = ModelRunStatus.Skipped;
            customEnd = Time.realtimeSinceStartup;
            if (!CoreMLBridge.IsConfigured(ModelSlot.Crosswalk)) { modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.NotConfigured; runCrosswalk = false; }
            else if (runCrosswalk) RunModel(cycle, ModelKeys.Crosswalk, crosswalkLabels, crosswalkConfThreshold, ModelSlot.Crosswalk);
            else modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.Skipped;
            crosswalkEnd = Time.realtimeSinceStartup;
            if (runCrosswalk) OnCrosswalkRan(cycle);
        }
        else
        {
            MarkAllModelsFailed();
        }
        return EndCycle(frameId, cycle);
    }

    // 비동기 주기: 캡처와 전처리는 이번 프레임에 하고, 추론은 여러 프레임에 나눠 기다린다. OnFrame은 요청마다 한 번 부른다.
    private IEnumerator RunCycleAsync(long frameId)
    {
        try
        {
            CycleInput cycle = BeginCycle();
            if (cycle.Input != null && modelsLoaded)
            {
                ranModels = true;
                preprocessEnd = Time.realtimeSinceStartup;
                int cycleIndex = modelCycleCount++;
                bool runCustom = ShouldRunCustom(cycleIndex, customEveryCycles);
                bool runCrosswalk = ShouldRunEvery(cycleIndex, CurrentCrosswalkEveryCycles(), CrosswalkCycleOffset);
                if (parallelModels)
                {
                    yield return RunModelsTogetherAsync(cycle, runCustom, runCrosswalk);
                }
                else
                {
                    yield return RunModelAsync(cycle, ModelKeys.Stock, stockLabels, stockConfThreshold, ModelSlot.Stock);
                    stockEnd = Time.realtimeSinceStartup;
                    if (runCustom) yield return RunModelAsync(cycle, ModelKeys.Custom, customLabels, customConfThreshold, ModelSlot.Custom);
                    else modelStatuses[ModelKeys.Custom] = ModelRunStatus.Skipped;
                    customEnd = Time.realtimeSinceStartup;
                    // 모델 파일이 없으면(iOS 포함) 돌리지 않고 바로 NotConfigured다. 없는 모델에 코루틴을 넘기면 그것만으로 한 프레임을 기다렸다(Buddy3 19~37ms).
                    if (!CoreMLBridge.IsConfigured(ModelSlot.Crosswalk)) { modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.NotConfigured; runCrosswalk = false; }
                    else if (runCrosswalk) yield return RunModelAsync(cycle, ModelKeys.Crosswalk, crosswalkLabels, crosswalkConfThreshold, ModelSlot.Crosswalk);
                    else modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.Skipped;
                    crosswalkEnd = Time.realtimeSinceStartup;
                    if (runCrosswalk) OnCrosswalkRan(cycle);
                }
            }
            else
            {
                MarkAllModelsFailed();
            }
            OnFrame?.Invoke(EndCycle(frameId, cycle));
            ReportTimings();
        }
        finally
        {
            requesting = false;
            cycleRoutine = null;
        }
    }

    // A-22: stock과 이 주기의 둘째 모델을 같은 프레임에 넘기고, 둘 다 끝날 때까지 기다린다.
    // 한 주기에 custom과 횡단보도가 같이 도는 일은 없다(ShouldRunEvery offset). 혹시 겹치면 횡단보도는 stock·custom 뒤에 따로 돌린다.
    // 시간 칸: stock = stock이 끝난 때까지, custom·횡단보도 = 그 뒤 둘째 모델이 끝날 때까지 더 걸린 시간(먼저 끝났으면 0에 가깝다).
    // 결과(results)에 들어가는 순서는 먼저 끝난 모델부터라 평소(stock 먼저)와 다를 수 있다.
    private IEnumerator RunModelsTogetherAsync(CycleInput cycle, bool runCustom, bool runCrosswalk)
    {
        if (!CoreMLBridge.IsConfigured(ModelSlot.Crosswalk)) { modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.NotConfigured; runCrosswalk = false; }
        else if (!runCrosswalk) modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.Skipped;
        if (!runCustom) modelStatuses[ModelKeys.Custom] = ModelRunStatus.Skipped;

        IEnumerator stock = RunModelAsync(cycle, ModelKeys.Stock, stockLabels, stockConfThreshold, ModelSlot.Stock);
        IEnumerator second = runCustom ? RunModelAsync(cycle, ModelKeys.Custom, customLabels, customConfThreshold, ModelSlot.Custom)
            : runCrosswalk ? RunModelAsync(cycle, ModelKeys.Crosswalk, crosswalkLabels, crosswalkConfThreshold, ModelSlot.Crosswalk)
            : null;

        bool stockMore = true, secondMore = second != null;
        float stockDone = 0f;
        while (stockMore || secondMore)
        {
            if (stockMore)
            {
                stockMore = stock.MoveNext();
                if (!stockMore) stockDone = Time.realtimeSinceStartup;
            }
            if (secondMore) secondMore = second.MoveNext();
            if (stockMore || secondMore) yield return null;
        }
        float bothDone = Time.realtimeSinceStartup;
        stockEnd = stockDone;
        customEnd = runCustom ? bothDone : stockEnd;

        if (runCustom && runCrosswalk)
            yield return RunModelAsync(cycle, ModelKeys.Crosswalk, crosswalkLabels, crosswalkConfThreshold, ModelSlot.Crosswalk);
        crosswalkEnd = Time.realtimeSinceStartup;
        if (runCrosswalk) OnCrosswalkRan(cycle);
    }

    /// <summary>모델까지 돈 cycleIndex번째(0부터) 주기에 custom을 돌릴지. 첫 주기는 항상 돌린다.</summary>
    public static bool ShouldRunCustom(int cycleIndex, int everyCycles) => ShouldRunEvery(cycleIndex, everyCycles, 0);

    /// <summary>
    /// everyCycles 주기마다 한 번, cycleIndex % everyCycles == offset인 주기에 돌릴지(A-20).
    /// offset을 다르게 주면 여러 모델이 같은 주기에 몰리지 않는다. everyCycles가 1 이하면 매 주기다.
    /// </summary>
    public static bool ShouldRunEvery(int cycleIndex, int everyCycles, int offset)
    {
        if (everyCycles <= 1) return true;
        int phase = ((offset % everyCycles) + everyCycles) % everyCycles;
        return cycleIndex % everyCycles == phase;
    }

    // 횡단보도 모델이 돈 주기 끝. 시간 로그를 남기고, bench_save_frames 스위치가 있으면 모델 입력 화면을 저장한다(A-21).
    // 저장 시간은 crosswalkEnd 뒤라 후처리 칸에 들어간다. 스위치가 있을 때만이라 평소 측정에는 영향이 없다.
    private void OnCrosswalkRan(in CycleInput cycle)
    {
        LogCrosswalkRun(customEnd, crosswalkEnd);
        ModelInputDump.OnCrosswalkRun(cycle.Input, ModelInputSize, lastCrosswalkBest);
    }

    // A-20: 횡단보도 모델이 돈 주기에 시간과 상자 수를 남긴다. 탐지 주기가 얼마나 늘었는지 폰에서 보려고 처음 몇 번과 가끔만 남긴다.
    private void LogCrosswalkRun(float startedAt, float endedAt)
    {
        crosswalkRuns++;
        if (crosswalkRuns > 5 && crosswalkRuns % 20 != 0) return;
        modelStatuses.TryGetValue(ModelKeys.Crosswalk, out ModelRunStatus status);
        int boxes = 0;
        foreach (DetectionResult r in results) if (r.ModelKey == ModelKeys.Crosswalk) boxes++;
        Debug.Log($"[A 횡단보도] {status} 추론 {(endedAt - startedAt) * 1000f:F0} ms, 상자 {boxes}개 ({crosswalkRuns}번째)");
    }

    private CycleInput BeginCycle()
    {
        cycleStart = Time.realtimeSinceStartup;
        ranModels = false;
        lastCrosswalkBest = 0f;
        results.Clear();
        modelStatuses.Clear();

        var cycle = new CycleInput { CapturedAt = Time.realtimeSinceStartupAsDouble, Scale = 1f };

        // 영상을 받기 바로 전의 카메라를 저장한다. 추론이 끝난 뒤 폰이 돌아가도 광선은 이 기준으로 쏜다.
        cycle.Projection = TryCaptureProjection();
        // 비동기면 결과가 늦게 오므로, 새 경로(A-8)를 안 쓸 때도 예전 경로를 캡처 시점 카메라로 고정한다.
        // 동기일 때는 OnFrame이 같은 프레임에 불려서 지금 카메라가 곧 캡처 시점 카메라다. 예전 동작을 바꾸지 않는다.
        if (!cycle.Projection.HasValue && asyncInference && Camera.main != null)
            cycle.Projection = CameraProjection.CaptureLegacy(Camera.main);

        try
        {
            if (TryCapture())
                cycle.Input = LetterboxUtil.ToLetterboxedBytes(rotatedTex, ModelInputSize, out cycle.Scale, out cycle.PadX, out cycle.PadY);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[CameraObjectDetector] 캡처 실패: {e.Message}");
        }

        cycle.ImageSize = rotatedTex != null ? new Vector2Int(rotatedTex.width, rotatedTex.height) : Vector2Int.zero;
        return cycle;
    }

    // 계약상 ModelStatuses에는 모델별 결과가 항상 있어야 한다. 받는 쪽이 키를 바로 읽어도 되게 채운다.
    private void MarkAllModelsFailed()
    {
        modelStatuses[ModelKeys.Stock] = ModelRunStatus.Failed;
        modelStatuses[ModelKeys.Custom] = ModelRunStatus.Failed;
        modelStatuses[ModelKeys.Crosswalk] = ModelRunStatus.Failed;
    }

    private DetectionFrame EndCycle(long frameId, in CycleInput cycle)
    {
        DetectionStatus status = DetectionMapping.DecideStatus(modelStatuses.Values);
        return new DetectionFrame(frameId, cycle.CapturedAt, Time.realtimeSinceStartupAsDouble, cycle.ImageSize, status, results, modelStatuses, cycle.Projection);
    }

    private void RunModel(in CycleInput cycle, string modelKey, string[] labels, float threshold, ModelSlot slot)
    {
        ModelRunStatus status;
        float[] output = null;
        try
        {
            status = CoreMLBridge.Run(cycle.Input, ModelInputSize, ModelInputSize, slot, out output);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[CameraObjectDetector] {modelKey} 추론 실패: {e.Message}");
            status = ModelRunStatus.Failed;
        }
        ApplyModelOutput(cycle, modelKey, labels, threshold, status, output);
    }

    // 추론 중 예외가 나도 이 모델만 Failed로 하고 주기는 끝까지 간다. yield는 try/catch 안에 둘 수 없어서 한 단계씩 직접 돌린다.
    private IEnumerator RunModelAsync(CycleInput cycle, string modelKey, string[] labels, float threshold, ModelSlot slot)
    {
        var run = new SentisDetector.AsyncResult();
        IEnumerator steps = null;
        try
        {
            steps = CoreMLBridge.RunAsync(cycle.Input, ModelInputSize, ModelInputSize, slot, run);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[CameraObjectDetector] {modelKey} 추론 실패: {e.Message}");
            run.Status = ModelRunStatus.Failed;
        }

        while (steps != null)
        {
            bool more;
            try
            {
                more = steps.MoveNext();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[CameraObjectDetector] {modelKey} 추론 실패: {e.Message}");
                run.Status = ModelRunStatus.Failed;
                run.Output = null;
                break;
            }
            if (!more) break;
            yield return null;
        }
        ApplyModelOutput(cycle, modelKey, labels, threshold, run.Status, run.Output);
    }

    private void ApplyModelOutput(in CycleInput cycle, string modelKey, string[] labels, float threshold, ModelRunStatus status, float[] output)
    {
        if (status == ModelRunStatus.Succeeded)
        {
            try
            {
                DetectionMapping.AppendResults(output, modelKey, labels, threshold, cycle.Scale, cycle.PadX, cycle.PadY, cycle.ImageSize.x, cycle.ImageSize.y, results,
                    out string bestLabel, out float bestConfidence, out Rect bestBounds);
                Debug.Log(DetectionMapping.FormatBestLog(modelKey, bestLabel, bestConfidence, bestBounds, threshold));
                if (modelKey == ModelKeys.Crosswalk) lastCrosswalkBest = bestConfidence;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[CameraObjectDetector] {modelKey} 결과 변환 실패: {e.Message}");
                status = ModelRunStatus.Failed;
            }
        }
        modelStatuses[modelKey] = status;
    }

    private CameraProjection? TryCaptureProjection()
    {
        if (!useCapturedProjection) return null;
        if (projectionTracker != null && projectionTracker.TryCapture(out CameraProjection projection)) return projection;

        if (!warnedProjectionFallback)
        {
            warnedProjectionFallback = true;
            Debug.LogWarning("[CameraObjectDetector] A-8 새 경로를 못 써서(tracker·카메라·행렬 없음 또는 iOS) 예전 방식으로 계산한다.");
        }
        return null;
    }

    // 카메라 영상을 rotatedTex까지 만든다. 영상이 아직 없으면 false.
    private bool TryCapture()
    {
        if (cameraManager == null || !cameraManager.TryAcquireLatestCpuImage(out XRCpuImage image)) return false;

        int width, height;
        using (image)
        {
            // 모델 입력(640)보다 훨씬 큰 영상(아이폰 1920x1440)은 변환할 때 정수배로 줄인다. 아래 설명은 CaptureSize.
            Vector2Int output = CaptureSize(image.width, image.height, ModelInputSize);
            width = output.x;
            height = output.y;
            if (!loggedCpuImageSize)
            {
                loggedCpuImageSize = true; // 폰 확인용: GPU 텍스처 크기(CameraProjectionTracker 로그)와 비율 비교
                Debug.Log($"[CameraObjectDetector] CPU 이미지 {image.width}x{image.height} → 변환 {width}x{height}");
            }

            var conversionParams = new XRCpuImage.ConversionParams
            {
                inputRect = new RectInt(0, 0, image.width, image.height),
                outputDimensions = new Vector2Int(width, height),
                outputFormat = TextureFormat.RGBA32,
                transformation = XRCpuImage.Transformation.MirrorY
            };

            int requiredSize = image.GetConvertedDataSize(conversionParams);
            if (!convertBuffer.IsCreated || convertBuffer.Length != requiredSize)
            {
                if (convertBuffer.IsCreated) convertBuffer.Dispose();
                convertBuffer = new NativeArray<byte>(requiredSize, Allocator.Persistent);
            }
            image.Convert(conversionParams, convertBuffer);
        }

        if (captureTex == null) captureTex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        else if (captureTex.width != width || captureTex.height != height) captureTex.Reinitialize(width, height);
        captureTex.LoadRawTextureData(convertBuffer);
        captureTex.Apply();

        if (rotatedTex == null) rotatedTex = new Texture2D(height, width, TextureFormat.RGBA32, false);
        else if (rotatedTex.width != height || rotatedTex.height != width) rotatedTex.Reinitialize(height, width);
        RotateInto(captureTex, rotatedTex);
        return true;
    }

    /// <summary>
    /// CPU 영상을 변환할 크기. 긴 변이 모델 입력의 2배 이상이면 정수배로 줄이되, 긴 변이 모델 입력보다 작아지지는 않게 한다.
    /// 아이폰(ARKit)은 CPU 영상이 1920x1440이라 예전에는 원래 크기로 변환하고, 90도 돌리고(C# 반복 276만 픽셀),
    /// 레터박스에서 다시 3배 최근접으로 줄였다(#163 리뷰). AR Foundation도 변환할 때 최근접으로 줄이므로
    /// 3배를 변환에서 줄이면 모델이 받는 픽셀은 같고, 변환·회전은 1/9로 준다. 안드로이드(640x480)는 그대로다.
    /// 상자는 화면 비율이라 영향이 없고, B의 픽셀 기준(최소 상자 크기 등)은 아이폰도 안드로이드와 같은 크기로 보게 된다.
    /// </summary>
    public static Vector2Int CaptureSize(int width, int height, int modelInputSize)
    {
        if (width <= 0 || height <= 0 || modelInputSize <= 0) return new Vector2Int(Mathf.Max(width, 0), Mathf.Max(height, 0));
        int factor = Mathf.Max(1, Mathf.Max(width, height) / modelInputSize);
        return new Vector2Int(width / factor, height / factor);
    }

    // 카메라 센서는 가로라서 세로 화면에 맞게 90도 돌린다. 픽셀이 아래 줄부터 저장되는 특성 때문에 직접 옮긴다.
    private void RotateInto(Texture2D source, Texture2D destination)
    {
        int w = source.width;
        int h = source.height;
        NativeArray<Color32> src = source.GetRawTextureData<Color32>();

        if (!rotateDstBuffer.IsCreated || rotateDstBuffer.Length != w * h)
        {
            if (rotateDstBuffer.IsCreated) rotateDstBuffer.Dispose();
            rotateDstBuffer = new NativeArray<Color32>(w * h, Allocator.Persistent);
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int dstX = y;
                int dstY = w - 1 - x;
                rotateDstBuffer[dstY * h + dstX] = src[y * w + x];
            }
        }

        destination.SetPixelData(rotateDstBuffer, 0);
        destination.Apply();
    }

    void OnDestroy()
    {
        if (convertBuffer.IsCreated) convertBuffer.Dispose();
        if (rotateDstBuffer.IsCreated) rotateDstBuffer.Dispose();
        if (captureTex != null) Destroy(captureTex);
        if (rotatedTex != null) Destroy(rotatedTex);
    }
}
