using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;
using UnityEngine;
using System.Linq;
using TMPro;

public class UI : MonoBehaviour
{
    public static event System.Action OnTeamSelectOpened;
    public static event System.Action OnWaitWorldStarted;
    public static event System.Action OnPlayAgainClicked;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetAnalyticsEvents()
    {
        OnTeamSelectOpened = null;
        OnWaitWorldStarted = null;
        OnPlayAgainClicked = null;
    }

    [SerializeField] GameObject chooseTeamView;
    [SerializeField] GameObject teamProgress;
    [SerializeField] GameObject chooseTeamHeader;
    [SerializeField] GameObject completeGameView;
    [SerializeField] GameObject waitWorldGenerate;
    [SerializeField] Button btnChooseConfirm;
    [SerializeField] Transform aim;

    [Header("TEAM COUNTERS")]
    [SerializeField] TMP_Text playerTeamCounter;
    [SerializeField] TMP_Text enemyTeamCounter;
    [SerializeField] ProgressBar playerTeamProgress;
    [SerializeField] ProgressBar enemyTeamProgress;

    [Header("COMPLETE GAME")]
    [SerializeField] Transform itemCompleteParent;
    [SerializeField] CompleteGameItemView completeGameItemPrefab;
    [SerializeField] TMP_Text labelCompleteResult;
    [SerializeField] Color defeatColor;
    [SerializeField] Color winColor;
    [SerializeField] Button btnPlayAgain;

    Color labelColor;
    string completeLabel;
    bool playAgainTriggered;

    private void Awake()
    {
        btnChooseConfirm.onClick.AddListener(ChooseConfirm_Clicked);
        btnPlayAgain.onClick.AddListener(PlayAgain_Clicked);

        GameManager.Single.onTeamChoosed.AddListener(Team_Choosed);
        GameManager.Single.onPlayerAnniged.AddListener(Player_Anniged);
        GameManager.Single.onPlayerTeamWin.AddListener(PlayerTeam_Winned);
        GameManager.Single.onEnemyTeamWin.AddListener(EnemyTeam_Winned);

        

        btnChooseConfirm.interactable = false;
    }

    private void Start()
    {
        ShotFeedback.Instance.Attach(aim.gameObject.AddComponent<ShotHud>());
        chooseTeamView.SetActive(true);
        teamProgress.SetActive(false);
        completeGameView.SetActive(false);
        waitWorldGenerate.SetActive(false);

        aim.gameObject.SetActive(false);

        var targetAnniged = GameManager.Single.needAnniged;
        playerTeamCounter.SetText($"{targetAnniged}");
        enemyTeamCounter.SetText($"{targetAnniged}");
        OnTeamSelectOpened?.Invoke();

    }

    private void Team_Choosed(Character.Team _)
    {
        btnChooseConfirm.interactable = true;
    }

    private void PlayAgain_Clicked()
    {
        if (playAgainTriggered)
            return;

        playAgainTriggered = true;
        OnPlayAgainClicked?.Invoke();
        if (btnPlayAgain != null)
            btnPlayAgain.interactable = false;

#if UNITY_WEBGL
        YG.YandexGame.FullscreenShow();
#endif

        var maps = WorldGeneratorInit.Inst != null ? WorldGeneratorInit.Inst.maps : null;
        WorldGeneratorInit.AdvanceMap(maps);

        UnityEngine.SceneManagement.SceneManager.LoadScene(0);
    }

    private void Player_Anniged()
    {
        chooseTeamView.SetActive(true);
        chooseTeamHeader.SetActive(false);
    }

    private void ChooseConfirm_Clicked()
    {
        chooseTeamView.SetActive(false);
        GameManager.Single.SetVisibleTeamPlatforms(false);

        if (GameManager.Single.mapGenerated)
        {
            GameManager.Single.SpawnPlayer();
            teamProgress.SetActive(true);
            aim.gameObject.SetActive(true);
        }
        else
        {
            waitWorldGenerate.SetActive(true);
            Legacy.Voxel.FrameBudget.Loading = true;
            OnWaitWorldStarted?.Invoke();
        }
    }

    private void Update()
    {
        if (GameManager.IsGameplayInputBlocked)
            return;

        var crossPos = new Vector2(Screen.width / 2, Screen.height / 1.58f);
        aim.position = crossPos;

        if (waitWorldGenerate.activeInHierarchy)
        {
            if (GameManager.Single.mapGenerated)
            {
                waitWorldGenerate.SetActive(false);
                teamProgress.SetActive(true);
                aim.gameObject.SetActive(true);
                GameManager.Single.SpawnPlayer();
            }
        }

        CountersUpdate();
    }

    private void CountersUpdate()
    {
        var playerTeamAnniged = (float)GameManager.Single.GetPlayerTeamAnniged();
        var enemyTeamAnniged = (float)GameManager.Single.GetEnemyTeamAnniged();
        var needAnniged = GameManager.Single.needAnniged;

        var playerTeamBar = (float)(needAnniged - playerTeamAnniged) / needAnniged;
        var enemyTeamBar  = (float)(needAnniged - enemyTeamAnniged) / needAnniged;

        playerTeamProgress.value = playerTeamBar;
        enemyTeamProgress.value = enemyTeamBar;

        playerTeamCounter.SetText($"{needAnniged - playerTeamAnniged}");
        enemyTeamCounter.SetText($"{needAnniged - enemyTeamAnniged}");
    }

    private void EnemyTeam_Winned()
    {
        completeLabel = "ÏÎÐÀÆÅÍÈÅ";
        labelColor = defeatColor;
        ShowCompleteView();
    }

    private void PlayerTeam_Winned()
    {
        completeLabel = "ÏÎÁÅÄÀ";
        labelColor = winColor;
        ShowCompleteView();
    }

    private void ShowCompleteView()
    {
        completeGameView.SetActive(true);
        chooseTeamView.SetActive(false);
        btnChooseConfirm.gameObject.SetActive(false);
        aim.gameObject.SetActive(false);

        labelCompleteResult.color = labelColor;
        labelCompleteResult.SetText(completeLabel);

        Clear();

        var datas = GameManager.Single.charactersProgressData;
        var info = datas.Select(d => d.Value).OrderBy(d => d.anniged).OrderByDescending(d => d.enemyAnniged);

        foreach (var data in info)
        {
            var item = Instantiate(completeGameItemPrefab, itemCompleteParent);
            item.Init(data.name, data.anniged, data.enemyAnniged);
        }

    }

    private void Clear()
    {
        foreach (Transform item in itemCompleteParent)
        {
            Destroy(item.gameObject);
        }
    }
}
