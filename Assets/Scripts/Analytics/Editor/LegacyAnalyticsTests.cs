using System.Collections.Generic;
using System.IO;
using GamePulse;
using Legacy.Analytics;
using Legacy.Voxel;
using NUnit.Framework;
using UnityEngine;

namespace Legacy.Analytics.Tests
{
    public sealed class LegacyAnalyticsTests
    {
        private const string PlayerIdPrefKey = "GamePulse.PlayerId";

        private bool _hadPlayerIdPref;
        private string _savedPlayerIdPref;
        private GameObject _tempObject;

        [SetUp]
        public void SetUp()
        {
            _hadPlayerIdPref = PlayerPrefs.HasKey(PlayerIdPrefKey);
            _savedPlayerIdPref = PlayerPrefs.GetString(PlayerIdPrefKey, string.Empty);
        }

        [TearDown]
        public void TearDown()
        {
            if (_tempObject != null)
            {
                Object.DestroyImmediate(_tempObject);
                _tempObject = null;
            }

            if (_hadPlayerIdPref)
                PlayerPrefs.SetString(PlayerIdPrefKey, _savedPlayerIdPref);
            else
                PlayerPrefs.DeleteKey(PlayerIdPrefKey);
            PlayerPrefs.Save();

            string queuePath = Path.Combine(Application.persistentDataPath, "gamepulse_queue.jsonl");
            if (File.Exists(queuePath))
                File.Delete(queuePath);
        }

        [Test]
        public void CanonicalMapKey_CoversAllKnownBiomesAndFallback()
        {
            Assert.AreEqual("desert_confrontation", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.DesertCanyonConfrontation, 3));
            Assert.AreEqual("no_variants_gorge", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.NoVariantsGorge, 0));
            Assert.AreEqual("red_rock_canyon", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.RedRockCanyon, 4));
            Assert.AreEqual("tomb", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.Tomb, 5));
            Assert.AreEqual("moonlit_valley", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.MoonlitValley, 6));
            Assert.AreEqual("mini_pylons", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.MiniPylons, 2));
            Assert.AreEqual("cold_glacier", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.ColdGlacier, 1));
            Assert.AreEqual("jungle_shrine", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.JungleShrine, 7));
            Assert.AreEqual("map_9", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.HeightmapDefault, 9));
            Assert.AreEqual("unknown_map", AnalyticsHelpers.CanonicalMapKey(MapTerrainStyle.HeightmapDefault, -1));
        }

        [Test]
        public void TryResolveYandexPlayerId_RejectsPlaceholdersAndEditorSimulation()
        {
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(true, true, true, "123456", out _));
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(false, false, true, "123456", out _));
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(false, true, false, "123456", out _));
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(false, true, true, "", out _));
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(false, true, true, "unauthorized", out _));
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(false, true, true, "anonymous", out _));
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(false, true, true, "null", out _));
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(false, true, true, "unknown", out _));
            Assert.IsFalse(AnalyticsHelpers.TryResolveYandexPlayerId(false, true, true, "000", out _));

            Assert.IsTrue(AnalyticsHelpers.TryResolveYandexPlayerId(false, true, true, " 987654321 ", out string resolved));
            Assert.AreEqual("yandex_987654321", resolved);
        }

        [Test]
        public void EnumLabels_ReturnConsistentSnakeCaseTokens()
        {
            Assert.AreEqual("marine", AnalyticsHelpers.TeamLabel(Character.Team.One));
            Assert.AreEqual("noob", AnalyticsHelpers.TeamLabel(Character.Team.Two));
            Assert.AreEqual("none", AnalyticsHelpers.TeamLabel(Character.Team.None));

            Assert.AreEqual("projectile", AnalyticsHelpers.DeathCauseLabel(CharacterDeathCause.Projectile));
            Assert.AreEqual("explosion", AnalyticsHelpers.DeathCauseLabel(CharacterDeathCause.Explosion));
            Assert.AreEqual("fall_out_of_world", AnalyticsHelpers.DeathCauseLabel(CharacterDeathCause.FallOutOfWorld));
            Assert.AreEqual("unknown", AnalyticsHelpers.DeathCauseLabel(CharacterDeathCause.Unknown));

            Assert.AreEqual("auto", AnalyticsHelpers.EffectsQualityLabel(0));
            Assert.AreEqual("high", AnalyticsHelpers.EffectsQualityLabel(3));
            Assert.AreEqual("auto", AnalyticsHelpers.DrawDistanceLabel(0));
            Assert.AreEqual("max", AnalyticsHelpers.DrawDistanceLabel(4));
        }

        [Test]
        public void SettingsSnapshot_DetectsActualModificationsOnly()
        {
            var initial = new AnalyticsSettingsSnapshot(false, true, 0, 2);
            var unchanged = new AnalyticsSettingsSnapshot(false, true, 0, 2);
            var changed = new AnalyticsSettingsSnapshot(true, true, 0, 2);

            Assert.IsTrue(initial == unchanged);
            Assert.IsFalse(initial != unchanged);
            Assert.IsTrue(initial != changed);
        }

        [Test]
        public void MatchTelemetryState_TracksMilestonesDeduplicatesDeathsAndComputesPerf()
        {
            var state = new MatchTelemetryState();
            state.ResetForNewMatch(2);
            Assert.AreEqual(2, state.MatchAttempt);
            Assert.IsFalse(state.MatchStarted);

            state.MarkWaitedForWorld();
            Assert.IsTrue(state.WaitedForWorld);

            state.BeginMatch("cold_glacier", 10f, 1250f);
            Assert.IsTrue(state.MatchStarted);
            Assert.AreEqual("cold_glacier", state.LevelId);
            Assert.AreEqual(1250f, state.WorldLoadMs, 0.01f);

            // First combat action fires only once across shots and grenades.
            Assert.IsTrue(state.RecordShot());
            Assert.IsFalse(state.RecordShot());
            Assert.IsFalse(state.RecordGrenade());
            Assert.AreEqual(2, state.ShotsFired);
            Assert.AreEqual(1, state.GrenadesThrown);

            // First kill fires only once per match.
            Assert.IsTrue(state.RecordKill());
            Assert.IsFalse(state.RecordKill());
            Assert.AreEqual(2, state.PlayerKills);
            Assert.AreEqual(2, state.KillsThisLife);

            // Death deduplication prevents double counting Health_Changed + FallOutOfWorld.
            Assert.IsTrue(state.TryRecordDeath());
            Assert.IsFalse(state.TryRecordDeath());
            Assert.AreEqual(1, state.PlayerDeaths);

            // Respawn resets per-life counters while keeping match totals.
            state.BeginRespawnLife(25f);
            Assert.AreEqual(0, state.KillsThisLife);
            Assert.IsTrue(state.TryRecordDeath());
            Assert.AreEqual(2, state.PlayerDeaths);

            state.RecordVehicleBoard();
            Assert.AreEqual(1, state.VehicleBoards);

            // Paused frames must be ignored; need >= 30 valid frames for perf summary.
            for (int i = 0; i < 20; i++)
                state.AccumulateFrame(1f / 60f, gameplayPaused: true);
            Assert.IsFalse(state.TryGetMatchPerf(out _, out _));

            for (int i = 0; i < 40; i++)
                state.AccumulateFrame(1f / 50f, gameplayPaused: false);
            Assert.IsTrue(state.TryGetMatchPerf(out float avgFps, out float minFps));
            Assert.AreEqual(50f, avgFps, 0.5f);
            Assert.AreEqual(50f, minFps, 0.5f);

            Assert.IsTrue(state.TryMarkMatchEnded());
            Assert.IsFalse(state.TryMarkMatchEnded());
        }

        [Test]
        public void MatchTelemetryState_TracksDamageRegenAndResetsPerLife()
        {
            var state = new MatchTelemetryState();
            state.ResetForNewMatch(1);
            state.BeginMatch("desert_confrontation", 5f, 400f);

            state.RecordDamage(40f);
            state.RecordDamage(0f);
            state.RecordRegenActivation();
            state.RecordHeal(15f, reachedFullHealth: false);
            state.RecordHeal(25f, reachedFullHealth: true);

            Assert.AreEqual(40f, state.DamageTaken, 0.001f);
            Assert.AreEqual(40f, state.DamageTakenThisLife, 0.001f);
            Assert.AreEqual(40f, state.HpRegenerated, 0.001f);
            Assert.AreEqual(40f, state.HpRegeneratedThisLife, 0.001f);
            Assert.AreEqual(1, state.RegenActivations);
            Assert.AreEqual(1, state.RegenActivationsThisLife);
            Assert.AreEqual(1, state.FullHeals);
            Assert.AreEqual(1, state.FullHealsThisLife);

            state.BeginRespawnLife(20f);
            Assert.AreEqual(0f, state.DamageTakenThisLife, 0.001f);
            Assert.AreEqual(0f, state.HpRegeneratedThisLife, 0.001f);
            Assert.AreEqual(0, state.RegenActivationsThisLife);
            Assert.AreEqual(0, state.FullHealsThisLife);

            state.RecordDamage(20f);
            Assert.AreEqual(60f, state.DamageTaken, 0.001f);
            Assert.AreEqual(20f, state.DamageTakenThisLife, 0.001f);
            Assert.AreEqual(40f, state.HpRegenerated, 0.001f);
            Assert.AreEqual(1, state.RegenActivations);
            Assert.AreEqual(1, state.FullHeals);

            state.ResetForNewMatch(2);
            Assert.AreEqual(0f, state.DamageTaken, 0.001f);
            Assert.AreEqual(0f, state.HpRegenerated, 0.001f);
            Assert.AreEqual(0, state.RegenActivations);
            Assert.AreEqual(0, state.FullHeals);
        }

        [Test]
        public void GameAnalyticsClient_ConfigureAndSetPlayerId_TransitionsCleanly()
        {
            PlayerPrefs.DeleteKey(PlayerIdPrefKey);
            PlayerPrefs.Save();

            _tempObject = new GameObject("TestAnalyticsClient");
            var client = _tempObject.AddComponent<GameAnalyticsClient>();
            Assert.IsFalse(client.IsConfigured);

            client.Configure("https://analytics.devworldofmine.online/", "ga_test_key", "0.1-test");
            Assert.IsTrue(client.IsConfigured);

            string initialAnon = client.GetPlayerId();
            Assert.IsNotNull(initialAnon);
            Assert.IsTrue(initialAnon.StartsWith("anon_"));

            client.Track("team_select_open", new Dictionary<string, object> { { "map", "cold_glacier" } });
            client.SetPlayerId("yandex_4242", mergeAnonymousSession: true);
            Assert.AreEqual("yandex_4242", client.GetPlayerId());
            Assert.AreEqual("yandex_4242", PlayerPrefs.GetString(PlayerIdPrefKey));

            // Should safely no-op outside WebGL/player runtime without throwing.
            Assert.IsFalse(client.FlushViaBeacon());
            client.NotifyWebVisibilityChanged(false);
            client.NotifyWebVisibilityChanged(true);
        }

        [Test]
        public void GameAnalyticsClient_TracksMaxQueueCapacitySafely()
        {
            PlayerPrefs.DeleteKey(PlayerIdPrefKey);
            PlayerPrefs.Save();

            _tempObject = new GameObject("TestAnalyticsCapacity");
            var client = _tempObject.AddComponent<GameAnalyticsClient>();
            client.Configure("https://analytics.devworldofmine.online/", "ga_test_key", "0.1-test");

            // Verify rapid queueing past MaxQueueSize (2000) does not throw or corrupt state.
            for (int i = 0; i < 2050; i++)
            {
                client.Track("burst_event", new Dictionary<string, object> { { "idx", i } });
            }

            Assert.IsTrue(client.IsConfigured);
        }
    }
}
