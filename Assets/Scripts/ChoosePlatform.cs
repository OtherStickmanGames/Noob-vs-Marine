using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using static Character;

public class ChoosePlatform : MonoBehaviour
{
    [SerializeField] public Team team;
    [SerializeField] public new Renderer renderer;
    [SerializeField] Material normal;
    [SerializeField] Material select;

    public UnityEvent<ChoosePlatform> onClick;

    private void Start()
    {
        foreach (var item in GetComponentsInChildren<Rigidbody>())
        {
            item.isKinematic = true;
            item.GetComponent<Collider>().enabled = false;
        }
    }

    private void OnMouseDown()
    {
        if (GameManager.Single.GameComplete || GameManager.IsGameplayInputBlocked)
            return;

        onClick?.Invoke(this);

        Select();
    }

    public void Select()
    {
        renderer.material = select;
        
    }

    public void Deselect()
    {
        renderer.material = normal;
    }
}
