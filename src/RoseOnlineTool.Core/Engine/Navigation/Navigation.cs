using System.Numerics;
using System.Text.Json;
using RoseOnlineTool.Core.Models;

namespace RoseOnlineTool.Core.Engine.Navigation;

/// <summary>
/// Upgraded Dijkstra shortest-path solver on waypoint graphs, replacing WineBotRose's
/// O(V*E) unweighted Bellman-Ford implementation with weighted Euclidean distance O((V+E) log V).
/// </summary>
public static class Pathfinder
{
    public static List<Vector2> FindShortestPath(
        IReadOnlyDictionary<Vector2, List<Vector2>> graph,
        Vector2 start,
        Vector2 goal)
    {
        if (graph.Count == 0) return new List<Vector2>();

        Vector2 startNode = graph.Keys.MinBy(p => Vector2.DistanceSquared(p, start));
        Vector2 goalNode = graph.Keys.MinBy(p => Vector2.DistanceSquared(p, goal));

        var dist = new Dictionary<Vector2, float>();
        var prev = new Dictionary<Vector2, Vector2>();
        var queue = new PriorityQueue<Vector2, float>();

        foreach (var node in graph.Keys)
            dist[node] = float.PositiveInfinity;

        dist[startNode] = 0f;
        queue.Enqueue(startNode, 0f);

        while (queue.TryDequeue(out var current, out float currentDist))
        {
            if (current == goalNode) break;
            if (currentDist > dist[current]) continue;

            if (!graph.TryGetValue(current, out var neighbors)) continue;
            foreach (var next in neighbors)
            {
                float weight = Vector2.Distance(current, next);
                float alt = currentDist + weight;
                if (alt < dist.GetValueOrDefault(next, float.PositiveInfinity))
                {
                    dist[next] = alt;
                    prev[next] = current;
                    queue.Enqueue(next, alt);
                }
            }
        }

        if (!prev.ContainsKey(goalNode) && startNode != goalNode)
            return new List<Vector2>();

        var path = new List<Vector2>();
        var step = goalNode;
        path.Add(step);
        while (prev.TryGetValue(step, out var parent))
        {
            step = parent;
            path.Add(step);
        }
        path.Reverse();
        return path;
    }
}

/// <summary>
/// Consolidated waypoint recorder extrapolated from RoseOnlineBot's RecordWaypoint.cs,
/// using JSON serialization and minimum-distance deduplication.
/// </summary>
public sealed class WaypointRecorder
{
    private readonly List<Waypoint> _waypoints = new();
    public IReadOnlyList<Waypoint> Waypoints => _waypoints;
    public bool IsRecording { get; private set; }
    public float MinStepDistance { get; set; } = 150f;

    public void Start()
    {
        _waypoints.Clear();
        IsRecording = true;
    }

    public void Stop() => IsRecording = false;

    public bool TryRecord(Vector3 currentPos, string label = "")
    {
        if (!IsRecording) return false;
        if (_waypoints.Count > 0)
        {
            var last = _waypoints[^1];
            float dist = Vector2.Distance(new Vector2(last.X, last.Y), new Vector2(currentPos.X, currentPos.Y));
            if (dist < MinStepDistance) return false;
        }

        _waypoints.Add(new Waypoint
        {
            Index = _waypoints.Count,
            X = currentPos.X,
            Y = currentPos.Y,
            Label = label
        });
        return true;
    }

    public static void SaveToFile(IEnumerable<Waypoint> waypoints, string path)
    {
        var json = JsonSerializer.Serialize(waypoints.ToList(), new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    public static List<Waypoint> LoadFromFile(string path)
    {
        if (!File.Exists(path)) return new List<Waypoint>();
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<Waypoint>>(json) ?? new List<Waypoint>();
    }
}
