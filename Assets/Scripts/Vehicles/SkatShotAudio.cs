using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    // Heavy laser cannon turret shots built from layered royalty-free Sonniss GDC assets
    // (Gamemaster Audio, David Dumais Audio, PMSFX, SoundMorph) + project cannon_fire_03.wav,
    // exported as 44.1 kHz mono WAVs in Assets/Resources/SkatShots (4 close + 4 air-absorbed far).
    internal sealed class SkatShotAudio : System.IDisposable
    {
        static readonly ProfilerMarker CreateShotPoolMarker = new("Skat.Audio.CreateShotPool");
        static readonly ProfilerMarker LoadShotsMarker = new("Skat.Audio.LoadShots");
        static readonly ProfilerMarker PlayShotMarker = new("Skat.Audio.PlayShot");

        const int Variants = 4;
        const int Voices = 16;
        const int PlayerReservedVoices = 5;
        const float MinDistance = 18f;
        const float MaxDistance = 140f;
        const float FarBlendStart = 24f;
        const float FarBlendEnd = 52f;
        const float FadeStart = 96f;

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
            using var sample = CreateShotPoolMarker.Auto();
            pool = new GameObject("Skat turret shots").transform;
            pool.SetParent(parent, false);
            for (int i = 0; i < Voices; i++)
            {
                var source = new GameObject("Laser cannon shot").AddComponent<AudioSource>();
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
            using var load = LoadShotsMarker.Auto();
            for (int i = 0; i < Variants; i++)
            {
                closeClips[i] = Resources.Load<AudioClip>("SkatShots/skat_laser_" + (i + 1));
                farClips[i] = Resources.Load<AudioClip>("SkatShots/skat_laser_far_" + (i + 1));
                if (closeClips[i]) closeClips[i].LoadAudioData();
                if (farClips[i]) farClips[i].LoadAudioData();
            }
        }

        public void Play(Vector3 origin, Camera view, bool mine)
        {
            if (disposed || !view || AudioListener.pause || AudioListener.volume <= 0f || SkatCraft.InputBlocked)
                return;
            float range = ShotFeedback.Quality == 1 ? 95f : ShotFeedback.Quality == 3 ? MaxDistance : 118f;
            float distance = Vector3.Distance(view.transform.position, origin);
            if (distance >= range) return;

            using var sample = PlayShotMarker.Auto();
            int variant = rng.Next(Variants);
            if (Variants > 1 && variant == lastVariant)
                variant = (variant + 1 + rng.Next(Variants - 1)) % Variants;
            lastVariant = variant;

            float pitch = .965f + (float)rng.NextDouble() * .07f;
            float gainJitter = .94f + (float)rng.NextDouble() * .06f;
            float fadeStart = Mathf.Min(FadeStart, range * .70f);
            float baseVolume = Mathf.Clamp01((mine ? .95f : .82f) * gainJitter * Mathf.InverseLerp(range, fadeStart, distance));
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
            // Reserve the last five voices for sustained player rapid fire (1.05 s tail / 0.22 s cadence).
            int limit = mine ? Voices : Voices - PlayerReservedVoices;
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
            // Do not Destroy() asset clips loaded via Resources.Load.
            for (int i = 0; i < Variants; i++)
                closeClips[i] = farClips[i] = null;
            if (pool) UnityEngine.Object.Destroy(pool.gameObject);
        }
    }
}
