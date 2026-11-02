using UnityEngine;

/// <summary>
/// 스폰된 원기둥에 붙어서, 위험 상태일 때 원래 색과 지정된 경고색 사이를 빠르게
/// 전환하며 깜빡이는 컴포넌트. HazardWarningManager가 긴박/낮은톤 여부에 따라
/// 다른 색으로 StartBlinking을 호출한다 (빨강=긴박, 주황=낮은톤).
///
/// 부드러운 색 보간(Lerp) 대신 Sin 값의 부호만으로 뚝뚝 끊기게 전환하는 이유:
/// 실제 경광등/사이렌처럼 "순간적으로 확 바뀌는" 느낌이 더 긴박하게 느껴지고,
/// 눈에도 훨씬 잘 띈다.
///
/// 원래 색은 "깜빡이지 않던 상태에서 처음 깜빡임을 시작할 때" 한 번만 기억한다.
/// HazardWarningManager는 낮은 톤 상태에서 StartBlinking을 매 프레임, 정지 상태에서
/// StopBlinking을 매 프레임 호출하는데, 예전처럼 호출될 때마다 원래 색을 다시 읽으면
/// 깜빡임 도중의 경고색(주황/빨강)을 원래 색으로 착각해서 그 색으로 굳어버리는 버그가 있었다.
/// </summary>
public class BlinkWarning : MonoBehaviour
{
    [SerializeField] private float blinkSpeed = 14f; // 클수록 빠르게 깜빡임

    private Renderer targetRenderer;
    private Color originalColor; // 경고가 아닐 때의 원래 색 (라벨별 GetColorForLabel 값)
    private Color blinkColor = Color.red;
    private bool isBlinking = false;

    void Awake()
    {
        // ObstaclePlacer는 AddComponent 직후에 라벨 색을 칠하므로, 여기서는 색을 읽지 않는다
        // (여기서 읽으면 라벨 색이 아니라 프리팹 기본색이 원래 색으로 저장됨)
        targetRenderer = GetComponentInChildren<Renderer>();
    }

    void Update()
    {
        if (!isBlinking || targetRenderer == null) return;

        // Sin 파형의 부호만 사용 - 부드럽게 오가는 대신, on/off로 딱딱 전환되게 만든다
        bool onPhase = Mathf.Sin(Time.time * blinkSpeed) > 0f;
        targetRenderer.material.color = onPhase ? blinkColor : originalColor;
    }

    // 깜빡일 색을 직접 지정 (예: 낮은 톤 상태의 주황색)
    // 이미 깜빡이는 중이면 색만 바꾼다 (원래 색을 다시 읽지 않음 - 경고색으로 굳는 버그 방지)
    public void StartBlinking(Color color)
    {
        if (!isBlinking && targetRenderer != null) originalColor = targetRenderer.material.color;
        blinkColor = color;
        isBlinking = true;
    }

    // 색 지정 없이 호출하면 기본값(빨강) - 긴박 상태(HandleImminent)가 주로 이 형태로 호출한다
    public void StartBlinking()
    {
        StartBlinking(Color.red);
    }

    // 깜빡이는 중이 아니면 아무것도 안 한다 - StopAll이 매 프레임 호출하므로,
    // 한 번도 깜빡인 적 없는 물체의 색을 덮어쓰지 않게 하기 위함
    public void StopBlinking()
    {
        if (!isBlinking) return;
        isBlinking = false;
        if (targetRenderer != null) targetRenderer.material.color = originalColor;
    }
}