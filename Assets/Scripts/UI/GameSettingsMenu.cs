using Legacy.Voxel;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed class GameSettingsMenu : MonoBehaviour
{
    public static event System.Action<bool> OnSettingsMenuToggled;
    public static event System.Action OnRespawnClicked;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetAnalyticsEvents()
    {
        OnSettingsMenuToggled = null;
        OnRespawnClicked = null;
    }

    private const string ShowFpsKey = "Legacy.Settings.FpsCounter";

    [SerializeField] private GameObject panel;
    [SerializeField] private Button openButton;
    [SerializeField] private Button closeButton;

    [Header("FPS")]
    [SerializeField] private GameObject fpsBadge;
    [SerializeField] private Toggle fpsToggle;
    [SerializeField] private Image fpsTrack;
    [SerializeField] private RectTransform fpsThumb;
    [SerializeField] private TMP_Text fpsState;
    [SerializeField] private Color fpsOnColor = new Color32(119, 198, 177, 255);
    [SerializeField] private Color fpsOffColor = new Color32(62, 78, 90, 255);

    private GameObject previousSelection;
    private GameManager pausedGame;
    private bool listenersBound;

    private void OnEnable()
    {
        if (!panel || !openButton || !closeButton || !fpsToggle || !fpsTrack || !fpsThumb || !fpsState)
        {
            enabled = false;
            return;
        }

        BuildEffectRows();
        bool showFps = PlayerPrefs.GetInt(ShowFpsKey, 0) != 0;
        fpsToggle.SetIsOnWithoutNotify(showFps);
        ApplyFps(showFps);

        openButton.onClick.AddListener(Open);
        closeButton.onClick.AddListener(Close);
        fpsToggle.onValueChanged.AddListener(SaveFps);
        listenersBound = true;
        RefreshOpenButton();
    }

    private void OnDisable()
    {
        if (!listenersBound)
            return;

        Close();
        openButton.onClick.RemoveListener(Open);
        closeButton.onClick.RemoveListener(Close);
        fpsToggle.onValueChanged.RemoveListener(SaveFps);
        listenersBound = false;
    }

    private void Update()
    {
        if (!Input.GetKeyDown(KeyCode.Escape))
            return;

        if (panel.activeSelf)
            Close();
        else
            Open();
    }

    private void LateUpdate()
    {
        RefreshOpenButton();
    }

    private void RefreshOpenButton()
    {
        bool canShow = !panel.activeSelf && Cursor.lockState != CursorLockMode.Locked;
        if (openButton.gameObject.activeSelf != canShow)
            openButton.gameObject.SetActive(canShow);
    }

    public void Open()
    {
        if (!listenersBound || panel.activeSelf)
            return;

        pausedGame = GameManager.Single;
        if (pausedGame)
            pausedGame.SetSettingsMenuOpen(true);

        var eventSystem = EventSystem.current;
        previousSelection = eventSystem ? eventSystem.currentSelectedGameObject : null;
        ShowRespawn(pausedGame && pausedGame.CanRespawnPlayer);
        panel.SetActive(true);
        RefreshOpenButton();
        if (eventSystem)
            eventSystem.SetSelectedGameObject(fpsToggle.gameObject);
        OnSettingsMenuToggled?.Invoke(true);
    }

    public void Close()
    {
        if (!listenersBound || !panel.activeSelf)
            return;

        panel.SetActive(false);
        if (pausedGame)
            pausedGame.SetSettingsMenuOpen(false);
        pausedGame = null;
        RefreshOpenButton();
        OnSettingsMenuToggled?.Invoke(false);

        var eventSystem = EventSystem.current;
        if (eventSystem)
        {
            GameObject selection = previousSelection && previousSelection.activeInHierarchy ? previousSelection : null;
            eventSystem.SetSelectedGameObject(selection);
        }
        previousSelection = null;
    }

    static readonly string[] Levels = { "Авто", "Низкое", "Среднее", "Высокое" };
    Toggle shakeRow, qualityRow, drawDistanceRow;
    TMP_Text qualityValue, drawDistanceValue;
    Button respawnButton;
    Vector2 closeAnchorMin, closeAnchorMax, closeSize;

    void BuildEffectRows()
    {
        ShotFeedback.ReadSettings();
        ChunkDrawDistanceSettings.ReadSettings();

        if (shakeRow)
        {
            ShowQuality();
            ShowDrawDistance();
            return;
        }

        shakeRow = Row("Shake", "Тряска камеры");
        shakeRow.SetIsOnWithoutNotify(ShotFeedback.Shake);
        SetShake(ShotFeedback.Shake, false);
        shakeRow.onValueChanged.AddListener(on => SetShake(on, true));

        qualityRow = CreateCycleRow("Effects", "Эффекты", out qualityValue);
        ShowQuality();
        qualityRow.onValueChanged.AddListener(_ =>
        {
            Save(ShotFeedback.QualityKey, (ShotFeedback.Quality + 1) % Levels.Length);
            ShowQuality();
        });

        drawDistanceRow = CreateCycleRow("DrawDistance", "Прорисовка", out drawDistanceValue);
        ShowDrawDistance();
        drawDistanceRow.onValueChanged.AddListener(_ =>
        {
            int next = (ChunkDrawDistanceSettings.ModeIndex + 1) % ChunkDrawDistanceSettings.LevelLabels.Length;
            ChunkDrawDistanceSettings.SaveMode(next);
            if (WorldGeneratorInit.Inst != null)
                WorldGeneratorInit.Inst.RefreshDrawDistance();
            ShowDrawDistance();
        });

        Link(fpsToggle, null, shakeRow);
        Link(shakeRow, fpsToggle, qualityRow);
        Link(qualityRow, shakeRow, drawDistanceRow);
        Link(drawDistanceRow, qualityRow, closeButton);
        Link(closeButton, drawDistanceRow, null);
        BuildRespawnButton();
    }

    void BuildRespawnButton()
    {
        var close = (RectTransform)closeButton.transform;
        closeAnchorMin = close.anchorMin;
        closeAnchorMax = close.anchorMax;
        closeSize = close.sizeDelta;

        respawnButton = Instantiate(closeButton, close.parent);
        respawnButton.name = "Respawn";
        var label = respawnButton.transform.Find("Label").GetComponent<TMP_Text>();
        label.enableAutoSizing = true;
        label.fontSizeMin = 26f;
        label.alignment = TextAlignmentOptions.Capline;
        label.SetText("ВОЗРОДИТЬСЯ");
        respawnButton.onClick.AddListener(Respawn);
        PlaceInFooter((RectTransform)respawnButton.transform, 0.09f, 0.57f);

        respawnButton.navigation = new Navigation
        {
            mode = Navigation.Mode.Explicit, selectOnUp = drawDistanceRow, selectOnRight = closeButton
        };
        closeButton.navigation = new Navigation
        {
            mode = Navigation.Mode.Explicit, selectOnUp = drawDistanceRow, selectOnLeft = respawnButton
        };
    }

    // The respawn button shares the footer with the close button, which is centered when alone.
    void ShowRespawn(bool show)
    {
        respawnButton.gameObject.SetActive(show);
        var close = (RectTransform)closeButton.transform;
        if (show)
        {
            PlaceInFooter(close, 0.59f, 0.91f);
            return;
        }

        close.anchorMin = closeAnchorMin;
        close.anchorMax = closeAnchorMax;
        close.sizeDelta = closeSize;
    }

    static void PlaceInFooter(RectTransform button, float left, float right)
    {
        button.anchorMin = new Vector2(left, button.anchorMin.y);
        button.anchorMax = new Vector2(right, button.anchorMax.y);
        button.sizeDelta = new Vector2(0f, button.sizeDelta.y);
    }

    void Respawn()
    {
        OnRespawnClicked?.Invoke();
        Close();
        if (GameManager.Single)
            GameManager.Single.RespawnPlayer();
    }

    Toggle CreateCycleRow(string rowName, string label, out TMP_Text valueText)
    {
        Toggle row = Row(rowName, label);
        row.transform.Find("Track").gameObject.SetActive(false);
        valueText = row.transform.Find("State").GetComponent<TMP_Text>();
        valueText.rectTransform.anchorMin = new Vector2(0.53f, 0f);
        valueText.rectTransform.anchorMax = Vector2.one;
        valueText.rectTransform.offsetMin = new Vector2(0f, 8f);
        valueText.rectTransform.offsetMax = new Vector2(-25f, -8f);
        valueText.color = fpsOnColor;
        valueText.alignment = TextAlignmentOptions.MidlineRight;
        return row;
    }

    void ShowQuality() => qualityValue.SetText("<  " + Levels[ShotFeedback.Quality] + "  >");

    void ShowDrawDistance() =>
        drawDistanceValue.SetText("<  " + ChunkDrawDistanceSettings.LevelLabels[ChunkDrawDistanceSettings.ModeIndex] + "  >");

    Toggle Row(string rowName, string label)
    {
        var row = Instantiate(fpsToggle, fpsToggle.transform.parent);
        row.name = rowName;
        row.transform.Find("Label").GetComponent<TMP_Text>().SetText(label);
        return row;
    }

    static void Link(Selectable item, Selectable up, Selectable down)
    {
        item.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = up, selectOnDown = down };
    }

    static void Save(string key, int value)
    {
        PlayerPrefs.SetInt(key, value);
        PlayerPrefs.Save();
        ShotFeedback.ReadSettings();
    }

    void SetShake(bool on, bool save)
    {
        if (save) Save(ShotFeedback.ShakeKey, on ? 1 : 0);
        var track = shakeRow.transform.Find("Track").GetComponent<Image>();
        var thumb = (RectTransform)track.transform.Find("Thumb");
        var state = shakeRow.transform.Find("State").GetComponent<TMP_Text>();
        StyleSwitch(on, track, thumb, state);
    }

    private void SaveFps(bool show)
    {
        ApplyFps(show);
        PlayerPrefs.SetInt(ShowFpsKey, show ? 1 : 0);
        PlayerPrefs.Save();
    }

    private void ApplyFps(bool show)
    {
        if (fpsBadge)
            fpsBadge.SetActive(show);

        StyleSwitch(show, fpsTrack, fpsThumb, fpsState);
    }

    void StyleSwitch(bool show, Image fpsTrack, RectTransform fpsThumb, TMP_Text fpsState)
    {
        fpsTrack.color = show ? fpsOnColor : fpsOffColor;
        Vector2 thumbAnchor = new Vector2(show ? 1f : 0f, 0.5f);
        fpsThumb.anchorMin = thumbAnchor;
        fpsThumb.anchorMax = thumbAnchor;
        float inset = fpsTrack.rectTransform.sizeDelta.y * 0.5f;
        fpsThumb.anchoredPosition = new Vector2(show ? -inset : inset, 0f);
        fpsState.SetText(show ? "Вкл" : "Выкл");
    }
}
