using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Linq;
using System;
using Random = UnityEngine.Random;

public class Pathfinder : MonoBehaviour
{
    [SerializeField] bool visiblePoints;
    [SerializeField] PathPoint pointPrefab;
    [SerializeField] Transform pointParent;
    [SerializeField] int startY = 10;
    [SerializeField] int widthMap = 32;
    [SerializeField] int heightMap = 32;
    [SerializeField] int pointWidth = 8;
    [SerializeField] int pointheight = 8;

    public List<PathPoint> points = new List<PathPoint>();
    [ReadOnlyField] public List<PathPoint> availablePoints = new List<PathPoint>();
    Dictionary<Vector3, PathPoint> pointsByPos = new Dictionary<Vector3, PathPoint>();

    int countPoints;

    public Action onAvailable;

    public const int ASYNC_POINTS_STEP = 180;


    private void Start()
    {
        WorldGeneratorInit.Inst.worldCreated += Init;
    }

    public void Init()
    {
        for (int x = 0; x <= widthMap; x += pointWidth)
        {
            for (int y = startY; y <= heightMap; y += pointheight)
            {
                for (int z = 0; z <= widthMap; z += pointWidth)
                {
                    var pos = new Vector3(x, y, z);
                    var point = Instantiate(pointPrefab, pos, Quaternion.identity);
                    point.Init(pointWidth, pointheight);
                    point.name += $" {pos}";
                    point.transform.SetParent(pointParent);
                    point.gameObject.SetActive(visiblePoints);

                    points.Add(point);
                    pointsByPos.Add(pos, point);
                }
            }
        }

        countPoints = points.Count;

        CalculateAdjacents();
        CalculateAvailableAdjacents();

        onAvailable?.Invoke();

        StartCoroutine(RecalculateOverlap());
    }


    public IEnumerator FindPath(PathfinderAgent agent, Transform target)
    {
        void CalculateDistances(PathPoint p)
        {
            if (!target || !agent)
                return;

            p.CalculateDistanceToA(target, agent);
            p.CalculateDistanceToB(agent.transform, agent);
        }

        void clear(PathPoint p)
        {
            if (p.paths.ContainsKey(agent))
                p.Clear(agent);
        }

        void resetDataByPrevFinding(PathPoint p)
        {
            var data = p.paths[agent];
            data.explored = false;
            data.reachableAdded = false;
        }

        //print($"поиск запущен {agent}");
        //yield return Clear(agent);
        //CalculateDistances(agent, target);

        yield return StartCoroutine(PointsEnumeration(CalculateDistances, clear, resetDataByPrevFinding));

        CalculatePath(agent);
    }

    IEnumerator PointsEnumeration(params Action<PathPoint>[] actionWithPoint)
    {
        var asyncStep = countPoints / ASYNC_POINTS_STEP;

        for (int i = 0; i < countPoints; i++)
        {
            foreach (var action in actionWithPoint)
            {
                action(points[i]);
            }

            if (i % asyncStep == 0)
            {
                yield return new WaitForEndOfFrame();
            }
        }
    }

    //public void FindPath(PathfinderAgent agent, Transform target)
    //{
    //    //print($"поиск запущен {agent}");
    //    Clear(agent);
    //    CalculateDistances(agent, target);
    //    CalculatePath(agent);
    //}

    

    void CalculateAdjacents()
    {
        foreach (var point in points)
        {
            List<Vector3> offsets = new List<Vector3>();

            for (int x = -pointWidth; x <= pointWidth; x += pointWidth)
            {
                for (int y = -pointheight; y <= pointheight; y += pointheight)
                {
                    for (int z = -pointWidth; z <= pointWidth; z += pointWidth)
                    {
                        var offset = new Vector3(x, y, z);
                        if (offset == Vector3.zero)
                            continue;

                        // Пропускаем соседа сверху
                        if (x == 0 && z == 0 && y > 0)
                            continue;

                        offsets.Add(offset);
                    }
                }
            }

            offsets = offsets.OrderBy(o => o.magnitude).ToList();

            //print("=-=-=-=-=-=-=-=-=-=-=-=-=-=-=-=-");
            foreach (var offset in offsets)
            {
                //print(offset);

                var key = point.transform.position + offset;
                if (pointsByPos.ContainsKey(key))
                {
                    point.adjacents.Add(pointsByPos[key]);
                }

                // Если точка доступна и под ней находится тоже доступная
                // значит скорее всего эа точка висит в воздухе и мы помечаем
                // ее как недоступную
                if (point.available)
                {
                    var checkDown = point.transform.position + (Vector3.down * pointheight);
                    if (pointsByPos.ContainsKey(checkDown))
                    {
                        if (pointsByPos[checkDown].available)
                        {
                            point.available = false;
                            //print($"нашел повисшего в воздухе {point}");
                        }
                    }
                }
            }
        }
    }

    public void CalculateAvailableAdjacents()
    {
        foreach (var point in points)
        {
            point.CalculateAvailableAdjacents();
        }
    }

    void CalculatePath(PathfinderAgent agent)
    {
        //availablePoints = points.FindAll(p => p.available);

        availablePoints.Clear();
        for (int i = 0; i < countPoints; i++)
        {
            if (points[i].available)
            {
                availablePoints.Add(points[i]);
            }
        }

        var startNode = availablePoints.OrderBy(p => p.paths[agent].distanceToA).First();
        startNode.SelectAsPath();
        var endNode = availablePoints.OrderBy(p => p.paths[agent].distanceToB).First();
        endNode.SelectAsPath();

        //points.ForEach(p =>
        //{
        //    var data = p.paths[agent];
        //    data.explored = false;
        //    data.reachableAdded = false;
        //});

        //print(startNode);
        //print($"Вычисление пути для {agent}");
        StartCoroutine(Optos());

        IEnumerator Optos()
        {
            int i = 0;

            yield return new WaitForSeconds(Random.Range(0f, 1f));

            //Queue<PathPoint> reacheable = new Queue<PathPoint>();
            //reacheable.Enqueue(startNode);
            List<PathPoint> reacheble_2 = new List<PathPoint> { startNode };
            List<PathPoint> explored = new List<PathPoint>();

            startNode.paths[agent].cost = 0;

            while (reacheble_2.Count > 0)
            {
                i++;

                var node = ChooseNode(reacheble_2, agent);

                if (endNode == node)
                    break;

                reacheble_2.Remove(node);
                explored.Add(node);
                node.paths[agent].explored = true;

                int ebalo = 0;
                int countAdjacents = node.availableAdjacents.Count;
                for (int idxAdjacent = 0; idxAdjacent < countAdjacents; idxAdjacent++)
                {
                   
                    var adjacent = node.availableAdjacents[idxAdjacent];

                    //if (!adjacent.paths.ContainsKey(agent))
                    //{
                    //    print($"{agent} =-= {agent.lifetime}");
                    //}

                    if (!adjacent.paths[agent].explored && !adjacent.paths[agent].reachableAdded)
                    // Рабочий вариант, но в процессе опитимизации поменял
                    //if (!explored.Contains(adjacent) && !reacheble_2.Contains(adjacent))
                    {
                        //print(explored.Contains(adjacent));
                        //adjacent.previous = point;
                        //reacheable.Enqueue(adjacent);
                        reacheble_2.Add(adjacent);
                        adjacent.paths[agent].reachableAdded = true;
                    }
                    //}
                    //catch (Exception e)
                    //{
                    //    Debug.LogError(agent.lifetime);
                    //    throw;
                    //}

                    if (heightMap * heightMap + 1 < adjacent.paths[agent].cost)
                    {
                        adjacent.paths[agent].previous = node;
                        var y = adjacent.transform.position.y;
                        adjacent.paths[agent].cost = (int)(y * y);
                    }
                    //print(agent);
                    if (agent.path.Count > 0)
                    {
                        yield return null;
                    }

                    //yield return null;
                    ebalo++;
                }
                //print($"{reacheble_2.Count} =-=- {ebalo} для {node} =-=-=-=- {explored.Count}");

                if (node != startNode)
                    node.Select();

                if (i > 1)
                {
                    //print("ищем..");
                    yield return null;
                    i = 0;
                }

                if (agent.path.Count > 0)
                {
                    yield return null;
                }
            }

            StartCoroutine(BuildPath(endNode, startNode, agent));
        }
    }

    IEnumerator BuildPath(PathPoint goalNode, PathPoint startNode, PathfinderAgent agent)
    {
        List<PathPoint> path = new List<PathPoint>();
        //print("Вызвано построение пути");
        while (goalNode)
        {
            if (goalNode == startNode)
            {
                //print($"Ноды старта {startNode} и цели {goalNode} совпали");
                break;
            }
            
            path.Add(goalNode);

            goalNode = goalNode.paths[agent].previous;
            //print("обаный стыд");
            yield return null;
        }

        foreach (var item in path)
        {
            item.SelectAsPath();
        }


        agent.SetPath(path);
        
    }


    PathPoint ChooseNode(List<PathPoint> reacheble, PathfinderAgent agent)
    {
        PathPoint bestNode = reacheble.First();

        foreach (var item in reacheble)
        {
            //if (!bestNode.paths.ContainsKey(agent) || !item.paths.ContainsKey(agent))
            //{
            //    print($"{agent.pathfindAvailable} =-=-= {agent.zakonchil} ### {agent.lifetime}");
            //}

            if (bestNode.paths[agent].cost > item.paths[agent].cost)
            {
                bestNode = item;
            }
        }

        return bestNode;
    }
    
    IEnumerator RecalculateOverlap()
    {
        foreach (var point in points)
        {
            point.CheckOverlap();

            int countAgents = point.paths.Count;
            var keysArray = point.paths.Keys.ToArray();
            for (int i = 0; i < countAgents; i++)
            {
                var key = keysArray[i];
                if (key == null)
                {
                    //point.paths.Remove(key);
                    //print($"REMOVNUL {key}");
                    break;
                }
            }

            //print("Заешл");
            yield return new WaitForSeconds(0.01f);

            //GC.Collect();
        }

        print("ЗАКОНЧИЛ ЦИКЛ ПЕРЕСЧЕТА ДОСТУПНОСТИ");

        StartCoroutine(RecalculateOverlap());
    }

    public void RemoveAgentFromPoints(PathfinderAgent agent)
    {
        StartCoroutine(RemoveAgentsPerfomansTest(agent));
        //for (int i = 0; i < countPoints; i++)
        //{
        //    points[i].paths.Remove(agent);
        //}
    }

    IEnumerator RemoveAgentsPerfomansTest(PathfinderAgent agent)
    {
        //print("Ремовим ебать");
        for (int i = 0; i < countPoints; i++)
        {
            points[i].paths.Remove(agent);
        }

        yield return null;
    }

}
