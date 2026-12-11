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

        bool showFps = PlayerPrefs.GetInt(ShowFpsKey, 1) != 0;
        fpsToggle.SetIsOnWithoutNotify(showFps);
        ApplyFps(showFps);

        openButton.onClick.AddListener(Open);
        closeButton.onClick.AddListener(Close);
        fpsToggle.onValueChanged.AddListener(SaveFps);
        listenersBound = true;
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

    public void Open()
    {
        if (!listenersBound || panel.activeSelf)
            return;

        pausedGame = GameManager.Single;
        if (pausedGame)
            pausedGame.SetSettingsMenuOpen(true);

        var eventSystem = EventSystem.current;
        previousSelection = eventSystem ? eventSystem.currentSelectedGameObject : null;
        openButton.gameObject.SetActive(false);
        panel.SetActive(true);
        if (eventSystem)
            eventSystem.SetSelectedGameObject(fpsToggle.gameObject);
    }

    public void Close()
    {
        if (!listenersBound || !panel.activeSelf)
            return;

        panel.SetActive(false);
        openButton.gameObject.SetActive(true);
        if (pausedGame)
            pausedGame.SetSettingsMenuOpen(false);
        pausedGame = null;

        var eventSystem = EventSystem.current;
        if (eventSystem)
        {
            GameObject selection = previousSelection && previousSelection.activeInHierarchy ? previousSelection : null;
            eventSystem.SetSelectedGameObject(selection);
        }
        previousSelection = null;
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

        fpsTrack.color = show ? fpsOnColor : fpsOffColor;
        Vector2 thumbAnchor = new Vector2(show ? 1f : 0f, 0.5f);
        fpsThumb.anchorMin = thumbAnchor;
        fpsThumb.anchorMax = thumbAnchor;
        float inset = fpsTrack.rectTransform.sizeDelta.y * 0.5f;
        fpsThumb.anchoredPosition = new Vector2(show ? -inset : inset, 0f);
        fpsState.SetText(show ? "Вкл" : "Выкл");
    }
}
