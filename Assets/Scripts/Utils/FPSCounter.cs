using TMPro;
using UnityEngine;

[RequireComponent(typeof(TextMeshProUGUI))]
public class FPSCounter : MonoBehaviour
{
    private const float SampleInterval = 0.5f;

    [SerializeField] private string displayFormat = "{0} FPS";

    private TextMeshProUGUI label;
    private string initialText;
    private float sampleDuration;
    private int frameCount;
    private int? currentFps;

    public int FPS => currentFps.GetValueOrDefault();

    private void Awake()
    {
        label = GetComponent<TextMeshProUGUI>();
        initialText = label.text;
    }

    private void OnEnable()
    {
        sampleDuration = 0f;
        frameCount = 0;
        currentFps = null;
        label.SetText(initialText);
    }

    private void Update()
    {
        sampleDuration += Time.unscaledDeltaTime;
        frameCount++;
        if (sampleDuration < SampleInterval)
            return;

        int fps = Mathf.RoundToInt(frameCount / sampleDuration);
        sampleDuration = 0f;
        frameCount = 0;

        if (fps == currentFps)
            return;

        currentFps = fps;
        label.SetText(displayFormat, fps);
    }
}
