using UnityEngine;

/// <summary>Ends the animation pause of <see cref="CharacterDetail"/> before the first LateUpdate.</summary>
[DefaultExecutionOrder(-30000)]
[RequireComponent(typeof(CharacterDetail))]
internal sealed class CharacterDetailResume : MonoBehaviour
{
    CharacterDetail detail;

    void Awake() => detail = GetComponent<CharacterDetail>();

    void LateUpdate() => detail.Resume();
}
