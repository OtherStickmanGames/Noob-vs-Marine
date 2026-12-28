using UnityEngine;

/// <summary>
/// Turns a close recording of an impact into the same impact heard from afar: softer highs and an echo of
/// the terrain, with the perceived loudness of the original. Baked, because audio filters do not work in WebGL.
/// </summary>
internal static class DistantImpact
{
    static readonly float[] EchoTimes = { .023f, .037f, .053f, .071f, .097f, .127f, .163f, .211f };
    const float Tail = .22f;
    const float Knee = .7f;
    const float Margin = 1.09f; // Never quieter than the original.

    public static AudioClip Bake(AudioClip clip, float cutoff, float echo)
    {
        int rate = clip.frequency;
        var dry = new float[clip.samples];
        if (clip.channels != 1 || !clip.GetData(dry, 0)) return null;

        var wet = new float[dry.Length + Mathf.RoundToInt(Tail * rate)];
        float follow = Follow(cutoff, rate), first = 0, second = 0;
        for (int i = 0; i < dry.Length; i++)
        {
            first += (dry[i] - first) * follow;
            second += (first - second) * follow;
            wet[i] = second;
        }
        var direct = (float[])wet.Clone();
        for (int e = 0; e < EchoTimes.Length; e++)
        {
            int delay = Mathf.RoundToInt(EchoTimes[e] * rate);
            float gain = echo * Mathf.Exp(-9f * EchoTimes[e]) * (e % 2 == 0 ? 1 : -1);
            for (int i = 0; i < dry.Length; i++) wet[i + delay] += direct[i] * gain;
        }

        // Soft limiting takes a little of the gain back, so approach the target in a few steps.
        float target = Loudness(dry, rate) * Margin, scale = 1;
        var result = new float[wet.Length];
        for (int step = 0; step < 4; step++)
        {
            for (int i = 0; i < wet.Length; i++) result[i] = Limit(wet[i] * scale);
            float loudness = Loudness(result, rate);
            if (loudness <= 0) return null;
            if (step < 3) scale *= target / loudness;
        }

        var baked = AudioClip.Create(clip.name + " distant", result.Length, 1, rate, false);
        baked.SetData(result, 0);
        return baked;
    }

    static float Follow(float cutoff, int rate) => 1f - Mathf.Exp(-2f * Mathf.PI * cutoff / rate);

    static float Limit(float x)
    {
        float size = Mathf.Abs(x);
        return size <= Knee ? x : Mathf.Sign(x) * (Knee + (1 - Knee) * (float)System.Math.Tanh((size - Knee) / (1 - Knee)));
    }

    // Loudest tenth of a second. Highs weigh more, as they do for the ear.
    static float Loudness(float[] data, int rate)
    {
        int window = rate / 10;
        var energy = new float[window];
        float follow = Follow(1700, rate), low = 0;
        double sum = 0, loudest = 0;
        for (int i = 0; i < data.Length; i++)
        {
            low += (data[i] - low) * follow;
            float heard = data[i] + .58f * (data[i] - low);
            int slot = i % window;
            sum += heard * heard - energy[slot];
            energy[slot] = heard * heard;
            if (sum > loudest) loudest = sum;
        }
        return (float)System.Math.Sqrt(loudest / window);
    }
}
