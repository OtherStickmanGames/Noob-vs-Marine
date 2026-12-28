using System.Collections.Generic;
using UnityEngine;
using Legacy.Vehicles;
using Surface = BlockImpactSettings.Surface;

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

    enum Kind { Flash, Spark, Chip, Tail, EmberTail, Smoke, ShoulderFlash, RubbleDust, StationPulse, HullSmoke, HullSpark, FragmentDust }
    const float FireLength = 12f;
    const float SmokeLifetime = .20f;
    struct Particle
    {
        public Kind kind;
        public Vector3 position, velocity;
        public Color color;
        public float radius, birth, duration, smokeSeed;
        public bool mine;
        public SkatVoxels station;
    }

    readonly Particle[] particles = new Particle[480];
    BlockFragments fragments;
    readonly List<Projectile> flying = new List<Projectile>(128);
    readonly System.Random random = new System.Random(737);
    int count, autoLevel = 2, stableSeconds, hullCount;
    float elapsed;
    int frames;
    bool hadEffects;
    ShotMesh batch;
    Camera view;
    ShotImpulse impulse;
    BlockImpactSettings materials;
    BlockImpactAudio impactAudio;
    FractureFeedback fracture;
    SkatShotAudio skatShotAudio;
    readonly int[] available = new int[256];
    readonly int[] selected = new int[256];
    ShotHud hud;
    internal int Level => Quality == 0 ? autoLevel : Quality;

    void Awake()
    {
        Instance = this;
        ReadSettings();
        batch = new ShotMesh(transform);
        fragments = new BlockFragments();
        materials = Resources.Load<BlockImpactSettings>("BlockImpactSettings");
        impactAudio = new BlockImpactAudio(transform, materials);
        fracture = new FractureFeedback(transform);
        skatShotAudio = new SkatShotAudio(transform);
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
        skatShotAudio?.Dispose();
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

    public void Launch(Projectile shot, SkatVoxels station = null)
    {
        flying.Add(shot);
        if (shot.Mine)
        {
            if (hud) hud.Kick();
            if (impulse) impulse.Kick();
        }
        if (station)
        {
            station.BeginPulse();
            skatShotAudio?.Play(shot.Origin, view, shot.Mine);
            int level = Detail(shot.Origin, shot.Mine);
            if (level > 0)
                Add(Kind.StationPulse, shot.Origin, shot.Direction, Tint(shot.Team), 1,
                    SkatVoxels.PulseDuration, shot.Mine, station: station);
            return;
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

    int FragmentBudget(bool mine)
    {
        int limit = Level == 1 ? 64 : Level == 2 ? 128 : 256;
        return Mathf.Max(0, limit - fragments.Count - (mine ? 0 : 24));
    }

    public void Explosion(Vector3 p, List<DestructedBlockData> blocks, Character owner)
    {
        if (impulse && view) impulse.Blast(Mathf.Clamp01(1 - Vector3.Distance(p, view.transform.position) / 18));
        if (!materials || blocks.Count == 0) return;
        bool mine = owner && GameManager.Single.player && GameManager.Single.player.Character == owner;
        int detail = Detail(p, mine);
        int budget = Mathf.Min(blocks.Count, Mathf.Min(12 * detail, FragmentBudget(mine)));
        System.Array.Clear(available, 0, available.Length);
        foreach (var block in blocks) available[block.ID]++;

        // Distribute a fixed fragment budget by material, carrying the rounding error forward.
        int dominant = 0, total = 0, assigned = 0;
        for (int id = 1; id < available.Length; id++)
        {
            if (available[id] == 0) continue;
            if (available[id] > available[dominant]) dominant = id;
            total += available[id];
            int end = Mathf.RoundToInt((float)total * budget / blocks.Count);
            selected[id] = end - assigned;
            assigned = end;
        }
        impactAudio.Play(materials.ForBlock((byte)dominant), p, view, mine);
        if (budget == 0) return;

        // Sample actual removed cells without shuffling the list used for physical debris.
        foreach (var block in blocks)
        {
            byte id = block.ID;
            if (selected[id] == 0 || random.Next(available[id]--) >= selected[id]) continue;
            selected[id]--;
            var surface = materials.ForBlock(id);
            Vector3 cell = block.pos + new Vector3(-.5f, .5f, .5f);
            Vector3 radial = cell - p;
            radial.y = Range(.8f, 2.4f) + Mathf.Abs(radial.y) * .55f;
            Vector3 direction = radial.normalized;
            Vector3 origin = Vector3.Lerp(p, cell, .74f);
            if (surface.count > 0 && surface != materials.indestructible)
                fragments.Emit(origin, direction, -direction, id, surface, 1, blast: true);
            if (random.Next(10) < surface.dustDensity)
                Add(Kind.RubbleDust, origin, direction * Range(1.2f, 2.8f), surface.dustColor,
                    surface.dustRadius * 1.25f, surface.dustLifetime * 1.4f, mine, Range(0, 1));
            if (random.Next(16) < surface.sparks)
                Add(Kind.Spark, origin, direction * Range(11, 21), surface.flashColor, .038f, .17f, mine);
        }
    }

    public void CharacterImpact(Projectile shot, RaycastHit hit, Character target, bool killed)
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
        Add(Kind.Flash, p, Vector3.zero, light, killed ? .95f : marine ? .72f : .52f, marine ? .072f : .095f, mine);
        if (marine)
            Add(Kind.Flash, p, hit.normal * 1.5f, HotCore, .38f, .05f, mine);
        for (int i = 0; i < detail * 2; ++i)
        {
            Vector3 direction = (hit.normal * 1.2f + Scatter()).normalized;
            Add(Kind.Chip, p, direction * Range(2,6) + Vector3.up, chip,
                Range(.035f,.093f), Range(.22f,.46f), mine);
            if (marine)
                Add(Kind.Spark, p, direction * Range(8,16), i % 2 == 0 ? HotCore : Ember, .048f, Range(.085f,.16f), mine);
            else if (i <= detail)
                Add(Kind.Spark, p, direction * Range(6,12), light, .034f, Range(.09f,.19f), mine);
        }
    }

    public void BlockImpact(Projectile shot, RaycastHit hit, byte block, Transform looseBlock = null)
    {
        if (!materials) return;
        var surface = materials.ForBlock(block);
        bool mine = shot.Mine;
        impactAudio.Play(surface, hit.point, view, mine);
        int detail = Detail(hit.point, mine);
        if (detail == 0) return;

        bool broken = surface != materials.indestructible;
        Vector3 normal = hit.normal;
        Vector3 p = hit.point + normal * .045f;
        Vector3 axis = normal;
        if (broken)
        {
            int amount = surface.count;
            if (block == 36) amount *= 2;
            if (!mine && detail < 3) amount = Mathf.CeilToInt(amount * (.4f + .2f * detail));
            axis = fragments.Emit(hit.point, normal, shot.Direction, block, surface,
                Mathf.Min(amount, FragmentBudget(mine)), looseBlock);
            if (mine && impulse && view)
                impulse.Fracture(Mathf.Clamp01(1 - Vector3.Distance(view.transform.position, p) / 32f));
        }

        Add(Kind.Flash, p, Vector3.zero, surface.flashColor, broken ? .72f : .42f, .072f, mine);
        Add(Kind.Flash, p, normal * 1.5f, Color.Lerp(surface.flashColor, Color.white, .6f), .33f, .05f, mine);
        Dust(surface, p, normal, axis, mine, detail);
        int sparks = Mathf.RoundToInt(surface.sparks * (.55f + .15f * detail));
        for (int i = 0; i < sparks; i++)
        {
            Vector3 tangent = Vector3.ProjectOnPlane(Scatter(), normal).normalized;
            Vector3 direction = (tangent + normal * Range(.14f,.8f)).normalized;
            Color color = i % 3 == 0 ? Color.Lerp(surface.flashColor, Color.white, .55f) : surface.flashColor;
            Add(Kind.Spark, p, direction * Range(12,23), color, Range(.019f,.046f), Range(.065f,.16f), mine);
        }
    }

    internal static void OnFragmentEffect(Legacy.Voxel.FragmentEffect effect)
    {
        if (Instance && Instance.isActiveAndEnabled && Instance.view && Instance.materials &&
            Time.timeScale > 0 && !GameManager.IsGameplayInputBlocked)
            Instance.fracture.Queue(effect, Instance.view.transform.position);
    }

    internal void FragmentVisuals(Legacy.Voxel.FragmentEffect effect, float scale)
    {
        if (!materials || !view || Time.timeScale <= 0) return;
        Vector3 point = effect.point, outward = effect.normal;
        byte block = effect.block;
        bool landing = effect.impactSpeed > 0;
        float distance = Vector3.Distance(point, view.transform.position);
        if (distance > 75f || distance < .5f) return;
        int detail = Detail(point, false);
        if (detail == 0) return;
        var surface = materials.ForBlock(block);
        if (surface == null || surface == materials.indestructible) return;
        Vector3 normal = outward.sqrMagnitude > .0001f ? outward.normalized : Vector3.up;
        if (effect.Tiny)
        {
            int crumbs = Mathf.Min(effect.blocks, Mathf.Min(detail, FragmentBudget(false)));
            fragments.EmitRubble(point, normal, block, surface, crumbs, 0, false);
            return;
        }
        scale = Mathf.Clamp01(scale);
        float amount = (.2f + .9f * scale) * (.25f + .25f * detail);
        if (distance < 42f)
        {
            int chips = Mathf.Min(14, Mathf.CeilToInt(surface.count * amount));
            fragments.EmitRubble(point, normal, block, surface, Mathf.Min(chips, FragmentBudget(false)), scale, landing);
        }

        // One billow at the cut and smaller rolls escaping along the contact plane.
        int puffs = Mathf.Min(8, Mathf.CeilToInt(surface.dustDensity * amount));
        Color tint = surface.dustColor;
        tint.a *= Mathf.Lerp(.22f, .92f, Mathf.InverseLerp(1, 5, distance));
        float size = surface.dustRadius * (.46f + 1.44f * scale);
        float life = surface.dustLifetime * (1.1f + .7f * scale);
        Vector3 origin = point + normal * .1f;
        Quaternion plane = Quaternion.FromToRotation(Vector3.forward, normal);
        float phase = Range(0, 2 * Mathf.PI);
        for (int i = 0; i < puffs; i++)
        {
            float angle = phase + i * 2.399963f + Range(-.36f, .36f);
            Vector3 radial = plane * new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
            float travel = i == 0 ? 0 : Range(.56f, 1.15f) * (landing ? 1.25f : .74f);
            float lift = landing ? Range(.07f, .18f) : Range(.23f, .55f);
            Vector3 drift = (radial * travel + normal * lift) * size;
            float radius = size * (i == 0 ? 1f : Range(.5f, .8f));
            Add(Kind.FragmentDust, origin + drift * .12f, drift, tint, radius,
                life * Range(.8f, 1.23f), false, Range(0, 1));
        }
        if (surface == materials.metal && detail > 1)
        {
            int sparks = Mathf.Min(6, Mathf.RoundToInt(surface.sparks * amount * .35f));
            for (int i = 0; i < sparks; i++)
            {
                Vector3 tangent = Vector3.ProjectOnPlane(Scatter(), normal).normalized;
                Add(Kind.Spark, origin, (tangent + normal * Range(.15f, .5f)) * Range(5, 11),
                    surface.flashColor, .024f, Range(.08f, .17f), false);
            }
        }
    }

    void Dust(Surface surface, Vector3 p, Vector3 normal, Vector3 axis, bool mine, int detail)
    {
        int amount = surface.dustDensity;
        if (!mine || detail == 1) amount = Mathf.Min(amount, detail + 2);
        if (amount == 0) return;
        Add(Kind.RubbleDust, p, axis * .72f, surface.dustColor, surface.dustRadius,
            surface.dustLifetime, mine, Range(0, 1));
        float angle = Range(0, 360);
        Quaternion facing = Quaternion.FromToRotation(Vector3.forward, normal);
        for (int i = 0; i < amount - 1; i++)
        {
            float a = (angle + i * 360f / (amount - 1) + Range(-14, 14)) * Mathf.Deg2Rad;
            Vector3 radial = facing * new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
            Add(Kind.RubbleDust, p + radial * .14f, radial * Range(.51f, 1.08f) + axis * Range(.25f, .72f),
                surface.dustColor, surface.dustRadius * Range(.42f,.72f),
                surface.dustLifetime * Range(.62f,1.1f), mine, Range(0,1));
        }
    }

    float Range(float low, float high) => Mathf.Lerp(low, high, (float)random.NextDouble());
    Vector3 Scatter() => new Vector3(Range(-1,1), Range(-1,1), Range(-1,1));

    // All vehicles share the existing world-space batch and a small, separate
    // allowance. Never consume the slots reserved for player feedback.
    internal int VehicleDetail(Vector3 point)
    {
        if (!view || Time.timeScale <= 0 || (view.transform.position - point).sqrMagnitude > 75 * 75)
            return 0;
        return Detail(point, false);
    }

    internal void HullSparks(Vector3 p, Vector3 outward, bool impact)
    {
        int detail = VehicleDetail(p);
        if (detail == 0 || (detail == 1 && !impact)) return;
        int n = impact ? detail * 2 + 1 : detail;
        for (int i = 0; i < n; i++)
        {
            var velocity = (outward + Scatter() * 1.1f + Vector3.up * .9f).normalized * Range(3, 8);
            Add(Kind.HullSpark, p, velocity, i % 3 == 0 ? HotCore : Ember, Range(.022f,.045f),
                Range(.13f,.32f), false);
        }
    }

    internal void HullSmoke(Vector3 p, Vector3 drift, bool severe)
    {
        var color = severe ? new Color(.14f,.135f,.14f,.93f) : new Color(.34f,.37f,.40f,.62f);
        var velocity = drift + Vector3.up * Range(1.3f, 1.85f) + Scatter() * .24f;
        Add(Kind.HullSmoke, p, velocity, color, severe ? .9f : .62f,
            severe ? Range(1.1f,1.5f) : Range(.75f,1.15f), false, smokeSeed: Range(0,.999f));
    }

    void Add(Kind kind, Vector3 p, Vector3 velocity, Color color, float size, float life, bool mine,
        float smokeSeed = 0, SkatVoxels station = null)
    {
        int limit = Level == 1 ? 100 : Level == 2 ? 240 : particles.Length;
        if (count >= limit - (mine ? 0 : 32)) return;
        if (kind == Kind.HullSmoke || kind == Kind.HullSpark)
        {
            if (hullCount >= (Level == 1 ? 14 : Level == 2 ? 36 : 68)) return;
            hullCount++;
        }
        particles[count++] = new Particle { kind = kind, position = p, velocity = velocity,
            color = color, radius = size, duration = life, birth = Time.time, smokeSeed = smokeSeed,
            mine = mine, station = station };
    }

    void LateUpdate()
    {
        Adapt();
        impactAudio.Prepare();
        if (!view) return;
        fracture.Flush(this, materials);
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
                if (f.kind == Kind.HullSpark || f.kind == Kind.HullSmoke) hullCount--;
                particles[i] = particles[--count];
                particles[count] = default;
                continue;
            }
            if (f.kind == Kind.StationPulse)
            {
                if (f.station && f.station.CanOperate)
                    batch.StationPulse(f.station.Turret, f.velocity, f.color, t, Level > 1);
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
                case Kind.HullSpark:
                    var velocity = f.velocity + Physics.gravity * age;
                    p += Physics.gravity * (.5f * age * age);
                    batch.Ribbon(p - velocity * .029f, p, f.radius * (1f - .55f * t), c);
                    break;
                case Kind.HullSmoke:
                    p += Vector3.up * (.22f * t * t);
                    c.a = f.color.a * Mathf.Clamp01(t * 9f);
                    // Reuse the volumetric atlas after the impact-flash phase.
                    batch.RubbleDust(p, f.radius * (.32f + .85f * t), f.smokeSeed, .28f + t * .72f, c);
                    break;
                case Kind.FragmentDust:
                    // Skip the hot first frames of the impact atlas. Spread, slow and rise.
                    float spread = t * (2 - t);
                    p = f.position + f.velocity * spread + Vector3.up * (f.radius * .46f * t * t);
                    c.a = f.color.a * Mathf.Clamp01(t * 12);
                    batch.RubbleDust(p, f.radius * (.28f + .72f * spread), f.smokeSeed, .28f + .72f * t, c);
                    break;
                case Kind.RubbleDust:
                    float expansion = 1 - fade * fade * fade;
                    p = f.position + f.velocity * expansion + Vector3.up * (.27f * t * t);
                    batch.RubbleDust(p, f.radius * (.24f + .76f * expansion), f.smokeSeed, t, f.color);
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
