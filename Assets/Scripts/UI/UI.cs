using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;
using UnityEngine;
using TMPro;

public class UI : MonoBehaviour
{
    [SerializeField] GameObject chooseTeamView;
    [SerializeField] GameObject teamProgress;
    [SerializeField] Button btnChooseConfirm;

    [Header("TEAM COUNTERS")]
    [SerializeField] TMP_Text playerTeamCounter;
    [SerializeField] TMP_Text enemyTeamCounter;
    [SerializeField] ProgressBar playerTeamProgress;
    [SerializeField] ProgressBar enemyTeamProgress;

    [SerializeField] Transform aim;

    private void Awake()
    {
        btnChooseConfirm.onClick.AddListener(ChooseConfirm_Clicked);

        GameManager.Instance.onTeamChoosed.AddListener(Team_Choosed);

        btnChooseConfirm.interactable = false;
    }

    private void Start()
    {
        chooseTeamView.SetActive(true);
        teamProgress.SetActive(false);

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
}
