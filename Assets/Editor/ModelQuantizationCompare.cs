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
/// A-10: 같은 yolo26n을 FP32 / FP16 / Uint8로 양자화해서 크기·속도·정확도를 비교하는 메뉴.
///
/// 정확도는 Ultralytics coco128(COCO 사진 128장 + 정답 라벨)로 잰다. 보행 관련 클래스만,
/// 앱과 같은 기준(conf 0.7, LetterboxUtil 전처리)으로 맞힌 것·잘못 잡은 것·놓친 것을 센다.
/// 정답 상자와 IoU 0.5 이상 겹치면 맞힌 것 (tools/ml/eval_filter.py와 같은 방식).
///
/// coco128 받기: Python에서 tools/ml/eval_filter.py를 한 번 돌리면 datasets/coco128에 받아진다.
/// 처음 실행할 때 폴더를 물어보고 기억해둔다.
/// </summary>
public static class ModelQuantizationCompare
{
    const string ModelPath = "Assets/Resources/Models/yolo26n.onnx";
    const string DatasetPrefKey = "SimCheong.Coco128Dir";
    const float ConfThreshold = 0.7f; // OnDeviceDetector.stockConfThreshold와 같게
    const int InputSize = 640;

    static readonly Dictionary<int, string> Classes = new Dictionary<int, string>
    {
        { 0, "person" }, { 1, "bicycle" }, { 2, "car" }, { 3, "motorcycle" }, { 5, "bus" }, { 7, "truck" },
    };

    class Variant
    {
        public string name;
        public Worker worker;
        public long fileBytes;
        public readonly List<double> ms = new List<double>();
        public readonly Dictionary<int, int[]> stats = new Dictionary<int, int[]>(); // classId -> [TP, FP, FN]
    }

    [MenuItem("Tools/SimCheong/Compare Model Quantization (FP32 vs FP16 vs Uint8)")]
    public static void Run()
    {
        string root = FindDatasetRoot();
        if (root == null) return;
        string[] images = Directory.GetFiles(Path.Combine(root, "images", "train2017"), "*.jpg").OrderBy(p => p).ToArray();
        string labelDir = Path.Combine(root, "labels", "train2017");

        var asset = AssetDatabase.LoadAssetAtPath<ModelAsset>(ModelPath);
        var variants = new List<Variant>
        {
            CreateVariant("FP32", asset, null),
            CreateVariant("FP16", asset, QuantizationType.Float16),
            CreateVariant("Uint8", asset, QuantizationType.Uint8),
        };

        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            for (int n = 0; n < images.Length; n++)
            {
                if (EditorUtility.DisplayCancelableProgressBar("Running quantization compare", $"{n + 1}/{images.Length}", (float)n / images.Length))
                    break;

                tex.LoadImage(File.ReadAllBytes(images[n]));
                byte[] input = LetterboxUtil.ToLetterboxedBytes(tex, InputSize, out float scale, out int padX, out int padY);
                FlipRows(input, InputSize);
                // 뒤집은 뒤에는 위쪽 여백이 (전체 - 아래 여백 - 그림 높이)가 된다 (홀수일 때 1픽셀 차이)
                int padTop = InputSize - padY - Mathf.RoundToInt(tex.height * scale);
                var gts = ReadLabels(Path.Combine(labelDir, Path.GetFileNameWithoutExtension(images[n]) + ".txt"), tex.width, tex.height);

                foreach (var v in variants)
                {
                    var sw = Stopwatch.StartNew();
                    float[] output = SentisDetector.Run(v.worker, input, InputSize);
                    sw.Stop();
                    if (n > 0) v.ms.Add(sw.Elapsed.TotalMilliseconds); // 첫 장은 셰이더 준비 시간이 섞여서 뺀다
                    Score(v, output, gts, scale, padX, padTop);
                }
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            Object.DestroyImmediate(tex);
            foreach (var v in variants) v.worker.Dispose();
        }

        Debug.Log(BuildReport(variants, images.Length));
    }

    static Variant CreateVariant(string name, ModelAsset asset, QuantizationType? type)
    {
        Model model = ModelLoader.Load(asset);
        if (type.HasValue) ModelQuantizer.QuantizeWeights(type.Value, ref model);

        // .sentis로 저장했다가 다시 불러서 쓴다 (Temp라서 커밋되지 않음).
        // 앱에 실제로 넣는 형태와 같고, 양자화한 모델을 메모리에서 바로 돌리면 가중치를 못 찾는 문제도 피한다.
        string path = Path.Combine("Temp", $"yolo26n_{name}.sentis");
        ModelWriter.Save(path, model);
        model = ModelLoader.Load(path);

        var backend = SystemInfo.supportsComputeShaders ? BackendType.GPUCompute : BackendType.CPU;
        return new Variant { name = name, worker = new Worker(model, backend), fileBytes = new FileInfo(path).Length };
    }

    static void Score(Variant v, float[] output, List<(int cls, Rect box)> gts, float scale, int padX, int padTop)
    {
        var used = new HashSet<int>();
        for (int i = 0; i + 5 < output.Length; i += 6)
        {
            if (output[i + 4] < ConfThreshold) continue;
            int cls = Mathf.RoundToInt(output[i + 5]);
            if (!Classes.ContainsKey(cls)) continue;

            // 640 레터박스 좌표 → 원본 사진 좌표
            var box = Rect.MinMaxRect(
                (output[i] - padX) / scale, (output[i + 1] - padTop) / scale,
                (output[i + 2] - padX) / scale, (output[i + 3] - padTop) / scale);

            float best = 0f;
            int bestIdx = -1;
            for (int g = 0; g < gts.Count; g++)
            {
                if (used.Contains(g) || gts[g].cls != cls) continue;
                float iou = IoU(box, gts[g].box);
                if (iou > best) { best = iou; bestIdx = g; }
            }
            if (best >= 0.5f) { Stat(v, cls)[0]++; used.Add(bestIdx); }
            else Stat(v, cls)[1]++;
        }
        for (int g = 0; g < gts.Count; g++)
            if (Classes.ContainsKey(gts[g].cls) && !used.Contains(g)) Stat(v, gts[g].cls)[2]++;
    }

    static int[] Stat(Variant v, int cls)
    {
        if (!v.stats.TryGetValue(cls, out var s)) v.stats[cls] = s = new int[3];
        return s;
    }

    static string BuildReport(List<Variant> variants, int imageCount)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[ModelQuantizationCompare] coco128 {imageCount}장, conf ≥ {ConfThreshold}, backend {(SystemInfo.supportsComputeShaders ? "GPUCompute" : "CPU")}");
        sb.AppendLine("| 모델 | 파일 크기 | 평균 추론 | " + string.Join(" | ", Classes.Values) + " |");
        foreach (var v in variants)
        {
            var cells = Classes.Keys.Select(c =>
            {
                var s = v.stats.TryGetValue(c, out var x) ? x : new int[3];
                return $"{s[0]}/{s[1]}/{s[2]}";
            });
            sb.AppendLine($"| {v.name} | {v.fileBytes / 1024f / 1024f:F1}MB | {v.ms.Average():F0}ms | " + string.Join(" | ", cells) + " |");
        }
        sb.AppendLine("(클래스 칸은 맞힘/잘못 잡음/놓침)");
        return sb.ToString();
    }

    internal static List<(int cls, Rect box)> ReadLabels(string path, int w, int h)
    {
        var list = new List<(int, Rect)>();
        if (!File.Exists(path)) return list;
        foreach (string line in File.ReadAllLines(path))
        {
            var p = line.Split(' ');
            if (p.Length < 5) continue;
            float cx = Num(p[1]) * w, cy = Num(p[2]) * h;
            float bw = Num(p[3]) * w, bh = Num(p[4]) * h;
            list.Add((int.Parse(p[0]), new Rect(cx - bw / 2, cy - bh / 2, bw, bh)));
        }
        return list;
    }

    static float Num(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    internal static float IoU(Rect a, Rect b)
    {
        float iw = Mathf.Max(0, Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin));
        float ih = Mathf.Max(0, Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin));
        float inter = iw * ih;
        float union = a.width * a.height + b.width * b.height - inter;
        return union > 0 ? inter / union : 0;
    }

    internal static string FindDatasetRoot()
    {
        // Ultralytics는 작업 폴더 근처의 datasets/ 아래에 받는다. 흔한 위치를 먼저 찾아보고, 없으면 물어본다
        string[] candidates =
        {
            EditorPrefs.GetString(DatasetPrefKey, ""),
            Path.GetFullPath("../datasets/coco128"),
            Path.GetFullPath("../../datasets/coco128"),
        };
        string root = candidates.FirstOrDefault(c => c != "" && Directory.Exists(Path.Combine(c, "images", "train2017")));
        if (root == null)
        {
            root = EditorUtility.OpenFolderPanel("coco128 폴더 선택 (images, labels가 들어 있는 폴더)", "", "coco128");
            if (string.IsNullOrEmpty(root) || !Directory.Exists(Path.Combine(root, "images", "train2017")))
            {
                Debug.LogError("[ModelQuantizationCompare] coco128 폴더를 찾지 못함. tools/ml/eval_filter.py를 먼저 돌려서 받아주세요.");
                return null;
            }
            EditorPrefs.SetString(DatasetPrefKey, root);
        }
        return root;
    }

    // Texture2D는 아래 줄부터 저장되므로, 모델이 기대하는 "첫 줄 = 맨 윗줄"로 뒤집는다
    internal static void FlipRows(byte[] rgba, int size)
    {
        int stride = size * 4;
        var tmp = new byte[stride];
        for (int top = 0, bottom = size - 1; top < bottom; top++, bottom--)
        {
            System.Buffer.BlockCopy(rgba, top * stride, tmp, 0, stride);
            System.Buffer.BlockCopy(rgba, bottom * stride, rgba, top * stride, stride);
            System.Buffer.BlockCopy(tmp, 0, rgba, bottom * stride, stride);
        }
    }
}
