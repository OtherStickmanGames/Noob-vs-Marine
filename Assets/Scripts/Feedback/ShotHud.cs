using UnityEngine;
using UnityEngine.UI;

public sealed class ShotHud : MonoBehaviour
{
    readonly RectTransform[] arms = new RectTransform[4];
    readonly Vector2[] rest = new Vector2[4];
    readonly Image[] marker = new Image[4];
    AudioSource audioSource;
    AudioClip hit, finish;
    float fired = -1, confirmed = -1;
    bool eliminated;

    void Awake()
    {
        for (int i = 0; i < 4; i++)
        {
            arms[i] = (RectTransform)transform.GetChild(i);
            rest[i] = arms[i].anchoredPosition;
            var line = new GameObject("Confirm", typeof(RectTransform), typeof(Image));
            line.transform.SetParent(transform, false);
            marker[i] = line.GetComponent<Image>();
            marker[i].raycastTarget = false;
            marker[i].rectTransform.sizeDelta = new Vector2(14, 4);
            line.transform.localRotation = Quaternion.Euler(0, 0, 45 + i * 90);
            marker[i].enabled = false;
        }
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

    void Update()
    {
        float kick = Mathf.Clamp01(1 - (Time.time - fired) / .16f);
        float fade = Mathf.Clamp01(1 - (Time.time - confirmed) / (eliminated ? .31f : .18f));
        Color color = eliminated ? new Color(1,.19f,.12f) : Color.white;
        color.a = Mathf.Min(1, fade * 2);
        for (int i = 0; i < 4; i++)
        {
            arms[i].anchoredPosition = rest[i] * (1 + .38f * kick * kick);
            var line = marker[i];
            line.enabled = fade > 0;
            if (fade <= 0) continue;
            line.color = color;
            line.rectTransform.anchoredPosition = line.transform.localRotation * Vector3.right * (16 + 12 * fade * fade);
        }
    }

    void OnDestroy()
    {
        Destroy(hit);
        Destroy(finish);
    }
}
