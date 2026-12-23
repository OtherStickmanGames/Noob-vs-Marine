using System.Collections.Generic;
using UnityEngine;

public class WorldEditor : MonoBehaviour
{
    public static void GroundImpact(Vector3 pos, int radius, List<DestructedBlockData> destroyedBlocks)
    {
        var world = WorldGeneratorInit.Inst;
        if (!world) return;
        world.DestroySphere(pos, radius, destroyedBlocks, groundContact: true);
        if (radius > 0) Legacy.Vehicles.SkatFleet.AreaDamage(pos, Mathf.Min(1.9f, radius * .38f));
    }

    public static void Explosion(Vector3 pos, int radius, List<DestructedBlockData> destroyedBlocks)
    {
        if (WorldGeneratorInit.Inst == null)
            return;

        WorldGeneratorInit.Inst.DestroySphere(pos, radius, destroyedBlocks, rebuildImmediate: false);
        if (radius > 0) Legacy.Vehicles.SkatFleet.AreaDamage(pos, Mathf.Min(1.9f, radius * .38f));
    }

    public static void ExplosionCylindrical(Vector3 pos, int radius, int height)
    {
        if (WorldGeneratorInit.Inst == null)
            return;

        WorldGeneratorInit.Inst.DestroyCylinder(pos, radius, height, null, rebuildImmediate: false);
    }

    public static void WorldDestruction(RaycastHit hit, int radius)
    {
        if (WorldGeneratorInit.Inst == null)
            return;

        Vector3 center = hit.point - (hit.normal * 0.5f);
        WorldGeneratorInit.Inst.DestroySphere(center, radius, null, rebuildImmediate: true);
    }

    public static readonly Vector3[] faceChecks = new Vector3[6]
    {
        new Vector3( 0.0f, 0.0f,-1.0f),
        new Vector3( 0.0f, 0.0f, 1.0f),
        new Vector3( 0.0f, 1.0f, 0.0f),
        new Vector3( 0.0f,-1.0f, 0.0f),
        new Vector3(-1.0f, 0.0f, 0.0f),
        new Vector3( 1.0f, 0.0f, 0.0f),
    };
}

public struct DestructedBlockData
{
    public byte ID;
    public Vector3 pos;
}
