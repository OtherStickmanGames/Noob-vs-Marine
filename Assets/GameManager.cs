using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Cinemachine;
using UnityEngine.Events;

public class GameManager : MonoBehaviour
{
    [SerializeField] SpawnTypes spawnTypes;
    [SerializeField] Character aiCharacterPrefab;
    [SerializeField] Character aiNoobPrefab;
    [SerializeField] Transform spawnPointOne;
    [SerializeField] Transform spawnPointTwo;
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

    public CinemachineVirtualCamera PlayerFollowCamera => playerFollowCamera;
    public CinemachineVirtualCamera RagdollFollowCamera => ragdollFollowCamera;
    public Character.Team ChoosedTeam { get; set; }
    public Character.Team EnemyTeam { get; set; }

    public List<Character> allPlayers = new List<Character>();
    public Dictionary<Character.Team, int> annigedCounter = new Dictionary<Character.Team, int>();

    public static GameManager Instance;

    public UnityEvent<Character.Team> onTeamChoosed;

    

    private void Awake()
    {
        Instance = this;

        annigedCounter.Add(Character.Team.One, 0);
        annigedCounter.Add(Character.Team.Two, 0);

        marinePlayer.gameObject.SetActive(false);
        noobPlayer.gameObject.SetActive(false);

        EventsHolder.onPlayerAnySpawned.AddListener(PlayerAny_Spawned);
        EventsHolder.characterAnniged.AddListener(Character_Anniged);

        pathfinder.onAvailable += Pathfinder_Availabled;

        chooseTeamLogic.Init();
        chooseTeamLogic.onTeamSelect.AddListener(Team_Choosed);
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

    internal void SpawnPlayer()
    {
        switch (ChoosedTeam)
        {
            case Character.Team.One:
                marinePlayer.gameObject.SetActive(true);
                break;

            case Character.Team.Two:
                noobPlayer.gameObject.SetActive(true);
                break;
        }

        chooseTeamCamera.Priority = 5;
        SetCursorVisible(false);
    }

    void StartSpawn(Transform spawnPoint, Character.Team team)
    {
        for (int i = 0; i < teamSize; i++)
        {
            Character prefab = null;

            switch (team)
            {
                case Character.Team.Two:
                    prefab = aiNoobPrefab;
                    break;

                case Character.Team.One:
                    prefab = aiCharacterPrefab;
                    break;
            }

            var randomOffset = Random.insideUnitCircle * 18f;
            var pos = spawnPoint.position + new Vector3(randomOffset.x, 0, randomOffset.y);
            var ai = Instantiate(prefab, pos, Quaternion.identity);
            ai.team = team;
            ai.onAnnig += AI_Anniged; 
        }
    }

    private void AI_Anniged(Character character)
    {
        annigedCounter[character.team]++;
    }

    private void Character_Anniged(Character character)
    {
        allPlayers.Remove(character);

        StartCoroutine(Delay());

        IEnumerator Delay()
        {
            yield return new WaitForSeconds(respawnDelay);

            Respawn(character.team);
        }
    }

    void Respawn(Character.Team team)
    {
        Character prefab = null;

        switch (team)
        {
            case Character.Team.Two:
                prefab = aiNoobPrefab;
                break;

            case Character.Team.One:
                prefab = aiCharacterPrefab;
                break;
        }

        Transform spawnPoint;

        if (team == Character.Team.One)
        {
            spawnPoint = spawnPointOne;
        }
        else
        {
            spawnPoint = spawnPointTwo;
        }

        var randomOffset = Random.insideUnitCircle * 18f;
        var pos = spawnPoint.position + new Vector3(randomOffset.x, 0, randomOffset.y);
        var ai = Instantiate(prefab, pos, Quaternion.identity);
        ai.team = team;
        ai.GetComponent<PathfinderAgent>().pathfindAvailable = true;
        ai.onAnnig += AI_Anniged;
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

    private void Update()
    {
#if UNITY_STANDALONE && !UNITY_EDITOR
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            Application.Quit();
        }
#endif
    }

    public static void SetCursorVisible(bool visible)
    {
        Cursor.lockState = visible ? CursorLockMode.None : CursorLockMode.Locked;
    }
}

[System.Flags]
public enum SpawnTypes
{
    Noob = 1 << 1,
    Marine = 2 << 1,
}
