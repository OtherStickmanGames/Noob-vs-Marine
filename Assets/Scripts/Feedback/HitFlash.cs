using UnityEngine;

public sealed class HitFlash : MonoBehaviour
{
    static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    static readonly int Tint = Shader.PropertyToID("_Color");
    SkinnedMeshRenderer[] parts;
    MaterialPropertyBlock flash;
    MaterialPropertyBlock[] original;
    float until;

    void Awake()
    {
        parts = GetComponentsInChildren<SkinnedMeshRenderer>(true);
        original = new MaterialPropertyBlock[parts.Length];
        for (int i = 0; i < parts.Length; i++) original[i] = new MaterialPropertyBlock();
        flash = new MaterialPropertyBlock();
        enabled = false;
    }

    public void Pulse()
    {
        until = Time.time + .065f;
        if (enabled) return;
        enabled = true;
        for (int i = 0; i < parts.Length; i++)
        {
            if (!parts[i]) continue;
            parts[i].GetPropertyBlock(original[i]);
            parts[i].GetPropertyBlock(flash);
            flash.SetColor(BaseColor, Color.white * 3);
            flash.SetColor(Tint, Color.white * 3);
            parts[i].SetPropertyBlock(flash);
        }
    }

    void Update() { if (Time.time >= until) enabled = false; }

    void OnDisable()
    {
        for (int i = 0; i < parts.Length; i++)
            if (parts[i]) parts[i].SetPropertyBlock(original[i].isEmpty ? null : original[i]);
    }
}
