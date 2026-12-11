using System.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Scripting;
using System;
using Random = UnityEngine.Random;

public class PathfinderAgent : MonoBehaviour
{
    RaycastHit[] allyHits = new RaycastHit[16];
    public GameObject hip;
    public float rayLength = 10;
    public Vector3 rayOffset;
    [Tooltip("ѕауза перед следующим поиском пути, случайно от min до max секунд")]
    public float minPathfindDelay = 1f;
    public float maxPathfindDelay = 2f;

    [ReadOnlyField] public Character target;
    [ReadOnlyField] public Character character;
    [ReadOnlyField] public State state;
    [ReadOnlyField] public float lifetime;

    public List<Vector3> path = new List<Vector3>();

    Pathfinder pathfinder;
    Vector3 point;
    bool hasPoint;
    MoveComponent moveComponent;
    Coroutine checkShotThroughAllyRoutine;

    Vector2 randomOffset;
    Vector3 targetPos;// вынесено, чтобы не было аллокации
    Ray shotRay;

    float distanceToTarget;
    float timerShotThroughAllyThresold;
    float checkDistToTargetTimer;
    float checkTargetTimer;
    float pathfindTimer;
    float pathfindDelay;
    bool playerHunter;
    bool pathfindingStarted;
    private UnityEvent playerAnnigedEvent;


    private void Start()
    {
        pathfinder = Pathfinder.Single;
        moveComponent = GetComponent<MoveComponent>();
        character = GetComponent<Character>();

        timerShotThroughAllyThresold = Random.Range(0.8f, 1.3f);

        EventsHolder.aiSpawned?.Invoke(this);

        // ƒелаем в качестве цели только игрока с веро€тностью в 30%
        if (GameManager.Single.player && GameManager.Single.player.Character.team != character.team)
        {
            if (Random.Range(0, 100) < 30)
            {
                playerHunter = true;
                playerAnnigedEvent = GameManager.Single.onPlayerAnniged;
                playerAnnigedEvent?.AddListener(Player_Anniged);
            }
        }
    }

    private void OnDestroy()
    {
        playerAnnigedEvent?.RemoveListener(Player_Anniged);
    }

    private void Player_Anniged()
    {
        playerHunter = false;
        SetRandomTarget();
    }

    public void LogicUpdate()
    {
        lifetime += Time.deltaTime;
        pathfindTimer += Time.deltaTime;

        var isThereEnemy = CheckNearEnemy();

        if (!target || character.IsStun)
            return;

        IntervalCheckDistanceToTarget();
        //Pathfinding();

        if (distanceToTarget < character.distanceToAtttack)
        {
            var dir = (target.transform.position - transform.position).normalized;

            hip.transform.forward = dir;

            if (!character.grenkaThrowing)// ѕока идет анимаци€ бросани€ греники, ничего не должно происходить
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
            if (!hasPoint)
            {
                point = path[0];
                hasPoint = true;
            }
        }
        else
        {
            moveComponent.Movenment = Vector2.zero;
            //CheckNearEnemy();
        }

        if (hasPoint)
        {
            SetTargetPos();

            var distance = Vector3.Distance(transform.position, targetPos);
            if (distance < 1.1f)
            {
                path.RemoveAt(0);
                hasPoint = false;
                moveComponent.Movenment = Vector2.zero;
                randomOffset = new Vector2(Random.Range(-0.1f, 0.1f), Random.Range(-0.1f, 0.1f)) * 30f;
            }
            else
            {
                var minePos2 = new Vector2(transform.position.x, transform.position.z);
                var pointPos2 = new Vector2(point.x, point.z);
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
        targetPos.x = point.x;
        targetPos.y = transform.position.y;
        targetPos.z = point.z;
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
                if (!character.grenkaThrowing)// ѕока идет анимаци€ бросани€ греники, ничего не должно происходить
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
                hasPoint = false;
                moveComponent.Movenment = Vector2.zero;
            }
        }
    }

    void SetRandomTarget()
    {
        if (playerHunter && GameManager.Single.player)
        {
            target = GameManager.Single.player.Character;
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
        var allPlayers = GameManager.Single.allPlayers;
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
        if (!moveComponent.Grounded)
            return;

        // ѕоиск теперь занимает один кадр, поэтому между поисками выдерживаем паузу,
        // иначе бот перестраивал бы путь каждый кадр
        if (!pathfindingStarted && pathfindTimer > pathfindDelay)
        {
            pathfindingStarted = true;
            pathfinder.RequestPath(this, target.transform.position);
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
        hasPoint = false;
        moveComponent.Movenment = Vector2.zero;
        character.IsShot = false;
    }

    // foundPath Ч общий буфер Pathfinder, поэтому точки копируютс€ в свой список
    public void SetPath(List<Vector3> foundPath)
    {
        state = State.Found;

        if (character.IsAnig)
            return;

        pathfindingStarted = false;
        pathfindTimer = 0;
        pathfindDelay = Random.Range(minPathfindDelay, maxPathfindDelay);

        path.Clear();
        for (int i = 0; i < foundPath.Count; i++)
        {
            path.Add(foundPath[i]);
        }

        if (path.Count > 0)
        {
            // Ѕлижайша€ к боту точка пути, из равных перва€
            var idx = 0;
            var nearestDistance = Vector3.Distance(transform.position, path[0]);
            for (int i = 1; i < path.Count; i++)
            {
                var distance = Vector3.Distance(transform.position, path[i]);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    idx = i;
                }
            }

            if (idx + 2 < path.Count)
                idx++;

            path.RemoveRange(0, idx + 1);
        }

        hasPoint = false;
    }

    float checkTimer;
    bool correctPos;

    void CheckStandPosition()
    {
        checkTimer += Time.deltaTime;

        if (checkShotThroughAllyRoutine == null && !hasPoint && checkTimer > timerShotThroughAllyThresold && character.ShotHitCount > 0)
        {
            checkShotThroughAllyRoutine = StartCoroutine(Async());

            IEnumerator Async()
            {
                // New shots reuse the ray buffer while this coroutine yields.
                int count = character.ShotHitCount;
                if (allyHits.Length < count) System.Array.Resize(ref allyHits, character.shotHits.Length);
                System.Array.Copy(character.shotHits, allyHits, count);
                for (int i = 0; i < count; ++i)
                {
                    var hit = allyHits[i];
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

    // “екущий путь бота в окне Scene, когда бот выделен
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        var from = transform.position;
        foreach (var pathPoint in path)
        {
            Gizmos.DrawLine(from, pathPoint);
            Gizmos.DrawSphere(pathPoint, 0.5f);
            from = pathPoint;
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
