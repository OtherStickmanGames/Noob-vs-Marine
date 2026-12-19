using System;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Physically modeled pulsed-energy turret shots (44.1 kHz mono, 4 variations + air-absorbed far pairs).
    // Zero per-shot allocations or AudioFilter DSP nodes (WebGL-safe).
    internal sealed class SkatShotAudio : IDisposable
    {
        const int SampleRate = 44100;
        const int Variants = 4;
        const int Voices = 10;
        const float MinDistance = 14f;
        const float MaxDistance = 110f;
        const float FarBlendStart = 20f;
        const float FarBlendEnd = 42f;
        const float FadeStart = 76f;

        struct VariantSpec
        {
            public int seed;
            public float duration;
            public float startFreq;
            public float endFreq;
            public float sweepTau;
            public float ratio;
            public float subStart;
            public float subEnd;
            public float bodyFreq;
            public float plasmaDecay;
            public float crackDecay;
            public float tailDecay;
            public float sputterAmt;
            public float sputterHz;
            public float friedlanderTp;
            public float friedlanderTau;
        }

        // Four cohesive variations of the same pulsed-energy turret (4.55 shots/s cadence, 0.19 s visual recoil).
        static readonly VariantSpec[] Specs =
        {
            new VariantSpec // 0: Balanced pulse discharge
            {
                seed = 3109, duration = .45f,
                startFreq = 2450f, endFreq = 145f, sweepTau = .044f, ratio = 1.52f,
                subStart = 175f, subEnd = 48f, bodyFreq = 420f,
                plasmaDecay = .072f, crackDecay = .013f, tailDecay = .145f,
                sputterAmt = .24f, sputterHz = 185f,
                friedlanderTp = .0085f, friedlanderTau = .016f
            },
            new VariantSpec // 1: Tighter, brighter snap
            {
                seed = 5471, duration = .42f,
                startFreq = 2780f, endFreq = 158f, sweepTau = .038f, ratio = 1.58f,
                subStart = 188f, subEnd = 52f, bodyFreq = 485f,
                plasmaDecay = .064f, crackDecay = .0105f, tailDecay = .128f,
                sputterAmt = .28f, sputterHz = 215f,
                friedlanderTp = .0072f, friedlanderTau = .0135f
            },
            new VariantSpec // 2: Heavier recoil discharge
            {
                seed = 7723, duration = .49f,
                startFreq = 2160f, endFreq = 130f, sweepTau = .052f, ratio = 1.46f,
                subStart = 192f, subEnd = 43f, bodyFreq = 375f,
                plasmaDecay = .082f, crackDecay = .016f, tailDecay = .170f,
                sputterAmt = .18f, sputterHz = 155f,
                friedlanderTp = .0105f, friedlanderTau = .020f
            },
            new VariantSpec // 3: High-voltage arc crackle
            {
                seed = 9281, duration = .46f,
                startFreq = 2590f, endFreq = 140f, sweepTau = .042f, ratio = 1.63f,
                subStart = 168f, subEnd = 46f, bodyFreq = 460f,
                plasmaDecay = .070f, crackDecay = .0125f, tailDecay = .152f,
                sputterAmt = .38f, sputterHz = 240f,
                friedlanderTp = .0080f, friedlanderTau = .0155f
            }
        };

        // Unconditionally stable Cytomic trapezoidal State-Variable Filter for rapid sweeps.
        struct Svf
        {
            double ic1, ic2;

            public void Reset() { ic1 = ic2 = 0.0; }

            public void Process(double x, double cutoff, double q, out double lp, out double bp, out double hp)
            {
                double clamped = cutoff < 20.0 ? 20.0 : cutoff > SampleRate * 0.45 ? SampleRate * 0.45 : cutoff;
                double g = Math.Tan(Math.PI * clamped / SampleRate);
                double k = 1.0 / q;
                double a1 = 1.0 / (1.0 + g * (g + k));
                double a2 = g * a1;
                double a3 = g * a2;
                double v3 = x - ic2;
                double v1 = a1 * ic1 + a2 * v3;
                double v2 = ic2 + a2 * ic1 + a3 * v3;
                ic1 = 2.0 * v1 - ic1;
                ic2 = 2.0 * v2 - ic2;
                lp = v2;
                bp = v1;
                hp = x - k * v1 - v2;
            }
        }

        readonly Transform pool;
        readonly AudioSource[] voices = new AudioSource[Voices];
        readonly AudioClip[] closeClips = new AudioClip[Variants];
        readonly AudioClip[] farClips = new AudioClip[Variants];
        readonly System.Random rng = new System.Random(4217);
        int nextVoice;
        int lastVariant = -1;
        bool disposed;

        public SkatShotAudio(Transform parent)
        {
            pool = new GameObject("Skat turret shots").transform;
            pool.SetParent(parent, false);
            for (int i = 0; i < Voices; i++)
            {
                var source = new GameObject("Pulse shot").AddComponent<AudioSource>();
                source.transform.SetParent(pool, false);
                source.playOnAwake = false;
                source.loop = false;
                source.spatialBlend = 1f;
                source.panStereo = 0f;
                source.spread = 0f;
                source.dopplerLevel = 0f;
                source.rolloffMode = AudioRolloffMode.Logarithmic;
                source.minDistance = MinDistance;
                source.maxDistance = MaxDistance;
                source.priority = 96;
                source.volume = 0f;
                voices[i] = source;
            }
            for (int i = 0; i < Variants; i++)
                Synthesize(Specs[i], i, out closeClips[i], out farClips[i]);
        }

        public void Play(Vector3 origin, Camera view, bool mine)
        {
            if (disposed || !view || AudioListener.pause || AudioListener.volume <= 0f || SkatCraft.InputBlocked)
                return;
            float range = ShotFeedback.Quality == 1 ? 80f : ShotFeedback.Quality == 3 ? MaxDistance : 95f;
            float distance = Vector3.Distance(view.transform.position, origin);
            if (distance >= range) return;

            int variant = rng.Next(Variants);
            if (Variants > 1 && variant == lastVariant)
                variant = (variant + 1 + rng.Next(Variants - 1)) % Variants;
            lastVariant = variant;

            float pitch = .965f + (float)rng.NextDouble() * .07f;
            float gainJitter = .94f + (float)rng.NextDouble() * .06f;
            float fadeStart = Mathf.Min(FadeStart, range * .70f);
            float baseVolume = Mathf.Clamp01((mine ? .92f : .78f) * gainJitter * Mathf.InverseLerp(range, fadeStart, distance));
            if (baseVolume <= .001f) return;

            int priority = mine ? 45 : Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(64f, 130f, distance / range)), 64, 130);
            if (distance <= FarBlendStart)
            {
                Trigger(closeClips[variant], origin, baseVolume, pitch, priority, mine);
            }
            else if (distance >= FarBlendEnd)
            {
                Trigger(farClips[variant], origin, baseVolume, pitch, priority, mine);
            }
            else
            {
                // Equal-power crossfade between full-bandwidth and air-absorbed versions.
                float t = Mathf.InverseLerp(FarBlendStart, FarBlendEnd, distance);
                float angle = t * (Mathf.PI * .5f);
                Trigger(closeClips[variant], origin, baseVolume * Mathf.Cos(angle), pitch, priority, mine);
                Trigger(farClips[variant], origin, baseVolume * Mathf.Sin(angle), pitch, priority + 1, mine);
            }
        }

        void Trigger(AudioClip clip, Vector3 origin, float volume, float pitch, int priority, bool mine)
        {
            if (!clip || volume <= .001f) return;
            // Reserve the last two voices exclusively for the player's own turret shots.
            int limit = mine ? Voices : Voices - 2;
            int slot = -1;
            for (int i = 0; i < limit; i++)
            {
                int index = (nextVoice + i) % limit;
                if (!voices[index].isPlaying) { slot = index; break; }
            }
            if (slot < 0)
            {
                if (!mine) return;
                slot = nextVoice % limit;
            }
            nextVoice = (slot + 1) % Voices;

            var voice = voices[slot];
            voice.Stop();
            voice.transform.position = origin;
            voice.clip = clip;
            voice.priority = priority;
            voice.volume = volume;
            voice.pitch = pitch;
            voice.Play();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            for (int i = 0; i < Voices; i++)
            {
                var v = voices[i];
                if (!v) continue;
                v.Stop();
                v.clip = null;
            }
            for (int i = 0; i < Variants; i++)
            {
                if (closeClips[i]) UnityEngine.Object.Destroy(closeClips[i]);
                if (farClips[i]) UnityEngine.Object.Destroy(farClips[i]);
                closeClips[i] = farClips[i] = null;
            }
            if (pool) UnityEngine.Object.Destroy(pool.gameObject);
        }

        static void Synthesize(VariantSpec spec, int index, out AudioClip closeClip, out AudioClip farClip)
        {
            int count = Mathf.RoundToInt(spec.duration * SampleRate);
            var close = new float[count];
            var far = new float[count];
            var noise = new System.Random(spec.seed);

            Svf triggerFilter = default, crackFilter = default, bodyFilter = default, tailFilter = default;
            double phase1 = noise.NextDouble() * 2.0 * Math.PI;
            double phase2 = noise.NextDouble() * 2.0 * Math.PI;
            double subPhase = noise.NextDouble() * 0.25 * Math.PI;
            double sputterPhase = noise.NextDouble() * 2.0 * Math.PI;
            double breechPhase = noise.NextDouble() * 0.5 * Math.PI;
            const double twoPiOverFs = 2.0 * Math.PI / SampleRate;
            int attackSamples = Math.Max(8, SampleRate / 1200); // ~0.8 ms click-free attack
            int releaseSamples = SampleRate / 28;               // ~35 ms clean tail taper

            for (int i = 0; i < count; i++)
            {
                double t = (double)i / SampleRate;
                double white = noise.NextDouble() * 2.0 - 1.0;

                // 1. High-voltage capacitor ignition snap (0-8 ms).
                double trigEnv = Math.Exp(-t / 0.0024);
                triggerFilter.Process(white, 4200.0, 1.4, out _, out double trigBp, out _);
                double trigger = trigEnv * trigBp * 2.2;

                // 2. Expanding ionized air shockwave (Friedlander N-wave) + supersonic crack.
                double friedlander = (1.0 - t / spec.friedlanderTp) * Math.Exp(-t / spec.friedlanderTau);
                double crackEnv = Math.Exp(-t / spec.crackDecay);
                double crackCutoff = 2200.0 + 9200.0 * Math.Exp(-t / 0.018);
                crackFilter.Process(white, crackCutoff, 0.9, out double crackLp, out _, out _);
                double crack = 0.52 * friedlander + 1.05 * crackEnv * crackLp;

                // 3. Dispersive waveguide / plasma coil chirp with ionization sputter.
                double instFreq = spec.endFreq + (spec.startFreq - spec.endFreq) * Math.Exp(-t / spec.sweepTau);
                phase1 += instFreq * twoPiOverFs;
                phase2 += instFreq * spec.ratio * twoPiOverFs;
                sputterPhase += spec.sputterHz * twoPiOverFs;
                double sputter = 1.0 - spec.sputterAmt * Math.Exp(-t / 0.028) * (0.5 + 0.5 * Math.Sin(sputterPhase));
                double plasmaEnv = Math.Exp(-t / spec.plasmaDecay);
                double bolt = plasmaEnv * sputter * Math.Tanh(1.45 * (
                    0.74 * Math.Sin(phase1 + 0.22 * white * Math.Exp(-t / 0.014)) +
                    0.34 * Math.Sin(phase2)));

                // 4. Electromagnetic barrel recoil punch + damped breech housing ring (aligned to 0.19 s recoil).
                double subFreq = spec.subEnd + (spec.subStart - spec.subEnd) * Math.Exp(-t / 0.036);
                subPhase += subFreq * twoPiOverFs;
                double subEnv = Math.Exp(-t / 0.095);
                double recoil = subEnv * Math.Tanh(1.75 * Math.Sin(subPhase));

                breechPhase += spec.bodyFreq * twoPiOverFs;
                double breech = Math.Exp(-t / 0.034) * (0.65 * Math.Sin(breechPhase) + 0.35 * Math.Sin(breechPhase * 1.41));
                bodyFilter.Process(breech + 0.45 * white * Math.Exp(-t / 0.022), spec.bodyFreq * 1.15, 2.1, out _, out double bodyBp, out _);

                // 5. Turbulent post-discharge air column tail.
                double tailEnv = (1.0 - Math.Exp(-t / 0.016)) * Math.Exp(-t / spec.tailDecay);
                double tailFreq = 340.0 + 780.0 * Math.Exp(-t / 0.085);
                tailFilter.Process(white, tailFreq, 1.1, out _, out double tailBp, out _);
                double tail = tailEnv * tailBp * 1.15;

                double env = 1.0;
                if (i < attackSamples)
                    env = 0.5 - 0.5 * Math.Cos(Math.PI * i / attackSamples);
                else if (i >= count - releaseSamples)
                    env = 0.5 + 0.5 * Math.Cos(Math.PI * (i - (count - releaseSamples)) / releaseSamples);

                double sample = Math.Tanh(0.90 * (0.48 * trigger + 0.62 * crack + 0.72 * bolt + 0.68 * recoil + 0.24 * bodyBp + 0.34 * tail));
                close[i] = (float)(env * sample);
            }

            // Remove tiny DC offset, re-pin edges to zero, and normalize close peak to 0.90.
            NormalizeInPlace(close, 0.90f);

            // Air-absorbed far companion: 24 dB/oct low-pass at 1050 Hz preserves bass punch while rolling off highs.
            Svf lp1 = default, lp2 = default;
            float farPeak = 0f;
            for (int i = 0; i < count; i++)
            {
                lp1.Process(close[i], 1050.0, 0.707, out double y1, out _, out _);
                lp2.Process(y1, 1050.0, 0.707, out double y2, out _, out _);
                double v = y2 * 1.18;
                if (i < attackSamples)
                    v *= 0.5 - 0.5 * Math.Cos(Math.PI * i / attackSamples);
                else if (i >= count - releaseSamples)
                    v *= 0.5 + 0.5 * Math.Cos(Math.PI * (i - (count - releaseSamples)) / releaseSamples);
                float f = (float)v;
                far[i] = f;
                float a = Mathf.Abs(f);
                if (a > farPeak) farPeak = a;
            }
            if (farPeak > 0.90f)
            {
                float scale = 0.90f / farPeak;
                for (int i = 0; i < count; i++) far[i] *= scale;
            }

            closeClip = CreateClip("Skat pulse " + (index + 1), close);
            farClip = CreateClip("Skat pulse far " + (index + 1), far);
        }

        static void NormalizeInPlace(float[] data, float targetPeak)
        {
            double mean = 0.0;
            for (int i = 0; i < data.Length; i++) mean += data[i];
            mean /= data.Length;
            float peak = 0f;
            for (int i = 0; i < data.Length; i++)
            {
                float v = (float)(data[i] - mean);
                data[i] = v;
                float a = Mathf.Abs(v);
                if (a > peak) peak = a;
            }
            // Keep exact zero endpoints so shots never click on start/end.
            int pin = 24;
            for (int i = 0; i < pin && i < data.Length; i++)
            {
                float w = (float)i / pin;
                data[i] *= w;
                data[data.Length - 1 - i] *= w;
            }
            if (peak > 0.0001f)
            {
                float scale = targetPeak / peak;
                for (int i = 0; i < data.Length; i++) data[i] *= scale;
            }
        }

        static AudioClip CreateClip(string name, float[] data)
        {
            var clip = AudioClip.Create(name, data.Length, 1, SampleRate, false);
            if (clip && clip.SetData(data, 0)) return clip;
            if (clip) UnityEngine.Object.Destroy(clip);
            return null;
        }
    }
}
