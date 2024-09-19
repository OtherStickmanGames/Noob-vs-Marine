using System;
using System.Collections;
using System.Collections.Generic;
using Cinemachine;
using UnityEngine;

public class Player : MonoBehaviour
{
    [SerializeField] Transform pelvisBone;

    CinemachineVirtualCamera playerFollowCamera;
    CinemachineVirtualCamera ragdollFollowCamera;
    Character character;

    private void Awake()
    {
        character = GetComponent<Character>();

        character.onStunChange += Stun_Changed;

        
    }

    private void Start()
    {
        playerFollowCamera = GameManager.Instance.PlayerFollowCamera;
        ragdollFollowCamera = GameManager.Instance.RagdollFollowCamera;

    }

    private void Stun_Changed(bool value)
    {
        if (value)
        {
            ragdollFollowCamera.Priority = 11;
        }
        else
        {
            ragdollFollowCamera.Priority = 9;

        }
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.B))
        {
            PhysicsExplosioner.Boom(pelvisBone.position, 5);
        }
    }
}
