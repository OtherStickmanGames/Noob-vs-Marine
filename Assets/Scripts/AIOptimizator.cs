using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class AIOptimizator : MonoBehaviour
{
    [ReadOnlyField] public List<PathfinderAgent> aiAgents = new List<PathfinderAgent>();
    List<PathfinderAgent> teamOne = new List<PathfinderAgent>();
    List<PathfinderAgent> teamTwo = new List<PathfinderAgent>();

    int idx;

    private void Awake()
    {
        EventsHolder.onPlayerAnySpawned.AddListener(PlayerAny_Spawned);
        EventsHolder.characterAnniged.AddListener(Character_Anniged);
    }

    private void Update()
    {
        if (aiAgents.Count == 0)
            return;

        //print($"{idx} =-==-=- {aiAgents.Count}");
        if (idx >= aiAgents.Count)
        {
            idx = 0;
        }
        var curAgent = aiAgents[idx];

        curAgent.CheckTarget();
        if (curAgent.target)
        {
            curAgent.CalculateDistanceToTarget();
        }

        //StartCoroutine(LogicUpdate());
        foreach (var item in teamTwo)
        {
            item.LogicUpdate();
        }
        foreach (var item in teamOne)
        {
            item.LogicUpdate();
        }

        idx++;
        
    }

    IEnumerator LogicUpdate()
    {
        foreach (var item in teamTwo)
        {
            item.LogicUpdate();
        }
        foreach (var item in teamOne)
        {
            item.LogicUpdate();
        }

        yield return null;
    }

    private void Character_Anniged(Character character)
    {
        var agent = character.GetComponent<PathfinderAgent>();
        if (agent)
        {
            aiAgents.Remove(agent);
            teamOne.Remove(agent);
            teamTwo.Remove(agent);
        }
    }

    private void PlayerAny_Spawned(Character character)
    {
        var agent = character.GetComponent<PathfinderAgent>();
        if (agent)
        {
            aiAgents.Add(agent);

            if (character.team == Character.Team.One)
            {
                teamOne.Add(agent);
            }
            else
            {
                teamTwo.Add(agent);
            }
        }        
    }
}
