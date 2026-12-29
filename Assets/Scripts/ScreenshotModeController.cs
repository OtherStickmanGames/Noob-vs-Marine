using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// Coordinates free-camera screenshot mode hotkeys, HUD CanvasGroup visibility, and PNG capture.
/// Runs before character/vehicle input controllers so mode transitions take effect immediately.
/// </summary>
[DefaultExecutionOrder(-50)]
public sealed class ScreenshotModeController : MonoBehaviour
{
    private struct HiddenCanvasEntry
    {
        public Canvas Canvas;
        public CanvasGroup Group;
        public float PreviousAlpha;
        public bool PreviousBlocksRaycasts;
        public bool PreviousInteractable;
        public bool AddedGroup;
    }

    private static ScreenshotModeController activeInstance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticInstance()
    {
        activeInstance = null;
    }

    [SerializeField] private KeyCode toggleFreeFlyKey = KeyCode.H;
    [SerializeField] private KeyCode togglePauseKey = KeyCode.P;
    [SerializeField] private KeyCode toggleHudKey = KeyCode.Tab;
    [SerializeField] private KeyCode captureScreenshotKey = KeyCode.F12;

    private readonly List<HiddenCanvasEntry> hiddenCanvases = new List<HiddenCanvasEntry>(4);
    private ScreenshotModeHud hud;
    private int filenameSequence;
    private bool hudHiddenApplied;

    public string LastCapturedPath { get; private set; }

    public static void SyncDynamicCanvases()
    {
        if (activeInstance && GameManager.ShouldHideHud)
            activeInstance.HideVisibleOverlayCanvases();
    }

    private void Awake()
    {
        activeInstance = this;
        EnsureHud();
    }

    private void OnEnable()
    {
        activeInstance = this;
        GameManager.OnHudVisibilityChanged += ApplyHiddenCanvases;
        ApplyHiddenCanvases(GameManager.ShouldHideHud);
    }

    private void OnDisable()
    {
        if (activeInstance == this)
            activeInstance = null;
        GameManager.OnHudVisibilityChanged -= ApplyHiddenCanvases;
        ApplyHiddenCanvases(false);
    }

    private void OnDestroy()
    {
        if (activeInstance == this)
            activeInstance = null;
        ApplyHiddenCanvases(false);
    }

    private void Update()
    {
#if UNITY_EDITOR || !UNITY_WEBGL
        var game = GameManager.Single;
        if (!game)
            return;

        if (!GameManager.IsSettingsMenuOpen)
        {
            if (Input.GetKeyDown(toggleFreeFlyKey))
            {
                game.ToggleFreeFlyActive();
            }
            else if (GameManager.IsFreeFlyActive)
            {
                if (Input.GetKeyDown(togglePauseKey))
                    game.ToggleFreeFlyPaused();

                if (Input.GetKeyDown(toggleHudKey))
                    game.ToggleFreeFlyHudHidden();
            }
        }

        if (Input.GetKeyDown(captureScreenshotKey))
        {
            CaptureScreenshot();
        }
#endif
    }

    /// <summary>
    /// Hides or restores active non-world-space Canvases via CanvasGroup so Graphic.canvas stays valid.
    /// </summary>
    public void ApplyHiddenCanvases(bool hideHud)
    {
        if (hideHud == hudHiddenApplied)
        {
            if (hideHud)
                HideVisibleOverlayCanvases();
            else if (hiddenCanvases.Count > 0)
                RestoreHiddenCanvases();
            return;
        }

        hudHiddenApplied = hideHud;
        if (hideHud)
        {
            RestoreHiddenCanvases();
            HideVisibleOverlayCanvases();
        }
        else
        {
            RestoreHiddenCanvases();
        }

        EnsureHud();
        if (hud)
            hud.RefreshImmediate();
    }

    private void HideVisibleOverlayCanvases()
    {
        var canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < canvases.Length; i++)
        {
            var canvas = canvases[i];
            if (!canvas || !canvas.enabled || !canvas.isRootCanvas || canvas.renderMode == RenderMode.WorldSpace)
                continue;

            if (ContainsCanvas(canvas))
                continue;

            var group = canvas.GetComponent<CanvasGroup>();
            bool addedGroup = false;
            if (!group)
            {
                group = canvas.gameObject.AddComponent<CanvasGroup>();
                addedGroup = true;
            }

            hiddenCanvases.Add(new HiddenCanvasEntry
            {
                Canvas = canvas,
                Group = group,
                PreviousAlpha = group.alpha,
                PreviousBlocksRaycasts = group.blocksRaycasts,
                PreviousInteractable = group.interactable,
                AddedGroup = addedGroup
            });

            group.alpha = 0f;
            group.blocksRaycasts = false;
            group.interactable = false;
        }
    }

    private bool ContainsCanvas(Canvas canvas)
    {
        for (int i = 0; i < hiddenCanvases.Count; i++)
        {
            if (hiddenCanvases[i].Canvas == canvas)
                return true;
        }
        return false;
    }

    private void RestoreHiddenCanvases()
    {
        for (int i = 0; i < hiddenCanvases.Count; i++)
        {
            var entry = hiddenCanvases[i];
            if (!entry.Group)
                continue;

            if (entry.AddedGroup)
            {
                if (Application.isPlaying)
                    Destroy(entry.Group);
                else
                    DestroyImmediate(entry.Group);
            }
            else
            {
                entry.Group.alpha = entry.PreviousAlpha;
                entry.Group.blocksRaycasts = entry.PreviousBlocksRaycasts;
                entry.Group.interactable = entry.PreviousInteractable;
            }
        }
        hiddenCanvases.Clear();
    }

    public string CaptureScreenshot()
    {
        string directory = ResolveWritableScreenshotDirectory();
        if (string.IsNullOrEmpty(directory))
            return null;

        string fullPath = BuildUniqueScreenshotPath(directory, DateTime.Now, ref filenameSequence);
        ScreenCapture.CaptureScreenshot(fullPath);
        LastCapturedPath = fullPath;
        Debug.Log($"[ScreenshotMode] Saved PNG: {fullPath}");

        if (GameManager.IsFreeFlyActive && !GameManager.IsFreeFlyHudHidden)
            StartCoroutine(NotifyAfterCapture(Path.GetFileName(fullPath)));

        return fullPath;
    }

    public static string GetPreferredScreenshotDirectory()
    {
#if UNITY_EDITOR
        return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots"));
#else
        string appDir = Path.GetDirectoryName(Application.dataPath);
        if (!string.IsNullOrEmpty(appDir))
            return Path.Combine(appDir, "Screenshots");
        return Path.Combine(Application.persistentDataPath, "Screenshots");
#endif
    }

    public static string BuildUniqueScreenshotPath(string directory, DateTime timestamp, ref int sequence)
    {
        string stem = $"Screenshot_{timestamp:yyyy-MM-dd_HH-mm-ss}_{timestamp.Millisecond:D3}";
        string path = Path.Combine(directory, $"{stem}.png");
        while (File.Exists(path))
        {
            sequence++;
            path = Path.Combine(directory, $"{stem}_{sequence:D2}.png");
        }
        return path;
    }

    private string ResolveWritableScreenshotDirectory()
    {
        string preferred = GetPreferredScreenshotDirectory();
        if (TryEnsureDirectory(preferred))
            return preferred;

        string fallback = Path.Combine(Application.persistentDataPath, "Screenshots");
        if (TryEnsureDirectory(fallback))
            return fallback;

        Debug.LogWarning("[ScreenshotMode] Failed to create screenshots directory.");
        return null;
    }

    private static bool TryEnsureDirectory(string path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[ScreenshotMode] Cannot create directory '{path}': {ex.Message}");
            return false;
        }
    }

    private void EnsureHud()
    {
        if (!hud)
            hud = ScreenshotModeHud.AttachToUiCanvas();
    }

    private IEnumerator NotifyAfterCapture(string fileName)
    {
        // Wait one frame so ScreenCapture completes before the toast renders.
        yield return null;
        EnsureHud();
        if (hud)
            hud.ShowSavedNotification(fileName);
    }
}
