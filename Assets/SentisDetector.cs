using System.Collections;
using Unity.InferenceEngine;
using UnityEngine;

/// <summary>
/// Unity Inference Engine(구 Sentis)으로 YOLO26n ONNX 모델을 돌리는 추론기.
/// iOS가 아닌 플랫폼(안드로이드, 에디터)에서 CoreMLBridge가 이쪽으로 넘겨준다.
///
/// 입출력은 CoreML 경로와 똑같이 맞췄다:
///   - 입력: LetterboxUtil이 만든 InputSize x InputSize RGBA 바이트 (첫 줄 = 이미지 맨 윗줄로 해석)
///   - 출력: (N, 6) 행렬을 1차원으로 펼친 배열, 각 행은 x1,y1,x2,y2,conf,classId (입력 크기 좌표계)
/// 모델은 nms=False로 내보낸 end2end 버전이라 출력이 이미 300개 후보로 정리되어 있다.
/// 입력 크기는 기본 모델의 입력 shape에서 읽는다(B-11). 모델 파일만 바꾸면 640/416/320 등으로 바뀐다.
///
/// 모델 파일은 Assets/Resources/Models/에 둔다. StreamingAssets는 안드로이드에서 APK 안에
/// 압축되어 있어 바로 읽을 수 없어서, Resources로 ModelAsset을 불러온다.
/// </summary>
/// <summary>어느 모델로 추론할지. Stock(COCO)만 꼭 있어야 하고, 나머지는 파일이 없으면 NotConfigured다.</summary>
public enum ModelSlot
{
    Stock,
    Custom,
    Crosswalk // A-20: 횡단보도 한 종류
}

public static class SentisDetector
{
    const string StockModelPath = "Models/yolo26n";
    const string CustomModelPath = "Models/yolo26n_custom"; // 커스텀 모델은 아직 미확보 - 없으면 건너뜀
    const string CrosswalkModelPath = "Models/yolo26n_crosswalk"; // A-20: 없으면 건너뜀
    const int DefaultInputSize = 640; // 모델을 못 읽었을 때 쓰는 값. 처음 내보낸 모델의 크기다
    static int inputSize = DefaultInputSize;

    static Worker stockWorker;
    static Worker customWorker;
    static Worker crosswalkWorker;
    static bool loadAttempted;
    static float[] inputBuffer;

    // 워밍업과 비동기 추론이 한 프레임에 쓸 시간(초). 안내 음성과 AR이 끊기지 않게 짧게 나눈다.
    const float FrameBudgetSeconds = 0.02f;

    // 비동기 추론이 한 프레임에 GPU로 넘길 레이어 수. CPU 시간(FrameBudgetSeconds)으로만 나누면 넘기는 일은 금방 끝나서
    // 한 프레임에 거의 모든 레이어가 넘어가고, GPU가 추론하는 약 0.9초 동안 화면을 못 그렸다(Buddy3).
    // 직전 프레임이 TargetFrameSeconds보다 길면 반으로 줄이고, 여유가 있으면 조금씩(약 12%) 늘린다. 기기마다 알맞은 값을 스스로 찾는다.
    // 상한은 두지 않는다(모델 레이어 297개보다 크게). 64로 막았을 때 빠른 폰 3대(Flip5, S24+, S23 Ultra)가 모두 상한에 닿아,
    // 모델 하나를 4~6프레임에 나눠 기다리느라 탐지가 늦어졌다. 느린 폰(Buddy3)은 13~22개에 머물러 영향이 없다.
    const float TargetFrameSeconds = 1f / 15f;
    const int MinLayersPerFrame = 1;
    const int MaxLayersPerFrame = 1024;
    static int layersPerFrame = 8;
    static int asyncRuns;

    // #182: 프레임 시간만 보고 반으로 줄이면, 탐지와 상관없이 프레임이 느릴 때(화면 15fps 제한, 발열로 느려진 폰)
    // 프레임마다 반으로 줄어 1개까지 내려간다. 그러면 레이어 297개를 297프레임에 나눠, 15fps에서 탐지 한 번이 약 20초 걸렸다
    // (찬빈 11/17 bench_fps15). 그래서 탐지 한 번을 이 프레임 수 안에 끝낼 만큼은 늘 넘긴다. 297개면 프레임당 13개 이상이다.
    // Buddy3는 평소 프레임당 13~22개(약 14~23프레임)라 이 바닥에 거의 닿지 않는다. 대신 아주 느린 프레임에서는 화면이 조금 더 끊길 수 있다.
    public const int MaxFramesPerInference = 24;
    static int knownLayerCount; // 워밍업·직전 추론에서 센 모델 레이어 수. 세기 전에는 0이라 바닥이 1개다

    // 비동기 추론의 결과 읽기가 이 시간 안에 끝나지 않으면 막고 받는다.
    // 읽기가 실패하면 IsReadbackRequestDone이 계속 false라서, 무한히 기다리지 않게 한다.
    const float ReadbackTimeoutSeconds = 2f;
    const float WarmUpReadbackTimeoutSeconds = 30f; // 설치 직후 첫 워밍업은 셰이더 준비로 오래 걸린다(Flip5 약 25초)

    /// <summary>RunAsync의 결과. 코루틴은 값을 돌려줄 수 없어서 이 객체에 채운다.</summary>
    public class AsyncResult
    {
        public ModelRunStatus Status = ModelRunStatus.Failed;
        public float[] Output; // Succeeded일 때만 채운다. 형식은 RunInference와 같다
    }

    public static bool IsStockLoaded => stockWorker != null;
    public static bool IsCustomLoaded => customWorker != null;
    public static bool IsCrosswalkLoaded => crosswalkWorker != null;

    public static bool IsLoaded(ModelSlot slot) => WorkerFor(slot) != null;

    static Worker WorkerFor(ModelSlot slot)
    {
        switch (slot)
        {
            case ModelSlot.Custom: return customWorker;
            case ModelSlot.Crosswalk: return crosswalkWorker;
            default: return stockWorker;
        }
    }

    static string NameOf(ModelSlot slot) => slot == ModelSlot.Custom ? "custom" : slot == ModelSlot.Crosswalk ? "crosswalk" : "stock";

    /// <summary>모델 입력의 한 변(픽셀). 기본 모델에서 읽는다. 모든 모델은 같은 크기여야 한다(레터박스를 한 번만 한다).</summary>
    public static int InputSize
    {
        get
        {
            LoadModels();
            return inputSize;
        }
    }

    /// <summary>모델을 한 번만 불러온다. 기본(COCO) 모델이 있으면 true.</summary>
    public static bool LoadModels()
    {
        if (loadAttempted) return stockWorker != null;
        loadAttempted = true;

        Debug.Log($"[SentisDetector] 모델 불러오기 시작 (앱 시작 후 {Time.realtimeSinceStartup:F1}초)");
        stockWorker = CreateWorker(StockModelPath, out int stockSize);
        customWorker = CreateWorker(CustomModelPath, out int customSize);
        crosswalkWorker = CreateWorker(CrosswalkModelPath, out int crosswalkSize);
        if (stockWorker == null) Debug.LogError($"[SentisDetector] 기본 모델을 찾지 못함: Resources/{StockModelPath}");
        else inputSize = stockSize;

        if (customWorker == null) Debug.Log("[SentisDetector] 커스텀 모델 없음 - 기본 모델만 사용");
        else customWorker = KeepIfSameSize(customWorker, "커스텀", customSize, stockSize);
        if (crosswalkWorker == null) Debug.Log("[SentisDetector] 횡단보도 모델 없음 - 횡단보도는 찾지 않음");
        else crosswalkWorker = KeepIfSameSize(crosswalkWorker, "횡단보도", crosswalkSize, stockSize);
        Debug.Log($"[SentisDetector] 모델 입력 크기 {inputSize}x{inputSize}");
        return stockWorker != null;
    }

    // 크기가 다른 입력을 넣으면 결과가 틀린다. 레터박스를 한 번만 하려고 기본 모델과 같은 크기만 쓰고, 다르면 그 모델을 뺀다.
    static Worker KeepIfSameSize(Worker worker, string name, int size, int stockSize)
    {
        if (stockWorker == null || size == stockSize) return worker;
        Debug.LogError($"[SentisDetector] {name} 모델 입력({size})이 기본 모델({stockSize})과 달라서 {name} 모델을 쓰지 않음. 같은 크기로 내보내야 함");
        worker.Dispose();
        return null;
    }

    static Worker CreateWorker(string resourcePath, out int size)
    {
        size = DefaultInputSize;
        float t0 = Time.realtimeSinceStartup;
        var asset = Resources.Load<ModelAsset>(resourcePath);
        if (asset == null) return null;
        float t1 = Time.realtimeSinceStartup;
        Model model = ModelLoader.Load(asset);
        size = ReadInputSize(model);
        float t2 = Time.realtimeSinceStartup;
        var backend = ChooseBackend();
        var worker = new Worker(model, backend);
        float t3 = Time.realtimeSinceStartup;

        // 설치 직후 첫 실행에 앱 시작 직후 한 프레임이 8~9초 멈춘다(11/9 Buddy3, 워밍업 전). 어디서 드는지 폰에서 보려고 남긴다.
        Debug.Log($"[SentisDetector] {resourcePath} 불러오기({backend}): 파일 {t1 - t0:F2}초, 모델 읽기 {t2 - t1:F2}초, Worker 만들기 {t3 - t2:F2}초");
        return worker;
    }

    /// <summary>
    /// 안드로이드는 CPU로 돌린다(A-14). Buddy3와 Flip5 모두 CPU가 2배 넘게 빨랐고 FPS·끊김·워밍업도 좋아졌다.
    /// 안드로이드는 GPU를 화면 그리기·AR 카메라와 나눠 써서 GPU 추론이 오히려 느렸다.
    /// 에디터 등 다른 곳은 GPU 컴퓨트를 쓰고, 컴퓨트가 안 되는 기기는 CPU로 돌린다.
    /// 비교용: 앱 저장 폴더에 sentis_gpu 파일이 있으면 GPU로, sentis_cpu 파일이 있으면 CPU로 돌린다.
    /// adb로 파일을 만들거나 지워서 다시 빌드하지 않고 두 방식을 비교한다.
    /// </summary>
    static BackendType ChooseBackend()
    {
        bool forceGpu = false, forceCpu = false;
        try
        {
            forceGpu = System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, "sentis_gpu"));
            forceCpu = System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, "sentis_cpu"));
        }
        catch (System.Exception) { }
        bool isAndroid = Application.platform == RuntimePlatform.Android;
        return ChooseBackend(isAndroid, SystemInfo.supportsComputeShaders, forceGpu, forceCpu);
    }

    /// <summary>백엔드 고르는 규칙. 테스트하려고 기기 정보와 분리했다.</summary>
    public static BackendType ChooseBackend(bool isAndroid, bool supportsComputeShaders, bool forceGpu, bool forceCpu)
    {
        if (!supportsComputeShaders) return BackendType.CPU;
        if (forceGpu) return BackendType.GPUCompute;
        if (forceCpu) return BackendType.CPU;
        return isAndroid ? BackendType.CPU : BackendType.GPUCompute;
    }

    /// <summary>모델 입력 shape(1x3xNxN)에서 N을 읽는다. 크기가 정해져 있지 않으면 기본값 640.</summary>
    public static int ReadInputSize(Model model)
    {
        if (model.inputs.Count == 0) return DefaultInputSize;
        DynamicTensorShape shape = model.inputs[0].shape;
        if (!shape.IsStatic() || shape.rank != 4 || shape.Get(2) != shape.Get(3)) return DefaultInputSize;
        return shape.Get(2);
    }

    /// <summary>
    /// 빈 입력으로 모델을 한 번씩 돌린다. 폰에서 첫 추론은 약 11초 걸려서(A-5), 안내가 시작된 뒤에 멈추지 않게 로딩 중에 미리 돌린다.
    /// 레이어를 나눠 실행하고 프레임마다 돌려준다. 코루틴으로 돌려도 되고, 끝까지 MoveNext를 불러도 된다.
    /// </summary>
    public static IEnumerator WarmUp()
    {
        if (!LoadModels()) yield break;

        float startedAt = Time.realtimeSinceStartup;
        foreach (ModelSlot slot in new[] { ModelSlot.Stock, ModelSlot.Custom, ModelSlot.Crosswalk })
        {
            Worker worker = WorkerFor(slot);
            if (worker == null) continue;
            string name = NameOf(slot);

            using (var input = new Tensor<float>(new TensorShape(1, 3, inputSize, inputSize)))
            {
                float scheduleStart = Time.realtimeSinceStartup;
                float frameStart = scheduleStart;
                float longestLayer = 0f;
                int warmUpLayers = 0;
                IEnumerator layers = worker.ScheduleIterable(input);
                while (true)
                {
                    float layerStart = Time.realtimeSinceStartup;
                    bool more = layers.MoveNext();
                    longestLayer = Mathf.Max(longestLayer, Time.realtimeSinceStartup - layerStart);
                    if (!more) break;
                    warmUpLayers++;
                    knownLayerCount = Mathf.Max(knownLayerCount, warmUpLayers);
                    if (Time.realtimeSinceStartup - frameStart < FrameBudgetSeconds) continue;
                    yield return null;
                    frameStart = Time.realtimeSinceStartup;
                }
                float scheduled = Time.realtimeSinceStartup - scheduleStart;

                // GPU 작업이 끝날 때까지 기다린다. 예전에는 여기서 막고 기다려서, 설치 직후 첫 실행(셰이더 준비)에 화면이 오래 멈췄다
                // (11/9 Buddy3 한 프레임 8.9초, Flip5 약 25초). 앱에서는 결과를 비동기로 기다려 화면·소리가 멈추지 않게 한다.
                // 에디터 테스트처럼 프레임이 돌지 않을 때는 예전처럼 막고 받는다.
                float waitStart = Time.realtimeSinceStartup;
                var output = worker.PeekOutput() as Tensor<float>;
                if (output != null)
                {
                    if (Application.isPlaying)
                    {
                        output.ReadbackRequest();
                        while (!output.IsReadbackRequestDone() && Time.realtimeSinceStartup - waitStart < WarmUpReadbackTimeoutSeconds)
                            yield return null;
                    }
                    output.DownloadToArray();
                }
                float waited = Time.realtimeSinceStartup - waitStart;

                // 첫 실행 비용이 레이어를 넘길 때(CPU) 드는지, GPU 결과를 기다릴 때 드는지 폰에서 보려고 남긴다.
                Debug.Log($"[SentisDetector] 워밍업({name}): 레이어 넘기기 {scheduled:F1}초(가장 긴 레이어 {longestLayer:F2}초), 결과 기다림 {waited:F1}초");
            }
            yield return null;
        }
        Debug.Log($"[SentisDetector] 워밍업 완료: {Time.realtimeSinceStartup - startedAt:F1}초");
    }

    /// <summary>
    /// rgba: InputSize*InputSize*4 바이트. 반환값: 6개씩 묶인 탐지 결과(최대 300개), 모델이 없으면 null.
    /// </summary>
    public static float[] RunInference(byte[] rgba, bool isCustom) => RunInference(rgba, isCustom ? ModelSlot.Custom : ModelSlot.Stock);

    public static float[] RunInference(byte[] rgba, ModelSlot slot)
    {
        if (!LoadModels()) return null;
        Worker worker = WorkerFor(slot);
        if (worker == null) return null;
        return Run(worker, rgba, inputSize);
    }

    /// <summary>
    /// RunInference와 같은 추론을 메인 스레드를 막지 않고 한다(B-11). 코루틴으로 돌리고, 끝나면 result에 결과가 있다.
    /// 레이어를 프레임마다 조금씩 실행하고, GPU 결과는 비동기로 읽는다. 동기 RunInference는 폰에서 탐지마다 1초 넘게 앱을 멈췄다(A-5).
    /// 끝까지 MoveNext를 불러도 된다(테스트). 그때는 결과 읽기를 ReadbackTimeoutSeconds만큼 기다린 뒤 막고 받는다.
    /// </summary>
    public static IEnumerator RunAsync(byte[] rgba, bool isCustom, AsyncResult result) =>
        RunAsync(rgba, isCustom ? ModelSlot.Custom : ModelSlot.Stock, result);

    public static IEnumerator RunAsync(byte[] rgba, ModelSlot slot, AsyncResult result)
    {
        result.Status = ModelRunStatus.Failed;
        result.Output = null;
        if (!LoadModels()) yield break;

        Worker worker = WorkerFor(slot);
        if (worker == null)
        {
            // 커스텀·횡단보도 모델은 없어도 된다(CoreMLBridge.Run과 같은 규칙). 기본 모델이 없으면 실패다.
            if (slot != ModelSlot.Stock) result.Status = ModelRunStatus.NotConfigured;
            yield break;
        }

        FillInput(rgba, inputSize);
        // 입력은 GPU 작업이 끝날 때까지 살려 둔다.
        using (var input = new Tensor<float>(new TensorShape(1, 3, inputSize, inputSize), inputBuffer))
        {
            float frameStart = Time.realtimeSinceStartup;
            int layerCount = 0, frames = 0, inFrame = 0;
            int floor = MinLayersFor(knownLayerCount);
            layersPerFrame = Mathf.Max(layersPerFrame, floor);
            IEnumerator layers = worker.ScheduleIterable(input);
            while (layers.MoveNext())
            {
                layerCount++;
                inFrame++;
                // 바닥(floor)까지는 CPU 시간 예산과 상관없이 넘긴다. 레이어 하나 넘기는 데는 CPU가 거의 안 든다.
                if (inFrame < layersPerFrame && (inFrame < floor || Time.realtimeSinceStartup - frameStart < FrameBudgetSeconds)) continue;
                yield return null;
                frames++;
                AdaptLayersPerFrame(Time.unscaledDeltaTime, floor);
                inFrame = 0;
                frameStart = Time.realtimeSinceStartup;
            }
            knownLayerCount = Mathf.Max(knownLayerCount, layerCount);

            // 폰에서 프레임당 레이어 수가 어디로 가는지 보려고 처음 몇 번과 그 뒤 가끔 남긴다.
            if (asyncRuns++ < 6 || asyncRuns % 30 == 0)
                Debug.Log($"[SentisDetector] 비동기 추론({NameOf(slot)}): 레이어 {layerCount}개를 {frames}프레임에 나눔, 지금 프레임당 {layersPerFrame}개(바닥 {floor}개)");

            var output = worker.PeekOutput() as Tensor<float>;
            if (output == null) yield break;

            output.ReadbackRequest();
            float requestedAt = Time.realtimeSinceStartup;
            while (!output.IsReadbackRequestDone() && Time.realtimeSinceStartup - requestedAt < ReadbackTimeoutSeconds)
                yield return null;

            // 읽기가 끝났으면 바로 돌아오고, 시간을 넘겼으면 여기서 기다린다.
            // 비동기로 읽은 뒤에는 GPU 버퍼 전체(1x300x6보다 큼)가 돌아와서 텐서 크기만큼 자른다. 앞부분은 동기 결과와 같다.
            float[] data = output.DownloadToArray();
            int length = output.shape.length;
            if (data.Length > length) System.Array.Resize(ref data, length);
            result.Output = data;
            result.Status = ModelRunStatus.Succeeded;
        }
    }

    static void AdaptLayersPerFrame(float lastFrameSeconds, int floor) => layersPerFrame = NextLayersPerFrame(layersPerFrame, lastFrameSeconds, floor);

    /// <summary>탐지 한 번을 MaxFramesPerInference 프레임 안에 끝내려면 프레임마다 넘겨야 하는 레이어 수(#182). 레이어 수를 모르면 1이다.</summary>
    public static int MinLayersFor(int layerCount) =>
        layerCount > 0 ? Mathf.Max(MinLayersPerFrame, Mathf.CeilToInt(layerCount / (float)MaxFramesPerInference)) : MinLayersPerFrame;

    /// <summary>
    /// 직전 프레임 시간으로 다음 프레임에 넘길 레이어 수를 정한다. 길면 반으로, 여유 있으면 약 12% 늘린다.
    /// floor 아래로는 줄이지 않는다(#182). 프레임이 다른 이유로 느려도 탐지가 멈추지 않게 한다.
    /// </summary>
    public static int NextLayersPerFrame(int current, float lastFrameSeconds, int floor = MinLayersPerFrame)
    {
        floor = Mathf.Clamp(floor, MinLayersPerFrame, MaxLayersPerFrame);
        int next = current;
        if (lastFrameSeconds > TargetFrameSeconds) next = current / 2;
        else if (lastFrameSeconds < TargetFrameSeconds * 0.75f) next = current + Mathf.Max(1, current / 8);
        return Mathf.Clamp(next, floor, MaxLayersPerFrame);
    }

    /// <summary>
    /// 주어진 Worker로 같은 전처리를 거쳐 추론한다. 양자화 비교(A-10)나 입력 크기 비교(B-11)처럼 모델을 바꿔 끼워 볼 때 쓴다.
    /// size는 그 모델의 입력 한 변이고, rgba는 size*size*4 바이트다.
    /// </summary>
    public static float[] Run(Worker worker, byte[] rgba, int size)
    {
        FillInput(rgba, size);
        using (var input = new Tensor<float>(new TensorShape(1, 3, size, size), inputBuffer))
        {
            worker.Schedule(input);
            // 결과를 CPU로 가져온다 (동기). 앱은 RunAsync를 쓴다.
            var output = worker.PeekOutput() as Tensor<float>;
            return output.DownloadToArray();
        }
    }

    // RGBA 바이트(HWC, 0~255) → 모델 입력(CHW, 0~1). 채널 순서는 R, G, B.
    static void FillInput(byte[] rgba, int size)
    {
        int plane = size * size;
        if (inputBuffer == null || inputBuffer.Length != 3 * plane) inputBuffer = new float[3 * plane];

        const float inv255 = 1f / 255f;
        for (int i = 0; i < plane; i++)
        {
            int p = i * 4;
            inputBuffer[i] = rgba[p] * inv255;
            inputBuffer[plane + i] = rgba[p + 1] * inv255;
            inputBuffer[2 * plane + i] = rgba[p + 2] * inv255;
        }
    }

    public static void Dispose()
    {
        stockWorker?.Dispose();
        customWorker?.Dispose();
        crosswalkWorker?.Dispose();
        stockWorker = customWorker = crosswalkWorker = null;
        loadAttempted = false;
    }
}
