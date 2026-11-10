using NUnit.Framework;
using Unity.InferenceEngine;

/// <summary>
/// 안드로이드 기본 백엔드를 CPU로 바꾼 규칙(A-14)을 확인한다.
/// </summary>
public class SentisBackendTests
{
    [Test]
    public void Android_DefaultsToCpu()
    {
        Assert.AreEqual(BackendType.CPU, SentisDetector.ChooseBackend(isAndroid: true, supportsComputeShaders: true, forceGpu: false, forceCpu: false));
    }

    [Test]
    public void Editor_DefaultsToGpu()
    {
        Assert.AreEqual(BackendType.GPUCompute, SentisDetector.ChooseBackend(isAndroid: false, supportsComputeShaders: true, forceGpu: false, forceCpu: false));
    }

    [Test]
    public void SentisGpuFile_SwitchesAndroidBackToGpu()
    {
        Assert.AreEqual(BackendType.GPUCompute, SentisDetector.ChooseBackend(isAndroid: true, supportsComputeShaders: true, forceGpu: true, forceCpu: false));
    }

    [Test]
    public void SentisCpuFile_SwitchesEditorToCpu()
    {
        Assert.AreEqual(BackendType.CPU, SentisDetector.ChooseBackend(isAndroid: false, supportsComputeShaders: true, forceGpu: false, forceCpu: true));
    }

    [Test]
    public void NoComputeShaders_AlwaysCpu()
    {
        Assert.AreEqual(BackendType.CPU, SentisDetector.ChooseBackend(isAndroid: true, supportsComputeShaders: false, forceGpu: true, forceCpu: false));
        Assert.AreEqual(BackendType.CPU, SentisDetector.ChooseBackend(isAndroid: false, supportsComputeShaders: false, forceGpu: false, forceCpu: false));
    }
}
