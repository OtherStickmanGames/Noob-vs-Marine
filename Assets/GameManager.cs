using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using Cinemachine;
using UnityEngine.Events;

[assembly: InternalsVisibleTo("Assembly-CSharp-Editor")]

public class GameManager : MonoBehaviour
{
    [SerializeField] SpawnTypes spawnTypes;
    [SerializeField] Character aiCharacterPrefab;
    [SerializeField] Character aiNoobPrefab;
    internal ParticleSystem DissolvePrefab => aiNoobPrefab ? aiNoobPrefab.DissolvePrefab : null;
    [SerializeField] Transform spawnPointOne;
    [SerializeField] Transform spawnPointTwo;
    [SerializeField] Transform teamOneBotsParent;
    [SerializeField] Transform teamTwoBotsParent;
    [SerializeField] Pathfinder pathfinder;
    [SerializeField] ChooseTeamLogic chooseTeamLogic;

    [Header("GAME SETTINGS")]
    [SerializeField] float respawnDelay = 3f;
    [SerializeField] int teamSize = 8;
    [SerializeField] public int needAnniged = 80;

    [Header("CAMERA'S")]
    [SerializeField] CinemachineVirtualCamera playerFollowCamera;
    [SerializeField] CinemachineVirtualCamera ragdollFollowCamera;
    [SerializeField] CinemachineVirtualCamera chooseTeamCamera;

    [Header("PLAYERS TEAMABLE")]
    [SerializeField] Player marinePlayer;
    [SerializeField] Player noobPlayer;
    [SerializeField] GameObject chooseTeamPlatforms;

    public CinemachineVirtualCamera PlayerFollowCamera => playerFollowCamera;
    public CinemachineVirtualCamera RagdollFollowCamera => ragdollFollowCamera;
    public Camera MainCamera { get; set; }
    public Character.Team ChoosedTeam { get; set; }
    public Character.Team EnemyTeam { get; set; }
    public bool GameComplete { get; set; }

    [ReadOnlyField] public List<Character> allPlayers = new List<Character>();
    public Dictionary<Character.Team, int> annigedCounter = new Dictionary<Character.Team, int>();
    public Dictionary<string, CharacterProgressData> charactersProgressData = new Dictionary<string, CharacterProgressData>();
    public string playerName = "Ты";

    public static GameManager Single;
    public static event System.Action<bool> OnHudVisibilityChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        Single = null;
        OnHudVisibilityChanged = null;
    }

    public static bool IsGameplayInputBlocked =>
        Single != null && (Single.settingsMenuOpen
                           || Single.settingsClosedFrame == Time.frameCount
                           || Single.freeFlyPaused
                           || Single.freeFlyUnpausedFrame == Time.frameCount);

    public static bool IsPlayerInputBlocked =>
        IsGameplayInputBlocked
        || (Single != null && (Single.freeFlyActive || Single.freeFlyExitedFrame == Time.frameCount));

    public static bool IsFreeFlyActive => Single != null && Single.freeFlyActive;
    public static bool IsFreeFlyPaused => Single != null && Single.freeFlyPaused;
    public static bool IsFreeFlyHudHidden => Single != null && Single.freeFlyHudHidden;
    public static bool IsSettingsMenuOpen => Single != null && Single.settingsMenuOpen;
    public static bool ShouldHideHud =>
        Single != null && Single.freeFlyActive && Single.freeFlyHudHidden && !Single.settingsMenuOpen;

    public FreeFlyCamera FreeFlyCamera => freeFlyCamera;
    internal CinemachineBrain CinemachineBrain => cinemachineBrain;

    [ReadOnlyField] public Player player;
    [ReadOnlyField] public bool mapGenerated;

    [HideInInspector] public UnityEvent<Character.Team> onTeamChoosed;
    [HideInInspector] public UnityEvent onPlayerAnniged;
    [HideInInspector] public UnityEvent onPlayerTeamWin;
    [HideInInspector] public UnityEvent onEnemyTeamWin;
    [HideInInspector] public UnityEvent<Player> onPlayerSpawned;
    [HideInInspector] public UnityEvent<Character, Character> onPlayerDiedWithDamager;
    [HideInInspector] public UnityEvent<Character, Character> onPlayerKilledEnemy;

    FreeFlyCamera freeFlyCamera;
    CinemachineBrain cinemachineBrain;
    private bool settingsMenuOpen;
    private int settingsClosedFrame = -1;
    private bool freeFlyActive;
    private bool freeFlyPaused;
    private bool freeFlyHudHidden = true;
    private int freeFlyUnpausedFrame = -1;
    private int freeFlyExitedFrame = -1;
    private float timeScaleBeforePause = 1f;
    private bool gameTimePausedByManager;
    private bool audioPauseBeforeFreeFlyPause;
    private bool audioPausedByFreeFly;
    private bool lastNotifiedHideHud;
    private CursorLockMode gameplayCursorMode;
    private GameObject bakedTemplatesContainer;
    private Character bakedTeamOneBotPrefab;
    private Mesh bakedTeamOneBotMesh;

    private void Awake()
    {
        LeanTween.init(800);

        Single = this;
        gameObject.AddComponent<ShotFeedback>();

        MainCamera = Camera.main;
        if (MainCamera)
        {
            cinemachineBrain = MainCamera.GetComponent<CinemachineBrain>();
            freeFlyCamera = MainCamera.GetComponent<FreeFlyCamera>();
            if (freeFlyCamera)
                freeFlyCamera.enabled = false;
        }

#if UNITY_EDITOR || !UNITY_WEBGL
        if (!GetComponent<ScreenshotModeController>())
            gameObject.AddComponent<ScreenshotModeController>();
#endif

        annigedCounter.Add(Character.Team.One, 0);
        annigedCounter.Add(Character.Team.Two, 0);
        EnsureBotParents();
        BakeBotTemplates();

        marinePlayer.gameObject.SetActive(false);
        noobPlayer.gameObject.SetActive(false);

        EventsHolder.onPlayerAnySpawned.AddListener(PlayerAny_Spawned);
        EventsHolder.characterAnniged.AddListener(Character_Anniged);


        pathfinder.onAvailable += Pathfinder_Availabled;

        chooseTeamLogic.Init();
        chooseTeamLogic.onTeamSelect.AddListener(Team_Choosed);

        StartCoroutine(Delay());

        IEnumerator Delay()
        {
            yield return new WaitForSeconds(0.1f);

            WorldGeneratorInit.Inst.worldCreated += World_Created;
        }
    }

    private void World_Created()
    {
        mapGenerated = true;
    }

    private void Team_Choosed(Character.Team team)
    {
        ChoosedTeam = team;
        onTeamChoosed?.Invoke(team);

        switch (ChoosedTeam)
        {
            case Character.Team.One:
                EnemyTeam = Character.Team.Two;
                break;

            case Character.Team.Two:
                EnemyTeam = Character.Team.One;
                break;
        }
    }

    private void Pathfinder_Availabled()
    {
        StartSpawn(spawnPointOne, Character.Team.One);
        StartSpawn(spawnPointTwo, Character.Team.Two);
    }

    public void SetVisibleTeamPlatforms(bool value)
    {
        chooseTeamPlatforms.SetActive(value);
    }

    internal void SpawnPlayer()
    {
        Player playerPrefab = default;
        Vector3 spawnPos = spawnPointOne.position;
        switch (ChoosedTeam)
        {
            case Character.Team.One:
                playerPrefab = marinePlayer;
                spawnPos = spawnPointOne.position;
                break;

            case Character.Team.Two:
                playerPrefab = noobPlayer;
                spawnPos = spawnPointTwo.position;
                break;
        }


        var player = Instantiate(playerPrefab, spawnPos, Quaternion.identity);
        player.gameObject.SetActive(true);
        player.Character.onAnnig += Player_Anniged;
        player.Character.onDisappear.AddListener(Player_Disappeared);
        player.Character.nickname = playerName;
        playerFollowCamera.Follow = player.CameraTarget;
        ragdollFollowCamera.Follow = player.PelvisBone;
        ragdollFollowCamera.LookAt = player.PelvisBone;
        chooseTeamCamera.Priority = 5;
        RagdollFollowCamera.Priority = 9;

        if (!charactersProgressData.ContainsKey(playerName))
        {
            charactersProgressData.Add(playerName, new CharacterProgressData(playerName));
        }

        this.player = player;

        SetCursorVisible(false);
        onPlayerSpawned?.Invoke(player);
    }

    internal bool CanRespawnPlayer =>
        !GameComplete && player && player.Character && !player.Character.IsAnig;

    // Returns a living player to the team base. Not counted as a death.
    internal void RespawnPlayer()
    {
        if (!CanRespawnPlayer)
            return;

        if (freeFlyActive)
            SetFreeFlyActive(false);

        var old = player.Character;
        var seat = Legacy.Vehicles.VehicleSeat.For(old);
        if (seat)
            seat.Detach();

        allPlayers.Remove(old);
        old.gameObject.SetActive(false);
        Destroy(old.gameObject);
        SpawnPlayer();
    }

    private void Player_Disappeared()
    {
        chooseTeamCamera.Priority = 12;
        onPlayerAnniged?.Invoke();
        SetCursorVisible(true);
        SetVisibleTeamPlatforms(true);
    }

    private void Player_Anniged(Character player, Character damager)
    {
        if (GameComplete)
            return;

        annigedCounter[player.team]++;
        charactersProgressData[player.nickname].anniged++;
        if (player != damager && damager != null)
        {
            charactersProgressData[damager.nickname].enemyAnniged++;
        }

        onPlayerDiedWithDamager?.Invoke(player, damager);
        CheckGameComplete();
    }

    void StartSpawn(Transform spawnPoint, Character.Team team)
    {
        StartCoroutine(Async());

        IEnumerator Async()
        {
            for (int i = 0; i < teamSize; i++)
            {
                if (!TryGetBotSpawnSetup(team, out var prefab, out var fallbackSpawnPoint))
                    yield break;

                var targetSpawnPoint = spawnPoint ? spawnPoint : fallbackSpawnPoint;
                if (!pathfinder)
                    yield break;

                Vector3 pos;
                while (!pathfinder.TrySpawnPosition(targetSpawnPoint.position, prefab, out pos))
                {
                    yield return new WaitForSeconds(.2f);
                    if (!pathfinder)
                        yield break;
                }

                var nickname = $"Игрочелик_{charactersProgressData.Count}";
                SpawnBot(prefab, pos, team, nickname);
                charactersProgressData.Add(nickname, new CharacterProgressData(nickname));

                yield return null;
            }
        }
    }

    private void AI_Anniged(Character character, Character damager)
    {
        if (GameComplete)
            return;

        charactersProgressData[character.nickname].anniged++;
        print($"Damager {damager.nickname} ### {character.nickname}");
        if (character != damager && damager != null)
        {
            charactersProgressData[damager.nickname].enemyAnniged++;
            if (this.player && damager == this.player.Character)
                onPlayerKilledEnemy?.Invoke(character, damager);
        }
        annigedCounter[character.team]++;
        CheckGameComplete();
    }

    private void Character_Anniged(Character character)
    {
        allPlayers.Remove(character);

        var team = character.team;
        if (team != Character.Team.One && team != Character.Team.Two)
            return;

        string nickname = character.nickname;
        StartCoroutine(Delay());

        IEnumerator Delay()
        {
            yield return new WaitForSeconds(respawnDelay);

            while (!TryRespawn(team, nickname)) yield return new WaitForSeconds(.2f);
        }
    }

    bool TryRespawn(Character.Team team, string nickname)
    {
        if (!TryGetBotSpawnSetup(team, out var prefab, out var spawnPoint))
            return false;

        if (!pathfinder || !pathfinder.TrySpawnPosition(spawnPoint.position, prefab, out var pos))
            return false;

        SpawnBot(prefab, pos, team, nickname);
        return true;
    }

    private void EnsureBotParents()
    {
        GetBotParent(Character.Team.One);
        GetBotParent(Character.Team.Two);
    }

    private Transform GetBotParent(Character.Team team)
    {
        switch (team)
        {
            case Character.Team.One:
                if (!teamOneBotsParent)
                    teamOneBotsParent = CreateBotParent("Bots Team One");
                return teamOneBotsParent;

            case Character.Team.Two:
                if (!teamTwoBotsParent)
                    teamTwoBotsParent = CreateBotParent("Bots Team Two");
                return teamTwoBotsParent;

            default:
                return null;
        }
    }

    private Transform CreateBotParent(string objectName)
    {
        var parentObject = new GameObject(objectName);
        if (gameObject.scene.IsValid() && parentObject.scene != gameObject.scene)
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(parentObject, gameObject.scene);
        return parentObject.transform;
    }

    private void BakeBotTemplates()
    {
        if (!aiCharacterPrefab || bakedTeamOneBotPrefab)
            return;

        if (!bakedTemplatesContainer)
        {
            bakedTemplatesContainer = new GameObject("Baked Bot Templates");
            bakedTemplatesContainer.SetActive(false);
            if (gameObject.scene.IsValid() && bakedTemplatesContainer.scene != gameObject.scene)
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(bakedTemplatesContainer, gameObject.scene);
        }

        if (SkinnedMeshCombiner.TryBakePrefab(
                aiCharacterPrefab,
                bakedTemplatesContainer.transform,
                out bakedTeamOneBotPrefab,
                out bakedTeamOneBotMesh))
        {
            return;
        }

        Destroy(bakedTemplatesContainer);
        bakedTemplatesContainer = null;
    }

    private bool TryGetBotSpawnSetup(Character.Team team, out Character prefab, out Transform spawnPoint)
    {
        switch (team)
        {
            case Character.Team.One:
                prefab = bakedTeamOneBotPrefab ? bakedTeamOneBotPrefab : aiCharacterPrefab;
                spawnPoint = spawnPointOne;
                return prefab != null && spawnPoint != null;

            case Character.Team.Two:
                prefab = aiNoobPrefab;
                spawnPoint = spawnPointTwo;
                return prefab != null && spawnPoint != null;

            default:
                prefab = null;
                spawnPoint = null;
                return false;
        }
    }

    private Character SpawnBot(Character prefab, Vector3 pos, Character.Team team, string nickname)
    {
        var ai = Instantiate(prefab, pos, Quaternion.identity, GetBotParent(team));
        ai.team = team;
        ai.onAnnig += AI_Anniged;
        ai.nickname = nickname;
        if (!ai.gameObject.activeSelf)
            ai.gameObject.SetActive(true);
        return ai;
    }

    private void PlayerAny_Spawned(Character character)
    {
        allPlayers.Add(character);
    }

    public int GetPlayerTeamAnniged()
    {
        return annigedCounter[ChoosedTeam];
    }

    public int GetEnemyTeamAnniged()
    {
        return annigedCounter[EnemyTeam];
    }

    private void CheckGameComplete()
    {
        if (GameComplete)
            return;

        var enemyTeamAnniged = GetEnemyTeamAnniged();
        var playerTeamAnniged = GetPlayerTeamAnniged();

        if (enemyTeamAnniged >= needAnniged)
        {
            onPlayerTeamWin?.Invoke();
            CompleterActions();
            return;
        }

        if (playerTeamAnniged >= needAnniged)
        {
            onEnemyTeamWin?.Invoke();
            CompleterActions();
        }

        void CompleterActions()
        {
            GameComplete = true;
            chooseTeamCamera.Priority = 12;
            SetCursorVisible(true);
            SetVisibleTeamPlatforms(true);
        }
    }

    public void SetSpawnPoints(Transform one, Transform two)
    {
        spawnPointOne = one;
        spawnPointTwo = two;
    }

    internal void BindScreenshotCameras(Camera mainCamera, CinemachineBrain brain, FreeFlyCamera freeFly)
    {
        Single = this;
        MainCamera = mainCamera;
        cinemachineBrain = brain;
        freeFlyCamera = freeFly;
        if (freeFlyCamera)
            freeFlyCamera.enabled = freeFlyActive && !settingsMenuOpen;
        if (cinemachineBrain)
            cinemachineBrain.enabled = !freeFlyActive;
    }

    public void SetFreeFlyActive(bool active)
    {
        if (freeFlyActive == active || !freeFlyCamera)
            return;

        freeFlyActive = active;
        if (active)
        {
            freeFlyHudHidden = true;
            freeFlyCamera.CaptureAnchor();
        }
        else
        {
            if (freeFlyPaused)
            {
                freeFlyPaused = false;
                freeFlyUnpausedFrame = Time.frameCount;
            }
            freeFlyHudHidden = true;
            freeFlyExitedFrame = Time.frameCount;
        }

        ApplySimulationAndCameraState();
    }

    public void ToggleFreeFlyActive() => SetFreeFlyActive(!freeFlyActive);

    public void SetFreeFlyPaused(bool paused)
    {
        if ((!freeFlyActive && paused) || freeFlyPaused == paused)
            return;

        freeFlyPaused = paused;
        if (!paused)
            freeFlyUnpausedFrame = Time.frameCount;

        ApplySimulationAndCameraState();
    }

    public void ToggleFreeFlyPaused() => SetFreeFlyPaused(!freeFlyPaused);

    public void SetFreeFlyHudHidden(bool hidden)
    {
        if (!freeFlyActive || freeFlyHudHidden == hidden)
            return;

        freeFlyHudHidden = hidden;
        ApplyHudVisibilityState();
    }

    public void ToggleFreeFlyHudHidden() => SetFreeFlyHudHidden(!freeFlyHudHidden);

    internal void SetSettingsMenuOpen(bool open)
    {
        if (settingsMenuOpen == open)
            return;

        settingsMenuOpen = open;
        if (!open)
            settingsClosedFrame = Time.frameCount;

        ApplySimulationAndCameraState();
    }

    private void ApplySimulationAndCameraState()
    {
        bool shouldPauseTime = settingsMenuOpen || freeFlyPaused;
        if (shouldPauseTime && !gameTimePausedByManager)
        {
            timeScaleBeforePause = Time.timeScale;
            Time.timeScale = 0f;
            gameTimePausedByManager = true;
        }
        else if (!shouldPauseTime && gameTimePausedByManager)
        {
            Time.timeScale = timeScaleBeforePause;
            gameTimePausedByManager = false;
        }

        if (freeFlyPaused && !audioPausedByFreeFly)
        {
            audioPauseBeforeFreeFlyPause = AudioListener.pause;
            AudioListener.pause = true;
            audioPausedByFreeFly = true;
        }
        else if (!freeFlyPaused && audioPausedByFreeFly)
        {
            AudioListener.pause = audioPauseBeforeFreeFlyPause;
            audioPausedByFreeFly = false;
        }

        if (cinemachineBrain)
            cinemachineBrain.enabled = !freeFlyActive;
        if (freeFlyCamera)
            freeFlyCamera.enabled = freeFlyActive && !settingsMenuOpen;

        ApplyGameCursor();
        ApplyHudVisibilityState();
    }

    private void ApplyHudVisibilityState()
    {
        bool hideHud = ShouldHideHud;
        if (hideHud != lastNotifiedHideHud)
        {
            lastNotifiedHideHud = hideHud;
            OnHudVisibilityChanged?.Invoke(hideHud);
        }
    }

    private void OnDestroy()
    {
        if (Single == this)
            Single = null;
        if (audioPausedByFreeFly)
        {
            AudioListener.pause = audioPauseBeforeFreeFlyPause;
            audioPausedByFreeFly = false;
        }
        if (gameTimePausedByManager)
        {
            Time.timeScale = timeScaleBeforePause;
            gameTimePausedByManager = false;
        }
        if (lastNotifiedHideHud)
        {
            lastNotifiedHideHud = false;
            OnHudVisibilityChanged?.Invoke(false);
        }
        if (bakedTeamOneBotPrefab)
            Destroy(bakedTeamOneBotPrefab.gameObject);
        if (bakedTemplatesContainer)
            Destroy(bakedTemplatesContainer);
        if (bakedTeamOneBotMesh)
            Destroy(bakedTeamOneBotMesh);
    }

    public static void SetCursorVisible(bool visible)
    {
        CursorLockMode mode = visible ? CursorLockMode.None : CursorLockMode.Locked;
        if (Single)
        {
            Single.gameplayCursorMode = mode;
            Single.ApplyGameCursor();
        }
        else
        {
            Cursor.lockState = mode;
            Cursor.visible = visible;
        }
    }

    private void ApplyGameCursor()
    {
        CursorLockMode mode = settingsMenuOpen
            ? CursorLockMode.None
            : freeFlyActive
                ? CursorLockMode.Locked
                : gameplayCursorMode;
        Cursor.lockState = mode;
        Cursor.visible = mode != CursorLockMode.Locked;
    }
}

[System.Serializable]
public class CharacterProgressData
{
    public string name;
    public int enemyAnniged;
    public int anniged;

    public CharacterProgressData(string nickname)
    {
        name = nickname;
    }
}

[System.Flags]
public enum SpawnTypes
{
    Noob = 1 << 1,
    Marine = 2 << 1,
}
