using System;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// A-26: 개발자 모드 화면(시나리오 버튼, 성능 표시)을 uGUI로 만드는 도우미.
/// 예전에는 OnGUI(Unity 옛날 즉시 모드 UI)를 썼다. OnGUI는 매 프레임 레이아웃·그리기를 두 번씩 하고 글자를 매번 새로 만들어
/// 쓰레기 메모리가 생기고, 회색 기본 버튼이라 모양도 낡아 보였다. uGUI는 바뀔 때만 다시 그린다.
/// 크기 단위는 Canvas Scaler 기준 해상도(1080×2400, 가로·세로 절반씩 반영)다. 씬의 Canvas와 같다.
/// </summary>
public static class DevPanelUi
{
    public static readonly Vector2 ReferenceResolution = new Vector2(1080f, 2400f);

    /// <summary>화면 전체를 덮는 오버레이 캔버스. interactive면 버튼을 누를 수 있게 GraphicRaycaster를 붙인다.</summary>
    public static Canvas CreateOverlayCanvas(string name, Transform parent, int sortingOrder, bool interactive)
    {
        var obj = new GameObject(name, typeof(RectTransform));
        if (parent != null) obj.transform.SetParent(parent, false);
        var canvas = obj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = sortingOrder;
        var scaler = obj.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = ReferenceResolution;
        scaler.matchWidthOrHeight = 0.5f;
        if (interactive) obj.AddComponent<GraphicRaycaster>();
        return canvas;
    }

    /// <summary>둥근 진회색 판. anchor·pivot이 왼쪽 위(0,1) 또는 오른쪽 위(1,1)인 고정 크기 상자.</summary>
    public static Image CreatePanel(string name, Transform parent, Vector2 anchor, Vector2 position, Vector2 size)
    {
        var image = CreateImage(name, parent, UiSprites.RoundedRect(64, 26f), UiTheme.Surface);
        image.type = Image.Type.Sliced;
        var r = image.rectTransform;
        r.anchorMin = r.anchorMax = r.pivot = anchor;
        r.anchoredPosition = position;
        r.sizeDelta = size;

        // 1px 테두리 (판 뒤에 조금 큰 판)
        var border = CreateImage(name + "Border", parent, UiSprites.RoundedRect(64, 26f), UiTheme.Border);
        border.type = Image.Type.Sliced;
        var b = border.rectTransform;
        b.anchorMin = b.anchorMax = b.pivot = anchor;
        b.anchoredPosition = position + new Vector2(anchor.x > 0.5f ? 2f : -2f, 2f);
        b.sizeDelta = size + new Vector2(4f, 4f);
        border.transform.SetSiblingIndex(image.transform.GetSiblingIndex());
        return image;
    }

    public static Image CreateImage(string name, Transform parent, Sprite sprite, Color color)
    {
        var obj = new GameObject(name, typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        var image = obj.AddComponent<Image>();
        image.sprite = sprite;
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    public static TextMeshProUGUI CreateText(string name, Transform parent, TMP_FontAsset font, float size, Color color)
    {
        var obj = new GameObject(name, typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        var text = obj.AddComponent<TextMeshProUGUI>();
        if (font != null) text.font = font;
        text.fontSize = size;
        text.color = color;
        text.raycastTarget = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
        return text;
    }

    /// <summary>판 안에 가로로 꽉 찬 버튼 한 줄. outline이면 바탕 없이 테두리만(보조 동작).</summary>
    public static Button CreateRowButton(Transform panel, TMP_FontAsset font, string number, string label,
        float top, float height, float sidePadding, bool outline, UnityAction onClick)
    {
        var image = CreateImage("Button_" + number, panel, UiSprites.RoundedRect(64, 18f), outline ? UiTheme.BorderStrong : UiTheme.Raised);
        image.type = Image.Type.Sliced;
        image.raycastTarget = true;
        var r = image.rectTransform;
        r.anchorMin = new Vector2(0f, 1f);
        r.anchorMax = new Vector2(1f, 1f);
        r.pivot = new Vector2(0.5f, 1f);
        r.offsetMin = new Vector2(sidePadding, 0f);
        r.offsetMax = new Vector2(-sidePadding, 0f);
        r.anchoredPosition = new Vector2(0f, -top);
        r.sizeDelta = new Vector2(-sidePadding * 2f, height);

        if (outline)
        {
            // 테두리만: 안쪽을 판 색으로 한 번 더 칠한다
            var inner = CreateImage("Inner", image.transform, UiSprites.RoundedRect(64, 16f), UiTheme.SurfaceSolid);
            inner.type = Image.Type.Sliced;
            Stretch(inner.rectTransform, 2f);
        }

        var button = image.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        var colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = Color.white;
        colors.selectedColor = Color.white;
        colors.pressedColor = new Color(0.65f, 0.65f, 0.65f, 1f); // 누르는 동안 조금 어둡게
        colors.colorMultiplier = 1f;
        colors.fadeDuration = 0.08f;
        button.colors = colors;
        button.onClick.AddListener(onClick);

        var text = CreateText("Label", image.transform, font, 30f, outline ? UiTheme.TextSecondary : UiTheme.TextBody);
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.text = string.IsNullOrEmpty(number) ? label : $"<color={UiTheme.ToHtml(UiTheme.TextMuted)}>{number}</color>   {label}";
        Stretch(text.rectTransform, 0f);
        text.rectTransform.offsetMin = new Vector2(24f, 0f);
        text.rectTransform.offsetMax = new Vector2(-16f, 0f);
        return button;
    }

    public static void Stretch(RectTransform r, float inset)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.pivot = new Vector2(0.5f, 0.5f);
        r.offsetMin = new Vector2(inset, inset);
        r.offsetMax = new Vector2(-inset, -inset);
    }

    /// <summary>판 위쪽에 붙는 글자 줄 (제목·상태)</summary>
    public static TextMeshProUGUI CreateTopText(Transform panel, TMP_FontAsset font, string name, float top, float height,
        float size, Color color, float sidePadding)
    {
        var text = CreateText(name, panel, font, size, color);
        var r = text.rectTransform;
        r.anchorMin = new Vector2(0f, 1f);
        r.anchorMax = new Vector2(1f, 1f);
        r.pivot = new Vector2(0.5f, 1f);
        r.offsetMin = new Vector2(sidePadding, 0f);
        r.offsetMax = new Vector2(-sidePadding, 0f);
        r.anchoredPosition = new Vector2(0f, -top);
        r.sizeDelta = new Vector2(-sidePadding * 2f, height);
        text.alignment = TextAlignmentOptions.TopLeft;
        return text;
    }
}
