using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class CharacterAnimationEventProvider : MonoBehaviour
{
    [SerializeField] MoveComponent moveComponent;
    [SerializeField] Character character;

    private void OnFootstep(AnimationEvent animationEvent)
    {
        moveComponent.OnFootstep(animationEvent);
    }

    private void OnLand(AnimationEvent animationEvent)
    {
        moveComponent.OnLand(animationEvent);
    }

    public void AnimEvent_ExitThrowGrenka()
    {
        character.AnimEvent_ExitThrowGrenka();
    }

    public void Anim_ResetIK()
    {
        character.Anim_ResetIK();
    }

    public void Anim_ThrowGrenka()
    {
        character.Anim_ThrowGrenka();
    }

    public void Anim_Shot()
    {
        character.Anim_Shot();
    }
}
