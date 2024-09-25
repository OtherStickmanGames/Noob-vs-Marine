using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class ReturnToPool : MonoBehaviour
{
    [SerializeField] float timeToDisable = 3f;

    Coroutine routine;

    private void OnEnable()
    {
        if (routine != null)
        {
            StopCoroutine(routine);
        }

        routine = StartCoroutine(Delay());

        IEnumerator Delay()
        {
            yield return new WaitForSeconds(timeToDisable);

            gameObject.SetActive(false);

            routine = null;
        }
    }
}
