using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;
using UnityEngine;
using TMPro;

public class CompleteGameItemView : MonoBehaviour
{
    [SerializeField] Image background;
    [SerializeField] new TMP_Text name;
    [SerializeField] TMP_Text anniged;
    [SerializeField] TMP_Text enemyAnniged;
    [SerializeField] Color playerItemColor;


    public void Init(string name, int anniged, int enemyAnniged)
    {
        this.name.SetText(name);
        this.anniged.SetText($"Пораж.{anniged}");
        this.enemyAnniged.SetText($"Унич.{enemyAnniged}");

        if (name == GameManager.Instance.playerName)
        {
            background.color = playerItemColor;
        }
    }
    
}
