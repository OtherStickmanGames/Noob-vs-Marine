using System.Collections.Generic;
using UnityEngine;
using Surface = BlockImpactSettings.Surface;

internal sealed class BlockImpactAudio
{
    const float MinDistance = 18f;
    const float MaxDistance = 90f;
    const float FadeStartDistance = 62f;

    readonly AudioSource[] voices = new AudioSource[10];
    readonly Dictionary<Surface, int> lastClip = new Dictionary<Surface, int>(9);
    readonly System.Random random = new System.Random(619);
    int next;

    public BlockImpactAudio(Transform parent)
    {
        var pool = new GameObject("Block impact sounds").transform;
        pool.SetParent(parent, false);
        for (int i = 0; i < voices.Length; i++)
        {
            var source = new GameObject("Impact").AddComponent<AudioSource>();
            source.transform.SetParent(pool, false);
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = MinDistance;
            source.maxDistance = MaxDistance;
            voices[i] = source;
        }
    }

    public void Play(Surface surface, Vector3 point, Camera view, bool mine, float gain = 1)
    {
        if (surface == null || !view) return;
        var clips = surface.clips;
        if (clips == null || clips.Length == 0 || surface.volume <= 0) return;
        float distance = Vector3.Distance(view.transform.position, point);
        if (distance >= MaxDistance) return;

        // Keep two voices available for the player even during a large fight.
        int limit = mine ? voices.Length : voices.Length - 2;
        int slot = -1;
        for (int i = 0; i < limit; i++)
        {
            int index = (next + i) % limit;
            if (!voices[index].isPlaying) { slot = index; break; }
        }
        if (slot < 0)
        {
            if (!mine) return;
            slot = next % limit;
        }
        next = (slot + 1) % voices.Length;
        int clip = random.Next(clips.Length);
        if (clips.Length > 1 && lastClip.TryGetValue(surface, out int last) && clip == last)
            clip = (clip + 1 + random.Next(clips.Length - 1)) % clips.Length;
        if (!clips[clip]) return;
        lastClip[surface] = clip;

        var voice = voices[slot];
        voice.Stop();
        voice.transform.position = point;
        voice.clip = clips[clip];
        voice.priority = mine ? 65 : 145;
        voice.volume = Mathf.Clamp01(surface.volume * gain * (mine ? 1f : .78f) * Mathf.InverseLerp(MaxDistance, FadeStartDistance, distance));
        voice.pitch = .93f + (float)random.NextDouble() * .14f;
        voice.Play();
    }
}
