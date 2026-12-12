using System.Collections.Generic;
using UnityEngine;

[DefaultExecutionOrder(500)]
public sealed class ShotFeedback : MonoBehaviour
{
    public static ShotFeedback Instance { get; private set; }
    public const string QualityKey = "Legacy.Settings.Effects";
    public const string ShakeKey = "Legacy.Settings.Shake";
    public static int Quality { get; private set; }
    public static bool Shake { get; private set; }
    public static void ReadSettings()
    {
        Quality = Mathf.Clamp(PlayerPrefs.GetInt(QualityKey, 0), 0, 3);
        Shake = PlayerPrefs.GetInt(ShakeKey, 1) != 0;
    }

    enum Kind { Flash, Spark, Chip, Dust, Tail, EmberTail, Smoke, ShoulderFlash, RubbleDust }
    const float FireLength = 12f;
    const float SmokeLifetime = .20f;
    struct Particle
    {
        public Kind kind;
        public Vector3 position, velocity;
        public Color color;
        public float radius, birth, duration, smokeSeed;
        public bool mine;
    }

    readonly Particle[] particles = new Particle[480];
    BlockFragments fragments;
    readonly List<Projectile> flying = new List<Projectile>(128);
    readonly System.Random random = new System.Random(737);
    int count, autoLevel = 2, stableSeconds;
    float elapsed;
    int frames;
    bool hadEffects;
    ShotMesh batch;
    Camera view;
    ShotImpulse impulse;
    AudioSource fractureSound;
    ShotHud hud;
    int Level => Quality == 0 ? autoLevel : Quality;

    void Awake()
    {
        Instance = this;
        ReadSettings();
        batch = new ShotMesh(transform);
        fragments = new BlockFragments();
        fractureSound = gameObject.AddComponent<AudioSource>();
        fractureSound.playOnAwake = false;
        fractureSound.priority = 65;
        fractureSound.clip = Resources.Load<AudioClip>("BlockBreak");
        if (fractureSound.clip) fractureSound.clip.LoadAudioData();
    }

    void Start()
    {
        view = GameManager.Single.MainCamera;
        impulse = GameManager.Single.PlayerFollowCamera.gameObject.AddComponent<ShotImpulse>();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        batch?.Dispose();
        fragments?.Dispose();
        if (fractureSound) Destroy(fractureSound);
        if (impulse) Destroy(impulse);
    }

    public void Attach(ShotHud target) => hud = target;
    static Color Tint(Character.Team team) => team == Character.Team.One
        ? new Color(.025f, .52f, 1) : new Color(1, .29f, .012f);

    // Keep the colour of character fragments independent of the projectile.
    static readonly Color Ember = new Color(1f, .115f, .008f);
    static readonly Color HotCore = new Color(1f, .66f, .16f);
    static bool IsMarine(Projectile shot) => shot.Team == Character.Team.One;
    static float TrailWidth(Projectile shot) => IsMarine(shot)
        ? (shot.Mine ? .17f : .125f) : (shot.Mine ? .118f : .083f);

    void Adapt()
    {
        if (Quality != 0 || Time.timeScale == 0 || !GameManager.Single.mapGenerated) return;
        elapsed += Time.unscaledDeltaTime;
        frames++;
        if (elapsed < 1f) return;
        float fps = frames / elapsed;
        elapsed = 0;
        frames = 0;
        if (fps < 44)
        {
            autoLevel = Mathf.Max(1, autoLevel - 1);
            stableSeconds = 0;
        }
        else if (fps >= 56)
        {
            if (++stableSeconds >= 4)
            {
                autoLevel = Mathf.Min(3, autoLevel + 1);
                stableSeconds = 0;
            }
        }
        else stableSeconds = 0;
    }

    int Detail(Vector3 p, bool mine)
    {
        if (mine) return Level;
        if (!view) return 0;
        Vector3 v = view.WorldToViewportPoint(p);
        if (v.z <= 0 || v.x < -.1f || v.x > 1.1f || v.y < -.1f || v.y > 1.1f) return 0;
        return v.z > 55 ? 1 : Mathf.Max(1, Level - (v.z > 25 ? 1 : 0));
    }

    public void Launch(Projectile shot)
    {
        flying.Add(shot);
        if (shot.Mine)
        {
            if (hud) hud.Kick();
            if (impulse) impulse.Kick();
        }
        int detail = Detail(shot.Origin, shot.Mine);
        if (detail == 0) return;
        if (IsMarine(shot))
        {
            if (shot.Mine)
            {
                Add(Kind.ShoulderFlash, shot.Origin, shot.Direction, HotCore, 1f, .064f, true,
                    smokeSeed: shot.SmokeSeed);
                return;
            }
            Add(Kind.Flash, shot.Origin, Vector3.zero, Ember, .58f, .052f, shot.Mine);
            Add(Kind.Flash, shot.Origin, shot.Direction * 5, HotCore, .29f, .043f, shot.Mine);
            for (int i = 0; i < detail; ++i)
                Add(Kind.Spark, shot.Origin, shot.Direction * 8 + Scatter() * 6, Ember, .043f, .082f, shot.Mine);
            return;
        }
        Color color = Tint(shot.Team);
        Add(Kind.Flash, shot.Origin, Vector3.zero, color, .46f, .072f, shot.Mine);
        for (int i = 1; i < detail; i++)
            Add(Kind.Spark, shot.Origin, shot.Direction * 6 + Scatter() * 4, color, .037f, .085f, shot.Mine);
    }

    public void Stop(Projectile shot, Vector3 end)
    {
        flying.Remove(shot);
        if (IsMarine(shot)) Smoke(shot, end, true);
        var tail = Tail(shot, end);
        if (!shot.Mine && Detail(end, false) == 0 && Detail(tail, false) == 0) return;
        if (IsMarine(shot))
            Add(Kind.EmberTail, tail, end - tail, Ember, TrailWidth(shot), shot.Mine ? .032f : .065f, shot.Mine);
        else
            Add(Kind.Tail, tail, end - tail, Tint(shot.Team), TrailWidth(shot),
                shot.Mine ? .085f : .06f, shot.Mine);
    }

    Vector3 Tail(Projectile shot, Vector3 end)
    {
        float length = Mathf.Min(shot.speed * .049f, 14f);
        if (IsMarine(shot))
        {
            length = FireLength;
            // A short streak collapses to a dot when viewed from directly behind.
            if (shot.Mine && view)
            {
                Vector3 sight = (end - view.transform.position).normalized;
                float alignment = Mathf.Abs(Vector3.Dot(sight, shot.Direction));
                length += 6f * Mathf.InverseLerp(.93f, 1f, alignment);
            }
        }
        return Vector3.MoveTowards(end, shot.Origin, length);
    }

    void Smoke(Projectile shot, Vector3 end, bool detached)
    {
        float life = shot.Mine ? SmokeLifetime : Level == 1 ? .075f : .115f;
        float length = shot.speed * life;
        Vector3 span = end - shot.Origin;
        if (span.sqrMagnitude < .01f || length <= 0) return;
        if (!shot.Mine)
        {
            Vector3 back = Vector3.MoveTowards(end, shot.Origin, length);
            if (Detail(end, false) == 0 && Detail(back, false) == 0 && Detail((back + end) * .5f, false) == 0)
                return;
        }
        Color tint = new Color(.82f, .78f, .72f, shot.Mine ? .86f : .43f);
        // Keep a snapshot of the path after the projectile goes back to the pool.
        if (detached)
            Add(Kind.Smoke, shot.Origin, span, tint, length, life, shot.Mine, smokeSeed: shot.SmokeSeed);
        else
            batch.Smoke(shot.Origin, span, length, 0, tint, shot.SmokeSeed, Level, shot.Mine);
    }

    public void Explosion(Vector3 p)
    {
        if (impulse && view) impulse.Blast(Mathf.Clamp01(1 - Vector3.Distance(p, view.transform.position) / 18));
    }

    // null is a non-block hit. Zero is terrain where no voxel was removed.
    public void Impact(Projectile shot, RaycastHit hit, byte? block, Character target, bool killed,
        Transform looseBlock = null)
    {
        bool mine = shot.Mine;
        if (target && mine && target.team != shot.Team && hud) hud.Confirm(killed);
        int detail = Detail(hit.point, mine);
        if (detail == 0) return;
        if (target) target.GetComponent<HitFlash>()?.Pulse();
        Vector3 p = hit.point + hit.normal * .045f;
        bool marine = IsMarine(shot);
        Color light = marine ? Ember : Tint(shot.Team);
        Color chip = target ? Tint(target.team) : new Color(.56f,.44f,.31f);
        bool heavy = marine && block > 0;
        if (block > 0)
        {
            var axis = fragments.Emit(hit.point, hit.normal, shot.Direction, block.Value, heavy, looseBlock);
            if (heavy) BreakBlock(p, hit.normal, axis, mine, detail);
        }
        Add(Kind.Flash, p, Vector3.zero, light, killed ? .95f : marine ? .72f : .52f, marine ? .072f : .095f, mine);
        if (marine)
            Add(Kind.Flash, p, hit.normal * 1.5f, HotCore, .38f, .05f, mine);
        if (!target && !heavy && detail > 1)
            Add(Kind.Dust, p, hit.normal * .7f + Vector3.up * .46f,
                new Color(.65f,.55f,.44f,.48f), .78f, .34f, mine);
        int sparks = heavy ? 5 + detail * 2 : detail * 2;
        for (int i = 0; i < sparks; ++i)
        {
            Vector3 direction = (hit.normal * 1.2f + Scatter()).normalized;
            if (heavy)
            {
                // Hot splinters race across the surface ahead of the slower chunks.
                Vector3 tangent = Vector3.ProjectOnPlane(direction, hit.normal).normalized;
                direction = (tangent + hit.normal * Range(.14f, .8f)).normalized;
                Add(Kind.Spark, p, direction * Range(12, 23), i % 3 == 0 ? HotCore : Ember,
                    Range(.019f, .046f), Range(.065f, .13f), mine);
                continue;
            }
            if (!block.HasValue)
                Add(Kind.Chip, p, direction * Range(2,6) + Vector3.up, chip,
                    Range(.035f,.093f), Range(.22f,.46f), mine);
            if (marine)
                Add(Kind.Spark, p, direction * Range(8,16), i % 2 == 0 ? HotCore : Ember, .048f, Range(.085f,.16f), mine);
            else if (i <= detail)
                Add(Kind.Spark, p, direction * Range(6,12), light, .034f, Range(.09f,.19f), mine);
        }
    }

    void BreakBlock(Vector3 p, Vector3 normal, Vector3 axis, bool mine, int detail)
    {
        if (mine && view)
        {
            float distance = Vector3.Distance(view.transform.position, p);
            if (impulse) impulse.Fracture(Mathf.Clamp01(1 - distance / 32f));
            if (fractureSound.clip)
            {
                fractureSound.pitch = Range(.91f, 1.08f);
                fractureSound.volume = .82f / (1 + distance * .038f);
                fractureSound.Play();
            }
        }

        // Central vent and offset lobes stay behind the solid debris.
        Add(Kind.RubbleDust, p, axis * .72f, Color.white, .98f, .36f, mine, Range(0, 1));
        int lobes = mine ? 5 : detail + 1;
        float angle = Range(0, 360);
        Quaternion facing = Quaternion.FromToRotation(Vector3.forward, normal);
        for (int i = 0; i < lobes; i++)
        {
            float a = (angle + i * 360f / lobes + Range(-14, 14)) * Mathf.Deg2Rad;
            Vector3 radial = facing * new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
            Add(Kind.RubbleDust, p + radial * .14f, radial * Range(.51f, 1.08f) + axis * Range(.25f, .72f),
                Color.white, Range(.42f, .72f), Range(.22f, .39f), mine, Range(0, 1));
        }
    }

    float Range(float low, float high) => Mathf.Lerp(low, high, (float)random.NextDouble());
    Vector3 Scatter() => new Vector3(Range(-1,1), Range(-1,1), Range(-1,1));

    void Add(Kind kind, Vector3 p, Vector3 velocity, Color color, float size, float life, bool mine, float smokeSeed = 0)
    {
        int limit = Level == 1 ? 100 : Level == 2 ? 240 : particles.Length;
        if (count >= limit - (mine ? 0 : 32)) return;
        particles[count++] = new Particle { kind = kind, position = p, velocity = velocity,
            color = color, radius = size, duration = life, birth = Time.time, smokeSeed = smokeSeed, mine = mine };
    }

    void LateUpdate()
    {
        Adapt();
        if (!view) return;
        bool active = count > 0 || flying.Count > 0 || fragments.Count > 0;
        if (!active && !hadEffects) return;
        hadEffects = active;
        batch.Begin(view);
        Vector3 eye = view.transform.position, forward = view.transform.forward;
        for (int i = count - 1; i >= 0; --i)
        {
            Particle f = particles[i];
            float age = Time.time - f.birth;
            float t = age / f.duration;
            if (t >= 1)
            {
                particles[i] = particles[--count];
                continue;
            }
            if (f.kind == Kind.Smoke)
            {
                batch.Smoke(f.position, f.velocity, f.radius, t, f.color, f.smokeSeed, Level, f.mine);
                continue;
            }
            if (f.kind != Kind.Tail && f.kind != Kind.EmberTail && Vector3.Dot(f.position - eye, forward) < 0) continue;
            Vector3 p = f.position + f.velocity * age;
            float fade = 1 - t;
            Color c = f.color;
            c.a *= fade;
            switch (f.kind)
            {
                case Kind.ShoulderFlash:
                    batch.ShoulderFlash(f.position, f.velocity, f.smokeSeed, t);
                    break;
                case Kind.Chip:
                    p.y -= 8 * age * age;
                    c.a = Mathf.Min(1, fade * 4);
                    batch.Chip(p, f.radius * (1 - t*t), Quaternion.Euler(f.velocity * (16 + 89*age)), c);
                    break;
                case Kind.Flash: batch.Glow(p, f.radius * (.75f + t), c); break;
                case Kind.Dust: batch.Glow(p, f.radius * (.35f + t), c, true); break;
                case Kind.RubbleDust:
                    float expansion = 1 - fade * fade * fade;
                    p = f.position + f.velocity * expansion + Vector3.up * (.27f * t * t);
                    batch.RubbleDust(p, f.radius * (.24f + .76f * expansion), f.smokeSeed, t);
                    break;
                case Kind.Spark: batch.Ribbon(p - f.velocity * .023f, p, f.radius, c); break;
                case Kind.Tail:
                case Kind.EmberTail:
                    batch.Ribbon(f.position + f.velocity * t, f.position + f.velocity, f.radius * fade, c, f.kind == Kind.EmberTail, f.mine);
                    break;
            }
        }
        fragments.Draw(view, eye, forward);
        for (int i = 0; i < flying.Count; ++i)
        {
            var shot = flying[i];
            Vector3 p = shot.transform.position;
            bool marine = IsMarine(shot);
            if (marine) Smoke(shot, p, false);
            if (!shot.Mine && Detail(p, false) == 0) continue;
            Color c = marine ? Ember : Tint(shot.Team);
            c.a = shot.Mine ? 1 : .69f;
            if (marine && shot.Mine)
                c.a *= 1 - Mathf.SmoothStep(0, 1, ((p - shot.Origin).magnitude / shot.speed - .025f) / .042f);
            batch.Ribbon(Tail(shot,p), p, TrailWidth(shot), c, marine, shot.Mine);
            if (marine && shot.Mine)
                batch.MarineHead(shot.Origin, p);
            else
                batch.Glow(p, marine ? .095f : .12f, c);
        }
        batch.Draw();
    }
}
