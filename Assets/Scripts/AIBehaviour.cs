using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Linq;

public class AIBehaviour : MonoBehaviour
{
    Character character;
    Animator animator;
    CharacterController characterController;

    private void Start()
    {
        character = GetComponent<Character>();
        animator = GetComponent<Animator>();
        characterController = GetComponent<CharacterController>();
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.H))
        {
            
        }
    }
}
