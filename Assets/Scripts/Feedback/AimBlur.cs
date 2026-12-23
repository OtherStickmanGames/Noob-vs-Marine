using LeTai.Asset.TranslucentImage;
using UnityEngine;

// The four arms share the camera's blur texture with full-screen menu panels.
internal sealed class AimBlur
{
    readonly TranslucentImageSource source;
    readonly TranslucentImage[] consumers;
    readonly RectTransform aim;
    readonly Camera camera;
    readonly Canvas canvas;
    readonly Rect original;
    readonly ScalableBlurConfig full, cropped;
    bool active;
    Vector2Int lastSize;
    Vector2Int lastCenter;
    float lastScale;

    public AimBlur(TranslucentImage arm)
    {
        source = arm.source;
        if (!source || source.BlurConfig is not ScalableBlurConfig config) return;
        camera = source.GetComponent<Camera>();
        aim = (RectTransform)arm.transform.parent;
        canvas = arm.GetComponentInParent<Canvas>(true).rootCanvas;
        if (!camera || canvas.renderMode != RenderMode.ScreenSpaceOverlay) return;
        original = source.BlurRegion;
        if (original != new Rect(0, 0, 1, 1) || source.Downsample != 0) return;
        consumers = canvas.GetComponentsInChildren<TranslucentImage>(true);
        full = config;
        cropped = Object.Instantiate(full);
    }

    public void Update()
    {
        if (!cropped || !source || !camera) return;
        foreach (var image in consumers)
        {
            if (image && image.isActiveAndEnabled && image.source == source && image.transform.parent != aim)
            {
                Restore();
                return;
            }
        }

        var size = new Vector2Int(camera.pixelWidth, camera.pixelHeight);
        if (size.x < 1 || size.y < 1) return;
        float scale = canvas.scaleFactor;
        // UI.Update positions the reticle above screen center. Use its actual
        // overlay coordinates, not the camera's optical axis.
        var center = Vector2Int.RoundToInt((Vector2)aim.position - camera.pixelRect.position);
        if (active && lastSize == size && lastScale == scale && lastCenter == center) return;
        lastSize = size;
        lastCenter = center;
        lastScale = scale;

        // Allow 57 canvas units for fully kicked arms, then
        // pad the multi-pass filter and align the crop to the downsample grid.
        float resolution = Mathf.Clamp(Mathf.Min(size.x, size.y) / 1080f, .5f, 2f);
        int half = Mathf.CeilToInt(60 * scale + 64 * resolution);
        int side = (2 * half + 14) / 8 * 8;
        int x = Mathf.Clamp((center.x - half) / 8 * 8, 0, Mathf.Max(0, size.x - side));
        int y = Mathf.Clamp((center.y - half) / 8 * 8, 0, Mathf.Max(0, size.y - side));
        float w = Mathf.Min(side, size.x) / (float)size.x;
        float h = Mathf.Min(side, size.y) / (float)size.y;
        // ScalableBlur.ScaleWithResolution uses target dimensions * crop fraction.
        float local = Mathf.Clamp(Mathf.Min(size.x * w * w, size.y * h * h) / 1080f, .5f, 2f);
        cropped.Radius = full.Radius * resolution / local;
        if (!active) source.BlurConfig = cropped;
        active = true;
        SetRegion(new Rect(x / (float)size.x, y / (float)size.y, w, h), size);
    }

    void SetRegion(Rect region, Vector2Int size)
    {
        source.BlurRegion = region;
        // Bind the new texture before TranslucentImage.LateUpdate samples it.
        if (size.x > 0 && size.y > 0) source.ReallocateBlurTexIfNeeded(size);
    }

    public void Restore()
    {
        if (!active) return;
        active = false;
        if (!source || !camera) return;
        source.BlurConfig = full;
        SetRegion(original, new Vector2Int(camera.pixelWidth, camera.pixelHeight));
    }

    public void Dispose()
    {
        Restore();
        if (cropped) Object.Destroy(cropped);
    }
}
