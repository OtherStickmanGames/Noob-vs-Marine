using System;
using Legacy.Voxel;
using UnityEngine;

namespace Legacy.Analytics
{
    /// <summary>
    /// Snapshot of persisted graphics and HUD settings for detecting actual user edits.
    /// </summary>
    public readonly struct AnalyticsSettingsSnapshot : IEquatable<AnalyticsSettingsSnapshot>
    {
        public readonly bool ShowFps;
        public readonly bool Shake;
        public readonly int EffectsQuality;
        public readonly int DrawDistanceMode;

        public AnalyticsSettingsSnapshot(bool showFps, bool shake, int effectsQuality, int drawDistanceMode)
        {
            ShowFps = showFps;
            Shake = shake;
            EffectsQuality = effectsQuality;
            DrawDistanceMode = drawDistanceMode;
        }

        public bool Equals(AnalyticsSettingsSnapshot other) =>
            ShowFps == other.ShowFps &&
            Shake == other.Shake &&
            EffectsQuality == other.EffectsQuality &&
            DrawDistanceMode == other.DrawDistanceMode;

        public override bool Equals(object obj) => obj is AnalyticsSettingsSnapshot other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(ShowFps, Shake, EffectsQuality, DrawDistanceMode);

        public static bool operator ==(AnalyticsSettingsSnapshot left, AnalyticsSettingsSnapshot right) => left.Equals(right);

        public static bool operator !=(AnalyticsSettingsSnapshot left, AnalyticsSettingsSnapshot right) => !left.Equals(right);
    }

    /// <summary>
    /// Pure helper functions and per-match accumulator state for Legacy 6 telemetry.
    /// Separated from MonoBehaviour orchestration for deterministic unit testing.
    /// </summary>
    public static class AnalyticsHelpers
    {
        /// <summary>
        /// Converts a map terrain style (or fallback index) into a stable snake_case level ID.
        /// </summary>
        public static string CanonicalMapKey(MapTerrainStyle style, int mapIndex)
        {
            switch (style)
            {
                case MapTerrainStyle.DesertCanyonConfrontation: return "desert_confrontation";
                case MapTerrainStyle.NoVariantsGorge: return "no_variants_gorge";
                case MapTerrainStyle.RedRockCanyon: return "red_rock_canyon";
                case MapTerrainStyle.Tomb: return "tomb";
                case MapTerrainStyle.MoonlitValley: return "moonlit_valley";
                case MapTerrainStyle.MiniPylons: return "mini_pylons";
                case MapTerrainStyle.ColdGlacier: return "cold_glacier";
                case MapTerrainStyle.JungleShrine: return "jungle_shrine";
                default: return mapIndex >= 0 ? $"map_{mapIndex}" : "unknown_map";
            }
        }

        /// <summary>
        /// Maps a Character.Team enum value to a readable lowercase analytics label.
        /// </summary>
        public static string TeamLabel(Character.Team team)
        {
            switch (team)
            {
                case Character.Team.One: return "marine";
                case Character.Team.Two: return "noob";
                default: return "none";
            }
        }

        /// <summary>
        /// Maps a CharacterDeathCause enum value to a snake_case analytics label.
        /// </summary>
        public static string DeathCauseLabel(CharacterDeathCause cause)
        {
            switch (cause)
            {
                case CharacterDeathCause.Projectile: return "projectile";
                case CharacterDeathCause.Explosion: return "explosion";
                case CharacterDeathCause.FallOutOfWorld: return "fall_out_of_world";
                default: return "unknown";
            }
        }

        /// <summary>
        /// Maps ShotFeedback quality index (0..3) to an English analytics label.
        /// </summary>
        public static string EffectsQualityLabel(int qualityIndex)
        {
            switch (qualityIndex)
            {
                case 0: return "auto";
                case 1: return "low";
                case 2: return "medium";
                case 3: return "high";
                default: return "unknown";
            }
        }

        /// <summary>
        /// Maps ChunkDrawDistanceMode index (0..4) to an English analytics label.
        /// </summary>
        public static string DrawDistanceLabel(int modeIndex)
        {
            switch (modeIndex)
            {
                case 0: return "auto";
                case 1: return "near";
                case 2: return "medium";
                case 3: return "far";
                case 4: return "max";
                default: return "unknown";
            }
        }

        /// <summary>
        /// Validates and formats a Yandex Games player ID so placeholder/editor IDs never collide.
        /// </summary>
        public static bool TryResolveYandexPlayerId(
            bool isEditor,
            bool sdkEnabled,
            bool isAuthorized,
            string rawPlayerId,
            out string formattedId)
        {
            formattedId = null;
            if (isEditor || !sdkEnabled || !isAuthorized || string.IsNullOrWhiteSpace(rawPlayerId))
                return false;

            string trimmed = rawPlayerId.Trim();
            if (string.Equals(trimmed, "unauthorized", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "anonymous", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "unknown", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "000", StringComparison.Ordinal))
            {
                return false;
            }

            formattedId = "yandex_" + trimmed;
            return true;
        }
    }

    /// <summary>
    /// Tracks per-match counters, combat milestones, death deduplication, and match FPS metrics.
    /// </summary>
    public sealed class MatchTelemetryState
    {
        public string LevelId { get; private set; }
        public int MatchAttempt { get; private set; }
        public bool MatchStarted { get; private set; }
        public bool MatchEnded { get; private set; }
        public bool FirstCombatTracked { get; private set; }
        public bool FirstKillTracked { get; private set; }
        public bool DeathRecordedForCurrentLife { get; private set; }

        public float MatchStartRealtime { get; private set; }
        public float LifeStartRealtime { get; private set; }
        public float ActivePlaySeconds { get; private set; }
        public float WorldLoadMs { get; private set; }
        public bool WaitedForWorld { get; private set; }

        public int ShotsFired { get; private set; }
        public int GrenadesThrown { get; private set; }
        public int PlayerKills { get; private set; }
        public int KillsThisLife { get; private set; }
        public int PlayerDeaths { get; private set; }
        public int VehicleBoards { get; private set; }

        public float DamageTaken { get; private set; }
        public float HpRegenerated { get; private set; }
        public int RegenActivations { get; private set; }
        public int FullHeals { get; private set; }

        public float DamageTakenThisLife { get; private set; }
        public float HpRegeneratedThisLife { get; private set; }
        public int RegenActivationsThisLife { get; private set; }
        public int FullHealsThisLife { get; private set; }

        private int _perfFrameCount;
        private double _perfFrameTimeSum;
        private float _perfMinFps = float.MaxValue;

        public void ResetForNewMatch(int attemptNumber)
        {
            LevelId = string.Empty;
            MatchAttempt = Math.Max(1, attemptNumber);
            MatchStarted = false;
            MatchEnded = false;
            FirstCombatTracked = false;
            FirstKillTracked = false;
            DeathRecordedForCurrentLife = false;
            MatchStartRealtime = 0f;
            LifeStartRealtime = 0f;
            ActivePlaySeconds = 0f;
            WorldLoadMs = 0f;
            WaitedForWorld = false;
            ShotsFired = 0;
            GrenadesThrown = 0;
            PlayerKills = 0;
            KillsThisLife = 0;
            PlayerDeaths = 0;
            VehicleBoards = 0;
            DamageTaken = 0f;
            HpRegenerated = 0f;
            RegenActivations = 0;
            FullHeals = 0;
            DamageTakenThisLife = 0f;
            HpRegeneratedThisLife = 0f;
            RegenActivationsThisLife = 0;
            FullHealsThisLife = 0;
            _perfFrameCount = 0;
            _perfFrameTimeSum = 0d;
            _perfMinFps = float.MaxValue;
        }

        public void MarkWaitedForWorld() => WaitedForWorld = true;

        public void BeginMatch(string levelId, float realtimeNow, float worldLoadMs)
        {
            LevelId = levelId ?? string.Empty;
            MatchStarted = true;
            MatchEnded = false;
            MatchStartRealtime = realtimeNow;
            LifeStartRealtime = realtimeNow;
            WorldLoadMs = Math.Max(0f, worldLoadMs);
            DeathRecordedForCurrentLife = false;
            KillsThisLife = 0;
            DamageTakenThisLife = 0f;
            HpRegeneratedThisLife = 0f;
            RegenActivationsThisLife = 0;
            FullHealsThisLife = 0;
        }

        public void BeginRespawnLife(float realtimeNow)
        {
            LifeStartRealtime = realtimeNow;
            DeathRecordedForCurrentLife = false;
            KillsThisLife = 0;
            DamageTakenThisLife = 0f;
            HpRegeneratedThisLife = 0f;
            RegenActivationsThisLife = 0;
            FullHealsThisLife = 0;
        }

        /// <summary>
        /// Records a shot and returns true if this is the first combat action of the match.
        /// </summary>
        public bool RecordShot()
        {
            ShotsFired++;
            if (FirstCombatTracked)
                return false;
            FirstCombatTracked = true;
            return true;
        }

        /// <summary>
        /// Records a grenade throw and returns true if this is the first combat action of the match.
        /// </summary>
        public bool RecordGrenade()
        {
            GrenadesThrown++;
            if (FirstCombatTracked)
                return false;
            FirstCombatTracked = true;
            return true;
        }

        /// <summary>
        /// Records a bot kill by the local player and returns true if this is the first kill of the match.
        /// </summary>
        public bool RecordKill()
        {
            PlayerKills++;
            KillsThisLife++;
            if (FirstKillTracked)
                return false;
            FirstKillTracked = true;
            return true;
        }

        /// <summary>
        /// Records a player death once per life to deduplicate Health_Changed and FallOutOfWorld hooks.
        /// </summary>
        public bool TryRecordDeath()
        {
            if (DeathRecordedForCurrentLife)
                return false;
            DeathRecordedForCurrentLife = true;
            PlayerDeaths++;
            return true;
        }

        public void RecordVehicleBoard() => VehicleBoards++;

        public void RecordDamage(float amount)
        {
            if (amount <= 0f)
                return;

            DamageTaken += amount;
            DamageTakenThisLife += amount;
        }

        public void RecordRegenActivation()
        {
            RegenActivations++;
            RegenActivationsThisLife++;
        }

        public void RecordHeal(float amount, bool reachedFullHealth)
        {
            if (amount <= 0f)
                return;

            HpRegenerated += amount;
            HpRegeneratedThisLife += amount;
            if (reachedFullHealth)
            {
                FullHeals++;
                FullHealsThisLife++;
            }
        }

        public bool TryMarkMatchEnded()
        {
            if (!MatchStarted || MatchEnded)
                return false;
            MatchEnded = true;
            return true;
        }

        public void AccumulateFrame(float unscaledDt, bool gameplayPaused)
        {
            if (!MatchStarted || MatchEnded || gameplayPaused)
                return;

            if (unscaledDt > 0.0005f && unscaledDt < 1.0f)
            {
                ActivePlaySeconds += unscaledDt;
                _perfFrameCount++;
                _perfFrameTimeSum += unscaledDt;
                float fps = 1.0f / unscaledDt;
                if (fps < _perfMinFps)
                    _perfMinFps = fps;
            }
        }

        public bool TryGetMatchPerf(out float avgFps, out float minFps)
        {
            if (_perfFrameCount < 30 || _perfFrameTimeSum <= 0.01d)
            {
                avgFps = 0f;
                minFps = 0f;
                return false;
            }

            avgFps = (float)(_perfFrameCount / _perfFrameTimeSum);
            minFps = _perfMinFps < 1000f ? _perfMinFps : avgFps;
            return true;
        }
    }
}
