using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using static Character;

public class ChooseTeamLogic : MonoBehaviour
{
    [SerializeField] ChoosePlatform chooseTeamMarine;
    [SerializeField] ChoosePlatform chooseTeamNoob;

    public UnityEvent<Team> onTeamSelect;

    public void Init()
    {
        chooseTeamMarine.onClick.AddListener(TeamMarine_Selected);
        chooseTeamNoob.onClick.AddListener(TeamNoob_Selected);
    }

    private void TeamNoob_Selected(ChoosePlatform choose)
    {
        chooseTeamMarine.Deselect();
        onTeamSelect?.Invoke(choose.team);
    }

    private void TeamMarine_Selected(ChoosePlatform choose)
    {
        chooseTeamNoob.Deselect();
        onTeamSelect?.Invoke(choose.team);
    }
}
