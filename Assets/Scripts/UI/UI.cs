using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;
using UnityEngine;

public class UI : MonoBehaviour
{
    [SerializeField] Transform aim;

    private void Update()
    {
        var crossPos = new Vector2(Screen.width / 2, Screen.height / 1.58f);
        aim.position = crossPos;
    }
}
