using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;
using UnityEngine;
using System;

public class UI : MonoBehaviour
{
    [SerializeField] Button btnChooseConfirm;

    [SerializeField] Transform aim;

    private void Awake()
    {
        btnChooseConfirm.onClick.AddListener(ChooseConfirm_Clicked);

        GameManager.Instance.onTeamChoosed.AddListener(Team_Choosed);

        btnChooseConfirm.interactable = false;
    }

    private void Team_Choosed(Character.Team _)
    {
        btnChooseConfirm.interactable = true;
    }

    private void ChooseConfirm_Clicked()
    {
        
    }

    private void Update()
    {
        var crossPos = new Vector2(Screen.width / 2, Screen.height / 1.58f);
        aim.position = crossPos;
    }
}
