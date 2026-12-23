using UnityEngine;

public class ReturnToPool : MonoBehaviour
{
    [SerializeField] float timeToDisable = 3f;

    void OnEnable() => Invoke(nameof(Release), timeToDisable);
    void OnDisable() => CancelInvoke(nameof(Release));
    void Release() => gameObject.SetActive(false);
}
