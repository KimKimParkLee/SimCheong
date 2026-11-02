using System;
using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

/// <summary>
/// 앱 시작 직후 카메라·위치 권한을 요청하고, 결과를 다른 스크립트가 기다릴 수 있게 알려주는 관문.
///
/// 안드로이드는 위치 권한을 실행 중에 따로 받아야 하는데, GPS를 켜는 GeoAnchorController.Start가
/// 권한보다 먼저 돌면 GPS가 실패하고 폴백 좌표로 넘어가 버린다. 그래서 씬이 로드되기 전에
/// 요청을 시작하고, GPS 쪽은 IsResolved가 true가 될 때까지 기다리면 된다.
///
/// 거부하면 음성(C-1 설계서 7.5의 V-PERM-* 문구)과 오류 진동으로 알린다.
/// iOS는 Info.plist 설명 문구로 시스템이 처음 사용할 때 묻기 때문에 여기서는 바로 통과시킨다.
/// </summary>
public static class PermissionGate
{
    public enum Result { Pending, Granted, CameraDenied, LocationDenied }

    public static Result State { get; private set; } = Result.Pending;
    public static bool IsResolved => State != Result.Pending;
    public static bool IsGranted => State == Result.Granted;

    /// <summary>권한 결과가 정해지는 순간 한 번 호출된다.</summary>
    public static event Action<Result> OnResolved;

    const string AskText = "카메라와 위치 권한을 허용해 주세요.";
    const string CameraDeniedText = "카메라 권한이 없어서 안내할 수 없어요. 설정에서 카메라를 허용해 주세요.";
    const string LocationDeniedText = "위치 권한이 없어서 안내할 수 없어요. 설정에서 위치를 허용해 주세요.";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void RequestOnStartup()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        bool hasCamera = Permission.HasUserAuthorizedPermission(Permission.Camera);
        bool hasLocation = Permission.HasUserAuthorizedPermission(Permission.FineLocation);
        if (hasCamera && hasLocation)
        {
            Resolve(Result.Granted);
            return;
        }

        TTSBridge.Speak(AskText, TTSBridge.Priority.Info);

        var callbacks = new PermissionCallbacks();
        callbacks.PermissionGranted += _ => CheckAfterAnswer();
        callbacks.PermissionDenied += _ => CheckAfterAnswer();
        Permission.RequestUserPermissions(new[] { Permission.Camera, Permission.FineLocation }, callbacks);
#else
        Resolve(Result.Granted);
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    // 두 권한을 한 번에 요청하면 콜백이 권한마다 따로 온다.
    // 둘 다 답이 나온 뒤(허용이든 거부든) 최종 결과를 한 번만 정한다.
    static int answered;

    static void CheckAfterAnswer()
    {
        if (++answered < 2) return;

        if (!Permission.HasUserAuthorizedPermission(Permission.Camera))
        {
            TTSBridge.Speak(CameraDeniedText, TTSBridge.Priority.Warning);
            HapticsBridge.Vibrate(HapticsBridge.Error);
            Resolve(Result.CameraDenied);
        }
        else if (!Permission.HasUserAuthorizedPermission(Permission.FineLocation))
        {
            TTSBridge.Speak(LocationDeniedText, TTSBridge.Priority.Warning);
            HapticsBridge.Vibrate(HapticsBridge.Error);
            Resolve(Result.LocationDenied);
        }
        else
        {
            Resolve(Result.Granted);
        }
    }
#endif

    static void Resolve(Result result)
    {
        State = result;
        Debug.Log($"[PermissionGate] 권한 결과: {result}");
        OnResolved?.Invoke(result);
    }
}
