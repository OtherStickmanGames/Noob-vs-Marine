using System.Collections.Generic;
using UnityEngine;
using Unity.Collections;

[DefaultExecutionOrder(-10)]
public sealed class AIOptimizator : MonoBehaviour
{
    [ReadOnlyField] public List<PathfinderAgent> aiAgents = new List<PathfinderAgent>(24);

    // Only the Unity object bindings live on the managed side. Native requests use IDs,
    // so despawning an agent cannot redirect a queued path to a different bot.
    public PathfinderAgent Resolve(int id)
    {
        foreach (var agent in aiAgents)
            if (agent && agent.GetInstanceID() == id) return agent;
        return null;
    }

    NativeList<NavigationActor> actors;
    NativeList<AgentFrame> inputs;
    NativeList<AgentDecision> output;
    NativeList<RoutePoint> routes;

    void Awake()
    {
        actors = new NativeList<NavigationActor>(32, Allocator.Persistent);
        inputs = new NativeList<AgentFrame>(32, Allocator.Persistent);
        output = new NativeList<AgentDecision>(32, Allocator.Persistent);
        routes = new NativeList<RoutePoint>(1024, Allocator.Persistent);
        EventsHolder.onPlayerAnySpawned.AddListener(Spawned);
        EventsHolder.characterAnniged.AddListener(Removed);
    }

    void OnDestroy()
    {
        EventsHolder.onPlayerAnySpawned.RemoveListener(Spawned);
        EventsHolder.characterAnniged.RemoveListener(Removed);
        if (actors.IsCreated) actors.Dispose();
        if (inputs.IsCreated) inputs.Dispose();
        if (output.IsCreated) output.Dispose();
        if (routes.IsCreated) routes.Dispose();
    }

    void Update()
    {
        var planner = Pathfinder.Single;
        if (Time.deltaTime <= 0 || GameManager.IsGameplayInputBlocked || !planner || !planner.Ready) return;
        for (int i = aiAgents.Count - 1; i >= 0; i--)
            if (!aiAgents[i]) aiAgents.RemoveAt(i);
        if (aiAgents.Count == 0) return;

        // The snapshot keeps the same indices as allPlayers until jobs complete.
        var players = GameManager.Single.allPlayers;
        actors.Clear();
        foreach (var p in players)
        {
            actors.Add(!p || p.IsAnig ? default : new NavigationActor
            {
                id = p.GetInstanceID(), team = (int)p.team, position = p.transform.position, stunned = p.IsStun
            });
        }
        routes.Clear();
        inputs.Clear();
        output.ResizeUninitialized(aiAgents.Count);
        foreach (var agent in aiAgents)
            inputs.Add(agent.isActiveAndEnabled ? agent.PrepareFrame(routes) : default);
        new AgentNavigationJob
        {
            field = planner.Navigator.field, actors = actors.AsArray(),
            inputs = inputs.AsArray(), routes = routes.AsArray(), output = output.AsArray()
        }.RunBatch();
        planner.ExecuteFragmentAvoidance(inputs.AsArray(), output.AsArray());

        for (int i = aiAgents.Count - 1; i >= 0; i--)
        {
            if (inputs[i].self == 0) continue;
            var perception = output[i];
            int neighbour = perception.visibleNeighbour;
            Character visible = neighbour >= 0 && neighbour < players.Count ? players[neighbour] : null;
            if (visible && visible.GetInstanceID() != actors[neighbour].id) visible = null;
            aiAgents[i].LogicUpdate(perception, visible);
        }
    }

    void Removed(Character character)
    {
        if (character.TryGetComponent(out PathfinderAgent agent))
        {
            agent.StopNavigation();
            aiAgents.Remove(agent);
        }
    }

    void Spawned(Character character)
    {
        if (character.TryGetComponent(out PathfinderAgent agent) && !aiAgents.Contains(agent))
            aiAgents.Add(agent);
    }
}
