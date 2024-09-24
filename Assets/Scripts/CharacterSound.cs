using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class CharacterSound : MonoBehaviour
{
    [SerializeField] bool shootIsLoop;
    [SerializeField] AudioSource shootSource;
    [SerializeField] AudioClip loopShoot;
    [SerializeField] AudioClip endShoot;
    [SerializeField] AudioClip singleShoot;

    Character character;
    new Camera camera;
    bool shootStarted;

    private void Start()
    {
        character = GetComponent<Character>();

        camera = Camera.main;
    }

    private void Update()
    {
        if (!character)
            return;

        if (!shootStarted)
        {
            if (character.IsShot)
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
