using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Копия старого поиска из Pathfinder.Init, CalculateAdjacents, CalculatePath, ChooseNode,
// BuildPath и PathPoint без корутин и GameObject. Нужна только как эталон для сравнения
// с FindPathJob. Доступность точек берётся из сетки, чтобы сравнивать только сам поиск
public static class LegacyPathSearch
{
    class Point
    {
        public int index;
        public Vector3 position;
        public bool available;
        public List<Point> adjacents = new List<Point>();
        public List<Point> availableAdjacents = new List<Point>();
        public int cost = int.MaxValue;
        public bool explored;
        public bool reachableAdded;
        public float distanceToA;
        public float distanceToB;
        public Point previous;
    }

    public static List<int> FindPath(PathGrid grid, int widthMap, int heightMap, int startY, int pointWidth, int pointheight, Vector3 agentPos, Vector3 targetPos)
    {
        var points = new List<Point>();
        var pointsByPos = new Dictionary<Vector3, Point>();

        for (int x = 0; x <= widthMap; x += pointWidth)
        {
            for (int y = startY; y <= heightMap; y += pointheight)
            {
                for (int z = 0; z <= widthMap; z += pointWidth)
                {
                    var pos = new Vector3(x, y, z);
                    var point = new Point { index = points.Count, position = pos };
                    point.available = grid.IsAvailable(point.index);

                    points.Add(point);
                    pointsByPos.Add(pos, point);
                }
            }
        }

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

                        if (x == 0 && z == 0 && y > 0)
                            continue;

                        offsets.Add(offset);
                    }
                }
            }

            offsets = offsets.OrderBy(o => o.magnitude).ToList();

            foreach (var offset in offsets)
            {
                var key = point.position + offset;
                if (pointsByPos.ContainsKey(key))
                {
                    point.adjacents.Add(pointsByPos[key]);
                }
            }
        }

        foreach (var point in points)
        {
            foreach (var adjacent in point.adjacents)
            {
                if (!adjacent.available)
                    continue;

                point.availableAdjacents.Add(adjacent);
            }
        }

        foreach (var point in points)
        {
            point.distanceToA = Vector3.Distance(targetPos, point.position);
            point.distanceToB = Vector3.Distance(agentPos, point.position);
        }

        var availablePoints = points.FindAll(p => p.available);

        var startNode = availablePoints.OrderBy(p => p.distanceToA).First();
        var endNode = availablePoints.OrderBy(p => p.distanceToB).First();

        List<Point> reacheble = new List<Point> { startNode };
        startNode.cost = 0;

        while (reacheble.Count > 0)
        {
            var node = ChooseNode(reacheble);

            if (endNode == node)
                break;

            reacheble.Remove(node);
            node.explored = true;

            int countAdjacents = node.availableAdjacents.Count;
            for (int idxAdjacent = 0; idxAdjacent < countAdjacents; idxAdjacent++)
            {
                var adjacent = node.availableAdjacents[idxAdjacent];

                if (!adjacent.explored && !adjacent.reachableAdded)
                {
                    reacheble.Add(adjacent);
                    adjacent.reachableAdded = true;
                }

                if (heightMap * heightMap + 1 < adjacent.cost)
                {
                    adjacent.previous = node;
                    var y = adjacent.position.y;
                    adjacent.cost = (int)(y * y);
                }
            }
        }

        var path = new List<int>();
        var goalNode = endNode;
        while (goalNode != null)
        {
            if (goalNode == startNode)
                break;

            path.Add(goalNode.index);
            goalNode = goalNode.previous;
        }

        return path;
    }

    static Point ChooseNode(List<Point> reacheble)
    {
        Point bestNode = reacheble.First();

        foreach (var item in reacheble)
        {
            if (bestNode.cost > item.cost)
            {
                bestNode = item;
            }
        }

        return bestNode;
    }
}
