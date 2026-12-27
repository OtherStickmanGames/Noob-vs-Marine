using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Legacy.Voxel
{
    public enum ChunkDrawDistanceMode
    {
        Auto = 0,
        Near = 1,
        Medium = 2,
        Far = 3,
        Max = 4
    }

    public readonly struct ChunkDrawDistanceProfile
    {
        public readonly float chunkDistance;
        public readonly float shadowDistance;
        public readonly float foliageMaxDistance;
        /// <summary>Beyond it characters are animated less often and cast no shadow (CharacterDetail).</summary>
        public readonly float characterDistance;

        public ChunkDrawDistanceProfile(float chunkDistance, float shadowDistance, float foliageMaxDistance, float characterDistance)
        {
            this.chunkDistance = chunkDistance;
            this.shadowDistance = shadowDistance;
            this.foliageMaxDistance = foliageMaxDistance;
            this.characterDistance = characterDistance;
        }
    }

    /// <summary>
    /// Persistent user setting and preset definitions for chunk draw distance, synchronized fog,
    /// foliage distance cap, and URP shadow distance.
    /// </summary>
    public static class ChunkDrawDistanceSettings
    {
        public const string PrefKey = "Legacy.Settings.DrawDistance";
        public static readonly string[] LevelLabels = { "Авто", "Близко", "Средне", "Далеко", "Максимум" };

        static readonly ChunkDrawDistanceProfile[] Profiles =
        {
            // Placeholder index 0 (Auto resolves dynamically to tiers 1..4).
            new ChunkDrawDistanceProfile(320f, 200f, float.PositiveInfinity, 60f),
            new ChunkDrawDistanceProfile(160f, 85f, 72f, 40f),
            new ChunkDrawDistanceProfile(230f, 130f, 95f, 50f),
            new ChunkDrawDistanceProfile(320f, 200f, float.PositiveInfinity, 60f),
            new ChunkDrawDistanceProfile(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, 80f),
        };

        public static ChunkDrawDistanceMode Mode { get; private set; }
        public static int ModeIndex => (int)Mode;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Mode = ChunkDrawDistanceMode.Auto;
        }

        public static void ReadSettings()
        {
            int raw = PlayerPrefs.GetInt(PrefKey, 0);
            Mode = (ChunkDrawDistanceMode)Mathf.Clamp(raw, 0, Profiles.Length - 1);
        }

        public static void SaveMode(int modeIndex)
        {
            int clamped = Mathf.Clamp(modeIndex, 0, Profiles.Length - 1);
            Mode = (ChunkDrawDistanceMode)clamped;
            PlayerPrefs.SetInt(PrefKey, clamped);
            PlayerPrefs.Save();
        }

        public static ChunkDrawDistanceProfile GetProfile(int tier)
        {
            int clamped = Mathf.Clamp(tier, 1, Profiles.Length - 1);
            return Profiles[clamped];
        }

        public static int DefaultAutoTier()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return (int)ChunkDrawDistanceMode.Medium;
#else
            return (int)ChunkDrawDistanceMode.Far;
#endif
        }
    }

    /// <summary>
    /// Controls chunk MeshRenderer visibility by camera distance without unloading chunk blocks or MeshColliders,
    /// while keeping atmospheric fog, foliage draw distance, and URP shadow distance aligned.
    /// </summary>
    public sealed class ChunkDrawDistanceController : IDisposable
    {
        const float CameraMoveThresholdSq = 4f * 4f;
        const float DistanceStepThreshold = 4f;
        const float HysteresisMargin = 4f;
        const float TransitionSpeed = 110f;
        const float AutoUnboundedBlendCeiling = 520f;
        const float AutoSampleInterval = 1f;
        const float AutoWarmupSeconds = 2f;
        const float AutoDownFpsThreshold = 44f;
        const float AutoUpFpsThreshold = 56f;
        const int AutoDownConfirmSeconds = 2;
        const int AutoUpConfirmSeconds = 5;

        readonly ConfrontationAtmosphere atmosphere;
        readonly List<Chunck> trackedChunks = new List<Chunck>(1024);
        readonly bool manageShadowDistance;

        VoxelFoliageLayer foliageLayer;
        float foliageBaseDrawDistance;
        float foliageBaseFadeStart;
        bool hasFoliageBaseline;

        UniversalRenderPipelineAsset savedShadowAsset;
        float savedShadowDistance;
        bool hasSavedShadow;

        int autoTier;
        float autoElapsed;
        int autoFrames;
        int lowFpsSeconds;
        int highFpsSeconds;
        float warmupRemaining;
        // Unknown (0) until the first sample after a reset.
        float lastAutoFps;
        bool worldReady;

        float currentChunkDistance = float.PositiveInfinity;
        float targetChunkDistance = float.PositiveInfinity;
        float currentShadowDistance = float.PositiveInfinity;
        float targetShadowDistance = float.PositiveInfinity;
        float currentFoliageMaxDistance = float.PositiveInfinity;
        float targetFoliageMaxDistance = float.PositiveInfinity;

        float lastAppliedChunkDistance = float.NaN;
        float lastAppliedAtmosphereDistance = float.NaN;
        Vector3 lastCameraPos;
        bool hasCameraSample;
        bool forceCullNext = true;
        bool forceExactRadiusNext;
        bool disposed;

        public float CurrentChunkDistance => currentChunkDistance;
        public float CharacterDistance => ChunkDrawDistanceSettings.GetProfile(ActiveTier).characterDistance;
        public int ActiveTier => ChunkDrawDistanceSettings.Mode == ChunkDrawDistanceMode.Auto
            ? autoTier
            : ChunkDrawDistanceSettings.ModeIndex;
        /// <summary>
        /// FPS is low or not measured yet, and a lower tier is left to try. While this holds, the frame
        /// budget keeps aiming at 60 FPS instead of accepting 30.
        /// </summary>
        public bool MayDropTier => worldReady
            && ChunkDrawDistanceSettings.Mode == ChunkDrawDistanceMode.Auto
            && autoTier > (int)ChunkDrawDistanceMode.Near
            && lastAutoFps < AutoDownFpsThreshold;
        public int TrackedChunkCount => trackedChunks.Count;

        public int VisibleChunkCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < trackedChunks.Count; i++)
                {
                    Chunck c = trackedChunks[i];
                    if (c != null && c.renderer != null && c.renderer.enabled)
                        count++;
                }
                return count;
            }
        }

        public ChunkDrawDistanceController(ConfrontationAtmosphere atmosphere, bool manageShadowDistance = true)
        {
            this.atmosphere = atmosphere;
            this.manageShadowDistance = manageShadowDistance;
            autoTier = ChunkDrawDistanceSettings.DefaultAutoTier();
            ChunkDrawDistanceSettings.ReadSettings();
            ApplyTargets(immediate: true);
        }

        public void RegisterChunk(Chunck chunk)
        {
            if (disposed || chunk == null)
                return;

            trackedChunks.Add(chunk);
        }

        public void AttachFoliageLayer(VoxelFoliageLayer layer)
        {
            foliageLayer = layer;
            if (foliageLayer != null)
            {
                foliageBaseDrawDistance = foliageLayer.DrawDistance;
                foliageBaseFadeStart = foliageLayer.FadeStartDistance;
                hasFoliageBaseline = true;
                ApplyFoliageDistance();
            }
            else
            {
                hasFoliageBaseline = false;
            }
        }

        public void NotifyWorldReady()
        {
            worldReady = true;
            warmupRemaining = AutoWarmupSeconds;
            lastAutoFps = 0f;
            autoElapsed = 0f;
            autoFrames = 0;
            lowFpsSeconds = 0;
            highFpsSeconds = 0;
            forceCullNext = true;
        }

        public void ReloadFromSettings(Camera activeCamera)
        {
            if (disposed)
                return;

            ChunkDrawDistanceSettings.ReadSettings();
            autoTier = ChunkDrawDistanceSettings.DefaultAutoTier();
            lastAutoFps = 0f;
            autoElapsed = 0f;
            autoFrames = 0;
            lowFpsSeconds = 0;
            highFpsSeconds = 0;
            ApplyTargets(immediate: true);

            if (activeCamera != null)
                UpdateVisibility(0f, activeCamera);
        }

        public void ApplyCurrentProfileImmediate(Camera activeCamera)
        {
            if (disposed)
                return;

            ApplyTargets(immediate: true);
            if (activeCamera != null)
                UpdateVisibility(0f, activeCamera);
        }

        public bool IsChunkInRange(Vector3 chunkOrigin, int chunkSize, Camera activeCamera)
        {
            if (float.IsPositiveInfinity(currentChunkDistance) || activeCamera == null)
                return true;

            float distSq = SqrDistanceToChunkBounds(activeCamera.transform.position, chunkOrigin, chunkSize);
            return distSq <= currentChunkDistance * currentChunkDistance;
        }

        public void TickAdaptation(float unscaledDeltaTime, bool isWorldReady, bool isGameplayActive)
        {
            if (disposed)
                return;

            if (isWorldReady && !worldReady)
                NotifyWorldReady();

            if (ChunkDrawDistanceSettings.Mode != ChunkDrawDistanceMode.Auto)
                return;

            if (!worldReady || !isGameplayActive || Time.timeScale <= 0f || unscaledDeltaTime <= 0f)
                return;

            if (warmupRemaining > 0f)
            {
                warmupRemaining -= unscaledDeltaTime;
                return;
            }

            autoElapsed += unscaledDeltaTime;
            autoFrames++;
            if (autoElapsed < AutoSampleInterval)
                return;

            float fps = autoFrames / autoElapsed;
            lastAutoFps = fps;
            autoElapsed = 0f;
            autoFrames = 0;

            if (fps < AutoDownFpsThreshold)
            {
                highFpsSeconds = 0;
                if (++lowFpsSeconds >= AutoDownConfirmSeconds && autoTier > (int)ChunkDrawDistanceMode.Near)
                {
                    autoTier--;
                    lowFpsSeconds = 0;
                    ApplyTargets(immediate: false);
                }
            }
            else if (fps >= AutoUpFpsThreshold)
            {
                lowFpsSeconds = 0;
                if (++highFpsSeconds >= AutoUpConfirmSeconds && autoTier < (int)ChunkDrawDistanceMode.Max)
                {
                    autoTier++;
                    highFpsSeconds = 0;
                    ApplyTargets(immediate: false);
                }
            }
            else
            {
                lowFpsSeconds = 0;
                highFpsSeconds = 0;
            }
        }

        public void UpdateVisibility(float unscaledDeltaTime, Camera activeCamera)
        {
            if (disposed)
                return;

            AdvanceTransitions(unscaledDeltaTime);

            if (activeCamera == null)
                return;

            var position = activeCamera.transform.position;
            atmosphere?.UpdateParticleVisibility(position);
            UpdateVisibilityForPosition(position);
        }

        public void UpdateVisibilityForPosition(Vector3 camPos)
        {
            if (disposed)
                return;

            bool targetUnbounded = float.IsPositiveInfinity(currentChunkDistance);
            bool lastWasUnbounded = float.IsPositiveInfinity(lastAppliedChunkDistance);

            if (targetUnbounded)
            {
                if (!lastWasUnbounded || forceCullNext)
                {
                    SetAllChunksVisible();
                    lastAppliedChunkDistance = float.PositiveInfinity;
                    lastCameraPos = camPos;
                    hasCameraSample = true;
                    forceCullNext = false;
                    forceExactRadiusNext = false;
                }
                return;
            }

            bool camMoved = !hasCameraSample || (camPos - lastCameraPos).sqrMagnitude >= CameraMoveThresholdSq;
            bool distChanged = float.IsNaN(lastAppliedChunkDistance)
                || lastWasUnbounded
                || Mathf.Abs(currentChunkDistance - lastAppliedChunkDistance) >= DistanceStepThreshold;

            if (!forceCullNext && !camMoved && !distChanged)
                return;

            bool tightened = !float.IsNaN(lastAppliedChunkDistance)
                && (lastWasUnbounded || currentChunkDistance < lastAppliedChunkDistance);
            bool exactRadius = forceExactRadiusNext || tightened;

            CullChunksAt(camPos, currentChunkDistance, exactRadius);

            lastAppliedChunkDistance = currentChunkDistance;
            lastCameraPos = camPos;
            hasCameraSample = true;
            forceCullNext = false;
            forceExactRadiusNext = false;
        }

        public void ForceSetDistancesForTest(float chunkDistance, float shadowDistance, float foliageMaxDistance, Vector3 camPos)
        {
            currentChunkDistance = targetChunkDistance = chunkDistance;
            currentShadowDistance = targetShadowDistance = shadowDistance;
            currentFoliageMaxDistance = targetFoliageMaxDistance = foliageMaxDistance;
            forceCullNext = true;
            forceExactRadiusNext = true;
            ApplyAtmosphereDistance();
            ApplyFoliageDistance();
            ApplyShadowDistance();
            UpdateVisibilityForPosition(camPos);
        }

        public static float SqrDistanceToChunkBounds(Vector3 point, Vector3 chunkMin, int chunkSize)
        {
            // GenerateChunkMeshJob emits vertices in [x - 1 .. x + size - 1] and [0 .. size] in Y/Z.
            float minX = chunkMin.x - 1f;
            float maxX = minX + chunkSize;
            float minY = chunkMin.y;
            float maxY = minY + chunkSize;
            float minZ = chunkMin.z;
            float maxZ = minZ + chunkSize;

            float dx = point.x < minX ? minX - point.x : (point.x > maxX ? point.x - maxX : 0f);
            float dy = point.y < minY ? minY - point.y : (point.y > maxY ? point.y - maxY : 0f);
            float dz = point.z < minZ ? minZ - point.z : (point.z > maxZ ? point.z - maxZ : 0f);
            return (dx * dx) + (dy * dy) + (dz * dz);
        }

        void ApplyTargets(bool immediate)
        {
            int tier = ActiveTier;
            ChunkDrawDistanceProfile profile = ChunkDrawDistanceSettings.GetProfile(tier);
            targetChunkDistance = profile.chunkDistance;
            targetShadowDistance = profile.shadowDistance;
            targetFoliageMaxDistance = profile.foliageMaxDistance;

            if (immediate)
            {
                currentChunkDistance = targetChunkDistance;
                currentShadowDistance = targetShadowDistance;
                currentFoliageMaxDistance = targetFoliageMaxDistance;
                forceCullNext = true;
                forceExactRadiusNext = true;
                ApplyAtmosphereDistance();
                ApplyFoliageDistance();
                ApplyShadowDistance();
            }
        }

        void AdvanceTransitions(float dt)
        {
            if (dt <= 0f)
                return;

            bool chunkChanged = StepDistance(ref currentChunkDistance, targetChunkDistance, dt);
            bool shadowChanged = StepDistance(ref currentShadowDistance, targetShadowDistance, dt);
            bool foliageChanged = StepDistance(ref currentFoliageMaxDistance, targetFoliageMaxDistance, dt);

            if (chunkChanged)
                ApplyAtmosphereDistance();
            if (foliageChanged)
                ApplyFoliageDistance();
            if (shadowChanged || chunkChanged)
                ApplyShadowDistance();
        }

        static bool StepDistance(ref float current, float target, float dt)
        {
            if (float.IsPositiveInfinity(current) && float.IsPositiveInfinity(target))
                return false;

            if (Mathf.Approximately(current, target))
                return false;

            float effectiveStart = float.IsPositiveInfinity(current) ? AutoUnboundedBlendCeiling : current;
            float effectiveTarget = float.IsPositiveInfinity(target) ? AutoUnboundedBlendCeiling : target;
            float next = Mathf.MoveTowards(effectiveStart, effectiveTarget, TransitionSpeed * dt);

            if (float.IsPositiveInfinity(target) && next >= AutoUnboundedBlendCeiling - 0.5f)
                current = float.PositiveInfinity;
            else
                current = next;

            return true;
        }

        void SetAllChunksVisible()
        {
            for (int i = trackedChunks.Count - 1; i >= 0; i--)
            {
                Chunck chunk = trackedChunks[i];
                if (chunk == null)
                {
                    RemoveDeadChunkAt(i);
                    continue;
                }
                chunk.SetInDrawDistance(true);
            }
        }

        void CullChunksAt(Vector3 camPos, float radius, bool exactRadius)
        {
            float showSq = radius * radius;
            float hideDist = exactRadius ? radius : (radius + HysteresisMargin);
            float hideSq = hideDist * hideDist;

            for (int i = trackedChunks.Count - 1; i >= 0; i--)
            {
                Chunck chunk = trackedChunks[i];
                if (chunk == null)
                {
                    RemoveDeadChunkAt(i);
                    continue;
                }

                float distSq = SqrDistanceToChunkBounds(camPos, chunk.pos, chunk.size);
                bool nextVisible = chunk.inDrawDistance ? (distSq <= hideSq) : (distSq <= showSq);
                chunk.SetInDrawDistance(nextVisible);
            }
        }

        void RemoveDeadChunkAt(int index)
        {
            int last = trackedChunks.Count - 1;
            if (index != last)
                trackedChunks[index] = trackedChunks[last];
            trackedChunks.RemoveAt(last);
        }

        void ApplyAtmosphereDistance()
        {
            if (atmosphere == null)
                return;

            if (!float.IsNaN(lastAppliedAtmosphereDistance)
                && Mathf.Approximately(lastAppliedAtmosphereDistance, currentChunkDistance))
                return;

            lastAppliedAtmosphereDistance = currentChunkDistance;
            atmosphere.ApplyDrawDistance(currentChunkDistance);
        }

        void ApplyFoliageDistance()
        {
            if (foliageLayer == null || !hasFoliageBaseline)
                return;

            float targetDraw = float.IsPositiveInfinity(currentFoliageMaxDistance)
                ? foliageBaseDrawDistance
                : Mathf.Min(foliageBaseDrawDistance, currentFoliageMaxDistance);

            if (!float.IsPositiveInfinity(currentChunkDistance))
                targetDraw = Mathf.Min(targetDraw, Mathf.Max(8f, currentChunkDistance * 0.65f));

            float ratio = foliageBaseDrawDistance > 0.01f
                ? (foliageBaseFadeStart / foliageBaseDrawDistance)
                : 0.68f;
            float targetFade = Mathf.Clamp(targetDraw * ratio, 0f, Mathf.Max(0f, targetDraw - 0.5f));

            foliageLayer.DrawDistance = targetDraw;
            foliageLayer.FadeStartDistance = targetFade;
        }

        void ApplyShadowDistance()
        {
            if (!manageShadowDistance)
                return;

            UniversalRenderPipelineAsset asset = ResolveActiveUrpAsset();
            if (asset == null)
                return;

            if (!hasSavedShadow || savedShadowAsset != asset)
            {
                RestoreShadowDistance();
                savedShadowAsset = asset;
                savedShadowDistance = asset.shadowDistance;
                hasSavedShadow = true;
            }

            float target = float.IsPositiveInfinity(currentShadowDistance)
                ? savedShadowDistance
                : Mathf.Min(savedShadowDistance, currentShadowDistance);
            if (atmosphere != null)
                target = Mathf.Min(target, atmosphere.FogShadowLimit);

            if (!Mathf.Approximately(asset.shadowDistance, target))
                asset.shadowDistance = target;
        }

        void RestoreShadowDistance()
        {
            if (hasSavedShadow && savedShadowAsset != null)
                savedShadowAsset.shadowDistance = savedShadowDistance;

            savedShadowAsset = null;
            hasSavedShadow = false;
        }

        static UniversalRenderPipelineAsset ResolveActiveUrpAsset()
        {
            return (QualitySettings.renderPipeline as UniversalRenderPipelineAsset)
                ?? (GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset)
                ?? (GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset);
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            RestoreShadowDistance();
            trackedChunks.Clear();
            foliageLayer = null;
        }
    }
}
