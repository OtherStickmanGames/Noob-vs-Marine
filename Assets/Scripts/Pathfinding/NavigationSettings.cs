using UnityEngine;
using Unity.Mathematics;

[CreateAssetMenu(menuName = "Legacy/Navigation Settings")]
public sealed class NavigationSettings : ScriptableObject
{
    [Header("Surface sampling (restart match after changes)")]
    [Range(2, 6)] public int fineStep = 3;
    [Tooltip("Flat ground uses twice the fine step. Turn off to use fine sampling everywhere.")]
    public bool adaptive = true;

    [Header("Route cost")]
    [Min(0)] public float jumpCost = 9;
    [Min(0)] public float dropCostPerBlock = 0.45f;
    [Min(0)] public float climbCostPerBlock = 0.6f;
    [Min(0)] public float congestion = 0.5f;
    [Range(0, 1)] public float continuity = 0.45f;
    [Tooltip("Direct / alternate / flank, relative weights")]
    public Vector3 routeWeights = new Vector3(50, 30, 20);
    public Vector3 detourPercent = new Vector3(10, 35, 70);

    [Header("Jump habits")]
    [Tooltip("Only when required / active / frequent, relative weights")]
    public Vector3 jumpWeights = new Vector3(50, 30, 20);
    public Vector2 activeInterval = new Vector2(3, 7);
    public Vector2 frequentInterval = new Vector2(0.05f, 0.4f);

    [Header("Steering")]
    [Min(0)] public float separationRadius = 2.2f;
    [Range(0, 1)] public float separationStrength = 0.75f;
    public Vector2 replanInterval = new Vector2(1, 2);
    [Min(0.1f)] public float targetRetry = 5;

    [Header("Stuck, seconds without progress")]
    public float correctAfter = 0.5f;
    public float evadeAfter = 1;
    public float replanAfter = 2;
    public float retargetAfter = 4;
    [Min(1)] public float memorySeconds = 12;
    [Min(0)] public float troubleCost = 32;

    [Header("Frame budgets")]
    [Tooltip("Search time per frame when there is room. Busy frames get half, free frames can get more.")]
    [Min(0.1f)] public float milliseconds = 2;
    [Range(8, 512)] public int expansionsPerSlice = 64;
    [UnityEngine.Serialization.FormerlySerializedAs("searchesPerFrame")]
    [Range(1, 8)] public int searchesPerPack = 2;
    [Min(0.1f)] public float startupMilliseconds = 6;

    [Header("Scene gizmos (Editor only)")]
    public bool drawNodes, drawBlocked, drawWalk, drawJump, drawDrop, drawTraffic;
    public bool selectedPath = true, showStyles = true;
    [Min(1)] public float drawRadius = 50;

    public static int Pick(Vector3 weights, float fraction)
    {
        weights = Vector3.Max(weights, Vector3.zero);
        float total = weights.x + weights.y + weights.z;
        if (total <= 0) return 0;
        float v = Mathf.Min(fraction, 0.999999f) * total;
        return v < weights.x ? 0 : v < weights.x + weights.y ? 1 : 2;
    }

    public RouteCosts Costs(int style) => new RouteCosts
    {
        jump = math.max(0, jumpCost),
        climb = math.max(0, climbCostPerBlock),
        fall = math.max(0, dropCostPerBlock),
        crowd = math.max(0, congestion),
        continuity = math.saturate(continuity),
        detour = math.max(0, detourPercent[style]) * .01f,
        trouble = math.max(0, troubleCost)
    };

    void OnValidate()
    {
        correctAfter = Mathf.Max(0.1f, correctAfter);
        evadeAfter = Mathf.Max(correctAfter, evadeAfter);
        replanAfter = Mathf.Max(evadeAfter, replanAfter);
        retargetAfter = Mathf.Max(replanAfter, retargetAfter);
    }
}

public struct RouteCosts
{
    public float jump, climb, fall, crowd, continuity, detour, trouble;
}

public enum RouteStyle { Direct, Alternate, Flank }
public enum JumpHabit { Necessary, Active, Frequent }
public enum Passage : byte { Unknown, Blocked, Walk, Jump, Drop }

public struct NavBody
{
    public float height, radius, speed, jumpHeight, gravity, step;

    public float FlightTime(float rise)
    {
        float up = math.sqrt(2 * gravity * jumpHeight);
        return (up + math.sqrt(math.max(0, up * up - 2 * gravity * rise))) / gravity;
    }
}

public struct RoutePoint
{
    public float3 position;
    public int id;
    public Passage arrival;
}
