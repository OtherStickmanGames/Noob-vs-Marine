using System;
using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Layered 44.1 kHz mono PCM loops shared by the fleet. Zero per-frame synthesis or DSP nodes (WebGL-safe).
    [RequireComponent(typeof(SkatCraft)), DisallowMultipleComponent]
    public sealed class SkatAudio : MonoBehaviour
    {
        static readonly ProfilerMarker InitializeMarker = new("Skat.Audio.Initialize");
        static readonly ProfilerMarker UpdateMarker = new("Skat.Audio.Update");
        static readonly ProfilerMarker SynthesizeCoreMarker = new("Skat.Audio.SynthesizeCore");
        static readonly ProfilerMarker SynthesizeTurbineMarker = new("Skat.Audio.SynthesizeTurbine");
        static readonly ProfilerMarker SynthesizeFaultMarker = new("Skat.Audio.SynthesizeFault");
        static readonly ProfilerMarker UploadLoopMarker = new("Skat.Audio.UploadLoop");

        const int SampleRate = 44100;
        const int LoopSeconds = 3;
        const int LoopSamples = SampleRate * LoopSeconds;
        const int NoiseWarmup = 2048;
        const int NoiseFade = 2048;
        const float MinDistance = 12f;
        const float TurbineMinDistance = 10f;
        const float MaxDistance = 85f;

        enum LoopKind { Core, Turbine, Fault }

        struct Biquad
        {
            double b0, b1, b2, a1, a2, z1, z2;

            public static Biquad LowPass(float cutoff, float q)
            {
                double w = 2.0 * Math.PI * cutoff / SampleRate;
                double cos = Math.Cos(w);
                double alpha = Math.Sin(w) / (2.0 * q);
                double a0 = 1.0 + alpha;
                return new Biquad
                {
                    b0 = ((1.0 - cos) * 0.5) / a0,
                    b1 = (1.0 - cos) / a0,
                    b2 = ((1.0 - cos) * 0.5) / a0,
                    a1 = (-2.0 * cos) / a0,
                    a2 = (1.0 - alpha) / a0
                };
            }

            public static Biquad BandPass(float center, float q)
            {
                double w = 2.0 * Math.PI * center / SampleRate;
                double cos = Math.Cos(w);
                double alpha = Math.Sin(w) / (2.0 * q);
                double a0 = 1.0 + alpha;
                return new Biquad
                {
                    b0 = alpha / a0,
                    b1 = 0.0,
                    b2 = -alpha / a0,
                    a1 = (-2.0 * cos) / a0,
                    a2 = (1.0 - alpha) / a0
                };
            }

            public float Process(float x)
            {
                double y = b0 * x + z1;
                z1 = b1 * x - a1 * y + z2;
                z2 = b2 * x - a2 * y;
                return (float)y;
            }
        }

        static AudioClip hover, spool, flutter;
        static int users;
        SkatCraft craft;
        AudioSource drive, turbine, fault;
        bool paused, humming, spinning, rattling;
        float rpm, load, gain, damage;
        int failedPod = -1;

        void OnEnable()
        {
            using var sample = InitializeMarker.Auto();
            craft = GetComponent<SkatCraft>();
            if (++users == 1)
            {
                var samples = new float[LoopSamples];
                var noise = new float[LoopSamples + NoiseFade];
                hover = MakeLoop(samples, noise, LoopKind.Core);
                spool = MakeLoop(samples, noise, LoopKind.Turbine);
                flutter = MakeLoop(samples, noise, LoopKind.Fault);
            }
            if (!drive) drive = Emitter(transform, "Skat lift", new Vector3(0, .35f, 0), MinDistance);
            if (!turbine) turbine = Emitter(drive.transform, "Skat turbine", Vector3.zero, TurbineMinDistance);
            if (!fault) fault = Emitter(drive.transform, "Uneven lift", Vector3.zero, MinDistance);
            drive.clip = hover;
            turbine.clip = spool;
            fault.clip = flutter;
        }

        static AudioSource Emitter(Transform parent, string name, Vector3 offset, float minDistance)
        {
            var source = new GameObject(name).AddComponent<AudioSource>();
            source.transform.SetParent(parent, false);
            source.transform.localPosition = offset;
            source.playOnAwake = false;
            source.loop = true;
            source.spatialBlend = 1f;
            source.panStereo = 0f;
            source.spread = 0f;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = minDistance;
            source.maxDistance = MaxDistance;
            source.priority = 96;
            source.volume = 0f;
            return source;
        }

        void LateUpdate()
        {
            var game = GameManager.Single;
            if (!craft || !craft.isActiveAndEnabled || !craft.Body || !craft.Motor ||
                !game || game.GameComplete || !game.MainCamera)
            {
                Silence();
                return;
            }
            if (SkatCraft.InputBlocked || AudioListener.pause)
            {
                if (paused) return;
                if (humming) drive.Pause();
                if (spinning) turbine.Pause();
                if (rattling) fault.Pause();
                paused = true;
                return;
            }
            if (paused)
            {
                if (humming) drive.UnPause();
                if (spinning) turbine.UnPause();
                if (rattling) fault.UnPause();
                paused = false;
            }

            float range = ShotFeedback.Quality == 1 ? 45f : ShotFeedback.Quality == 3 ? MaxDistance : 65f;
            float distance = Vector3.Distance(game.MainCamera.transform.position, drive.transform.position);
            if (distance >= range || AudioListener.volume <= 0)
            {
                Silence();
                return;
            }
            using var sample = UpdateMarker.Auto();
            // The physical lift stops when the craft settles on the ground, even
            // if the auxiliary station still has power. Let the rotors coast down.
            var body = craft.Body;
            var motor = craft.Motor;
            bool running = body.CanDrive;
            float dt = Time.deltaTime;
            gain = Mathf.MoveTowards(gain, running ? 1 : 0, dt * (running ? 3.2f : 4.5f));
            if (gain <= 0) { Silence(); return; }
            var axes = motor.Parking ? Vector2.zero : motor.InputAxes;
            float speedNorm = Mathf.Clamp01(motor.Speed / 20f);
            float demand = Mathf.Clamp01(Mathf.Abs(axes.y) + .5f * Mathf.Abs(axes.x));
            float targetRpm = running ? .76f * speedNorm + .24f * demand : 0f;
            float targetLoad = running ? .52f * speedNorm + .48f * demand : 0f;
            rpm = Mathf.Lerp(rpm, targetRpm, 1f - Mathf.Exp(-(targetRpm > rpm ? 7f : 3.2f) * dt));
            load = Mathf.Lerp(load, targetLoad, 1f - Mathf.Exp(-(targetLoad > load ? 11f : 4.5f) * dt));

            // High-frequency turbine air attenuates sooner with distance (simple air absorption).
            float coreLevel = gain * Mathf.InverseLerp(range, range * .68f, distance);
            float turbineLevel = gain * Mathf.InverseLerp(range * .78f, range * .32f, distance);
            int priority = Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(56f, 128f, distance / range)), 56, 128);
            drive.priority = priority;
            turbine.priority = priority + 2;
            fault.priority = priority + 4;

            bool uneven = body.LiftCount == 3;
            damage = Mathf.MoveTowards(damage, uneven ? 1 : 0, dt * 6f);
            float corePitch = .84f + .40f * rpm - .05f * damage;
            float spoolPitch = .74f + .84f * load - .06f * damage;
            if (!running)
            {
                corePitch *= .56f + .44f * gain;
                spoolPitch *= .42f + .58f * gain;
            }
            Play(drive, ref humming, coreLevel * (.36f + .34f * rpm), corePitch);
            if (turbineLevel > .001f)
                Play(turbine, ref spinning, turbineLevel * (.16f + .52f * load), spoolPitch);
            else if (spinning)
            {
                turbine.Stop();
                spinning = false;
            }
            if (damage > 0)
            {
                if (uneven && (failedPod < 0 || body.LiftIntact(failedPod)))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        if (body.LiftIntact(i)) continue;
                        failedPod = i;
                        fault.transform.localPosition = new Vector3((i & 1) == 0 ? -1.05f : 1.05f, 0, i < 2 ? 2.05f : -2.05f);
                        break;
                    }
                }
                Play(fault, ref rattling, coreLevel * damage * (.48f + .26f * rpm), .86f + .52f * rpm);
            }
            else if (rattling)
            {
                fault.Stop();
                rattling = false;
            }
        }

        static void Play(AudioSource source, ref bool playing, float volume, float pitch)
        {
            if (!playing && !source.clip) return;
            source.volume = volume;
            source.pitch = pitch;
            if (playing) return;
            source.Play();
            playing = true;
        }

        void Silence()
        {
            if (humming && drive) drive.Stop();
            if (spinning && turbine) turbine.Stop();
            if (rattling && fault) fault.Stop();
            paused = humming = spinning = rattling = false;
            rpm = load = gain = damage = 0;
        }

        void OnDisable()
        {
            Silence();
            if (drive) drive.clip = null;
            if (turbine) turbine.clip = null;
            if (fault) fault.clip = null;
            if (--users != 0) return;
            if (hover) Destroy(hover);
            if (spool) Destroy(spool);
            if (flutter) Destroy(flutter);
            hover = spool = flutter = null;
        }

        void OnDestroy()
        {
            if (drive) Destroy(drive.gameObject);
        }

        static void FillFilteredNoise(float[] dest, System.Random rng, Func<float, float> filter)
        {
            // Warm up biquads so sample 0 matches steady-state sample LoopSamples.
            for (int i = 0; i < NoiseWarmup; i++) filter((float)(rng.NextDouble() * 2.0 - 1.0));
            for (int i = 0; i < dest.Length; i++) dest[i] = filter((float)(rng.NextDouble() * 2.0 - 1.0));
        }

        static float WrapNoise(float[] noise, int i)
        {
            if (i >= NoiseFade) return noise[i];
            float a = (i + .5f) * (Mathf.PI * .5f / NoiseFade);
            return noise[i] * Mathf.Sin(a) + noise[LoopSamples + i] * Mathf.Cos(a);
        }

        static float RandomPhase(System.Random rng) => (float)(rng.NextDouble() * 2.0 * Math.PI);

        static AudioClip MakeLoop(float[] samples, float[] noise, LoopKind kind)
        {
            using var sample = (kind == LoopKind.Core ? SynthesizeCoreMarker :
                kind == LoopKind.Turbine ? SynthesizeTurbineMarker : SynthesizeFaultMarker).Auto();
            // Integer cycle counts over 3 s keep every partial perfectly seamless.
            // Static random phases prevent all harmonics from spiking at sample 0.
            int seed = kind == LoopKind.Core ? 1571 : kind == LoopKind.Turbine ? 4099 : 8191;
            var rng = new System.Random(seed);
            const double twoPiOverN = 2.0 * Math.PI / LoopSamples;

            if (kind == LoopKind.Core)
            {
                var lp = Biquad.LowPass(240f, 1.1f);
                var bp = Biquad.BandPass(340f, 2.6f);
                FillFilteredNoise(noise, rng, w => 1.35f * lp.Process(w) + .95f * bp.Process(w));

                // Four slightly detuned lift pods (54-60.7 Hz fundamentals) with 2nd-4th harmonics.
                int[] ks = { 162, 168, 176, 182 };
                float[] p1 = new float[4], p2 = new float[4], p3 = new float[4], p4 = new float[4];
                for (int j = 0; j < 4; j++)
                {
                    p1[j] = RandomPhase(rng);
                    p2[j] = RandomPhase(rng);
                    p3[j] = RandomPhase(rng);
                    p4[j] = RandomPhase(rng);
                }
                float b1 = RandomPhase(rng), b2 = RandomPhase(rng);

                for (int i = 0; i < LoopSamples; i++)
                {
                    double t = i * twoPiOverN;
                    double hum = 0.0;
                    for (int j = 0; j < 4; j++)
                    {
                        double wt = ks[j] * t;
                        hum += .24 * Math.Sin(wt + p1[j])
                             + .18 * Math.Sin(2.0 * wt + p2[j])
                             + .11 * Math.Sin(3.0 * wt + p3[j])
                             + .055 * Math.Sin(4.0 * wt + p4[j]);
                    }
                    double swell = .93 + .04 * Math.Sin(3.0 * t + b1) + .03 * Math.Sin(5.0 * t + b2);
                    double driven = Math.Tanh(1.18 * (hum + .08 * hum * hum));
                    samples[i] = (float)(driven * swell + .36 * WrapNoise(noise, i));
                }
            }
            else if (kind == LoopKind.Turbine)
            {
                var mid = Biquad.BandPass(720f, 1.4f);
                var air = Biquad.BandPass(2100f, .85f);
                var cap = Biquad.LowPass(5200f, .707f);
                FillFilteredNoise(noise, rng, w => 1.1f * mid.Process(w) + .95f * cap.Process(air.Process(w)));

                // Clustered ducted-fan blade-pass partials with subtle air-turbulence FM.
                int[] ks = { 855, 865, 877, 886 };
                float[] p1 = new float[4], p2 = new float[4], p3 = new float[4], pm = new float[4];
                for (int j = 0; j < 4; j++)
                {
                    p1[j] = RandomPhase(rng);
                    p2[j] = RandomPhase(rng);
                    p3[j] = RandomPhase(rng);
                    pm[j] = RandomPhase(rng);
                }
                float s1 = RandomPhase(rng), s2 = RandomPhase(rng);

                for (int i = 0; i < LoopSamples; i++)
                {
                    double t = i * twoPiOverN;
                    double fan = 0.0;
                    for (int j = 0; j < 4; j++)
                    {
                        double wob = .09 * Math.Sin(7.0 * t + pm[j]) + .05 * Math.Sin(17.0 * t + pm[j] * .5);
                        double wt = ks[j] * t + wob;
                        fan += .15 * Math.Sin(wt + p1[j])
                             + .06 * Math.Sin(2.0 * wt + p2[j])
                             + .022 * Math.Sin(4.0 * wt + p3[j]);
                    }
                    double flow = .90 + .06 * Math.Sin(6.0 * t + s1) + .04 * Math.Sin(13.0 * t + s2);
                    samples[i] = (float)(Math.Tanh(1.05 * fan) * flow + .68 * WrapNoise(noise, i) * flow);
                }
            }
            else
            {
                var cough = Biquad.BandPass(980f, 1.6f);
                var hiss = Biquad.BandPass(2800f, 1.2f);
                FillFilteredNoise(noise, rng, w => 1.3f * cough.Process(w) + .75f * hiss.Process(w));

                int[] rk = { 491, 613, 1087, 1741, 2411 };
                float[] rp = new float[rk.Length];
                for (int j = 0; j < rk.Length; j++) rp[j] = RandomPhase(rng);
                float tp = RandomPhase(rng);

                for (int i = 0; i < LoopSamples; i++)
                {
                    double t = i * twoPiOverN;
                    // Irregular lopsided stagger with secondary bounce on each damaged load cycle.
                    double b = .5 + .5 * Math.Sin(19.0 * t + .9 * Math.Sin(5.0 * t) + .45 * Math.Sin(2.0 * t));
                    double b2 = .5 + .5 * Math.Sin(38.0 * t + 1.1);
                    double env = b * b * Math.Sqrt(b) * (1.0 + .25 * b2 * b2 * b2 * b2);
                    double metal = 0.0;
                    for (int j = 0; j < rk.Length; j++)
                        metal += (.28 - j * .04) * Math.Sin(rk[j] * t + rp[j]);
                    double thud = .28 * Math.Sin(216.0 * t + tp);
                    double rasp = Math.Tanh(1.6 * (metal + thud));
                    samples[i] = (float)(env * (.68 * rasp + .82 * WrapNoise(noise, i)));
                }
            }

            // Remove DC offset and normalize peak with headroom for pitch resampling.
            double mean = 0.0;
            for (int i = 0; i < LoopSamples; i++) mean += samples[i];
            mean /= LoopSamples;
            float peak = 0f;
            for (int i = 0; i < LoopSamples; i++)
            {
                float v = (float)(samples[i] - mean);
                samples[i] = v;
                float abs = Mathf.Abs(v);
                if (abs > peak) peak = abs;
            }
            if (peak > .0001f)
            {
                float norm = .85f / peak;
                for (int i = 0; i < LoopSamples; i++) samples[i] *= norm;
            }

            string clipName = kind == LoopKind.Core ? "Skat hover" : kind == LoopKind.Turbine ? "Skat turbine" : "Skat flutter";
            using var upload = UploadLoopMarker.Auto();
            var clip = AudioClip.Create(clipName, LoopSamples, 1, SampleRate, false);
            if (clip && clip.SetData(samples, 0)) return clip;
            if (clip) Destroy(clip);
            return null;
        }
    }
}
