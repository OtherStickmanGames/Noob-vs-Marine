using System.Collections.Generic;
using UnityEngine;
using Surface = BlockImpactSettings.Surface;

internal sealed class BlockImpactAudio
{
    const float MinDistance = 18f;
    const float MaxDistance = 90f;
    const float FadeStartDistance = 62f;

    // Distance is heard in the character of the sound, not only in its volume.
    static readonly (float distance, float cutoff, float echo)[] Ranges = { (14f, 5500f, .22f), (32f, 3000f, .42f) };

    readonly AudioSource[] voices = new AudioSource[10];
    readonly Dictionary<Surface, int> lastClip = new Dictionary<Surface, int>(9);
    readonly Dictionary<AudioClip, AudioClip>[] distant =
        { new Dictionary<AudioClip, AudioClip>(27), new Dictionary<AudioClip, AudioClip>(27) };
    readonly Queue<AudioClip> pending = new Queue<AudioClip>(27);
    readonly System.Random random = new System.Random(619);
    int next;

    public BlockImpactAudio(Transform parent, BlockImpactSettings materials)
    {
        if (materials)
            foreach (var surface in new[] { materials.stone, materials.metal, materials.wood, materials.sand, materials.soil,
                         materials.sandstone, materials.snow, materials.ice, materials.indestructible })
                foreach (var clip in surface.clips)
                    if (clip && !pending.Contains(clip)) pending.Enqueue(clip);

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

    /// <summary>Prepares one recording per call, so the work ends long before the player joins the match.</summary>
    public void Prepare()
    {
        if (pending.Count == 0) return;
        var clip = pending.Dequeue();
        if (clip.loadState == AudioDataLoadState.Loading)
        {
            pending.Enqueue(clip);
            return;
        }
        if (clip.loadState != AudioDataLoadState.Loaded) return;
        for (int i = 0; i < Ranges.Length; i++)
        {
            var baked = DistantImpact.Bake(clip, Ranges[i].cutoff, Ranges[i].echo);
            if (baked) distant[i][clip] = baked;
        }
    }

    AudioClip Heard(AudioClip clip, float distance)
    {
        for (int i = Ranges.Length - 1; i >= 0; i--)
            if (distance >= Ranges[i].distance && distant[i].TryGetValue(clip, out var baked)) return baked;
        return clip;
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
        voice.clip = Heard(clips[clip], distance);
        voice.priority = mine ? 65 : 145;
        voice.volume = Mathf.Clamp01(surface.volume * gain * (mine ? 1f : .78f) * Mathf.InverseLerp(MaxDistance, FadeStartDistance, distance));
        voice.pitch = .93f + (float)random.NextDouble() * .14f;
        voice.Play();
    }
}
