using System.IO;
using NUnit.Framework;
using UnityEngine;

// A-11: 커스텀 모델(yolo26n_custom.onnx)이 Sentis에서 돌고, 앱이 기대하는 형식으로 나오는지 확인한다.
// bus.jpg에 커스텀 클래스 중 사람만 있어서 볼라드·계단 정확도는 여기서 알 수 없다. 실제 길 영상으로 따로 봐야 한다.
// bus.jpg(810x1080)는 LetterboxUtil이 최근접으로 줄이면서 신뢰도가 떨어진다 (앱의 custom 기준값 0.7에 못 미침, 부드럽게 줄이면 0.85).
// 폰의 CPU 이미지(640x480)는 줄이지 않으므로 그 문제가 없다. 그래서 여기서는 낮은 기준으로 "찾는지"만 본다.
public class CustomModelTests
{
    private const string ImagePath = "Assets/Editor/TestData/bus.jpg";
    // A-20: 한국 거리 횡단보도(사람 눈높이). crosswalk_3 v1(ece479, CC BY 4.0)에서 평가용으로 뺀 사진이라 학습에는 안 썼다.
    private const string CrosswalkImagePath = "Assets/Editor/TestData/crosswalk.jpg";
    private static int InputSize => SentisDetector.InputSize; // 모델에서 읽는다(B-11)
    private const int CustomClassCount = 9;
    private const int PersonClass = 6; // Bike, Bollard, Car, Curb, Hole, Kickboard, Person, Pillar, Stairs

    private static byte[] LoadInput(string path = ImagePath)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            tex.LoadImage(File.ReadAllBytes(path));
            byte[] bytes = LetterboxUtil.ToLetterboxedBytes(tex, InputSize, out _, out _, out _);
            return FlipRows(bytes);
        }
        finally
        {
            Object.DestroyImmediate(tex);
        }
    }

    // Texture2D는 아래 줄부터 저장되므로, 모델이 기대하는 "첫 줄 = 맨 윗줄"로 뒤집는다
    private static byte[] FlipRows(byte[] rgba)
    {
        int stride = InputSize * 4;
        var flipped = new byte[rgba.Length];
        for (int y = 0; y < InputSize; y++)
            System.Buffer.BlockCopy(rgba, y * stride, flipped, (InputSize - 1 - y) * stride, stride);
        return flipped;
    }

    [Test]
    public void CustomModel_LoadsAndFindsPeopleInBusImage()
    {
        Assert.That(SentisDetector.LoadModels(), Is.True);
        Assert.That(SentisDetector.IsCustomLoaded, Is.True, "Resources/Models/yolo26n_custom.onnx를 못 읽음");

        float[] output = SentisDetector.RunInference(LoadInput(), isCustom: true);

        Assert.That(output, Is.Not.Null);
        Assert.That(output.Length, Is.EqualTo(300 * 6), "stock과 같은 1x300x6이어야 ProcessOutput이 그대로 읽는다");

        int people = 0;
        for (int i = 0; i < output.Length; i += 6)
        {
            int classId = Mathf.RoundToInt(output[i + 5]);
            Assert.That(classId, Is.InRange(0, CustomClassCount - 1));
            if (output[i + 4] >= 0.25f && classId == PersonClass) people++;
        }
        Assert.That(people, Is.GreaterThanOrEqualTo(1), "사진 속 사람을 하나도 못 찾음");
    }

    // 워밍업 뒤에도 같은 Worker로 진짜 추론이 정상이어야 한다. 얼마나 빨라지는지는 폰에서만 알 수 있다.
    [Test]
    public void WarmUp_FinishesAndModelsStillFindPeople()
    {
        System.Collections.IEnumerator warmUp = CoreMLBridge.WarmUp();
        while (warmUp.MoveNext()) { }

        float[] output = SentisDetector.RunInference(LoadInput(), isCustom: true);

        Assert.That(output, Is.Not.Null);
        int people = 0;
        for (int i = 0; i < output.Length; i += 6)
        {
            if (output[i + 4] >= 0.25f && Mathf.RoundToInt(output[i + 5]) == PersonClass) people++;
        }
        Assert.That(people, Is.GreaterThanOrEqualTo(1), "워밍업 뒤 진짜 입력에서 사람을 못 찾음");
    }

    // A-20: 횡단보도 모델 파일이 없으면 NotConfigured이고 다른 두 모델은 그대로 돈다.
    // 파일이 있으면 stock과 같은 입력 크기에 1x300x6, 클래스는 0(crosswalk)만 나온다.
    [Test]
    public void CrosswalkModel_IsNotConfiguredWhenMissing_OrOneClassWhenPresent()
    {
        byte[] input = LoadInput();
        ModelRunStatus status = CoreMLBridge.Run(input, InputSize, InputSize, ModelSlot.Crosswalk, out float[] output);
        var asyncResult = new SentisDetector.AsyncResult();
        System.Collections.IEnumerator run = SentisDetector.RunAsync(input, ModelSlot.Crosswalk, asyncResult);
        while (run.MoveNext()) { }

        if (!SentisDetector.IsCrosswalkLoaded)
        {
            Assert.That(status, Is.EqualTo(ModelRunStatus.NotConfigured));
            Assert.That(output, Is.Null);
            Assert.That(asyncResult.Status, Is.EqualTo(ModelRunStatus.NotConfigured));
        }
        else
        {
            Assert.That(status, Is.EqualTo(ModelRunStatus.Succeeded));
            Assert.That(output.Length, Is.EqualTo(300 * 6));
            for (int i = 0; i < output.Length; i += 6) Assert.That(Mathf.RoundToInt(output[i + 5]), Is.EqualTo(0));
            Assert.That(asyncResult.Status, Is.EqualTo(ModelRunStatus.Succeeded));
        }

        Assert.That(CoreMLBridge.Run(input, InputSize, InputSize, ModelSlot.Stock, out _), Is.EqualTo(ModelRunStatus.Succeeded), "횡단보도와 상관없이 stock은 돈다");
        Assert.That(CoreMLBridge.Run(input, InputSize, InputSize, ModelSlot.Custom, out _), Is.EqualTo(ModelRunStatus.Succeeded), "횡단보도와 상관없이 custom은 돈다");
    }

    // A-20: 횡단보도 모델이 횡단보도 사진에서는 앱 기준값 이상으로 잡고, 횡단보도가 없는 bus.jpg에서는 아무것도 안 잡아야 한다.
    // 정확도는 tools/ml/crosswalk/evaluate.py로 평가 세트에서 따로 잰다. 여기서는 Sentis에서 같은 결과가 나오는지만 본다.
    [Test]
    public void CrosswalkModel_FindsCrosswalk_AndNothingInBusImage()
    {
        Assert.That(SentisDetector.LoadModels(), Is.True);
        Assert.That(SentisDetector.IsCrosswalkLoaded, Is.True, "Resources/Models/yolo26n_crosswalk.onnx를 못 읽음");
        const float threshold = CameraObjectDetector.DefaultCrosswalkConfThreshold;

        Assert.That(MaxScore(SentisDetector.RunInference(LoadInput(CrosswalkImagePath), ModelSlot.Crosswalk)), Is.GreaterThanOrEqualTo(threshold), "횡단보도 사진에서 횡단보도를 못 찾음");
        Assert.That(MaxScore(SentisDetector.RunInference(LoadInput(), ModelSlot.Crosswalk)), Is.LessThan(threshold), "횡단보도가 없는 사진에서 횡단보도를 찾음");
    }

    private static float MaxScore(float[] output)
    {
        Assert.That(output, Is.Not.Null);
        float max = 0f;
        for (int i = 0; i < output.Length; i += 6) max = Mathf.Max(max, output[i + 4]);
        return max;
    }

    // B-11: 비동기 추론도 동기 추론과 같은 결과를 내야 한다. 폰에서 멈춤이 사라지는지는 폰에서만 알 수 있다.
    [TestCase(false)]
    [TestCase(true)]
    public void RunAsync_MatchesSyncInference(bool isCustom)
    {
        byte[] input = LoadInput();
        float[] expected = SentisDetector.RunInference(input, isCustom);

        var result = new SentisDetector.AsyncResult();
        System.Collections.IEnumerator run = SentisDetector.RunAsync(input, isCustom, result);
        while (run.MoveNext()) { }

        Assert.That(result.Status, Is.EqualTo(ModelRunStatus.Succeeded));
        Assert.That(result.Output, Is.EqualTo(expected).Within(1e-4f));
    }

    // A-22 실험(bench_parallel_models): 두 모델을 번갈아 한 걸음씩 돌려도(같은 프레임에 같이 넘김) 따로 돌린 결과와 같아야 한다.
    // 두 모델이 입력 버퍼를 같이 쓰지만 내용이 같고, Worker는 모델마다 따로다.
    [Test]
    public void RunAsync_TwoModelsInterleaved_MatchSyncResults()
    {
        byte[] input = LoadInput();
        float[] expectedStock = SentisDetector.RunInference(input, ModelSlot.Stock);
        float[] expectedCustom = SentisDetector.RunInference(input, ModelSlot.Custom);

        var stockResult = new SentisDetector.AsyncResult();
        var customResult = new SentisDetector.AsyncResult();
        System.Collections.IEnumerator stock = SentisDetector.RunAsync(input, ModelSlot.Stock, stockResult);
        System.Collections.IEnumerator custom = SentisDetector.RunAsync(input, ModelSlot.Custom, customResult);
        bool stockMore = true, customMore = true;
        while (stockMore || customMore)
        {
            if (stockMore) stockMore = stock.MoveNext();
            if (customMore) customMore = custom.MoveNext();
        }

        Assert.That(stockResult.Status, Is.EqualTo(ModelRunStatus.Succeeded));
        Assert.That(customResult.Status, Is.EqualTo(ModelRunStatus.Succeeded));
        Assert.That(stockResult.Output, Is.EqualTo(expectedStock).Within(1e-4f));
        Assert.That(customResult.Output, Is.EqualTo(expectedCustom).Within(1e-4f));
    }

    [TestCase("2", 7, true, 2)]
    [TestCase(" 4\n", 7, true, 4)]
    [TestCase("0", 7, false, 0)]
    [TestCase("8", 7, false, 8)]
    [TestCase("", 7, false, 0)]
    [TestCase("abc", 7, false, 0)]
    public void TryParseWorkerCount_AcceptsOnlyOneToMax(string text, int max, bool ok, int expected)
    {
        Assert.That(CameraObjectDetector.TryParseWorkerCount(text, max, out int workers), Is.EqualTo(ok));
        if (ok) Assert.That(workers, Is.EqualTo(expected));
    }

    // B-11: 빠른 폰은 프레임당 레이어 수가 64에 막혀 모델 하나를 4~6프레임에 나눠 기다렸다. 상한 없이 모델 레이어 수(297)를 넘어야 한다.
    [Test]
    public void LayersPerFrame_GrowsPastOldCapOnFastFrames_AndHalvesOnSlowFrames()
    {
        int layers = 8;
        for (int i = 0; i < 60; i++) layers = SentisDetector.NextLayersPerFrame(layers, 1f / 60f);
        Assert.That(layers, Is.GreaterThan(297), "빠른 프레임이 이어지면 한 프레임에 모델 전체를 넘길 수 있어야 한다");

        int halved = SentisDetector.NextLayersPerFrame(layers, 0.2f);
        Assert.That(halved, Is.EqualTo(layers / 2), "프레임이 길면 반으로 줄인다");

        Assert.That(SentisDetector.NextLayersPerFrame(1, 0.5f), Is.EqualTo(1), "1 아래로는 줄이지 않는다");
        Assert.That(SentisDetector.NextLayersPerFrame(20, 0.06f), Is.EqualTo(20), "목표 근처(1/15초의 75~100%)면 그대로 둔다");
    }

    // #182: 화면이 15fps로 제한되면 프레임이 늘 1/15초보다 조금 길어서, 예전에는 프레임마다 반으로 줄어 1개까지 내려갔다.
    // 그러면 297개를 297프레임(약 20초)에 나눴다. 바닥 아래로 안 내려가서 탐지 한 번이 24프레임 안에 끝나야 한다.
    [Test]
    public void LayersPerFrame_NeverDropsBelowFloor_WhenFramesAreSlowForOtherReasons()
    {
        const int modelLayers = 297;
        int floor = SentisDetector.MinLayersFor(modelLayers);
        Assert.That(floor, Is.EqualTo(13), "297개를 24프레임에 나누려면 프레임당 13개");

        int layers = 8;
        int framesForOneInference = 0;
        int scheduled = 0;
        while (scheduled < modelLayers)
        {
            layers = SentisDetector.NextLayersPerFrame(Mathf.Max(layers, floor), 1f / 14.5f, floor); // 15fps 제한에서 조금 긴 프레임
            scheduled += layers;
            framesForOneInference++;
        }
        Assert.That(layers, Is.EqualTo(floor), "느린 프레임이 이어져도 바닥에서 멈춘다");
        Assert.That(framesForOneInference, Is.LessThanOrEqualTo(SentisDetector.MaxFramesPerInference));
    }

    [Test]
    public void MinLayersFor_UnknownCountIsOne()
    {
        Assert.That(SentisDetector.MinLayersFor(0), Is.EqualTo(1));
        Assert.That(SentisDetector.MinLayersFor(10), Is.EqualTo(1));
        Assert.That(SentisDetector.MinLayersFor(24 * 5 + 1), Is.EqualTo(6));
    }

    // B-11: 입력 크기는 모델 파일에서 읽는다. 크기를 바꿔 내보내도 출력 형식(1x300x6)은 같아야 ProcessOutput이 그대로 읽는다.
    [Test]
    public void InputSize_IsReadFromModel_AndOutputStays300x6()
    {
        Assert.That(SentisDetector.LoadModels(), Is.True);
        Assert.That(new[] { 640, 416, 320 }, Does.Contain(SentisDetector.InputSize));
        Assert.That(CoreMLBridge.InputSize, Is.EqualTo(SentisDetector.InputSize));

        float[] stock = SentisDetector.RunInference(LoadInput(), isCustom: false);
        Assert.That(stock, Is.Not.Null);
        Assert.That(stock.Length, Is.EqualTo(300 * 6));
    }

    [Test]
    public void Bridge_ReturnsCustomModelOutput()
    {
        float[] output = CoreMLBridge.RunInference(LoadInput(), InputSize, InputSize, isCustom: true);

        Assert.That(output, Is.Not.Null);
        Assert.That(output.Length, Is.EqualTo(300 * 6));
    }
}
