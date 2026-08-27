using UnityEngine;

/// <summary>
/// 스폰된 원기둥에 붙어서, 위험 상태일 때 원래 색과 지정된 경고색 사이를 빠르게
/// 전환하며 깜빡이는 컴포넌트. HazardWarningManager가 긴박/낮은톤 여부에 따라
/// 다른 색으로 StartBlinking을 호출한다 (빨강=긴박, 주황=낮은톤).
///
/// 부드러운 색 보간(Lerp) 대신 Sin 값의 부호만으로 뚝뚝 끊기게 전환하는 이유:
/// 실제 경광등/사이렌처럼 "순간적으로 확 바뀌는" 느낌이 더 긴박하게 느껴지고,
/// 눈에도 훨씬 잘 띈다.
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
        targetRenderer = GetComponent<Renderer>();
        if (targetRenderer != null) originalColor = targetRenderer.material.color;
    }

    void Update()
    {
        if (!isBlinking || targetRenderer == null) return;

        // Sin 파형의 부호만 사용 - 부드럽게 오가는 대신, on/off로 딱딱 전환되게 만든다
        bool onPhase = Mathf.Sin(Time.time * blinkSpeed) > 0f;
        targetRenderer.material.color = onPhase ? blinkColor : originalColor;
    }

    // 깜빡일 색을 직접 지정 (예: 낮은 톤 상태의 주황색)
    public void StartBlinking(Color color)
    {
        if (targetRenderer != null) originalColor = targetRenderer.material.color; // 시작 시점 원래 색 다시 기억
        blinkColor = color;
        isBlinking = true;
    }

    // 색 지정 없이 호출하면 기본값(빨강) - 긴박 상태(HandleImminent)가 주로 이 형태로 호출한다
    public void StartBlinking()
    {
        StartBlinking(Color.red);
    }

    public void StopBlinking()
    {
        isBlinking = false;
        if (targetRenderer != null) targetRenderer.material.color = originalColor;
    }
}