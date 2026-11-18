using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// A-19: AR 카메라 설정 고르기와 실험 스위치 읽기(찬빈 11/16 (1)).
public class CameraConfigPickerTests
{
    static CameraConfigPicker.Option Opt(int index, int cpuW, int cpuH, int texW, int texH, int maxFps, bool depth = false) =>
        new CameraConfigPicker.Option
        {
            Index = index,
            Cpu = new Vector2Int(cpuW, cpuH),
            Texture = new Vector2Int(texW, texH),
            MinFps = maxFps == 60 ? 60 : 15,
            MaxFps = maxFps,
            DepthSensor = depth,
        };

    [Test]
    public void ParseSwitch_ReadsWords()
    {
        var r = CameraConfigPicker.ParseSwitch("light nofocus\n");
        Assert.IsTrue(r.Lightest);
        Assert.IsTrue(r.NoAutoFocus);
        Assert.IsFalse(r.Index.HasValue);

        r = CameraConfigPicker.ParseSwitch(" 2 ");
        Assert.IsFalse(r.Lightest);
        Assert.AreEqual(2, r.Index);

        r = CameraConfigPicker.ParseSwitch("LIGHT,unknown");
        Assert.IsTrue(r.Lightest);
        Assert.IsFalse(r.NoAutoFocus);
        Assert.IsFalse(r.Torch);

        // A-23: 손전등은 다른 낱말과 같이 쓸 수 있다
        r = CameraConfigPicker.ParseSwitch("torch");
        Assert.IsTrue(r.Torch);
        Assert.IsFalse(r.Lightest);
        Assert.IsFalse(r.Index.HasValue);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   \n")]
    public void ParseSwitch_EmptyChangesNothing(string text)
    {
        var r = CameraConfigPicker.ParseSwitch(text);
        Assert.IsFalse(r.Lightest);
        Assert.IsFalse(r.NoAutoFocus);
        Assert.IsFalse(r.Index.HasValue);
    }

    [Test]
    public void PickLightest_KeepsCpuSizeAndPrefersSmallTexture30Fps()
    {
        var options = new List<CameraConfigPicker.Option>
        {
            Opt(0, 640, 480, 1920, 1080, 30),   // 지금
            Opt(1, 640, 480, 1920, 1080, 60),
            Opt(2, 640, 480, 1280, 720, 30),    // 가장 가벼움
            Opt(3, 1280, 720, 640, 480, 30),    // 텍스처는 더 작지만 CPU 영상(탐지 입력)이 바뀐다
            Opt(4, 640, 480, 1280, 720, 30, depth: true),
        };
        Assert.AreEqual(2, CameraConfigPicker.PickLightest(options, 0));
    }

    [Test]
    public void PickLightest_Avoids60FpsEvenIfTextureIsSmaller()
    {
        var options = new List<CameraConfigPicker.Option>
        {
            Opt(0, 640, 480, 1920, 1080, 30),
            Opt(1, 640, 480, 1280, 720, 60),
        };
        Assert.AreEqual(0, CameraConfigPicker.PickLightest(options, 0));
    }

    [Test]
    public void PickLightest_UsesAllWhenCurrentUnknown()
    {
        var options = new List<CameraConfigPicker.Option>
        {
            Opt(0, 1280, 720, 1920, 1080, 30),
            Opt(1, 640, 480, 1280, 720, 30),
        };
        Assert.AreEqual(1, CameraConfigPicker.PickLightest(options, -1));
    }

    [Test]
    public void PickLightest_FallsBackToCpuSizeWhenTextureUnknown()
    {
        // iOS·에디터는 텍스처 크기를 모른다(0). 그때는 CPU 영상 크기로 비교한다.
        var options = new List<CameraConfigPicker.Option>
        {
            new CameraConfigPicker.Option { Index = 0, Cpu = new Vector2Int(1920, 1440), Fps = 30 },
            new CameraConfigPicker.Option { Index = 1, Cpu = new Vector2Int(1280, 720), Fps = 30 },
        };
        Assert.AreEqual(1, CameraConfigPicker.PickLightest(options, -1));
    }

    [Test]
    public void PickLightest_EmptyIsMinusOne()
    {
        Assert.AreEqual(-1, CameraConfigPicker.PickLightest(new List<CameraConfigPicker.Option>(), 0));
        Assert.AreEqual(-1, CameraConfigPicker.PickLightest(null, 0));
    }

    [Test]
    public void Format_ShowsCurrentMarkAndDetails()
    {
        string line = CameraConfigPicker.Format(Opt(0, 640, 480, 1920, 1080, 30), true);
        Assert.AreEqual("[A 카메라] * #0 CPU 640x480 텍스처 1920x1080 30fps(15~30) 깊이 센서 안 씀", line);

        line = CameraConfigPicker.Format(new CameraConfigPicker.Option { Index = 1, Cpu = new Vector2Int(1920, 1440), Fps = 60 }, false);
        Assert.AreEqual("[A 카메라]   #1 CPU 1920x1440 60fps 깊이 센서 안 씀", line);
    }
}
