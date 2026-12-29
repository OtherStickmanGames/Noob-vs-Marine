using System;
using System.Collections.Generic;
using GamePulse;
using Legacy.Vehicles;
using Legacy.Voxel;
using UnityEngine;
using UnityEngine.SceneManagement;
using YG;

namespace Legacy.Analytics
{
    /// <summary>
    /// Connects Legacy 6 gameplay, UI, vehicle, settings, and Yandex Games SDK events
    /// to the GamePulse GameAnalyticsClient without coupling core game systems to telemetry.
    /// </summary>
    [DefaultExecutionOrder(10)]
    [RequireComponent(typeof(GameAnalyticsClient))]
    public sealed class LegacyAnalytics : MonoBehaviour
    {
        private const string ShowFpsPrefKey = "Legacy.Settings.FpsCounter";

        public static LegacyAnalytics Instance { get; private set; }

        private readonly MatchTelemetryState _state = new MatchTelemetryState();
        private GameAnalyticsClient _client;

        private int _matchCounter;
        private bool _yandexIdentityChecked;
        private bool _teamSelectOpenedSent;
        private bool _pendingTeamSelectOpen;
        private Character.Team _lastSelectedTeam = Character.Team.None;
        private string _pendingRespawnSource = "death_screen";
        private bool _hasOpenSettingsSnapshot;
        private AnalyticsSettingsSnapshot _openSettingsSnapshot;
        private string _lastFullAdSource = "startup";

        private GameManager _boundGame;
        private WorldGeneratorInit _boundWorld;
        private Character _boundPlayerChar;
        private HealthComponent _boundPlayerHealth;
        private HealthRegeneration _boundPlayerRegen;
        private bool _globalSubscribed;
        private bool _sceneEventsSubscribed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Instance = null;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                enabled = false;
                Destroy(this);
                return;
            }

            Instance = this;
            _client = GetComponent<GameAnalyticsClient>();
            SubscribeGlobalEvents();
            BindCurrentScene();
        }

        private void Start()
        {
            TrySyncYandexIdentity(emitAuthEvent: false);
            TryFlushPendingTeamSelectOpen();
        }

        private void Update()
        {
            if (!CanSend())
                return;

            _state.AccumulateFrame(Time.unscaledDeltaTime, GameManager.IsGameplayInputBlocked);
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            UnsubscribeSceneBindings();
            UnsubscribeGlobalEvents();
        }

        private bool CanSend() =>
            _client != null &&
            _client.IsTrackingActive;

        private void TrackSafe(string eventName, Dictionary<string, object> props = null)
        {
            if (!CanSend())
                return;
            _client.Track(eventName, props);
        }

        private void SubscribeGlobalEvents()
        {
            if (_globalSubscribed)
                return;
            _globalSubscribed = true;

            SceneManager.sceneLoaded += HandleSceneLoaded;
            Application.focusChanged += HandleApplicationFocusChanged;

            UI.OnTeamSelectOpened += HandleTeamSelectOpened;
            UI.OnWaitWorldStarted += HandleWaitWorldStarted;
            UI.OnPlayAgainClicked += HandlePlayAgainClicked;

            GameSettingsMenu.OnSettingsMenuToggled += HandleSettingsMenuToggled;
            GameSettingsMenu.OnRespawnClicked += HandleRespawnClicked;

            VehicleSeat.OnSeatEntered += HandleSeatEntered;
            SkatCompanion.OnPlayerCalledCompanion += HandlePlayerCalledCompanion;
            SkatCraft.OnTurretShotFired += HandleTurretShotFired;

            EventsHolder.characterAnniged.AddListener(HandleAnyCharacterAnniged);

            YandexGame.GetDataEvent += HandleYandexGetData;
            YandexGame.onShowWindowGame += HandleWindowShown;
            YandexGame.onHideWindowGame += HandleWindowHidden;
            YandexGame.OpenFullAdEvent += HandleFullAdOpened;
            YandexGame.CloseFullAdEvent += HandleFullAdClosed;
            YandexGame.ErrorFullAdEvent += HandleFullAdError;
            YandexGame.OpenVideoEvent += HandleVideoAdOpened;
            YandexGame.CloseVideoEvent += HandleVideoAdClosed;
            YandexGame.RewardVideoEvent += HandleVideoAdRewarded;
            YandexGame.ErrorVideoEvent += HandleVideoAdError;
        }

        private void UnsubscribeGlobalEvents()
        {
            if (!_globalSubscribed)
                return;
            _globalSubscribed = false;

            SceneManager.sceneLoaded -= HandleSceneLoaded;
            Application.focusChanged -= HandleApplicationFocusChanged;

            UI.OnTeamSelectOpened -= HandleTeamSelectOpened;
            UI.OnWaitWorldStarted -= HandleWaitWorldStarted;
            UI.OnPlayAgainClicked -= HandlePlayAgainClicked;

            GameSettingsMenu.OnSettingsMenuToggled -= HandleSettingsMenuToggled;
            GameSettingsMenu.OnRespawnClicked -= HandleRespawnClicked;

            VehicleSeat.OnSeatEntered -= HandleSeatEntered;
            SkatCompanion.OnPlayerCalledCompanion -= HandlePlayerCalledCompanion;
            SkatCraft.OnTurretShotFired -= HandleTurretShotFired;

            EventsHolder.characterAnniged.RemoveListener(HandleAnyCharacterAnniged);

            YandexGame.GetDataEvent -= HandleYandexGetData;
            YandexGame.onShowWindowGame -= HandleWindowShown;
            YandexGame.onHideWindowGame -= HandleWindowHidden;
            YandexGame.OpenFullAdEvent -= HandleFullAdOpened;
            YandexGame.CloseFullAdEvent -= HandleFullAdClosed;
            YandexGame.ErrorFullAdEvent -= HandleFullAdError;
            YandexGame.OpenVideoEvent -= HandleVideoAdOpened;
            YandexGame.CloseVideoEvent -= HandleVideoAdClosed;
            YandexGame.RewardVideoEvent -= HandleVideoAdRewarded;
            YandexGame.ErrorVideoEvent -= HandleVideoAdError;
        }

        private void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            BindCurrentScene();
        }

        private void BindCurrentScene()
        {
            UnsubscribeSceneBindings();

            _matchCounter++;
            _state.ResetForNewMatch(_matchCounter);
            _teamSelectOpenedSent = false;
            _pendingTeamSelectOpen = false;
            _lastSelectedTeam = Character.Team.None;
            _pendingRespawnSource = "death_screen";
            _hasOpenSettingsSnapshot = false;

            _boundGame = GameManager.Single;
            _boundWorld = WorldGeneratorInit.Inst;

            if (_boundWorld != null)
                _boundWorld.MapInitialized += HandleWorldMapInitialized;

            if (_boundGame != null && !_sceneEventsSubscribed)
            {
                _sceneEventsSubscribed = true;
                _boundGame.onTeamChoosed.AddListener(HandleTeamChosen);
                _boundGame.onPlayerSpawned.AddListener(HandlePlayerSpawned);
                _boundGame.onPlayerKilledEnemy.AddListener(HandlePlayerKilledEnemy);
                _boundGame.onPlayerDiedWithDamager.AddListener(HandlePlayerDied);
                _boundGame.onPlayerTeamWin.AddListener(HandlePlayerTeamWin);
                _boundGame.onEnemyTeamWin.AddListener(HandleEnemyTeamWin);
            }
        }

        private void UnsubscribeSceneBindings()
        {
            UnbindPlayerCharacter();

            if (_boundGame != null && _sceneEventsSubscribed)
            {
                _boundGame.onTeamChoosed.RemoveListener(HandleTeamChosen);
                _boundGame.onPlayerSpawned.RemoveListener(HandlePlayerSpawned);
                _boundGame.onPlayerKilledEnemy.RemoveListener(HandlePlayerKilledEnemy);
                _boundGame.onPlayerDiedWithDamager.RemoveListener(HandlePlayerDied);
                _boundGame.onPlayerTeamWin.RemoveListener(HandlePlayerTeamWin);
                _boundGame.onEnemyTeamWin.RemoveListener(HandleEnemyTeamWin);
            }

            if (_boundWorld != null)
                _boundWorld.MapInitialized -= HandleWorldMapInitialized;

            _sceneEventsSubscribed = false;
            _boundGame = null;
            _boundWorld = null;
        }

        private void BindPlayerCharacter(Character character)
        {
            UnbindPlayerCharacter();
            if (character == null)
                return;

            _boundPlayerChar = character;
            _boundPlayerChar.onShot += HandlePlayerShot;
            _boundPlayerChar.onGrenadeThrow += HandlePlayerGrenadeThrow;

            _boundPlayerHealth = character.GetComponent<HealthComponent>();
            if (_boundPlayerHealth != null)
            {
                _boundPlayerHealth.Damaged += HandlePlayerDamaged;
                _boundPlayerHealth.Healed += HandlePlayerHealed;
            }

            _boundPlayerRegen = character.GetComponent<HealthRegeneration>();
            if (_boundPlayerRegen != null)
            {
                _boundPlayerRegen.RegenStarted += HandlePlayerRegenStarted;
            }
        }

        private void UnbindPlayerCharacter()
        {
            if (_boundPlayerHealth != null)
            {
                _boundPlayerHealth.Damaged -= HandlePlayerDamaged;
                _boundPlayerHealth.Healed -= HandlePlayerHealed;
                _boundPlayerHealth = null;
            }

            if (_boundPlayerRegen != null)
            {
                _boundPlayerRegen.RegenStarted -= HandlePlayerRegenStarted;
                _boundPlayerRegen = null;
            }

            if (_boundPlayerChar == null)
                return;

            _boundPlayerChar.onShot -= HandlePlayerShot;
            _boundPlayerChar.onGrenadeThrow -= HandlePlayerGrenadeThrow;
            _boundPlayerChar = null;
        }

        private void HandleApplicationFocusChanged(bool hasFocus)
        {
            if (!hasFocus && CanSend())
                _client.Flush();
        }

        private void HandleWindowShown()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (CanSend())
                _client.NotifyWebVisibilityChanged(true);
#endif
        }

        private void HandleWindowHidden()
        {
            if (!CanSend())
                return;

#if UNITY_WEBGL && !UNITY_EDITOR
            _client.NotifyWebVisibilityChanged(false);
#else
            _client.Flush();
#endif
        }

        private void HandleYandexGetData()
        {
            TrySyncYandexIdentity(emitAuthEvent: true);
        }

        private void TrySyncYandexIdentity(bool emitAuthEvent)
        {
            if (!CanSend())
                return;

            if (!AnalyticsHelpers.TryResolveYandexPlayerId(
                    Application.isEditor,
                    YandexGame.SDKEnabled,
                    YandexGame.auth,
                    YandexGame.playerId,
                    out string yandexId))
            {
                return;
            }

            string prevId = _client.GetPlayerId();
            if (string.Equals(prevId, yandexId, StringComparison.Ordinal))
                return;

            bool wasAnonymous = !string.IsNullOrEmpty(prevId) && prevId.StartsWith("anon_", StringComparison.Ordinal);
            _client.SetPlayerId(yandexId, mergeAnonymousSession: true);

            if (emitAuthEvent && wasAnonymous && !_yandexIdentityChecked)
            {
                _yandexIdentityChecked = true;
                TrackSafe("yandex_auth_resolved", new Dictionary<string, object>
                {
                    { "device_type", YandexGame.EnvironmentData.deviceType ?? "desktop" },
                    { "lang", YandexGame.lang ?? "ru" },
                });
            }
        }

        private string CurrentMapKey()
        {
            if (_boundWorld == null)
                _boundWorld = WorldGeneratorInit.Inst;

            return _boundWorld != null
                ? AnalyticsHelpers.CanonicalMapKey(_boundWorld.ActiveTerrainStyle, _boundWorld.ActiveMapIndex)
                : "unknown_map";
        }

        private string CurrentMapName()
        {
            if (_boundWorld == null)
                _boundWorld = WorldGeneratorInit.Inst;

            return _boundWorld != null ? _boundWorld.ActiveMapName : string.Empty;
        }

        private static AnalyticsSettingsSnapshot CaptureSettingsSnapshot()
        {
            ShotFeedback.ReadSettings();
            ChunkDrawDistanceSettings.ReadSettings();
            bool showFps = PlayerPrefs.GetInt(ShowFpsPrefKey, 0) != 0;
            return new AnalyticsSettingsSnapshot(
                showFps,
                ShotFeedback.Shake,
                ShotFeedback.Quality,
                ChunkDrawDistanceSettings.ModeIndex);
        }

        private void HandleTeamSelectOpened()
        {
            if (_teamSelectOpenedSent)
                return;

            if (_boundGame == null || _boundWorld == null)
                BindCurrentScene();

            if (_boundWorld != null && !_boundWorld.IsMapInitialized)
            {
                _pendingTeamSelectOpen = true;
                return;
            }

            EmitTeamSelectOpen();
        }

        private void HandleWorldMapInitialized()
        {
            TryFlushPendingTeamSelectOpen();
        }

        private void TryFlushPendingTeamSelectOpen()
        {
            if (!_pendingTeamSelectOpen || _teamSelectOpenedSent)
                return;

            if (_boundWorld != null && !_boundWorld.IsMapInitialized)
                return;

            EmitTeamSelectOpen();
        }

        private void EmitTeamSelectOpen()
        {
            if (_teamSelectOpenedSent)
                return;

            TrySyncYandexIdentity(emitAuthEvent: false);
            _pendingTeamSelectOpen = false;
            _teamSelectOpenedSent = true;

            AnalyticsSettingsSnapshot settings = CaptureSettingsSnapshot();
            string mapKey = CurrentMapKey();

            TrackSafe("team_select_open", new Dictionary<string, object>
            {
                { "map", mapKey },
                { "map_name", CurrentMapName() },
                { "map_index", _boundWorld != null ? _boundWorld.ActiveMapIndex : -1 },
                { "terrain_style", _boundWorld != null ? _boundWorld.ActiveTerrainStyle.ToString() : string.Empty },
                { "device_type", YandexGame.EnvironmentData.deviceType ?? "desktop" },
                { "lang", YandexGame.lang ?? "ru" },
                { "yandex_auth", YandexGame.auth },
                { "quality_effects", AnalyticsHelpers.EffectsQualityLabel(settings.EffectsQuality) },
                { "draw_distance", AnalyticsHelpers.DrawDistanceLabel(settings.DrawDistanceMode) },
                { "shake", settings.Shake },
                { "fps_hud", settings.ShowFps },
                { "is_editor", Application.isEditor },
            });
        }

        private void HandleTeamChosen(Character.Team team)
        {
            if (team == _lastSelectedTeam)
                return;
            _lastSelectedTeam = team;

            TrackSafe("team_selected", new Dictionary<string, object>
            {
                { "team", AnalyticsHelpers.TeamLabel(team) },
                { "map", CurrentMapKey() },
                { "is_respawn", _state.MatchStarted },
            });
        }

        private void HandleWaitWorldStarted()
        {
            _state.MarkWaitedForWorld();
            float elapsedGenSec = _boundWorld != null
                ? Mathf.Max(0f, Time.realtimeSinceStartup - _boundWorld.GenerationStartRealtime)
                : 0f;

            TrackSafe("world_wait_start", new Dictionary<string, object>
            {
                { "map", CurrentMapKey() },
                { "gen_elapsed_sec", Math.Round(elapsedGenSec, 2) },
            });
        }

        private void HandlePlayerSpawned(Player player)
        {
            if (player == null || player.Character == null)
                return;

            BindPlayerCharacter(player.Character);

            string mapKey = CurrentMapKey();
            string team = AnalyticsHelpers.TeamLabel(_boundGame != null ? _boundGame.ChoosedTeam : player.Character.team);

            if (!_state.MatchStarted)
            {
                float worldLoadMs = _boundWorld != null ? _boundWorld.LastGenerationDurationMs : 0f;
                _state.BeginMatch(mapKey, Time.realtimeSinceStartup, worldLoadMs);

                AnalyticsSettingsSnapshot settings = CaptureSettingsSnapshot();
                TrackSafe("level_start", new Dictionary<string, object>
                {
                    { "level", mapKey },
                    { "map_name", CurrentMapName() },
                    { "map_index", _boundWorld != null ? _boundWorld.ActiveMapIndex : -1 },
                    { "team", team },
                    { "vehicles_per_team", _boundWorld != null ? _boundWorld.ActiveVehiclesPerTeam : 0 },
                    { "target_score", _boundGame != null ? _boundGame.needAnniged : 0 },
                    { "world_load_ms", Math.Round(worldLoadMs, 1) },
                    { "waited_for_world", _state.WaitedForWorld },
                    { "quality_effects", AnalyticsHelpers.EffectsQualityLabel(settings.EffectsQuality) },
                    { "draw_distance", AnalyticsHelpers.DrawDistanceLabel(settings.DrawDistanceMode) },
                    { "device_type", YandexGame.EnvironmentData.deviceType ?? "desktop" },
                });
                return;
            }

            _state.BeginRespawnLife(Time.realtimeSinceStartup);
            string source = _pendingRespawnSource;
            _pendingRespawnSource = "death_screen";

            TrackSafe("player_respawn", new Dictionary<string, object>
            {
                { "level", mapKey },
                { "team", team },
                { "source", source },
                { "death_count", _state.PlayerDeaths },
            });
        }

        private void HandlePlayerShot()
        {
            if (!_state.MatchStarted || _state.MatchEnded)
                return;

            if (_state.RecordShot())
            {
                TrackSafe("first_combat_action", new Dictionary<string, object>
                {
                    { "level", _state.LevelId },
                    { "action", "shot" },
                    { "elapsed_sec", Math.Round(Mathf.Max(0f, Time.realtimeSinceStartup - _state.MatchStartRealtime), 2) },
                });
            }
        }

        private void HandlePlayerDamaged(HealthComponent health, float amount, Character damager)
        {
            if (health == null || health != _boundPlayerHealth || !_state.MatchStarted || _state.MatchEnded)
                return;

            _state.RecordDamage(amount);
        }

        private void HandlePlayerHealed(HealthComponent health, float amount)
        {
            if (health == null || health != _boundPlayerHealth || !_state.MatchStarted || _state.MatchEnded ||
                _state.DeathRecordedForCurrentLife)
                return;

            bool fullHeal = health.MaxValue > 0f && health.Value >= health.MaxValue - 0.001f;
            _state.RecordHeal(amount, fullHeal);
        }

        private void HandlePlayerRegenStarted(HealthRegeneration regen)
        {
            if (regen == null || regen != _boundPlayerRegen || !_state.MatchStarted || _state.MatchEnded ||
                _state.DeathRecordedForCurrentLife)
                return;

            _state.RecordRegenActivation();
        }

        private void HandlePlayerGrenadeThrow()
        {
            if (!_state.MatchStarted || _state.MatchEnded)
                return;

            if (_state.RecordGrenade())
            {
                TrackSafe("first_combat_action", new Dictionary<string, object>
                {
                    { "level", _state.LevelId },
                    { "action", "grenade" },
                    { "elapsed_sec", Math.Round(Mathf.Max(0f, Time.realtimeSinceStartup - _state.MatchStartRealtime), 2) },
                });
            }
        }

        private void HandleTurretShotFired(Character actor, SkatCraft craft)
        {
            if (actor == null || actor != _boundPlayerChar || !_state.MatchStarted || _state.MatchEnded)
                return;

            if (_state.RecordShot())
            {
                TrackSafe("first_combat_action", new Dictionary<string, object>
                {
                    { "level", _state.LevelId },
                    { "action", "turret" },
                    { "elapsed_sec", Math.Round(Mathf.Max(0f, Time.realtimeSinceStartup - _state.MatchStartRealtime), 2) },
                });
            }
        }

        private void HandlePlayerKilledEnemy(Character victim, Character damager)
        {
            if (!_state.MatchStarted || _state.MatchEnded)
                return;

            if (_state.RecordKill())
            {
                bool inVehicle = _boundPlayerChar != null && VehicleSeat.For(_boundPlayerChar) != null;
                TrackSafe("first_kill", new Dictionary<string, object>
                {
                    { "level", _state.LevelId },
                    { "elapsed_sec", Math.Round(Mathf.Max(0f, Time.realtimeSinceStartup - _state.MatchStartRealtime), 2) },
                    { "in_vehicle", inVehicle },
                });
            }
        }

        private void HandlePlayerDied(Character victim, Character damager)
        {
            RecordPlayerDeath(victim, damager);
        }

        private void HandleAnyCharacterAnniged(Character character)
        {
            if (character != null && character == _boundPlayerChar)
            {
                RecordPlayerDeath(character, character.healthComponent != null ? character.healthComponent.LastDamager : null);
            }
        }

        private void RecordPlayerDeath(Character victim, Character damager)
        {
            if (victim == null || victim != _boundPlayerChar || !_state.MatchStarted || _state.MatchEnded)
                return;

            if (!_state.TryRecordDeath())
                return;

            _pendingRespawnSource = "death_screen";
            string cause = AnalyticsHelpers.DeathCauseLabel(victim.LastDeathInfo.Cause);
            bool inVehicle = VehicleSeat.For(victim) != null;
            float survivalSec = Mathf.Max(0f, Time.realtimeSinceStartup - _state.LifeStartRealtime);

            string killerType;
            if (damager == null)
                killerType = "environment";
            else if (damager == victim)
                killerType = "self";
            else
                killerType = "bot";

            TrackSafe("player_death", new Dictionary<string, object>
            {
                { "level", _state.LevelId },
                { "team", AnalyticsHelpers.TeamLabel(victim.team) },
                { "cause", cause },
                { "in_vehicle", inVehicle },
                { "survival_sec", Math.Round(survivalSec, 2) },
                { "kills_before_death", _state.KillsThisLife },
                { "death_number", _state.PlayerDeaths },
                { "killer_type", killerType },
                { "damage_taken_life", Math.Round(_state.DamageTakenThisLife, 1) },
                { "hp_regenerated_life", Math.Round(_state.HpRegeneratedThisLife, 1) },
                { "regen_activations_life", _state.RegenActivationsThisLife },
                { "full_heals_life", _state.FullHealsThisLife },
            });
        }

        private void HandleSeatEntered(VehicleSeat seat, Character actor)
        {
            if (seat == null || actor == null || actor != _boundPlayerChar || !_state.MatchStarted || _state.MatchEnded)
                return;

            _state.RecordVehicleBoard();
            SkatCraft craft = seat.GetComponent<SkatCraft>();

            TrackSafe("vehicle_board", new Dictionary<string, object>
            {
                { "level", _state.LevelId },
                { "seat", seat.IsDriver ? "driver" : "gunner" },
                { "vehicle_team", craft != null ? AnalyticsHelpers.TeamLabel(craft.Team) : "unknown" },
                { "had_bot_driver", craft != null && !seat.IsDriver && craft.Pilot != null && craft.Pilot.Driving },
            });
        }

        private void HandlePlayerCalledCompanion(SkatCraft craft)
        {
            if (!_state.MatchStarted || _state.MatchEnded)
                return;

            TrackSafe("companion_called", new Dictionary<string, object>
            {
                { "level", _state.LevelId },
            });
        }

        private void HandleSettingsMenuToggled(bool open)
        {
            if (open)
            {
                _openSettingsSnapshot = CaptureSettingsSnapshot();
                _hasOpenSettingsSnapshot = true;

                TrackSafe("settings_open", new Dictionary<string, object>
                {
                    { "level", CurrentMapKey() },
                    { "in_match", _state.MatchStarted && !_state.MatchEnded },
                });
                return;
            }

            if (!_hasOpenSettingsSnapshot)
                return;

            _hasOpenSettingsSnapshot = false;
            AnalyticsSettingsSnapshot current = CaptureSettingsSnapshot();
            if (current != _openSettingsSnapshot)
            {
                TrackSafe("settings_changed", new Dictionary<string, object>
                {
                    { "level", CurrentMapKey() },
                    { "fps_hud", current.ShowFps },
                    { "shake", current.Shake },
                    { "effects_quality", AnalyticsHelpers.EffectsQualityLabel(current.EffectsQuality) },
                    { "draw_distance", AnalyticsHelpers.DrawDistanceLabel(current.DrawDistanceMode) },
                });
            }
        }

        private void HandleRespawnClicked()
        {
            _pendingRespawnSource = "settings_menu";
        }

        private void HandlePlayerTeamWin() => RecordMatchEnd(win: true);

        private void HandleEnemyTeamWin() => RecordMatchEnd(win: false);

        private void RecordMatchEnd(bool win)
        {
            if (!_state.TryMarkMatchEnded() || !CanSend())
                return;

            float wallDurationSec = Mathf.Max(0f, Time.realtimeSinceStartup - _state.MatchStartRealtime);
            float durationSec = _state.ActivePlaySeconds > 0.5f ? _state.ActivePlaySeconds : wallDurationSec;

            bool validTeam = _boundGame != null &&
                (_boundGame.ChoosedTeam == Character.Team.One || _boundGame.ChoosedTeam == Character.Team.Two) &&
                (_boundGame.EnemyTeam == Character.Team.One || _boundGame.EnemyTeam == Character.Team.Two);

            int playerScore = validTeam ? _boundGame.GetEnemyTeamAnniged() : 0;
            int enemyScore = validTeam ? _boundGame.GetPlayerTeamAnniged() : 0;
            int targetScore = _boundGame != null ? _boundGame.needAnniged : 0;

            var extra = new Dictionary<string, object>
            {
                { "map_name", CurrentMapName() },
                { "map_index", _boundWorld != null ? _boundWorld.ActiveMapIndex : -1 },
                { "team", _boundGame != null ? AnalyticsHelpers.TeamLabel(_boundGame.ChoosedTeam) : "none" },
                { "player_team_score", playerScore },
                { "enemy_team_score", enemyScore },
                { "target_score", targetScore },
                { "player_kills", _state.PlayerKills },
                { "player_deaths", _state.PlayerDeaths },
                { "shots_fired", _state.ShotsFired },
                { "grenades_thrown", _state.GrenadesThrown },
                { "vehicle_boards", _state.VehicleBoards },
                { "damage_taken", Math.Round(_state.DamageTaken, 1) },
                { "hp_regenerated", Math.Round(_state.HpRegenerated, 1) },
                { "regen_activations", _state.RegenActivations },
                { "full_heals", _state.FullHeals },
                { "world_load_ms", Math.Round(_state.WorldLoadMs, 1) },
            };

            bool hasPerf = _state.TryGetMatchPerf(out float avgFps, out float minFps);
            if (hasPerf)
            {
                extra["avg_fps"] = Math.Round(avgFps, 1);
                extra["min_fps"] = Math.Round(minFps, 1);
            }

            _client.TrackLevelEnd(
                levelId: _state.LevelId,
                win: win,
                durationSec: durationSec,
                attempt: _state.MatchAttempt,
                reason: "score_reached",
                extra: extra);

            if (hasPerf)
            {
                _client.TrackPerfMetric(_state.LevelId, _state.WorldLoadMs, avgFps, minFps);
            }

            _client.Flush();
        }

        private void HandlePlayAgainClicked()
        {
            _lastFullAdSource = "play_again";
            TrackSafe("play_again", new Dictionary<string, object>
            {
                { "level", _state.MatchStarted ? _state.LevelId : CurrentMapKey() },
                { "attempt", _state.MatchAttempt },
            });
            if (CanSend())
                _client.Flush();
        }

        private void HandleFullAdOpened() => TrackFullAd("opened");
        private void HandleFullAdClosed() => TrackFullAd("closed");
        private void HandleFullAdError() => TrackFullAd("error");

        private void TrackFullAd(string status)
        {
            TrackSafe("ad_interstitial", new Dictionary<string, object>
            {
                { "status", status },
                { "source", _lastFullAdSource },
                { "level", _state.MatchStarted ? _state.LevelId : CurrentMapKey() },
            });
        }

        private void HandleVideoAdOpened() => TrackVideoAd("opened", 0);
        private void HandleVideoAdClosed() => TrackVideoAd("closed", 0);
        private void HandleVideoAdRewarded(int adId) => TrackVideoAd("rewarded", adId);
        private void HandleVideoAdError() => TrackVideoAd("error", 0);

        private void TrackVideoAd(string status, int adId)
        {
            TrackSafe("ad_rewarded", new Dictionary<string, object>
            {
                { "status", status },
                { "ad_id", adId },
                { "level", _state.MatchStarted ? _state.LevelId : CurrentMapKey() },
            });
        }
    }
}
