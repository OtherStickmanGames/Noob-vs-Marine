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
    /// Runs at least one pack of priority/rotating background work per frame, then
    /// continues consuming leftover frame time after rendering up to TargetMs.
    /// </summary>
    public static class FrameBudget
    {
        public static float TargetMs = 16.6f;
        public static bool WorksPaused;

        /// <summary>Yield sentinel indicating a coroutine pack is waiting on an external/async operation.</summary>
        public static readonly object Waiting = new object();

        public static double LastMainThreadMs { get; private set; }
        public static double LastRenderMs { get; private set; }
        public static double LastWorkMs { get; private set; }
        public static double LastBetweenFramesMs { get; private set; }
        public static double PhysicsMs { get; private set; }
        public static int PhysicsSteps { get; private set; }
        static long physicsStart;

        public static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

        public static double LeftMs => TargetMs - LastBetweenFramesMs - (Stopwatch.GetTimestamp() - frameStartTicks) * MsPerTick;

        static FrameWork[] priorityWorks = Array.Empty<FrameWork>();
        static FrameWork[] otherWorks = Array.Empty<FrameWork>();
        static int otherWorksTurn = -1;

        static long frameStartTicks;
        static long scriptsEndTicks;
        static long frameEndTicks;
        static double workMs;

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
            LastMainThreadMs = 0;
            LastRenderMs = 0;
            LastWorkMs = 0;
            LastBetweenFramesMs = 0;
            workMs = 0;
            frameStartTicks = scriptsEndTicks = frameEndTicks = Stopwatch.GetTimestamp();
        }

        public static void Install(FrameWork[] priority, FrameWork[] others)
        {
            priorityWorks = priority ?? Array.Empty<FrameWork>();
            otherWorks = others ?? Array.Empty<FrameWork>();
            otherWorksTurn = -1;
            WorksPaused = false;
            LastMainThreadMs = 0;
            LastRenderMs = 0;
            LastWorkMs = 0;
            LastBetweenFramesMs = 0;
            workMs = 0;
            frameStartTicks = scriptsEndTicks = frameEndTicks = Stopwatch.GetTimestamp();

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

        public static void Uninstall()
        {
            priorityWorks = Array.Empty<FrameWork>();
            otherWorks = Array.Empty<FrameWork>();
            otherWorksTurn = -1;
            WorksPaused = false;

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
#if UNITY_WEBGL && !UNITY_EDITOR
            LastBetweenFramesMs = (frameStartTicks - frameEndTicks) * MsPerTick;
#endif
            LastWorkMs = workMs;
            workMs = 0;
        }

        static void ScriptsEnd()
        {
            scriptsEndTicks = Stopwatch.GetTimestamp();
        }

        static void RenderEnd()
        {
            LastRenderMs = (Stopwatch.GetTimestamp() - scriptsEndTicks) * MsPerTick;

            if (!WorksPaused)
                RunWorksAfterRender();

            frameEndTicks = Stopwatch.GetTimestamp();
            LastMainThreadMs = (frameEndTicks - frameStartTicks) * MsPerTick;
        }

        public static void RunPriorityWorks()
        {
            if (WorksPaused || priorityWorks == null)
                return;

            for (int i = 0; i < priorityWorks.Length; i++)
                priorityWorks[i].Run();
        }

        static void RunWorksAfterRender()
        {
            if (otherWorks != null && otherWorks.Length > 0)
            {
                for (int step = 1; step <= otherWorks.Length; step++)
                {
                    int idx = (otherWorksTurn + step) % otherWorks.Length;
                    if (otherWorks[idx].Run())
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
            if (works == null || works.Length == 0)
                return false;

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

            if (didWork)
                longestPackMs = Math.Max(packMs, longestPackMs * LongestPackFade);
            else
                idleFrame = Time.frameCount;

            return didWork;
        }
    }
}
