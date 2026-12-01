using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 위험 판정 복도의 방향. 걷고 있으면 최근 이동 방향, 서 있으면 폰이 보는 방향이다(11/20).
///
/// 예전에는 복도가 항상 폰 방향이었다. 11/18 밤 걷기에서 폰이 걷는 방향보다 11~13° 차 쪽으로 돌아 있어서
/// 1m쯤 옆에 선 주차 차가 "정면 2~3m 자동차"가 됐다(car#78·#80·#88). 부딪힐지는 폰이 아니라 몸이 가는 방향이 정한다.
/// 서 있을 때는 이동 방향이 없으니 폰 방향을 쓴다(폰을 돌려 주변을 살필 때).
/// 모퉁이를 도는 중처럼 이동 방향과 폰 방향이 크게 다르면 폰 방향을 쓴다. 이동 방향은 최근 1초라 꺾은 뒤 늦게 따라온다.
/// 횡단보도 안내는 폰을 비춰 찾는 것이라 이 방향을 쓰지 않는다(HazardEvaluator).
/// </summary>
public class WalkingDirection
{
    public const float WindowSeconds = 1f; // 이 시간 동안 이동한 방향을 걷는 방향으로 본다
    public const float StartSpeed = 0.5f; // 이 속도(m/s) 넘게 움직이면 걷는 방향을 쓰기 시작한다
    public const float StopSpeed = 0.3f; // 쓰는 중에는 이 아래로 느려져야 폰 방향으로 돌아간다. 경계에서 오가지 않게 한다
    public const float MaxSpeed = 3f; // 이보다 빠른 이동은 걸음이 아니라 AR 위치가 튄 것으로 보고 처음부터 다시 잰다
    public const float MaxPhoneAngle = 30f; // 걷는 방향이 폰 방향과 이보다 크게 다르면 폰 방향을 쓴다(모퉁이·옆을 비출 때)

    private readonly Queue<(float time, Vector3 position)> samples = new Queue<(float, Vector3)>();
    private bool walking;

    /// <summary>마지막 Update에서 걷는 방향을 썼는지. 아니면 폰 방향이다.</summary>
    public bool FollowsWalking { get; private set; }

    /// <summary>마지막 Update의 걷는 방향과 폰 방향의 차이(도, 오른쪽 +). 걷고 있지 않으면 null.</summary>
    public float? PhoneAngle { get; private set; }

    /// <summary>11/24: 기록한 위치를 수평으로 delta만큼 옮긴다. GPS 보정으로 사용자를 옮겨도 걷는 방향이 틀어지지 않게 한다.</summary>
    public void Shift(Vector3 delta)
    {
        delta.y = 0f;
        if (delta == Vector3.zero || samples.Count == 0) return;
        var shifted = samples.ToArray();
        samples.Clear();
        foreach (var (time, position) in shifted) samples.Enqueue((time, position + delta));
    }

    /// <summary>
    /// 11/25: 기록한 위치를 pivot(사용자 위치)을 중심으로 수평으로 degrees만큼(시계 방향 +) 돌린다.
    /// 걷는 동안 방향(yaw)을 고치면 폰 방향도 같이 돌므로, 기록도 같이 돌려야 걷는 방향과 폰 방향이 어긋나지 않는다.
    /// </summary>
    public void Rotate(Vector3 pivot, float degrees)
    {
        if (Mathf.Approximately(degrees, 0f) || samples.Count == 0) return;
        Quaternion turn = Quaternion.Euler(0f, degrees, 0f);
        var rotated = samples.ToArray();
        samples.Clear();
        foreach (var (time, position) in rotated)
        {
            Vector3 flat = turn * new Vector3(position.x - pivot.x, 0f, position.z - pivot.z);
            samples.Enqueue((time, new Vector3(pivot.x + flat.x, 0f, pivot.z + flat.z)));
        }
    }

    public void Reset()
    {
        samples.Clear();
        walking = false;
        FollowsWalking = false;
        PhoneAngle = null;
    }

    /// <summary>
    /// 지금 위치와 폰 정면으로 복도 방향(수평 단위 벡터)을 돌려준다.
    /// 폰이 바로 위·아래를 봐서 폰 방향을 모르면, 걷고 있을 때는 걷는 방향을, 아니면 0 벡터(복도 없음)를 돌려준다.
    /// </summary>
    public Vector3 Update(float now, Vector3 position, Vector3 phoneForward)
    {
        Vector3 phone = Flat(phoneForward);
        bool phoneKnown = phone.sqrMagnitude > 0.0001f;
        phone = phoneKnown ? phone.normalized : Vector3.zero;
        FollowsWalking = false;
        PhoneAngle = null;

        Vector3 flat = Flat(position);
        if (samples.Count > 0 && now < samples.Peek().time) samples.Clear(); // 시간이 거꾸로 가면(새 세션) 다시 잰다
        samples.Enqueue((now, flat));
        while (samples.Count > 1 && now - samples.Peek().time > WindowSeconds) samples.Dequeue();

        var (oldestTime, oldestPosition) = samples.Peek();
        float span = now - oldestTime;
        if (span < WindowSeconds * 0.5f)
        {
            walking = false;
            return phone;
        }

        Vector3 moved = flat - oldestPosition;
        float speed = moved.magnitude / span;
        if (speed > MaxSpeed)
        {
            samples.Clear();
            samples.Enqueue((now, flat));
            walking = false;
            return phone;
        }

        walking = walking ? speed >= StopSpeed : speed >= StartSpeed;
        if (!walking) return phone;

        Vector3 direction = moved / moved.magnitude;
        if (phoneKnown)
        {
            float angle = Vector3.SignedAngle(direction, phone, Vector3.up);
            PhoneAngle = angle;
            if (Mathf.Abs(angle) > MaxPhoneAngle) return phone;
        }

        FollowsWalking = true;
        return direction;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
}
