using System;
using TMPro;
using UnityEngine;

/// <summary>
/// Compact uGUI status bar shown only when Free Camera mode is active and the user unhides HUD (Tab).
/// </summary>
public sealed class ScreenshotModeHud : MonoBehaviour
{
    static readonly Color32 CardBgColor = new Color32(10, 22, 34, 222);
    static readonly Color32 CardBorderColor = new Color32(126, 200, 227, 92);
    static readonly Color32 LivePillBg = new Color32(83, 227, 207, 46);
    static readonly Color32 LivePillText = new Color32(104, 240, 218, 255);
    static readonly Color32 PausePillBg = new Color32(255, 189, 77, 50);
    static readonly Color32 PausePillText = new Color32(255, 202, 88, 255);
    static readonly Color32 PrimaryTextColor = new Color32(240, 250, 255, 255);
    static readonly Color32 SecondaryTextColor = new Color32(204, 224, 236, 255);
    static readonly Color32 SpeedTextColor = new Color32(148, 224, 255, 255);
    static readonly Color32 SavedTextColor = new Color32(144, 255, 154, 255);

    const float ToastDurationSeconds = 2.6f;

    GameObject cardRoot;
    UnityEngine.UI.Image statePillBg;
    TMP_Text statePillLabel;
    TMP_Text titleLabel;
    TMP_Text speedLabel;
    TMP_Text hintLabel;
    TMP_Text toastLabel;

    bool built;
    bool lastRussian;
    bool lastPaused;
    float lastSpeedScale = -1f;
    float toastHideAt = -1f;
    string pendingToastText;

    public RectTransform CardRect => cardRoot ? (RectTransform)cardRoot.transform : null;
    public bool IsCardVisible => cardRoot && cardRoot.activeSelf;

    public static ScreenshotModeHud AttachToUiCanvas()
    {
        var ui = FindAnyObjectByType<UI>(FindObjectsInactive.Include);
        if (!ui)
            return null;

        var existing = ui.GetComponentInChildren<ScreenshotModeHud>(true);
        if (existing)
            return existing;

        var root = new GameObject("ScreenshotModeHud", typeof(RectTransform), typeof(ScreenshotModeHud));
        root.transform.SetParent(ui.transform, false);
        var rt = (RectTransform)root.transform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        return root.GetComponent<ScreenshotModeHud>();
    }

    public void ShowSavedNotification(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return;

        pendingToastText = Language.Rus
            ? $"Скриншот сохранён: {fileName}"
            : $"Screenshot saved: {fileName}";
        toastHideAt = Time.unscaledTime + ToastDurationSeconds;

        if (built && toastLabel)
        {
            toastLabel.SetText(pendingToastText);
            if (!toastLabel.gameObject.activeSelf)
                toastLabel.gameObject.SetActive(true);
        }
    }

    public void RefreshImmediate()
    {
        bool showCard = ShouldDisplayCard();
        if (showCard && !built)
            BuildCard();

        if (!cardRoot)
            return;

        if (cardRoot.activeSelf != showCard)
            cardRoot.SetActive(showCard);

        if (!showCard)
            return;

        UpdateContent();
    }

    void LateUpdate()
    {
        RefreshImmediate();
    }

    static bool ShouldDisplayCard() =>
        GameManager.IsFreeFlyActive && !GameManager.IsFreeFlyHudHidden && !GameManager.IsSettingsMenuOpen;

    void BuildCard()
    {
        built = true;
        var font = ResolveFont();

        cardRoot = new GameObject("Card", typeof(RectTransform), typeof(UnityEngine.UI.Image),
            typeof(UnityEngine.UI.Outline), typeof(UnityEngine.UI.VerticalLayoutGroup),
            typeof(UnityEngine.UI.ContentSizeFitter));
        cardRoot.transform.SetParent(transform, false);

        var rect = (RectTransform)cardRoot.transform;
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = new Vector2(-28f, 28f);

        var bg = cardRoot.GetComponent<UnityEngine.UI.Image>();
        bg.color = CardBgColor;
        bg.raycastTarget = false;

        var border = cardRoot.GetComponent<UnityEngine.UI.Outline>();
        border.effectColor = CardBorderColor;
        border.effectDistance = new Vector2(1.5f, -1.5f);

        var vLayout = cardRoot.GetComponent<UnityEngine.UI.VerticalLayoutGroup>();
        vLayout.padding = new RectOffset(18, 18, 12, 12);
        vLayout.spacing = 7f;
        vLayout.childAlignment = TextAnchor.UpperLeft;
        vLayout.childControlWidth = true;
        vLayout.childControlHeight = true;
        vLayout.childForceExpandWidth = false;
        vLayout.childForceExpandHeight = false;

        var fitter = cardRoot.GetComponent<UnityEngine.UI.ContentSizeFitter>();
        fitter.horizontalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;

        // Header row: status pill + title + speed multiplier
        var headerGo = new GameObject("Header", typeof(RectTransform), typeof(UnityEngine.UI.HorizontalLayoutGroup));
        headerGo.transform.SetParent(cardRoot.transform, false);
        var hLayout = headerGo.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>();
        hLayout.spacing = 12f;
        hLayout.childAlignment = TextAnchor.MiddleLeft;
        hLayout.childControlWidth = true;
        hLayout.childControlHeight = true;
        hLayout.childForceExpandWidth = false;
        hLayout.childForceExpandHeight = false;

        var pillGo = new GameObject("StatePill", typeof(RectTransform), typeof(UnityEngine.UI.Image),
            typeof(UnityEngine.UI.HorizontalLayoutGroup));
        pillGo.transform.SetParent(headerGo.transform, false);
        statePillBg = pillGo.GetComponent<UnityEngine.UI.Image>();
        statePillBg.raycastTarget = false;
        var pillLayout = pillGo.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>();
        pillLayout.padding = new RectOffset(10, 10, 3, 3);
        pillLayout.childAlignment = TextAnchor.MiddleCenter;
        pillLayout.childControlWidth = true;
        pillLayout.childControlHeight = true;
        pillLayout.childForceExpandWidth = false;
        pillLayout.childForceExpandHeight = false;

        statePillLabel = CreateText(pillGo.transform, "StateLabel", font, 18f, FontStyles.Bold, LivePillText);
        titleLabel = CreateText(headerGo.transform, "Title", font, 19f, FontStyles.Bold, PrimaryTextColor);
        speedLabel = CreateText(headerGo.transform, "Speed", font, 18f, FontStyles.Bold, SpeedTextColor);

        hintLabel = CreateText(cardRoot.transform, "Hint", font, 16f, FontStyles.Normal, SecondaryTextColor);
        toastLabel = CreateText(cardRoot.transform, "Toast", font, 16f, FontStyles.Bold, SavedTextColor);
        toastLabel.gameObject.SetActive(false);

        lastPaused = !GameManager.IsFreeFlyPaused;
        lastRussian = !Language.Rus;
        lastSpeedScale = -1f;
        cardRoot.SetActive(false);
    }

    void UpdateContent()
    {
        bool rus = Language.Rus;
        bool paused = GameManager.IsFreeFlyPaused;
        var game = GameManager.Single;
        float speedScale = game && game.FreeFlyCamera ? game.FreeFlyCamera.SpeedScale : 1f;

        if (rus != lastRussian || paused != lastPaused)
        {
            lastRussian = rus;
            lastPaused = paused;

            statePillBg.color = paused ? PausePillBg : LivePillBg;
            statePillLabel.color = paused ? PausePillText : LivePillText;
            statePillLabel.SetText(paused ? (rus ? "ПАУЗА" : "PAUSED") : (rus ? "ИДЁТ ИГРА" : "LIVE"));

            titleLabel.SetText(rus ? "СВОБОДНАЯ КАМЕРА" : "FREE CAMERA");
            hintLabel.SetText(rus
                ? "WASD/QE полёт  ·  Shift быстрее  ·  Колесо скорость  ·  P пауза  ·  Tab HUD  ·  F12 снимок  ·  H выход"
                : "WASD/QE Fly  ·  Shift Boost  ·  Wheel Speed  ·  P Pause  ·  Tab HUD  ·  F12 Shot  ·  H Exit");
        }

        if (!Mathf.Approximately(speedScale, lastSpeedScale))
        {
            lastSpeedScale = speedScale;
            speedLabel.SetText(rus ? $"Скорость: {speedScale:0.##}x" : $"Speed: {speedScale:0.##}x");
        }

        if (toastHideAt >= 0f && Time.unscaledTime >= toastHideAt)
        {
            toastHideAt = -1f;
            pendingToastText = null;
            if (toastLabel && toastLabel.gameObject.activeSelf)
                toastLabel.gameObject.SetActive(false);
        }
        else if (!string.IsNullOrEmpty(pendingToastText) && toastLabel && !toastLabel.gameObject.activeSelf)
        {
            toastLabel.SetText(pendingToastText);
            toastLabel.gameObject.SetActive(true);
        }
    }

    static TMP_Text CreateText(Transform parent, string name, TMP_FontAsset font, float size, FontStyles style, Color32 color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        go.transform.SetParent(parent, false);
        var text = go.GetComponent<TextMeshProUGUI>();
        text.raycastTarget = false;
        text.richText = false;
        if (font)
            text.font = font;
        text.fontSize = size;
        text.fontStyle = style;
        text.color = color;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        return text;
    }

    static TMP_FontAsset ResolveFont()
    {
        var font = Resources.Load<TMP_FontAsset>("Fonts & Materials/Roboto-Bold SDF");
        if (font)
            return font;
        return TMP_Settings.defaultFontAsset;
    }
}
