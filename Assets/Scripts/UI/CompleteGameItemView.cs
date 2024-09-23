using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;
using UnityEngine;
using TMPro;

public class CompleteGameItemView : MonoBehaviour
{
    [SerializeField] new TMP_Text name;
    [SerializeField] TMP_Text anniged;
    [SerializeField] TMP_Text enemyAnniged;


    public void Init(string name, int anniged, int enemyAniged)
    {
        this.name.SetText(name);
        this.anniged.SetText($"{anniged}");
        this.enemyAnniged.SetText($"{enemyAnniged}");
    }
    
}
