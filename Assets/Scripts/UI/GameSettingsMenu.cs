using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed class GameSettingsMenu : MonoBehaviour
{
    private const string ShowFpsKey = "Legacy.Settings.ShowFps";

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
        bool showFps = PlayerPrefs.GetInt(ShowFpsKey, 1) != 0;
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
        panel.SetActive(true);
        RefreshOpenButton();
        if (eventSystem)
            eventSystem.SetSelectedGameObject(fpsToggle.gameObject);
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

        var eventSystem = EventSystem.current;
        if (eventSystem)
        {
            GameObject selection = previousSelection && previousSelection.activeInHierarchy ? previousSelection : null;
            eventSystem.SetSelectedGameObject(selection);
        }
        previousSelection = null;
    }

    static readonly string[] Levels = { "Авто", "Низкое", "Среднее", "Высокое" };
    Toggle shakeRow, qualityRow;
    TMP_Text qualityValue;

    void BuildEffectRows()
    {
        if (shakeRow) return;
        ShotFeedback.ReadSettings();

        shakeRow = Row("Shake", "Тряска камеры");
        shakeRow.SetIsOnWithoutNotify(ShotFeedback.Shake);
        SetShake(ShotFeedback.Shake, false);
        shakeRow.onValueChanged.AddListener(on => SetShake(on, true));

        qualityRow = Row("Effects", "Эффекты");
        qualityRow.transform.Find("Track").gameObject.SetActive(false);
        qualityValue = qualityRow.transform.Find("State").GetComponent<TMP_Text>();
        qualityValue.rectTransform.anchorMin = new Vector2(0.53f, 0f);
        qualityValue.rectTransform.anchorMax = Vector2.one;
        qualityValue.rectTransform.offsetMin = new Vector2(0f, 8f);
        qualityValue.rectTransform.offsetMax = new Vector2(-25f, -8f);
        qualityValue.color = fpsOnColor;
        qualityValue.alignment = TextAlignmentOptions.MidlineRight;
        ShowQuality();
        qualityRow.onValueChanged.AddListener(_ =>
        {
            Save(ShotFeedback.QualityKey, (ShotFeedback.Quality + 1) % Levels.Length);
            ShowQuality();
        });

        Link(fpsToggle, null, shakeRow);
        Link(shakeRow, fpsToggle, qualityRow);
        Link(qualityRow, shakeRow, closeButton);
        Link(closeButton, qualityRow, null);
    }

    void ShowQuality() => qualityValue.SetText("<  " + Levels[ShotFeedback.Quality] + "  >");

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
