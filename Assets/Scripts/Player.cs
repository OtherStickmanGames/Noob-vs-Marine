using System;
using System.Collections;
using System.Collections.Generic;
using Cinemachine;
using StarterAssets;
using UnityEngine;

public class Player : MonoBehaviour
{
    [SerializeField] Transform pelvisBone;
    [SerializeField] Transform cameraTarget;

    public Transform CameraTarget => cameraTarget;
    public Transform PelvisBone => pelvisBone;
    public Character Character => character;

    CinemachineVirtualCamera playerFollowCamera;
    CinemachineVirtualCamera ragdollFollowCamera;
    Character character;

    private void Awake()
    {
        character = GetComponent<Character>();

        character.onStunChange += Stun_Changed;

        Character.SetInput(FindObjectOfType<StarterAssetsInputs>());
    }

    private void Start()
    {
        playerFollowCamera = GameManager.Single.PlayerFollowCamera;
        ragdollFollowCamera = GameManager.Single.RagdollFollowCamera;

    }

    private void Stun_Changed(bool value)
    {
        //print($"Ч блять {value} ### {gameObject}");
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
        if (GameManager.IsGameplayInputBlocked)
            return;

        if (Input.GetKeyDown(KeyCode.B))
        {
            PhysicsExplosioner.Boom(pelvisBone.position, 5);
        }
    }
}
