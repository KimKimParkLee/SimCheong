using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 발표자가 시연 직전, 지금 보고 있는 방향을 새 기준으로 확정하는 버튼.
/// GPS/나침반 오차가 심할 때 시연을 안정적으로 진행하기 위한 수동 대안.
/// </summary>
public class ManualHeadingButton : MonoBehaviour
{
    [SerializeField] private GeoAnchorController geoAnchorController;
    [SerializeField] private Image buttonImage;
    [SerializeField] private Color idleColor = Color.white;
    [SerializeField] private Color confirmedColor = Color.green;

    void Start()
    {
        if (buttonImage != null) buttonImage.color = idleColor;
    }

    public void OnConfirmPressed()
    {
        geoAnchorController.ManualConfirmHeadingToCurrentDirection();
        if (buttonImage != null) buttonImage.color = confirmedColor;
    }
}