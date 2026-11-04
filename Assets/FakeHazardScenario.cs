#if UNITY_EDITOR
using UnityEngine;

/// <summary>
/// B-3: 폰 없이 위험 판정을 시험하는 가짜 물체 하나. 시작 위치와 속도로 시간별 월드 위치를 만든다.
/// 위치는 시작할 때의 사용자 위치와 정면 방향을 기준으로 정한다. 에디터 전용이다.
/// </summary>
public sealed class FakeHazardScenario
{
    private const float WalkPaceLimitSeconds = 120f; // 멈춘 물체는 사용자가 걸어갈 시간을 넉넉히 준다
    private const float CarSpeed = 5.5f;             // 약 20km/h. 화면에서 따라가며 볼 수 있는 속도

    public readonly string Name;
    public readonly string Label;

    private readonly Vector3 start;
    private readonly Vector3 velocity;
    private readonly float duration;

    private FakeHazardScenario(string name, string label, Vector3 start, Vector3 velocity, float duration)
    {
        Name = name;
        Label = label;
        this.start = start;
        this.velocity = velocity;
        this.duration = duration;
    }

    public Vector3 PositionAt(float elapsed) => start + velocity * elapsed;

    public bool IsFinished(float elapsed) => elapsed > duration;

    /// <summary>정면 14m에서 다가와 2m 앞까지 온다.</summary>
    public static FakeHazardScenario ApproachingCar(Vector3 origin, Vector3 forward)
    {
        return new FakeHazardScenario("다가오는 차", DetectionLabels.Car, origin + forward * 14f, -forward * CarSpeed, 12f / CarSpeed);
    }

    /// <summary>정면 8m에 멈춰 있다. 사용자가 걸어가면 5m 안에서 긴박해야 한다.</summary>
    public static FakeHazardScenario StoppedCar(Vector3 origin, Vector3 forward)
    {
        return new FakeHazardScenario("멈춘 차", DetectionLabels.Car, origin + forward * 8f, Vector3.zero, WalkPaceLimitSeconds);
    }

    /// <summary>복도 옆(오른쪽 3.5m)을 나란히 지나간다. 경고가 없어야 한다.</summary>
    public static FakeHazardScenario SidePassingCar(Vector3 origin, Vector3 forward)
    {
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        return new FakeHazardScenario("옆으로 지나가는 차", DetectionLabels.Car, origin + forward * 14f + right * 3.5f, -forward * CarSpeed, 14f / CarSpeed);
    }

    /// <summary>정면 4m에 서 있다.</summary>
    public static FakeHazardScenario StoppedPerson(Vector3 origin, Vector3 forward)
    {
        return new FakeHazardScenario("서 있는 사람", DetectionLabels.Person, origin + forward * 4f, Vector3.zero, WalkPaceLimitSeconds);
    }

    /// <summary>정면 3m의 볼라드. 라벨은 지금 판정 코드에 맞춰 대문자다(소문자 전환은 판정 코드와 함께 한다).</summary>
    public static FakeHazardScenario Bollard(Vector3 origin, Vector3 forward)
    {
        return new FakeHazardScenario("볼라드", DetectionLabels.Bollard, origin + forward * 3f, Vector3.zero, WalkPaceLimitSeconds);
    }
}
#endif
