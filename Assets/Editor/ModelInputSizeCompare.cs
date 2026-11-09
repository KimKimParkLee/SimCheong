using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// B-11: 모델 입력 크기(640 / 416 / 320)에 따라 정확도와 추론 시간이 어떻게 바뀌는지 비교하는 메뉴.
///
/// coco128(COCO 사진 128장 + 정답)을 앱과 같은 전처리(LetterboxUtil)로 넣고, 씬과 같은 기준(stock 0.5, custom 0.7)으로
/// 맞힌 것·잘못 잡은 것·놓친 것을 센다. 정답 상자와 IoU 0.5 이상 겹치면 맞힌 것이다(A-10 비교와 같은 방식).
///   - stock: 보행 관련 COCO 클래스(person, bicycle, car, motorcycle, bus, truck)
///   - custom: 정답이 있는 사람·자전거·자동차만 잰다. 앱은 이 셋을 stock 결과로 쓰므로(DetectionMapping.IsCoveredByStock)
///     custom 점수는 "크기를 줄이면 custom이 얼마나 나빠지나"를 보는 대신 값이다. 볼라드·계단은 정답이 없어 못 잰다.
/// 추론 시간은 에디터 GPU 기준이라 참고만 한다. 폰 시간은 따로 잰다.
///
/// 후보 모델: Assets/Editor/ModelCandidates/yolo26n[_custom]_{640,416,320}.onnx (tools/ml/export_onnx.py로 만든다).
/// Editor 폴더라 빌드에 들어가지 않는다.
/// </summary>
public static class ModelInputSizeCompare
{
    const string CandidateDir = "Assets/Editor/ModelCandidates";
    const float StockConf = 0.5f;  // A-12 전 씬 값. 지금 씬은 0.35(#130)라 아래 목록에 같이 잰다
    const float CustomConf = 0.7f; // 씬의 CameraObjectDetector.customConfThreshold
    static readonly float[] StockThresholds = { StockConf, 0.4f, 0.35f, 0.3f };
    // custom 하나만 쓸 때(stock 빼기) 사람·차·자전거를 얼마나 잡는지 보려고 custom도 기준을 낮춰 가며 잰다.
    static readonly float[] CustomThresholds = { CustomConf, 0.5f, 0.35f };

    static readonly Dictionary<int, string> StockClasses = new Dictionary<int, string>
    {
        { 0, "person" }, { 1, "bicycle" }, { 2, "car" }, { 3, "motorcycle" }, { 5, "bus" }, { 7, "truck" },
    };

    // custom classId → COCO classId (정답이 있는 것만): 0 Bike → bicycle, 2 Car → car, 6 Person → person
    static readonly Dictionary<int, int> CustomToCoco = new Dictionary<int, int> { { 0, 1 }, { 2, 2 }, { 6, 0 } };

    class Variant
    {
        public string name;
        public int size;
        public bool isCustom;
        public float threshold;
        public Worker worker;
        public readonly List<double> ms = new List<double>();
        public readonly Dictionary<int, int[]> stats = new Dictionary<int, int[]>(); // COCO classId -> [TP, FP, FN]
        public readonly int[] nearPerson = new int[2]; // 15m 안 크기의 사람 정답 -> [맞힘, 놓침]
    }

    // 앱은 사람을 15m 안에서만 쓴다(ObstaclePlacer.GetMaxDistanceForLabel). 세로 화각 약 65°인 폰 카메라에서
    // 키 1.7m인 사람은 15m에서 640 영상 기준 약 57px이다. 이보다 조금 작은 50px 이상을 "앱이 쓰는 사람"으로 따로 센다.
    const float NearPersonMinHeight640 = 50f;

    [MenuItem("Tools/SimCheong/Compare Model Input Size (640 vs 416 vs 320)")]
    public static void Run()
    {
        string root = ModelQuantizationCompare.FindDatasetRoot();
        if (root == null) return;
        string[] images = Directory.GetFiles(Path.Combine(root, "images", "train2017"), "*.jpg").OrderBy(p => p).ToArray();
        string labelDir = Path.Combine(root, "labels", "train2017");

        var variants = new List<Variant>();
        foreach (int size in new[] { 640, 416, 320 })
        {
            // 입력이 작아지면 같은 물체의 conf가 낮아질 수 있어서, stock은 기준을 낮춰 가며 같이 잰다.
            AddVariant(variants, "stock", $"{CandidateDir}/yolo26n_{size}.onnx", size, false, StockThresholds);
            AddVariant(variants, "custom", $"{CandidateDir}/yolo26n_custom_{size}.onnx", size, true, CustomThresholds);
        }
        if (variants.Count == 0) return;

        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            for (int n = 0; n < images.Length; n++)
            {
                if (EditorUtility.DisplayCancelableProgressBar("Running input size compare", $"{n + 1}/{images.Length}", (float)n / images.Length))
                    break;

                tex.LoadImage(File.ReadAllBytes(images[n]));
                var gts = ModelQuantizationCompare.ReadLabels(Path.Combine(labelDir, Path.GetFileNameWithoutExtension(images[n]) + ".txt"), tex.width, tex.height);

                foreach (var group in variants.GroupBy(v => v.size))
                {
                    int size = group.Key;
                    byte[] input = LetterboxUtil.ToLetterboxedBytes(tex, size, out float scale, out int padX, out int padY);
                    ModelQuantizationCompare.FlipRows(input, size);
                    // 뒤집은 뒤에는 위쪽 여백이 (전체 - 아래 여백 - 그림 높이)가 된다 (홀수일 때 1픽셀 차이)
                    int padTop = size - padY - Mathf.RoundToInt(tex.height * scale);

                    // 같은 모델은 한 번만 추론하고, 기준만 바꿔 채점한다.
                    var outputs = new Dictionary<Worker, (float[] output, double ms)>();
                    foreach (var v in group)
                    {
                        if (!outputs.TryGetValue(v.worker, out var run))
                        {
                            var sw = Stopwatch.StartNew();
                            float[] output = SentisDetector.Run(v.worker, input, size);
                            sw.Stop();
                            outputs[v.worker] = run = (output, sw.Elapsed.TotalMilliseconds);
                        }
                        if (n > 0) v.ms.Add(run.ms); // 첫 장은 셰이더 준비 시간이 섞여서 뺀다
                        Score(v, run.output, gts, scale, padX, padTop, 640f / Mathf.Max(tex.width, tex.height));
                    }
                }
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            Object.DestroyImmediate(tex);
            foreach (var worker in variants.Select(v => v.worker).Distinct()) worker.Dispose();
        }

        Debug.Log(BuildReport(variants, images.Length));
    }

    static void AddVariant(List<Variant> variants, string name, string assetPath, int size, bool isCustom, float[] thresholds)
    {
        var asset = AssetDatabase.LoadAssetAtPath<ModelAsset>(assetPath);
        if (asset == null)
        {
            Debug.LogWarning($"[ModelInputSizeCompare] {assetPath} 없음 - {name} 건너뜀");
            return;
        }
        Model model = ModelLoader.Load(asset);
        int modelSize = SentisDetector.ReadInputSize(model);
        if (modelSize != size)
        {
            Debug.LogError($"[ModelInputSizeCompare] {assetPath} 입력이 {modelSize}라 {size}와 다름 - 건너뜀");
            return;
        }
        var backend = SystemInfo.supportsComputeShaders ? BackendType.GPUCompute : BackendType.CPU;
        var worker = new Worker(model, backend);
        foreach (float threshold in thresholds)
            variants.Add(new Variant { name = $"{name} {size} @{threshold:0.##}", size = size, isCustom = isCustom, threshold = threshold, worker = worker });
    }

    static void Score(Variant v, float[] output, List<(int cls, Rect box)> gts, float scale, int padX, int padTop, float to640)
    {
        float threshold = v.threshold;
        IEnumerable<int> scored = v.isCustom ? CustomToCoco.Values : StockClasses.Keys;
        var scoredSet = new HashSet<int>(scored);

        var used = new HashSet<int>();
        for (int i = 0; i + 5 < output.Length; i += 6)
        {
            if (output[i + 4] < threshold) continue;
            int cls = Mathf.RoundToInt(output[i + 5]);
            if (v.isCustom)
            {
                if (!CustomToCoco.TryGetValue(cls, out cls)) continue;
            }
            else if (!StockClasses.ContainsKey(cls)) continue;

            // 입력 크기 레터박스 좌표 → 원본 사진 좌표
            var box = Rect.MinMaxRect(
                (output[i] - padX) / scale, (output[i + 1] - padTop) / scale,
                (output[i + 2] - padX) / scale, (output[i + 3] - padTop) / scale);

            float best = 0f;
            int bestIdx = -1;
            for (int g = 0; g < gts.Count; g++)
            {
                if (used.Contains(g) || gts[g].cls != cls) continue;
                float iou = ModelQuantizationCompare.IoU(box, gts[g].box);
                if (iou > best) { best = iou; bestIdx = g; }
            }
            if (best >= 0.5f) { Stat(v, cls)[0]++; used.Add(bestIdx); }
            else Stat(v, cls)[1]++;
        }
        for (int g = 0; g < gts.Count; g++)
        {
            if (scoredSet.Contains(gts[g].cls) && !used.Contains(g)) Stat(v, gts[g].cls)[2]++;
            if (gts[g].cls == 0 && gts[g].box.height * to640 >= NearPersonMinHeight640)
                v.nearPerson[used.Contains(g) ? 0 : 1]++;
        }
    }

    static int[] Stat(Variant v, int cls)
    {
        if (!v.stats.TryGetValue(cls, out var s)) v.stats[cls] = s = new int[3];
        return s;
    }

    static string BuildReport(List<Variant> variants, int imageCount)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[ModelInputSizeCompare] coco128 {imageCount}장, conf 기준은 이름의 @값(씬: stock {StockConf}, custom {CustomConf}), backend {(SystemInfo.supportsComputeShaders ? "GPUCompute" : "CPU")}");
        sb.AppendLine("| 모델 | 평균 추론(에디터) | 15m 안 사람 맞힘/놓침 | " + string.Join(" | ", StockClasses.Values) + " |");
        foreach (var v in variants)
        {
            var cells = StockClasses.Keys.Select(c =>
            {
                if (v.isCustom && !CustomToCoco.ContainsValue(c)) return "-";
                var s = v.stats.TryGetValue(c, out var x) ? x : new int[3];
                return $"{s[0]}/{s[1]}/{s[2]}";
            });
            sb.AppendLine($"| {v.name} | {(v.ms.Count > 0 ? v.ms.Average() : 0):F0}ms | {v.nearPerson[0]}/{v.nearPerson[1]} | " + string.Join(" | ", cells) + " |");
        }
        sb.AppendLine("(클래스 칸은 맞힘/잘못 잡음/놓침, '-'는 그 모델에 없는 클래스)");
        return sb.ToString();
    }
}
