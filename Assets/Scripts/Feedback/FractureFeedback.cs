using Legacy.Voxel;
using UnityEngine;

// Fixed world-space voices. A detached body can travel or be recycled while its crack decays.
internal sealed class FractureFeedback
{
    const float Range = 90f;
    const float MergeRadius = 4f;
    const int Variants = 4; // Two fractures, a landing and a short chip per material.
    const int Families = 5;
    readonly AudioClip[] clips = new AudioClip[Families * Variants];
    readonly AudioSource[] voices = new AudioSource[6];
    readonly System.Random random = new System.Random(8421);
    readonly int[] nextBreak = new int[Families];

    struct Request
    {
        public FragmentEffect effect;
        public float scale, distance, priority;
        public bool Landing => effect.impactSpeed > 0;
    }

    readonly Request[] pending = new Request[4];
    int count;
    readonly Vector3[] recent = new Vector3[8];
    readonly float[] until = new float[8];
    readonly bool[] wasLanding = new bool[8];
    int next;

    public FractureFeedback(Transform parent)
    {
        string[] names = { "Stone", "Timber", "Metal", "Ice", "Earth" };
        for (int i = 0; i < names.Length; i++)
        {
            string path = "Fracture/" + names[i];
            clips[i * Variants] = Resources.Load<AudioClip>(path + "Break1");
            clips[i * Variants + 1] = Resources.Load<AudioClip>(path + "Break2");
            clips[i * Variants + 2] = Resources.Load<AudioClip>(path + "Land");
            clips[i * Variants + 3] = Resources.Load<AudioClip>(path + "Chip");
        }
        foreach (var clip in clips)
            if (clip) clip.LoadAudioData();
        for (int i = 0; i < voices.Length; i++)
        {
            var voice = new GameObject("Fracture").AddComponent<AudioSource>();
            voice.transform.SetParent(parent, false);
            voice.playOnAwake = false;
            voice.spatialBlend = 1;
            voice.dopplerLevel = 0;
            voice.rolloffMode = AudioRolloffMode.Logarithmic;
            voice.minDistance = 15f;
            voice.maxDistance = Range;
            voices[i] = voice;
        }
    }

    // A single cut may release several islands. Keep the most audible in each cluster
    // and defer particle/audio work until the existing LateUpdate batch.
    public void Queue(FragmentEffect effect, Vector3 listener)
    {
        float distance = Vector3.Distance(listener, effect.point);
        if (distance >= Range || (effect.Tiny && (distance >= 24f || effect.impactSpeed > 0))) return;
        float scale = Mathf.InverseLerp(1f, 9f, Mathf.Log(effect.blocks, 2));
        if (effect.impactSpeed > 0)
            scale *= Mathf.Lerp(.55f, 1, Mathf.InverseLerp(3.5f, 15, effect.impactSpeed));
        var request = new Request
        {
            effect = effect, distance = distance, scale = scale,
            priority = (.25f + scale) / Mathf.Max(12, distance)
        };
        int weakest = 0;
        for (int i = 0; i < count; i++)
        {
            if (pending[i].Landing == request.Landing &&
                (pending[i].effect.point - effect.point).sqrMagnitude < MergeRadius * MergeRadius)
            {
                if (pending[i].priority < request.priority) pending[i] = request;
                return;
            }
            if (pending[i].priority < pending[weakest].priority) weakest = i;
        }
        if (count < pending.Length) pending[count++] = request;
        else if (request.priority > pending[weakest].priority) pending[weakest] = request;
    }

    public void Flush(ShotFeedback fx, BlockImpactSettings materials)
    {
        for (int i = 0; i < count; i++)
        {
            var request = pending[i];
            var e = request.effect;
            if (Duplicate(e.point, request.Landing)) continue;
            fx.FragmentVisuals(e, request.scale);
            if (!AudioListener.pause && AudioListener.volume > 0)
                Play(request, materials);
        }
        count = 0;
    }

    bool Duplicate(Vector3 point, bool landing)
    {
        float now = Time.time;
        for (int i = 0; i < recent.Length; i++)
            if (until[i] > now && wasLanding[i] == landing &&
                (recent[i] - point).sqrMagnitude < MergeRadius * MergeRadius) return true;
        recent[next] = point;
        until[next] = now + .09f;
        wasLanding[next] = landing;
        next = (next + 1) % recent.Length;
        return false;
    }

    void Play(Request request, BlockImpactSettings materials)
    {
        var surface = materials.ForBlock(request.effect.block);
        if (surface == null || surface.volume <= 0) return;
        int family = surface == materials.wood ? 1 : surface == materials.metal ? 2 :
            surface == materials.ice ? 3 :
            surface == materials.sand || surface == materials.soil || surface == materials.snow ? 4 : 0;
        bool small = request.effect.blocks < 8;
        int variant = small ? 3 : request.Landing ? 2 : nextBreak[family];
        var clip = clips[family * Variants + variant];
        if (!clip) return;
        int limit = small ? 2 : voices.Length;
        for (int i = 0; i < limit; i++)
        {
            var source = voices[i];
            if (source.isPlaying) continue;
            if (!small && !request.Landing) nextBreak[family] ^= 1;
            source.transform.position = request.effect.point;
            source.clip = clip;
            source.priority = small ? 152 : request.distance < 24 ? 88 : 140;
            float pitch = small ? Mathf.Lerp(1.15f, .81f, request.effect.blocks / 7f) :
                Mathf.Lerp(1.28f, .81f, request.scale);
            source.pitch = pitch + (float)random.NextDouble() * .1f - .05f;
            float volume = Mathf.Lerp(.24f, .91f, request.scale) * surface.volume;
            if (request.effect.Tiny) volume *= .7f * Mathf.InverseLerp(24, 12, request.distance);
            if (request.Landing) volume *= Mathf.Lerp(.54f, 1, Mathf.InverseLerp(3.5f, 12, request.effect.impactSpeed));
            source.volume = volume * Mathf.InverseLerp(Range, 55f, request.distance);
            source.Play();
            return;
        }
    }
}
