using System.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting;
using System;
using Random = UnityEngine.Random;

public class PathfinderAgent : MonoBehaviour
{
    public GameObject hip;
    public float rayLength = 10;
    public Vector3 rayOffset;

    [ReadOnlyField] public Character target;
    [ReadOnlyField] public Character character;
    [ReadOnlyField] public State state;
    [ReadOnlyField] public bool pathfindAvailable;
    [ReadOnlyField] public float lifetime;

    public List<PathPoint> path = new List<PathPoint>();

    Pathfinder pathfinder;
    PathPoint point = null;
    MoveComponent moveComponent;
    Coroutine checkShotThroughAllyRoutine;

    Vector2 randomOffset;
    Vector3 targetPos;// вынесено, чтобы не было аллокации
    Ray shotRay;

    float distanceToTarget;
    float timerShotThroughAllyThresold;
    float checkDistToTargetTimer;
    float checkTargetTimer;
    bool playerHunter;
    bool pathfindingStarted;


    private void Start()
    {
        pathfinder = FindObjectOfType<Pathfinder>();
        moveComponent = GetComponent<MoveComponent>();
        character = GetComponent<Character>();

        pathfinder.onAvailable += Pathfinder_Availabled;
        timerShotThroughAllyThresold = Random.Range(0.8f, 1.3f);

        EventsHolder.aiSpawned?.Invoke(this);

        // Делаем в качестве цели только игрока с вероятностью в 30%
        if (GameManager.Instance.player && GameManager.Instance.player.Character.team != character.team)
        {
            if (Random.Range(0, 100) < 30)
            {
                playerHunter = true;
                GameManager.Instance.onPlayerAnniged.AddListener(Player_Anniged);
            }
        }

        StartCoroutine(InitPointsAsync());
    }

    private void Player_Anniged()
    {
        playerHunter = false;
        SetRandomTarget();
    }

    private void Pathfinder_Availabled()
    {
        StartCoroutine(Delay());

        IEnumerator Delay()
        {
            yield return new WaitForSeconds(0.8f);

            InitPoints();

            pathfindAvailable = true;
        }
    }

    void InitPoints()
    {
        foreach (var point in pathfinder.points)
        {
            point.paths.Add(this, new PathPoint.PathData());
        }
    }

    IEnumerator InitPointsAsync()
    {
        pathfindAvailable = false;

        var countPoints = pathfinder.points.Count;
        var asyncStep = countPoints / Pathfinder.ASYNC_POINTS_STEP;

        for (int i = 0; i < countPoints; i++)
        {
            pathfinder.points[i].paths.Add(this, new PathPoint.PathData());

            if(i % asyncStep == 0)
            {
                yield return null;
                //print("разгрузили");
            }
        }

        pathfindAvailable = true;
        zakonchil = true;
    }

    public bool zakonchil;

    

    public void LogicUpdate()
    {
        lifetime += Time.deltaTime;

        var isThereEnemy = CheckNearEnemy();

        if (!target || character.IsStun)
            return;

        IntervalCheckDistanceToTarget();
        //Pathfinding();

        if (distanceToTarget < character.distanceToAtttack)
        {
            var dir = (target.transform.position - transform.position).normalized;

            hip.transform.forward = dir;

            if (!character.grenkaThrowing)// Пока идет анимация бросания греники, ничего не должно происходить
            {
                if (Random.Range(0, 100) < 18)
                {
                    character.ThrowGrenka();
                }
                else
                {
                    character.IsShot = true;
                    character.shotRay = new Ray(transform.position + (Vector3.up * 1.8f), dir);
                }
            }

            //CheckStandPosition();
        }
        else
        {
            if (!isThereEnemy)
                character.IsShot = false;

            Pathfinding();
            //StartCoroutine(Pathfinding());
        }

        if (path.Count > 0)
        {
            if (point == null)
            {
                point = path[0];
            }
        }
        else
        {
            moveComponent.Movenment = Vector2.zero;
            //CheckNearEnemy();
        }

        if (point)
        {
            SetTargetPos();

            var distance = Vector3.Distance(transform.position, targetPos);
            if (distance < 1.1f)
            {
                path.Remove(point);
                point = null;
                moveComponent.Movenment = Vector2.zero;
                randomOffset = new Vector2(Random.Range(-0.1f, 0.1f), Random.Range(-0.1f, 0.1f)) * 30f;
            }
            else
            {
                var minePos2 = new Vector2(transform.position.x, transform.position.z);
                var pointPos2 = new Vector2(point.transform.position.x, point.transform.position.z);
                pointPos2 += randomOffset;
                var movenment = (pointPos2 - minePos2).normalized;

                var dir = (targetPos - transform.position).normalized;

                if (Physics.Raycast(transform.position - rayOffset, dir, out var hit, rayLength))
                {
                    //print("надо сигать");
                    moveComponent.Jump = true;
                }

                state = State.Move;
                moveComponent.Movenment = movenment;
            }
        }
        else if (!correctPos)
        {
            moveComponent.Movenment = Vector2.zero;
        }
    }

    void SetTargetPos()
    {
        targetPos.x = point.transform.position.x;
        targetPos.y = transform.position.y;
        targetPos.z = point.transform.position.z;
        targetPos.x += randomOffset.x;
        targetPos.z += randomOffset.y;
    }

    bool CheckNearEnemy()
    {
        if (character.grenkaThrowing)
            return false;

        foreach (var enemy in GetTargets())
        {
            var dist = Vector3.Distance(enemy.transform.position, transform.position);
            if (dist < character.distanceToAtttack)
            {
                if (!character.grenkaThrowing)// Пока идет анимация бросания греники, ничего не должно происходить
                {
                    if (Random.Range(0, 100) < 18)
                    {
                        character.ThrowGrenka();
                    }
                    else
                    {
                        var dir = (enemy.transform.position - transform.position).normalized;

                        hip.transform.forward = dir;
                        character.IsShot = true;
                        shotRay.direction = dir;
                        shotRay.origin = transform.position + (Vector3.up * 1.8f);
                        character.shotRay = shotRay;
                    }
                }

                return true;
            }
        }

        return false;
    }

    public void CheckTarget()
    {
        if (!pathfindAvailable)
            return;

        checkTargetTimer += Time.deltaTime * Random.Range(1f, 1.8f);

        if(checkTargetTimer > 0.5f)
        {
            checkTargetTimer = 0;

            if (!target || target.IsAnig || target.IsStun)
            {
                SetRandomTarget();
            }

            if (!target)
            {
                SetIdle();
            }
        }
    }

    public void CalculateDistanceToTarget()
    {
        distanceToTarget = Vector3.Distance(target.transform.position, transform.position);
    }

    void IntervalCheckDistanceToTarget()
    {
        checkDistToTargetTimer += Time.deltaTime * Random.Range(1f, 1.8f);

        if (checkDistToTargetTimer > 1.8f)
        {
            checkDistToTargetTimer = 0;

            var dist = Vector3.Distance(transform.position, target.transform.position);
            if (dist < character.distanceToAtttack)
            {
                path.Clear();
                point = null;
                moveComponent.Movenment = Vector2.zero;
            }
        }
    }

    void SetRandomTarget()
    {
        if (playerHunter && GameManager.Instance.player)
        {
            target = GameManager.Instance.player.Character;
            if (target != null)
            {
                return;
            }
        }

        var targets = GetTargets();
        if (targets.Count > 0)
        {
            target = targets[Random.Range(0, targets.Count)];
        }
    }

    readonly List<Character> targets = new List<Character>();// No Alloc
    List<Character> GetTargets()
    {
        targets.Clear();
        var allPlayers = GameManager.Instance.allPlayers;
        for (int i = 0; i < allPlayers.Count; i++)
        {
            var p = allPlayers[i];
            if (p && p.team != character.team && !p.IsStun && !p.IsAnig)
            {
                targets.Add(p);
            }
        }

        return targets;
    }

    void Pathfinding()
    {
        if (!pathfindAvailable)
            return;

        if (!moveComponent.Grounded)
            return;

        if (!pathfindingStarted)
        {
            pathfindingStarted = true;
            StartCoroutine(pathfinder.FindPath(this, target.transform));
            state = State.Finding;
        }
    }

    //IEnumerator Pathfinding()
    //{
    //    if (pathfindAvailable && moveComponent.Grounded)
    //    {
    //        if (!pathfindingStarted)
    //        {
    //            pathfindingStarted = true;
    //            pathfinder.FindPath(this, target.transform);
    //        }
    //    }

    //    yield return null;
    //}

    void SetIdle()
    {
        path.Clear();
        point = null;
        moveComponent.Movenment = Vector2.zero;
        character.IsShot = false;
    }

    public void SetPath(List<PathPoint> path)
    {
        state = State.Found;

        if (character.IsAnig)
        {
            pathfinder.RemoveAgentFromPoints(this);
            return;
        }

        if (!this)// HOT FIX
            return;

        pathfindingStarted = false;

        foreach (var pathPoint in path)
        {
            pathPoint.CalculateDistanceToA(transform, this);
        }
        //print(path.Count + " количество");
        if (path.Any())
        {
            List<PathPoint> sorted = path.OrderBy(p => p.paths[this].distanceToA).ToList();

            var nearest = sorted.First();
            var idx = path.IndexOf(nearest);
            if (idx + 2 < path.Count)
                idx++;

            //print(idx);
            for (int i = 0; i <= idx; i++)
            {
                path.RemoveAt(0);
            }
        }

        this.path = path;

        point = null;

        //pathfinder.FindPath(this, target.transform);
    }

    float checkTimer;
    bool correctPos;

    void CheckStandPosition()
    {
        checkTimer += Time.deltaTime;

        if (checkShotThroughAllyRoutine == null && !point && checkTimer > timerShotThroughAllyThresold && character.shotHits != null)
        {
            checkShotThroughAllyRoutine = StartCoroutine(Async());

            IEnumerator Async()
            {
                foreach (var hit in character.shotHits)
                {
                    if (hit.transform)
                    {
                        var hited = hit.transform.GetComponent<Character>();
                        if (hited && hited.team == character.team)
                        {
                            var pos2D = new Vector2(transform.position.x, transform.position.z);
                            var offsetPos = pos2D + Random.insideUnitCircle;
                            moveComponent.Movenment = (offsetPos - pos2D).normalized;
                            correctPos = true;
                            break;
                        }
                        else
                        {
                            correctPos = false;
                            checkTimer = 0;
                        }

                        
                    }

                    yield return null;
                }

                checkShotThroughAllyRoutine = null;
                //var hits = character.shotHits.ToList().FindAll(h => h.transform?.GetComponent<Character>());
                //var souznick = hits.Find(h => h.transform.GetComponent<Character>().team == character.team);
                //if (souznick.transform)
                //{
                //    var pos2D = new Vector2(transform.position.x, transform.position.z);
                //    var offsetPos = pos2D + Random.insideUnitCircle;
                //    moveComponent.Movenment = (offsetPos - pos2D).normalized;
                //    correctPos = true;
                //    //print("arrgghh");
                //}
                //else
                //{
                //    correctPos = false;
                //}

                //checkTimer = 0;
            }

            
        }
    }

    public enum State
    {
        Idle = 0,
        Finding = 1,
        Found = 2, 
        Move = 3
    }
}
