using UnityEngine;

/// <summary>
/// A-28: 위험 대상 3D 모델이 보는 방향. 예전에는 빠르기가 0.5m/s를 넘으면 가는 방향, 아니면 사용자 쪽을 봤는데,
/// 카메라 거리 추정이 흔들려 빠르기가 0.5 근처를 오르내리면서 모델이 이쪽저쪽으로 계속 돌았다(11/19 성운 영상).
///   - 고정 방향(IsFixedLabel): 처음 나타날 때 사용자 쪽을 한 번 보고 다시는 안 돈다.
///     볼라드·기둥·계단·연석·구멍과, 11/21부터 차·트럭·버스·오토바이·자전거·킥보드(탈것)도, 11/22부터 사람도 여기 든다.
///   - 움직이는 방향을 따르는 경우(지금은 앱에서 쓰는 라벨이 없다. 테스트와 나중을 위해 남긴다):
///     빠르기를 약 1초 평균 내고(흔들림 줄이기), 0.8m/s 넘게 0.6초 이상 움직여야 "움직임",
///     0.3m/s 아래로 내려가야 "멈춤"으로 바꾼다(경계에서 왔다 갔다 하지 않게).
///     움직일 때만 가는 방향으로, 그것도 20°보다 크게 바뀔 때만 목표를 바꾸고 초당 90°까지만 돈다.
///     멈추면 사용자 쪽으로 홱 돌지 않고 마지막 방향을 유지한다.
/// 11/21 탈것 고정: 차 방향은 카메라로 알 수 없고(차를 점 하나로만 안다), 움직임 판단도 거리 흔들림에 가끔 틀린다.
///   그래서 탈것을 가는 방향으로 돌리면 서 있는 차가 돌거나, 등지고 세웠던 차가 다가올 때 휙 도는 문제가 생겼다(#237).
///   화면 모형은 사용자를 보고 고정하고, 다가오는지는 판정(B)·경고(C)가 알린다. 차 모형은 앞뒤가 거의 대칭이라 어색함이 적다.
/// 매 프레임 계산은 숫자 몇 개뿐이다.
/// </summary>
public class HazardHeading
{
    public const float AverageSeconds = 1f;
    public const float StartMovingSpeed = 0.8f;
    public const float StartMovingSeconds = 0.6f;
    public const float StopMovingSpeed = 0.3f;
    public const float RetargetDegrees = 20f;
    public const float TurnDegreesPerSecond = 90f;

    private readonly bool fixedHeading;
    private Vector3 averaged;
    private float movingFor;
    private float targetYaw;

    public float Yaw { get; private set; }
    public bool IsMoving { get; private set; }

    /// <summary>initialYaw: 처음 볼 방향(도, 보통 사용자 쪽). fixedHeading이면 이 방향에서 다시는 안 돈다.</summary>
    public HazardHeading(float initialYaw, bool fixedHeading)
    {
        Yaw = targetYaw = initialYaw;
        this.fixedHeading = fixedHeading;
    }

    /// <summary>
    /// 모델 방향을 고정하는 대상인지. 고정물, 탈것(11/21), 사람(11/22)이다.
    /// 11/22 사람도 고정: 가는 방향으로 돌리면 거리 흔들림·트랙 쪼개짐 때 마네킹이 돌거나 걷다 섰다 해서 어색했다(성운 11/22 걷기).
    /// 고정이면 걷는 동작도 하지 않고(DisplaySpeed 0) 사용자를 보고 서 있다. 다가오는지는 판정(B)·경고(C)가 알린다.
    /// </summary>
    public static bool IsFixedLabel(string label)
    {
        switch ((label ?? "").ToLowerInvariant())
        {
            case DetectionLabels.Person:
            case DetectionLabels.Bollard:
            case DetectionLabels.Pillar:
            case DetectionLabels.Stairs:
            case DetectionLabels.Curb:
            case DetectionLabels.Hole:
            case DetectionLabels.Car:
            case DetectionLabels.Truck:
            case DetectionLabels.Bus:
            case DetectionLabels.Motorcycle:
            case DetectionLabels.Bicycle:
            case DetectionLabels.Kickboard:
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 처음 보여 줄 방향(도). toUserYaw는 대상에서 사용자 쪽을 보는 방향(YawOf(사용자 - 대상)).
    /// 모두 사용자 쪽을 본다. #237에서 탈것을 등지게 했다가 11/21에 되돌렸다(탈것은 IsFixedLabel로 고정).
    /// HazardFloorView(C-38)가 이 함수를 부르므로 남겨 둔다.
    /// </summary>
    public static float InitialYaw(string label, float toUserYaw)
    {
        return toUserYaw;
    }

    /// <summary>바닥 방향의 도(북쪽 +Z 기준 시계 방향). 0 벡터면 null.</summary>
    public static float? YawOf(Vector3 direction)
    {
        direction.y = 0f;
        if (direction.sqrMagnitude < 1e-6f) return null;
        return Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
    }

    /// <summary>
    /// 이번 프레임 속도(m/s, 수평)를 넣고 보여 줄 방향(도)을 받는다.
    /// reportedStatic: B(판정)가 "멈춤"으로 보낸 대상. 주차된 차도 거리 추정이 흔들리면 움직이는 것처럼 보여서(11/18 23:41 영상),
    /// B가 멈춤이라고 하면 속도를 0으로 보고 돌리지 않는다.
    /// </summary>
    public float Step(Vector3 velocity, float dt, bool reportedStatic = false)
    {
        if (fixedHeading || dt <= 0f) return Yaw;
        if (reportedStatic) velocity = Vector3.zero;
        velocity.y = 0f;
        averaged = Vector3.Lerp(averaged, velocity, 1f - Mathf.Exp(-dt / AverageSeconds));
        float speed = averaged.magnitude;

        if (!IsMoving)
        {
            movingFor = speed > StartMovingSpeed ? movingFor + dt : 0f;
            if (movingFor >= StartMovingSeconds) IsMoving = true;
        }
        else if (speed < StopMovingSpeed)
        {
            IsMoving = false;
            movingFor = 0f;
        }

        if (IsMoving)
        {
            float? along = YawOf(averaged);
            if (along.HasValue && Mathf.Abs(Mathf.DeltaAngle(targetYaw, along.Value)) > RetargetDegrees) targetYaw = along.Value;
        }
        Yaw = Mathf.MoveTowardsAngle(Yaw, targetYaw, TurnDegreesPerSecond * dt);
        return Yaw;
    }

    /// <summary>걷는 동작에 쓸 빠르기 (평균 낸 값, 멈춤이면 0)</summary>
    public float DisplaySpeed => IsMoving ? averaged.magnitude : 0f;
}
