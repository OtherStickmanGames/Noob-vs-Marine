using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Linq;

public class PhysicsExplosioner : MonoBehaviour
{
    public static List<Character> Boom(Vector3 pos, float radius, float force = 5000)
    {
        RaycastHit[] result = Physics.SphereCastAll(pos, radius * 1.3f, Vector3.up);


        List<Character> chars = new List<Character>();
        foreach (var hit in result)
        {
            var anyBody = hit.collider.GetComponent<Rigidbody>();
            if (!anyBody)
            {
                continue;
            }

            var character = anyBody.GetComponentInParent<Character>();
            if (character && !chars.Contains(character))
            {
                chars.Add(character);
                character.EnableDisableRagdoll(true);

                foreach (var body in character.bodyparts)
                {
                    body.AddExplosionForce(force, pos, radius * 3);
                    //print("силушка ≈бырска€");
                }
            }
            else
            {
                continue;
            }
        }

        return chars;
    }
}
