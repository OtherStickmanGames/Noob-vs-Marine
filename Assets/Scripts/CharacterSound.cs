using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class CharacterSound : MonoBehaviour
{
    [SerializeField] bool shootIsLoop;
    [SerializeField] AudioSource shootSource;
    [SerializeField] AudioClip loopShoot;
    [SerializeField] AudioClip endShoot;
    [SerializeField] AudioClip[] singleShoots;
    [SerializeField] AudioClip rockStrike;

    Character character;
    new Camera camera;
    bool shootStarted;

    private void Start()
    {
        character = GetComponent<Character>();
        character.onGroundCollision.AddListener(Ground_Collisioned);

        camera = Camera.main;

        if (!shootIsLoop)
        {
            character.onShot += Character_Shooted;
        }
    }

    private void Ground_Collisioned()
    {
        var sound = Pool.GetSound(rockStrike, character.bodyparts[0].transform.position);
        sound.Play();
    }

    private void Character_Shooted()
    {
        shootSource.clip = singleShoots[Random.Range(0, singleShoots.Length)];
        shootSource.priority = Random.Range(90, 128);
        shootSource.Play();
    }

    private void Update()
    {
        if (!character || !shootIsLoop)
            return;

        if (!shootStarted)
        {
            if (character.IsShot && !character.IsStun)
            {
                shootStarted = true;
                shootSource.priority = Random.Range(90, 128);
                shootSource.clip = loopShoot;
                shootSource.loop = true;
                shootSource.Play();
            }
        }
        else
        {
            if (!character.IsShot)
            {
                shootSource.clip = endShoot;
                shootSource.loop = false;
                shootSource.Play();
                shootStarted = false;
            }
        }
        
    }

}
