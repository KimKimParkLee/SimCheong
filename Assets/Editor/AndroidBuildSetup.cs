using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.XR.Management;

/// <summary>
/// 안드로이드 빌드에 필요한 프로젝트 설정을 한 번에 적용하는 에디터 도구.
///
/// 팀원 누구나 같은 설정으로 폰 빌드를 할 수 있게, 수동으로 메뉴를 찾아다니는 대신
/// 메뉴 하나(Tools/SimCheong/Apply Android Settings)로 적용한다. 배치모드에서도
/// -executeMethod AndroidBuildSetup.ApplyFromCommandLine 으로 호출할 수 있다.
/// </summary>
[InitializeOnLoad]
public static class AndroidBuildSetup
{
    // 윈도우 사용자 이름이 한글이면 임시 폴더 경로에 한글이 들어가는데, ARCore 빌드 도구
    // (arcoreimg)가 이런 경로를 읽지 못해 빌드가 실패한다("Illegal byte sequence").
    // 에디터가 켜질 때 이 프로세스의 임시 폴더만 프로젝트 안의 영문 경로로 바꿔서 피한다.
    static AndroidBuildSetup()
    {
        string tempPath = Path.GetTempPath();
        if (IsAscii(tempPath)) return;

        string asciiTemp = Path.GetFullPath(Path.Combine("Temp", "AsciiTmp"));
        if (!IsAscii(asciiTemp)) return; // 프로젝트 경로에도 한글이 있으면 방법이 없음 - 영문 경로로 옮겨야 함

        Directory.CreateDirectory(asciiTemp);
        System.Environment.SetEnvironmentVariable("TMP", asciiTemp);
        System.Environment.SetEnvironmentVariable("TEMP", asciiTemp);
    }

    static bool IsAscii(string s)
    {
        foreach (char c in s)
            if (c > 127) return false;
        return true;
    }

    // iOS 번들 ID(com.apot.simcheong)와 같은 앱으로 취급되도록 패키지명을 맞춘다
    const string PackageName = "com.apot.simcheong";
    const string ARCoreLoaderTypeName = "UnityEngine.XR.ARCore.ARCoreLoader";
    const string ApkPath = "Builds/Android/SimCheong.apk";

    [MenuItem("Tools/SimCheong/Apply Android Settings")]
    public static void Apply()
    {
        ApplyPlayerSettings();
        bool loaderOk = EnableARCoreLoader();
        AssetDatabase.SaveAssets();
        Debug.Log($"[AndroidBuildSetup] 안드로이드 설정 적용 완료 (ARCore 로더: {(loaderOk ? "활성" : "실패")})");
    }

    [MenuItem("Tools/SimCheong/Build Android APK")]
    public static void BuildApk()
    {
        BuildInternal();
    }

    // 배치모드용: 설정만 적용하고 종료
    public static void ApplyFromCommandLine()
    {
        Apply();
        EditorApplication.Exit(0);
    }

    // 배치모드용: 설정 적용 + APK 빌드, 실패하면 종료 코드 1
    public static void BuildApkFromCommandLine()
    {
        BuildReport report = BuildInternal();
        EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
    }

    static BuildReport BuildInternal()
    {
        Apply();
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);

        Directory.CreateDirectory(Path.GetDirectoryName(ApkPath));
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/SceneSimCheong.unity" },
            locationPathName = ApkPath,
            target = BuildTarget.Android,
            options = BuildOptions.None
        });
        Debug.Log($"[AndroidBuildSetup] 빌드 결과: {report.summary.result}, 크기 {report.summary.totalSize / (1024 * 1024)}MB, 경로 {ApkPath}");
        return report;
    }

    static void ApplyPlayerSettings()
    {
        var android = NamedBuildTarget.Android;
        PlayerSettings.SetApplicationIdentifier(android, PackageName);
        // ARCore와 Sentis(GPU) 모두 64비트 IL2CPP가 필요하다
        PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        // ARCore를 필수로 두고 Vulkan을 쓰면 API 29(Android 10) 이상이 필요하다
        if ((int)PlayerSettings.Android.minSdkVersion < (int)AndroidSdkVersions.AndroidApiLevel29)
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
        // 보행 중 폰을 세로로 들고 쓰는 앱이라 세로 고정
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
    }

    static bool EnableARCoreLoader()
    {
        if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget))
        {
            Debug.LogError("[AndroidBuildSetup] XR Plug-in Management 설정 파일을 찾지 못함 - Project Settings > XR Plug-in Management를 한 번 열어주세요");
            return false;
        }

        if (!perTarget.HasManagerSettingsForBuildTarget(BuildTargetGroup.Android))
            perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);

        var general = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
        general.InitManagerOnStart = true;

        var manager = general.Manager;
        bool ok = XRPackageMetadataStore.IsLoaderAssigned(ARCoreLoaderTypeName, BuildTargetGroup.Android)
                  || XRPackageMetadataStore.AssignLoader(manager, ARCoreLoaderTypeName, BuildTargetGroup.Android);
        EditorUtility.SetDirty(perTarget);
        return ok;
    }
}
