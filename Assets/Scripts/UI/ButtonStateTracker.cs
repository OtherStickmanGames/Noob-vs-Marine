using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class ButtonStateTracker : MonoBehaviour
{
    [SerializeField] TMP_Text label;
    [SerializeField] Image outline;
    [SerializeField] float transcurancy = 0.38f;
    Button button;
    Color normal;
    Color normalOutline;

    private void Start()
    {
        button = GetComponent<Button>();
        normal = label.color;
        normalOutline = outline.color;
    }

    private void Update()
    {
        if (button.interactable)
        {
            label.color = normal;
            outline.color = normalOutline;
        }
        else
        {
            var c = normal;
            c.a = transcurancy;
            label.color = c;
            c = normalOutline;
            c.a = transcurancy;
            outline.color = c;
        }
    }
}
