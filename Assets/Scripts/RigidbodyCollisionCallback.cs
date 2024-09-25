using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System;

public class RigidbodyCollisionCallback : MonoBehaviour
{
    public Action<Collision> onCollision;

    private void OnCollisionEnter(Collision collision)
    {
        onCollision?.Invoke(collision);
    }
}
