using System;
using System.Collections.Generic;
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
/// 거부한 뒤 설정에서 허용하고 앱으로 돌아오면 권한을 다시 확인해 State를 바꾼다.
/// iOS는 Info.plist 설명 문구로 시스템이 처음 사용할 때 묻기 때문에 여기서는 바로 통과시킨다.
/// </summary>
public static class PermissionGate
{
    public enum Result { Pending, Granted, CameraDenied, LocationDenied }

    public static Result State { get; private set; } = Result.Pending;
    public static bool IsResolved => State != Result.Pending;
    public static bool IsGranted => State == Result.Granted;

    /// <summary>권한 결과가 정해지는 순간 호출된다. 거부 뒤 설정에서 바꾸고 돌아오면 바뀐 결과로 한 번 더 호출된다.</summary>
    public static event Action<Result> OnResolved;

    const string AskText = "카메라와 위치 권한을 허용해 주세요.";
    // 카메라의 뒤 문장은 임시다. 나중에 허용했을 때 AR 세션이 카메라를 다시 잡는지 폰으로 확인되면 뺀다 (C-1 7.5 원문은 앞 문장까지).
    // 위치는 허용하면 GeoAnchorController가 이어서 시작해서(#50) 원문 그대로 쓴다.
    const string CameraDeniedText = "카메라 권한이 없어서 안내할 수 없어요. 설정에서 카메라를 허용해 주세요. 허용한 뒤 앱을 다시 실행해 주세요.";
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
        Application.focusChanged += RecheckOnFocus;

        var permissions = new[] { Permission.Camera, Permission.FineLocation };
        var waiting = new AnswerTracker(permissions);
        var callbacks = new PermissionCallbacks();
        // 허용·거부 말고도 답이 오는 길이 두 개 더 있다. 이걸 안 받으면 State가 Pending에 머물러 로딩에서 멈춘다 (#24).
        //  - PermissionRequestDismissed: 권한 창이 바깥 터치 등으로 그냥 닫힘
        //  - PermissionDeniedAndDontAskAgain: "다시 묻지 않음". Unity 6에서는 obsolete이고 PermissionDenied로 오지만,
        //    구독자가 있으면 이쪽으로만 오는 버전도 있어서 같이 받는다. 같은 권한이 두 번 와도 한 번으로 센다.
        callbacks.PermissionGranted += name => CheckAfterAnswer(waiting, name);
        callbacks.PermissionDenied += name => CheckAfterAnswer(waiting, name);
        callbacks.PermissionRequestDismissed += name => CheckAfterAnswer(waiting, name);
#pragma warning disable CS0618
        callbacks.PermissionDeniedAndDontAskAgain += name => CheckAfterAnswer(waiting, name);
#pragma warning restore CS0618
        Permission.RequestUserPermissions(permissions, callbacks);
#else
        Resolve(Result.Granted);
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    // 두 권한을 한 번에 요청하면 콜백이 권한마다 따로 온다.
    // 둘 다 답이 나온 뒤(허용이든 거부든 창 닫힘이든) 실제 권한 상태로 최종 결과를 한 번만 정한다.
    static void CheckAfterAnswer(AnswerTracker waiting, string permission)
    {
        if (IsResolved || !waiting.Answer(permission)) return;

        Result result = Decide(Permission.HasUserAuthorizedPermission(Permission.Camera),
                               Permission.HasUserAuthorizedPermission(Permission.FineLocation));
        AnnounceIfDenied(result);
        Resolve(result);
    }

    // 설정에서 돌아오면 포커스가 다시 온다. 결과가 그대로면(계속 거부) 다시 알리지 않는다.
    // 오류 화면에 있는 동안 반복 안내는 C-6에서 한다.
    static void RecheckOnFocus(bool hasFocus)
    {
        if (!hasFocus) return;

        Result result = Recheck(State, Permission.HasUserAuthorizedPermission(Permission.Camera),
                                Permission.HasUserAuthorizedPermission(Permission.FineLocation));
        if (result == State) return;

        AnnounceIfDenied(result);
        Resolve(result);
    }

    static void AnnounceIfDenied(Result result)
    {
        if (result != Result.CameraDenied && result != Result.LocationDenied) return;

        TTSBridge.Speak(result == Result.CameraDenied ? CameraDeniedText : LocationDeniedText, TTSBridge.Priority.Warning);
        HapticsBridge.Vibrate(HapticsBridge.Error);
    }
#endif

    /// <summary>실제 권한 상태로 결과를 정한다. 카메라가 없으면 위치보다 먼저 알린다.</summary>
    public static Result Decide(bool hasCamera, bool hasLocation)
    {
        if (!hasCamera) return Result.CameraDenied;
        if (!hasLocation) return Result.LocationDenied;
        return Result.Granted;
    }

    /// <summary>
    /// 앱으로 돌아왔을 때의 결과. 거부 상태일 때만 다시 정한다.
    /// Pending은 아직 권한 창의 답을 기다리는 중이고(창이 닫혀도 포커스가 돌아온다),
    /// Granted에서 설정으로 권한을 끄면 안드로이드가 앱 프로세스를 끝내서 여기로 오지 않는다.
    /// </summary>
    public static Result Recheck(Result current, bool hasCamera, bool hasLocation)
    {
        if (current != Result.CameraDenied && current != Result.LocationDenied) return current;
        return Decide(hasCamera, hasLocation);
    }

    /// <summary>요청한 권한마다 답이 왔는지 센다. 모든 권한에 답이 오면 Answer가 true를 돌려준다.</summary>
    public sealed class AnswerTracker
    {
        readonly HashSet<string> pending;

        public AnswerTracker(IEnumerable<string> permissions) { pending = new HashSet<string>(permissions); }

        public bool IsDone => pending.Count == 0;

        /// <summary>요청하지 않은 권한이나 이미 답한 권한은 무시한다.</summary>
        public bool Answer(string permission)
        {
            pending.Remove(permission);
            return IsDone;
        }
    }

    static void Resolve(Result result)
    {
        State = result;
        Debug.Log($"[PermissionGate] 권한 결과: {result}");
        OnResolved?.Invoke(result);
    }
}
