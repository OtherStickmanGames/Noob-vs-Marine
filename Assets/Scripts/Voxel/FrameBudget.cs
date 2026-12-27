using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Legacy.Voxel
{
    /// <summary>
    /// Frame-time budget scheduler integrated into Unity's PlayerLoop.
    /// Each frame runs one pack of every priority work after all LateUpdates, so an edit is drawn
    /// in the frame that made it. After rendering it runs one pack of the rotating works, then
    /// keeps filling the frame up to TargetMs.
    ///
    /// Division of labour with the quality adaptation (ChunkDrawDistanceController, PhysicsDetail):
    /// quality makes the game itself cheaper to get back to 60 FPS, the budget only decides how much
    /// deferred work fits next to it. The budget settles for 30 FPS only once quality has nothing left
    /// to give (QualityMayDrop), and quality reads GameDeltaTime, which leaves deferred work out.
    /// </summary>
    public static class FrameBudget
    {
        // Main-thread time per frame: 60 FPS, or 30 on a device that cannot hold 60.
        // Below 16.7 and 33.3 because the browser needs the rest to present the frame.
        public const float FastTargetMs = 14f, SlowTargetMs = 30f;
        // The player is only waiting for the map: finishing sooner matters more than smoothness.
        public const float LoadingTargetMs = 50f;
        // Between the two thresholds the previous decision stays, so the target does not flap.
        const double SlowFrameMs = 18, FastFrameMs = 12;
        const float DecisionPeriod = 1f;
        const double SixtyFpsMs = 1000.0 / 60;

        /// <summary>How far deferred work may fill the frame.</summary>
        public static float TargetMs { get; private set; } = FastTargetMs;
        /// <summary>The player has nothing to do until the map is ready.</summary>
        public static bool Loading { get; set; }
        /// <summary>Quality adaptation is still on its way down, so 60 FPS is not given up yet.</summary>
        public static bool QualityMayDrop { get; set; }
        public static bool WorksPaused;

        /// <summary>Yield sentinel indicating a coroutine pack is waiting on an external/async operation.</summary>
        public static readonly object Waiting = new object();

        public static double LastMainThreadMs { get; private set; }
        public static double LastRenderMs { get; private set; }
        public static double LastWorkMs { get; private set; }
        /// <summary>Part of LastMainThreadMs spent on deferred work after rendering.</summary>
        public static double LastDeferredMs { get; private set; }
        public static double PhysicsMs { get; private set; }
        public static int PhysicsSteps { get; private set; }
        static long physicsStart;

        public static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

        // The gap between frames is not subtracted: in a browser it is mostly idle waiting for the
        // next animation frame, so subtracting it left no room for work exactly when the frame was free.
        public static double LeftMs => TargetMs - (Stopwatch.GetTimestamp() - frameStartTicks) * MsPerTick;

        /// <summary>
        /// Time.unscaledDeltaTime without the stretch caused by deferred work. Quality adaptation must
        /// use this, otherwise filling a frame looks like a slow game and lowers quality for nothing.
        /// </summary>
        public static float GameDeltaTime => (float)(GameFrameMs(Time.unscaledDeltaTime * 1000.0, LastMainThreadMs,
            LastDeferredMs, Application.platform == RuntimePlatform.WebGLPlayer || QualitySettings.vSyncCount > 0) * .001);

        public static double GameFrameMs(double frameMs, double mainThreadMs, double deferredMs, bool synced)
        {
            // The main thread fits 60 FPS, or the frame waited longer than one refresh for something
            // else (GPU, background tab): deferred work is not what made it long.
            if (deferredMs <= 0 || mainThreadMs <= SixtyFpsMs || frameMs - mainThreadMs > SixtyFpsMs)
                return frameMs;
            // Too slow for 60 FPS even without deferred work. With vsync the frame would have waited
            // for the same refresh anyway.
            if (mainThreadMs - deferredMs > SixtyFpsMs)
                return synced ? frameMs : Math.Max(frameMs - deferredMs, SixtyFpsMs);
            return Math.Min(frameMs, SixtyFpsMs);
        }

        static FrameWork[] priorityWorks = Array.Empty<FrameWork>();
        static FrameWork[] otherWorks = Array.Empty<FrameWork>();
        static int otherWorksTurn = -1;

        static long frameStartTicks;
        static long scriptsEndTicks;
        static double workMs;
        static float gameTargetMs = FastTargetMs;
        static int decisionFrames, slowFrames, fastFrames;
        static float decisionTimer;

        struct FrameStartHook { }
        struct PhysicsBeginHook { }
        struct PhysicsEndHook { }
        struct ScriptsEndHook { }
        struct RenderEndHook { }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            priorityWorks = Array.Empty<FrameWork>();
            otherWorks = Array.Empty<FrameWork>();
            otherWorksTurn = -1;
            WorksPaused = false;
            Loading = false;
            QualityMayDrop = false;
            TargetMs = gameTargetMs = FastTargetMs;
            LastMainThreadMs = 0;
            LastRenderMs = 0;
            LastWorkMs = 0;
            LastDeferredMs = 0;
            workMs = 0;
            ResetDecision();
            frameStartTicks = scriptsEndTicks = Stopwatch.GetTimestamp();
        }

        static void ResetDecision()
        {
            decisionFrames = slowFrames = fastFrames = 0;
            decisionTimer = 0f;
        }

        /// <summary>Starts the scheduler with the world's own works. Other systems join later through Add.</summary>
        public static void Install(FrameWork[] priority, FrameWork[] others)
        {
            ResetStatics();
            priorityWorks = priority ?? Array.Empty<FrameWork>();
            otherWorks = others ?? Array.Empty<FrameWork>();

            var loop = PlayerLoop.GetCurrentPlayerLoop();
            RemoveHooks(loop);

            AddHook(ref loop, typeof(Initialization), null, typeof(FrameStartHook), FrameStart);
            // Measure PhysX plus collision callbacks, including catch-up steps.
            AddHook(ref loop, typeof(FixedUpdate), typeof(FixedUpdate.PhysicsFixedUpdate), typeof(PhysicsBeginHook), BeginPhysics, true);
            AddHook(ref loop, typeof(FixedUpdate), typeof(FixedUpdate.PhysicsFixedUpdate), typeof(PhysicsEndHook), EndPhysics);
            AddHook(ref loop, typeof(PreLateUpdate), typeof(PreLateUpdate.ScriptRunBehaviourLateUpdate), typeof(ScriptsEndHook), ScriptsEnd);
            AddHook(ref loop, typeof(PostLateUpdate), typeof(PostLateUpdate.FinishFrameRendering), typeof(RenderEndHook), RenderEnd);

            PlayerLoop.SetPlayerLoop(loop);
        }

        /// <summary>Adds a deferred work: it runs after rendering, in turn with the others.</summary>
        public static void Add(FrameWork work)
        {
            if (Array.IndexOf(otherWorks, work) >= 0)
                return;

            // A pack may add or remove works: a pass keeps going over the array it started with.
            var works = new FrameWork[otherWorks.Length + 1];
            otherWorks.CopyTo(works, 0);
            works[otherWorks.Length] = work;
            otherWorks = works;
        }

        public static void Remove(FrameWork work)
        {
            otherWorks = Array.FindAll(otherWorks, other => other != work);
            otherWorksTurn = -1;
        }

        public static void Uninstall()
        {
            ResetStatics();

            var loop = PlayerLoop.GetCurrentPlayerLoop();
            RemoveHooks(loop);
            PlayerLoop.SetPlayerLoop(loop);
        }

        static void AddHook(ref PlayerLoopSystem loop, Type phase, Type after, Type hookType, PlayerLoopSystem.UpdateFunction hook, bool before = false)
        {
            var phases = loop.subSystemList;
            if (phases == null)
                return;

            int phaseIdx = Array.FindIndex(phases, system => system.type == phase);
            if (phaseIdx < 0)
                return;

            var existing = phases[phaseIdx].subSystemList ?? Array.Empty<PlayerLoopSystem>();
            var systems = new List<PlayerLoopSystem>(existing);
            int place = 0;
            if (after != null)
            {
                int found = systems.FindIndex(system => system.type == after);
                if (found < 0 && phase == typeof(FixedUpdate)) return;
                place = found >= 0 ? found + (before ? 0 : 1) : systems.Count;
            }

            systems.Insert(place, new PlayerLoopSystem { type = hookType, updateDelegate = hook });
            phases[phaseIdx].subSystemList = systems.ToArray();
        }

        static void RemoveHooks(PlayerLoopSystem loop)
        {
            var phases = loop.subSystemList;
            if (phases == null)
                return;

            for (int i = 0; i < phases.Length; i++)
            {
                var systems = phases[i].subSystemList;
                if (systems == null)
                    continue;

                phases[i].subSystemList = Array.FindAll(
                    systems,
                    system => system.type != typeof(FrameStartHook)
                           && system.type != typeof(PhysicsBeginHook)
                           && system.type != typeof(PhysicsEndHook)
                           && system.type != typeof(ScriptsEndHook)
                           && system.type != typeof(RenderEndHook));
            }
        }

        static void BeginPhysics() => physicsStart = Stopwatch.GetTimestamp();

        static void EndPhysics()
        {
            PhysicsMs += (Stopwatch.GetTimestamp() - physicsStart) * MsPerTick;
            PhysicsSteps++;
        }

        static void FrameStart()
        {
            PhysicsMs = 0;
            PhysicsSteps = 0;
            frameStartTicks = Stopwatch.GetTimestamp();
            LastWorkMs = workMs;
            workMs = 0;
            UpdateTarget(LastMainThreadMs - LastDeferredMs, Time.unscaledDeltaTime);
        }

        // Deferred work adapts to any frame length, the rest of the game does not: it alone decides.
        // Most frames of the second must agree, so a single hitch does not change the target.
        static void UpdateTarget(double gameMs, float dt)
        {
            TargetMs = Loading ? LoadingTargetMs : gameTargetMs;
            if (Loading)
            {
                ResetDecision();
                return;
            }

            // A stall or a background tab says nothing about the usual frame.
            if (dt > .25f)
                return;

            decisionFrames++;
            if (gameMs > SlowFrameMs) slowFrames++;
            else if (gameMs < FastFrameMs) fastFrames++;
            decisionTimer += dt;
            if (decisionTimer >= DecisionPeriod)
            {
                if (QualityMayDrop || fastFrames * 2 > decisionFrames)
                    gameTargetMs = FastTargetMs;
                else if (slowFrames * 2 > decisionFrames && decisionFrames > 2)
                    gameTargetMs = SlowTargetMs;
                ResetDecision();
            }
            TargetMs = gameTargetMs;
        }

        static void ScriptsEnd()
        {
            if (!WorksPaused)
                RunPriorityWorks();
            scriptsEndTicks = Stopwatch.GetTimestamp();
        }

        static void RenderEnd()
        {
            long renderEnd = Stopwatch.GetTimestamp();
            LastRenderMs = (renderEnd - scriptsEndTicks) * MsPerTick;

            if (!WorksPaused)
                RunWorksAfterRender();

            long frameEnd = Stopwatch.GetTimestamp();
            LastDeferredMs = (frameEnd - renderEnd) * MsPerTick;
            LastMainThreadMs = (frameEnd - frameStartTicks) * MsPerTick;
        }

        static void RunPriorityWorks()
        {
            var works = priorityWorks;
            for (int i = 0; i < works.Length; i++)
                works[i].Run();
        }

        static void RunWorksAfterRender()
        {
            var others = otherWorks;
            if (others.Length > 0)
            {
                for (int step = 1; step <= others.Length; step++)
                {
                    int idx = (otherWorksTurn + step) % others.Length;
                    if (others[idx].Run())
                    {
                        otherWorksTurn = idx;
                        break;
                    }
                }
            }

            bool anyPack;
            do
            {
                anyPack = RunFittingWorks(otherWorks);
                anyPack |= RunFittingWorks(priorityWorks);
            }
            while (anyPack);
        }

        static bool RunFittingWorks(FrameWork[] works)
        {
            bool anyPack = false;
            for (int i = 0; i < works.Length; i++)
            {
                if (works[i].FitsInFrame && works[i].Run())
                    anyPack = true;
            }

            return anyPack;
        }

        /// <summary>
        /// Advances a coroutine by one yield step outside Unity's fixed once-per-frame coroutine scheduler.
        /// Returns true if actual work occurred in this step (false when null, finished, or awaiting Waiting/AsyncOperation).
        /// </summary>
        public static bool RoutinePack(ref IEnumerator routine)
        {
            if (routine == null)
                return false;

            if (routine.Current is AsyncOperation operation && !operation.isDone)
                return false;

            var running = routine;
            if (!running.MoveNext())
            {
                if (routine == running)
                    routine = null;
                return true;
            }

            return running.Current != Waiting;
        }

        internal static void AddWorkMs(double ms)
        {
            workMs += ms;
        }
    }

    /// <summary>
    /// Budgeted unit of work whose running duration decays exponentially over frames.
    /// </summary>
    public sealed class FrameWork
    {
        const double LongestPackFade = 0.95;

        readonly Func<bool> pack;
        readonly ProfilerMarker marker;
        double longestPackMs;
        int idleFrame = -1;
        // The first call also pays for warming the code up, so its length says nothing about the next one.
        bool called;

        public FrameWork(string name, Func<bool> pack)
        {
            this.pack = pack ?? throw new ArgumentNullException(nameof(pack));
            marker = new ProfilerMarker("FrameWork." + name);
        }

        public bool FitsInFrame => FrameBudget.LeftMs >= longestPackMs;

        public bool Run()
        {
            if (idleFrame == Time.frameCount)
                return false;

            long startTicks = Stopwatch.GetTimestamp();
            marker.Begin();
            bool didWork = pack();
            marker.End();
            double packMs = (Stopwatch.GetTimestamp() - startTicks) * FrameBudget.MsPerTick;

            FrameBudget.AddWorkMs(packMs);

            if (!didWork)
                idleFrame = Time.frameCount;
            else if (called)
                longestPackMs = Math.Max(packMs, longestPackMs * LongestPackFade);
            called = true;

            return didWork;
        }
    }
}
