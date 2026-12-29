using LeTai.Asset.TranslucentImage;
using UnityEngine;
using UnityEngine.UI;
using Legacy.Vehicles;

[DefaultExecutionOrder(200)] // Check the displayed aim after CinemachineBrain moves the camera.
public sealed class ShotHud : MonoBehaviour
{
    readonly Image[] arms = new Image[4];
    readonly Color[] restColors = new Color[4];
    readonly float[] restBlending = new float[4];
    readonly Vector2[] rest = new Vector2[4];
    readonly Image[] marker = new Image[4];
    RaycastHit[] aimHits = new RaycastHit[16];
    Color? aimTint;
    AudioSource audioSource;
    AudioClip hit, finish;
    float fired = -1, confirmed = -1;
    bool eliminated;
    AimBlur blur;

    void Awake()
    {
        for (int i = 0; i < 4; i++)
        {
            arms[i] = transform.GetChild(i).GetComponent<Image>();
            rest[i] = arms[i].rectTransform.anchoredPosition;
            restColors[i] = arms[i].color;
            if (arms[i] is TranslucentImage glass)
                restBlending[i] = glass.spriteBlending;
            var line = new GameObject("Confirm", typeof(RectTransform), typeof(Image));
            line.transform.SetParent(transform, false);
            marker[i] = line.GetComponent<Image>();
            marker[i].raycastTarget = false;
            marker[i].rectTransform.sizeDelta = new Vector2(14, 4);
            line.transform.localRotation = Quaternion.Euler(0, 0, 45 + i * 90);
            marker[i].enabled = false;
        }
        if (arms[0] is TranslucentImage arm) blur = new AimBlur(arm);
        audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.spatialBlend = 0;
        audioSource.priority = 25;
        hit = Tone(false);
        finish = Tone(true);
    }

    static AudioClip Tone(bool kill)
    {
        const int hz = 44100;
        var data = new float[kill ? 8820 : 3528];
        for (int i = 0; i < data.Length; i++)
        {
            float t = i / (float)hz;
            float phase = 2 * Mathf.PI * t;
            float tick = Mathf.Sin(phase * 1280) + .52f * Mathf.Sin(phase * 2040);
            float ring = kill ? Mathf.Sin(phase * 1710) * Mathf.Exp(-26*t) : 0;
            data[i] = Mathf.Min(1, t * 1000) * (.42f * tick * Mathf.Exp(-85*t) + .32f * ring);
        }
        var clip = AudioClip.Create(kill ? "Elimination" : "Hit", data.Length, 1, hz, false);
        clip.SetData(data, 0);
        return clip;
    }

    public void Kick() => fired = Time.time;
    public void Confirm(bool kill)
    {
        if (!isActiveAndEnabled) return;
        confirmed = Time.time;
        eliminated = kill;
        audioSource.PlayOneShot(kill ? finish : hit, .65f);
    }

    Color? GetAimTint()
    {
        var game = GameManager.Single;
        if (!game || !game.player || !game.MainCamera || GameManager.IsPlayerInputBlocked)
            return null;

        var player = game.player.Character;
        if (!player || player.IsAnig) return null;

        // Use the actual HUD center, independent of random shot spread.
        var ray = game.MainCamera.ScreenPointToRay(transform.position);
        float range = game.MainCamera.farClipPlane;
        int count;
        while ((count = Physics.RaycastNonAlloc(ray, aimHits, range,
                   Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) == aimHits.Length)
            System.Array.Resize(ref aimHits, aimHits.Length * 2);

        // Hits are unordered. Ignore the local crew throughout the seat transition.
        Collider nearest = null;
        float distance = float.PositiveInfinity;
        var seat = VehicleSeat.For(player);
        var ownCraft = seat ? seat.GetComponent<SkatCraft>() : null;
        for (int i = 0; i < count; i++)
        {
            var hit = aimHits[i];
            if (hit.distance >= distance || hit.collider.transform.IsChildOf(player.transform)) continue;
            if (ownCraft && ownCraft.IsCrewCollider(hit.collider.transform)) continue;
            if (DroppedWeapon.IsDroppedWeaponCollider(hit.collider)) continue;
            nearest = hit.collider;
            distance = hit.distance;
        }

        var target = nearest ? nearest.GetComponentInParent<Character>() : null;
        if (!target || target.IsAnig || target.team == Character.Team.None) return null;
        if (SkatFleet.Trace(ray.origin, ray.GetPoint(distance), ownCraft, out _)) return null;
        return target.team == player.team ? Color.green : Color.red;
    }

    void LateUpdate()
    {
        var tint = GetAimTint();
        if (tint == aimTint) return;
        aimTint = tint;
        for (int i = 0; i < arms.Length; i++)
        {
            arms[i].color = tint ?? restColors[i];
            if (arms[i] is TranslucentImage glass)
                glass.spriteBlending = tint.HasValue ? 1f : restBlending[i];
        }
    }

    void OnDisable() => blur?.Restore();

    void Update()
    {
        if (GameManager.ShouldHideHud)
        {
            blur?.Restore();
            return;
        }
        blur?.Update();
        float kick = Mathf.Clamp01(1 - (Time.time - fired) / .16f);
        float fade = Mathf.Clamp01(1 - (Time.time - confirmed) / (eliminated ? .31f : .18f));
        Color color = eliminated ? new Color(1,.19f,.12f) : Color.white;
        color.a = Mathf.Min(1, fade * 2);
        for (int i = 0; i < 4; i++)
        {
            arms[i].rectTransform.anchoredPosition = rest[i] * (1 + .38f * kick * kick);
            var line = marker[i];
            line.enabled = fade > 0;
            if (fade <= 0) continue;
            line.color = color;
            line.rectTransform.anchoredPosition = line.transform.localRotation * Vector3.right * (16 + 12 * fade * fade);
        }
    }

    void OnDestroy()
    {
        blur?.Dispose();
        Destroy(hit);
        Destroy(finish);
    }
}
