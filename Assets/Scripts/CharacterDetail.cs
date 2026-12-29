using System.Collections.Generic;
using Legacy.Vehicles;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Makes distant living characters cheaper without changing what they do. The limits follow the same
/// quality tier as chunk draw distance.
/// Near: untouched. Reduced: animated every second or third frame, without a shadow.
/// Hidden: the fog already covers the character completely, so it is not drawn and its bones rest.
/// The animator state machine always keeps its own time, because shots are fired by animation events.
/// The player, vehicle crews and anyone knocked down or getting up stay at full detail.
/// </summary>
[DefaultExecutionOrder(30000)] // After every Update that reads or drives an animator.
internal sealed class CharacterDetail : MonoBehaviour
{
    internal enum Level { Full, Reduced, Hidden }

    // Longest pause between poses. Keeps low frame rates from turning into a slide show.
    const float MaxPause = .07f;
    // The distances are meant for the regular 50 degree camera. A narrower view extends them.
    static readonly float RegularView = Mathf.Tan(25f * Mathf.Deg2Rad);

    sealed class Body
    {
        public Character actor;
        public Animator animator;
        public Renderer[] renderers;
        public ShadowCastingMode[] shadows;
        public AnimatorCullingMode culling;
        public Level level;
        public int frames;
        public float waited, speed;
        public bool paused, caughtUp;
    }

    readonly List<Body> bodies = new(32);

    void OnEnable() => EventsHolder.onPlayerAnySpawned.AddListener(Track);

    void OnDisable()
    {
        EventsHolder.onPlayerAnySpawned.RemoveListener(Track);
        Resume();
        foreach (var body in bodies)
            if (body.actor) SetLevel(body, Level.Full);
        bodies.Clear();
    }

    void Track(Character actor)
    {
        if (actor.TryGetComponent<Player>(out _)) return;
        var animator = actor.GetComponentInChildren<Animator>();
        if (!animator) return;
        var renderers = new List<Renderer>();
        foreach (var renderer in actor.GetComponentsInChildren<Renderer>(true))
            if (renderer is SkinnedMeshRenderer || renderer is MeshRenderer) renderers.Add(renderer);
        bodies.Add(new Body
        {
            actor = actor,
            animator = animator,
            renderers = renderers.ToArray(),
            shadows = renderers.ConvertAll(r => r.shadowCastingMode).ToArray(),
            culling = animator.cullingMode,
            // Spread the skipped frames of a crowd evenly.
            frames = bodies.Count
        });
    }

    void Update()
    {
        var game = GameManager.Single;
        var world = WorldGeneratorInit.Inst;
        if (!game || !game.MainCamera || !world || world.DrawDistanceController == null) return;

        bool simulate = Time.deltaTime > 0f && !GameManager.IsGameplayInputBlocked;
        var view = game.MainCamera;
        var eye = view.transform.position;
        var forward = view.transform.forward;
        float near = world.DrawDistanceController.CharacterDistance *
            Mathf.Max(1f, RegularView / Mathf.Tan(view.fieldOfView * .5f * Mathf.Deg2Rad));
        float fog = RenderSettings.fog && RenderSettings.fogMode == FogMode.Linear
            ? RenderSettings.fogEndDistance : float.PositiveInfinity;

        for (int i = bodies.Count - 1; i >= 0; i--)
        {
            var body = bodies[i];
            var actor = body.actor;
            if (!actor || actor.IsAnig)
            {
                if (actor) SetLevel(body, Level.Full);
                bodies.RemoveAt(i);
                continue;
            }
            if (!Controllable(body) || VehicleSeat.For(actor))
            {
                SetLevel(body, Level.Full);
                if (simulate) body.waited = 0f;
                continue;
            }

            Vector3 offset = actor.transform.position - eye;
            float distance = offset.magnitude;
            // Fog grows with view depth, so a character at the edge of the screen is covered later.
            SetLevel(body, LevelFor(distance, Vector3.Dot(offset, forward), near, fog, body.level));
            if (!simulate) continue;

            // A shot leaves the muzzle, so the pose must be current even where nobody can see it.
            var culling = body.level != Level.Hidden ? body.culling
                : actor.IsShot ? AnimatorCullingMode.AlwaysAnimate : AnimatorCullingMode.CullUpdateTransforms;
            if (body.animator.cullingMode != culling) body.animator.cullingMode = culling;
            Pace(body, distance > near * 2f ? 3 : 2);
        }
    }

    internal static Level LevelFor(float distance, float depth, float near, float fog, Level current)
    {
        // Margins keep a character on the border from switching every frame.
        if (depth > (current == Level.Hidden ? fog : fog + 3f)) return Level.Hidden;
        return distance > (current == Level.Full ? near + 3f : near) ? Level.Reduced : Level.Full;
    }

    // Skips the animation of this frame, or plays the skipped time together with it.
    static void Pace(Body body, int period)
    {
        if (body.level == Level.Full && body.waited <= 0f) return;
        body.frames++;
        body.waited += Time.deltaTime;
        if (body.level != Level.Full && body.frames < period && body.waited < MaxPause)
        {
            body.animator.enabled = false;
            body.paused = true;
            return;
        }
        body.speed = body.animator.speed;
        body.animator.speed = body.speed * (body.waited / Time.deltaTime);
        body.caughtUp = true;
        body.frames = 0;
        body.waited = 0f;
    }

    /// <summary>
    /// Runs right after animation, before any LateUpdate: other scripts never see a paused animator.
    /// </summary>
    internal void Resume()
    {
        foreach (var body in bodies)
        {
            if (body.caughtUp)
            {
                body.caughtUp = false;
                if (body.animator) body.animator.speed = body.speed;
            }
            if (!body.paused) continue;
            body.paused = false;
            if (body.actor && body.animator && !Down(body.actor)) body.animator.enabled = true;
        }
    }

    static bool Down(Character actor) => actor.IsAnig || actor.IsStun || actor.IsRagdolled || actor.IsGettingUp;

    static bool Controllable(Body body) => body.animator && body.animator.enabled && !Down(body.actor);

    static void SetLevel(Body body, Level level)
    {
        if (body.level == level) return;
        if (level == Level.Full && body.animator && !body.actor.IsGettingUp && !VehicleSeat.For(body.actor))
            body.animator.cullingMode = body.culling;
        for (int i = 0; i < body.renderers.Length; i++)
        {
            var renderer = body.renderers[i];
            if (!renderer) continue;
            renderer.forceRenderingOff = level == Level.Hidden;
            renderer.shadowCastingMode = level == Level.Full ? body.shadows[i] : ShadowCastingMode.Off;
        }
        body.level = level;
    }
}
