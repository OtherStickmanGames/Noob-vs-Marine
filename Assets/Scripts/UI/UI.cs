using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;
using UnityEngine;
using TMPro;

public class UI : MonoBehaviour
{
    [SerializeField] GameObject chooseTeamView;
    [SerializeField] GameObject teamProgress;
    [SerializeField] GameObject chooseTeamHeader;
    [SerializeField] GameObject completeGameView;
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

    Color labelColor;
    string completeLabel;

    private void Awake()
    {
        btnChooseConfirm.onClick.AddListener(ChooseConfirm_Clicked);

        GameManager.Instance.onTeamChoosed.AddListener(Team_Choosed);
        GameManager.Instance.onPlayerAnniged.AddListener(Player_Anniged);
        GameManager.Instance.onPlayerTeamWin.AddListener(PlayerTeam_Winned);
        GameManager.Instance.onEnemyTeamWin.AddListener(EnemyTeam_Winned);

        btnChooseConfirm.interactable = false;
    }

    private void Player_Anniged()
    {
        chooseTeamView.SetActive(true);
        chooseTeamHeader.SetActive(false);
    }

    private void Start()
    {
        chooseTeamView.SetActive(true);
        teamProgress.SetActive(false);
        completeGameView.SetActive(false);

        var targetAnniged = GameManager.Instance.needAnniged;
        playerTeamCounter.SetText($"{targetAnniged}");
        enemyTeamCounter.SetText($"{targetAnniged}");

    }

    private void Team_Choosed(Character.Team _)
    {
        btnChooseConfirm.interactable = true;
    }

    private void ChooseConfirm_Clicked()
    {
        GameManager.Instance.SpawnPlayer();

        chooseTeamView.SetActive(false);
        teamProgress.SetActive(true);
    }

    private void Update()
    {
        var crossPos = new Vector2(Screen.width / 2, Screen.height / 1.58f);
        aim.position = crossPos;

        CountersUpdate();
    }

    private void CountersUpdate()
    {
        var playerTeamAnniged = (float)GameManager.Instance.GetPlayerTeamAnniged();
        var enemyTeamAnniged = (float)GameManager.Instance.GetEnemyTeamAnniged();
        var needAnniged = GameManager.Instance.needAnniged;

        var playerTeamBar = (float)(needAnniged - playerTeamAnniged) / needAnniged;
        var enemyTeamBar  = (float)(needAnniged - enemyTeamAnniged) / needAnniged;

        playerTeamProgress.value = playerTeamBar;
        enemyTeamProgress.value = enemyTeamBar;

        playerTeamCounter.SetText($"{needAnniged - playerTeamAnniged}");
        enemyTeamCounter.SetText($"{needAnniged - enemyTeamAnniged}");
    }

    private void EnemyTeam_Winned()
    {
        completeLabel = "œŒ–¿∆≈Õ»≈";
        labelColor = defeatColor;
        ShowCompleteView();
    }

    private void PlayerTeam_Winned()
    {
        completeLabel = "œŒ¡≈ƒ¿";
        labelColor = winColor;
        ShowCompleteView();
    }

    private void ShowCompleteView()
    {
        completeGameView.SetActive(true);
        chooseTeamView.SetActive(false);

        labelCompleteResult.color = labelColor;
        labelCompleteResult.SetText(completeLabel);

        Clear();

        var datas = GameManager.Instance.charactersProgressData;

        foreach (var data in datas)
        {
            var item = Instantiate(completeGameItemPrefab, itemCompleteParent);
            item.Init(data.Key, data.Value.anniged, data.Value.enemyAnniged);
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
