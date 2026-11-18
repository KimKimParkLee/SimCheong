using System;
using NUnit.Framework;

// A-21: 모델 입력 화면 저장(bench_save_frames)의 순수 함수들. 실제 저장은 폰에서 확인한다.
public class ModelInputDumpTests
{
    [TearDown]
    public void TearDown() => ModelInputDump.ResetForTests();

    [Test]
    public void ShouldSave_EveryOtherRunFromTheFirst_UpToMax()
    {
        Assert.That(ModelInputDump.ShouldSave(0, 2, 0, 10), Is.True, "첫 횡단보도 주기는 저장");
        Assert.That(ModelInputDump.ShouldSave(1, 2, 1, 10), Is.False);
        Assert.That(ModelInputDump.ShouldSave(2, 2, 1, 10), Is.True);
        Assert.That(ModelInputDump.ShouldSave(3, 1, 1, 10), Is.True, "1 이하면 매번");
        Assert.That(ModelInputDump.ShouldSave(4, 2, 10, 10), Is.False, "최대 장수를 채우면 그만");
    }

    [TestCase(0.0012f, "140350_512_cw001.jpg")]
    [TestCase(0.724f, "140350_512_cw724.jpg")]
    [TestCase(1.0f, "140350_512_cw999.jpg")]
    [TestCase(-0.5f, "140350_512_cw000.jpg")]
    public void FileNameFor_HasPhoneTimeAndCrosswalkConfPermille(float conf, string expected)
    {
        var time = new DateTime(2026, 11, 18, 14, 3, 50, 512);
        Assert.That(ModelInputDump.FileNameFor(time, conf), Is.EqualTo(expected));
    }

    [Test]
    public void FlipRows_ReversesRowOrderOnly()
    {
        const int size = 2;
        byte[] rgba = { 1, 2, 3, 4, 5, 6, 7, 8, /* 둘째 줄 */ 9, 10, 11, 12, 13, 14, 15, 16 };
        byte[] flipped = ModelInputDump.FlipRows(rgba, size);
        Assert.That(flipped, Is.EqualTo(new byte[] { 9, 10, 11, 12, 13, 14, 15, 16, 1, 2, 3, 4, 5, 6, 7, 8 }));
    }

    [Test]
    public void OnCrosswalkRun_DoesNothingWhenSwitchIsOff()
    {
        ModelInputDump.ResetForTests(forceEnabled: false);
        Assert.DoesNotThrow(() => ModelInputDump.OnCrosswalkRun(new byte[416 * 416 * 4], 416, 0.5f));
        Assert.That(ModelInputDump.IsEnabled, Is.False);
    }

    [Test]
    public void OnCrosswalkRun_IgnoresWrongSizedInput()
    {
        ModelInputDump.ResetForTests(forceEnabled: true);
        Assert.DoesNotThrow(() => ModelInputDump.OnCrosswalkRun(new byte[10], 416, 0.5f));
        Assert.DoesNotThrow(() => ModelInputDump.OnCrosswalkRun(null, 416, 0.5f));
    }
}
