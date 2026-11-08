using System.Collections;
using UnityEngine;
using UnityEngine.AdaptivePerformance;
using UnityEngine.AdaptivePerformance.Provider;

/// <summary>
/// B-11 실험: 탐지 중 GPU 클럭이 낮게 머무는 문제(B-12, Flip5에서 최대 719MHz 중 220~295MHz)를 Adaptive Performance로 풀어 본다.
/// 앱이 시작하면 스스로 붙어서, 어떤 프로바이더가 켜졌는지와 GPU 성능 단계를 바꿀 수 있는지 로그에 남긴다.
/// 바꿀 수 있으면 GPU를 최대 단계로 요청하고, 폰이 발열 경고를 보내면 자동 조절로 되돌린다.
/// Android 프로바이더(ADPF)는 GPU 단계를 바꾸지 못하고, 삼성 프로바이더(GameSDK, 지원 종료 예정)만 바꿀 수 있다.
/// </summary>
public class GpuPerformanceRequest : MonoBehaviour
{
    public static bool Enabled = true; // 실험을 끄려면 false

    private const float InitTimeoutSeconds = 15f;
    private const float StatusLogIntervalSeconds = 10f;

    private IAdaptivePerformance ap;
    private bool manualControl;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (!Enabled || !Application.isMobilePlatform) return;
        var go = new GameObject(nameof(GpuPerformanceRequest));
        DontDestroyOnLoad(go);
        go.AddComponent<GpuPerformanceRequest>();
    }

    private IEnumerator Start()
    {
        float startedAt = Time.realtimeSinceStartup;
        while ((Holder.Instance == null || !Holder.Instance.Initialized) && Time.realtimeSinceStartup - startedAt < InitTimeoutSeconds)
            yield return null;

        ap = Holder.Instance;
        if (ap == null || !ap.Initialized || !ap.Active)
        {
            Debug.Log($"[GpuPerf] Adaptive Performance 없음 (instance={ap != null}, initialized={ap?.Initialized}, active={ap?.Active})");
            yield break;
        }

        IDevicePerformanceControl control = ap.DevicePerformanceControl;
        bool gpuLevel = ap.SupportedFeature(Feature.GpuPerformanceLevel);
        bool cpuLevel = ap.SupportedFeature(Feature.CpuPerformanceLevel);
        bool gpuBoost = ap.SupportedFeature(Feature.GpuPerformanceBoost);
        Debug.Log($"[GpuPerf] 켜짐: 프로바이더 기능 GPU단계={gpuLevel}(최대 {control.MaxGpuPerformanceLevel}), CPU단계={cpuLevel}(최대 {control.MaxCpuPerformanceLevel}), GPU부스트={gpuBoost}, 자동조절={control.AutomaticPerformanceControl}");

        ap.ThermalStatus.ThermalEvent += OnThermal;

        if (gpuLevel && control.MaxGpuPerformanceLevel > 0)
        {
            control.AutomaticPerformanceControl = false;
            control.GpuLevel = control.MaxGpuPerformanceLevel;
            manualControl = true;
            Debug.Log($"[GpuPerf] GPU 최대 단계 요청: {control.GpuLevel}/{control.MaxGpuPerformanceLevel}");
        }
        else
        {
            Debug.Log("[GpuPerf] GPU 단계를 바꿀 수 없어서 프로바이더 기본 동작만 쓴다");
        }

        while (true)
        {
            yield return new WaitForSecondsRealtime(StatusLogIntervalSeconds);
            PerformanceMetrics p = ap.PerformanceStatus.PerformanceMetrics;
            ThermalMetrics t = ap.ThermalStatus.ThermalMetrics;
            Debug.Log($"[GpuPerf] 상태: GPU단계 {p.CurrentGpuLevel}, CPU단계 {p.CurrentCpuLevel}, 병목 {p.PerformanceBottleneck}, 발열경고 {t.WarningLevel}, 온도단계 {t.TemperatureLevel:F2}, 수동={manualControl}");
        }
    }

    // 폰이 발열 경고를 보내면 수동 요청을 그만두고 자동 조절에 맡긴다. 오래 걸을 때 폰이 뜨거워지지 않게 한다.
    private void OnThermal(ThermalMetrics metrics)
    {
        if (!manualControl || metrics.WarningLevel == WarningLevel.NoWarning) return;
        ap.DevicePerformanceControl.AutomaticPerformanceControl = true;
        manualControl = false;
        Debug.LogWarning($"[GpuPerf] 발열 경고({metrics.WarningLevel})라 자동 조절로 되돌림");
    }

    private void OnDestroy()
    {
        if (ap != null) ap.ThermalStatus.ThermalEvent -= OnThermal;
    }
}
