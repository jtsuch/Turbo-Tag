using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// <summary>
/// The current map's bot navigation (made in the editor by BotNavBuilder into Resources/BotNav/{Map}): loads the
/// walkable mesh and its moves (jumps, drops, climbs, ledge grabs, zip lines, pads) when the map loads, answers path
/// queries, and says which leg of a path is a move. A move that keeps failing is switched off for a while. Without
/// data for the map bots still run straight at things (and say so in the log).
/// </summary>
public static class BotNav
{
    public static BotNavData Data { get; private set; }
    public static bool Ready => Data != null;

    private static NavMeshDataInstance mesh;
    private static readonly List<(BotNavData.Link link, NavMeshLinkInstance instance)> links = new();
    private static readonly Dictionary<int, float> disabledUntil = new();   // Link index → time it comes back
    private static string loadedFor;

    // ─── Loading ──────────────────────────────────────────────────────────────

    /// <summary>Loads the active map's data (once per map).</summary>
    public static void EnsureLoaded()
    {
        string map = SceneManager.GetActiveScene().name;
        if (loadedFor == map) { RestoreLinks(); return; }
        Unload();
        loadedFor = map;
        Data = Resources.Load<BotNavData>("BotNav/" + map);
        var meshData = Resources.Load<NavMeshData>("BotNav/" + map + "_Mesh");
        if (Data == null || meshData == null)
        {
            Data = null;
            Debug.LogWarning($"[Bots] No navigation for {map} (run Turbo Tag/Bots/Build Bot Navigation): bots will run straight at things.");
            return;
        }
        mesh = NavMesh.AddNavMeshData(meshData);
        for (int i = 0; i < Data.links.Length; i++) links.Add((Data.links[i], AddLink(Data.links[i])));
        Debug.Log($"[Bots] Navigation for {map}: {Data.links.Length} moves, {Data.spots.Length} hiding spots.");
    }

    private static NavMeshLinkInstance AddLink(BotNavData.Link l) =>
        NavMesh.AddLink(new NavMeshLinkData
        {
            startPosition = l.start, endPosition = l.end, width = 0f, bidirectional = false,
            costModifier = 1f + l.cost, area = 0, agentTypeID = 0,
        });

    public static void Unload()
    {
        foreach (var (_, instance) in links) NavMesh.RemoveLink(instance);
        links.Clear();
        disabledUntil.Clear();
        if (mesh.valid) NavMesh.RemoveNavMeshData(mesh);
        mesh = default;
        Data = null;
        loadedFor = null;
    }

    // ─── Queries ──────────────────────────────────────────────────────────────

    /// <summary>The nearest point on the walkable mesh within <paramref name="range"/>.</summary>
    public static bool Snap(Vector3 p, float range, out Vector3 onMesh)
    {
        onMesh = p;
        if (!Ready) return false;
        if (!NavMesh.SamplePosition(p, out var hit, range, NavMesh.AllAreas)) return false;
        onMesh = hit.position;
        return true;
    }

    /// <summary>A path from <paramref name="from"/> to <paramref name="to"/> (corners, moves included); false if none.</summary>
    public static bool Path(Vector3 from, Vector3 to, List<Vector3> corners, out bool partial)
    {
        corners.Clear();
        partial = false;
        if (!Ready || !Snap(from, 4f, out var a) || !Snap(to, 7f, out var b)) return false;
        var path = new NavMeshPath();
        if (!NavMesh.CalculatePath(a, b, NavMesh.AllAreas, path) || path.status == NavMeshPathStatus.PathInvalid) return false;
        partial = path.status == NavMeshPathStatus.PathPartial;
        corners.AddRange(path.corners);
        return corners.Count > 0;
    }

    /// <summary>
    /// When the plain path stops short (the goal is up on a roof with no way the mesh knows): a route through a move
    /// that lands near the goal (a climb up the wall, a ledge grab, a jump across). Corners include the move's ends.
    /// </summary>
    public static bool PathViaMove(Vector3 from, Vector3 to, List<Vector3> corners)
    {
        if (!Ready || !Snap(from, 4f, out var a) || !Snap(to, 7f, out var b)) return false;
        var candidates = new List<(float score, BotNavData.Link link)>();
        for (int i = 0; i < links.Count; i++)
        {
            if (disabledUntil.ContainsKey(i)) continue;
            var l = links[i].link;
            if (l.kind == BotNavData.LinkKind.Drop) continue;
            float flat = new Vector2(l.end.x - b.x, l.end.z - b.z).magnitude;
            if (flat > 16f || Mathf.Abs(l.end.y - b.y) > 3f) continue;
            candidates.Add((flat + Vector3.Distance(l.start, a) * 0.25f + l.cost, l));
        }
        candidates.Sort((x, y) => x.score.CompareTo(y.score));
        var first = new NavMeshPath();
        var second = new NavMeshPath();
        for (int i = 0; i < candidates.Count && i < 8; i++)
        {
            var l = candidates[i].link;
            if (!NavMesh.CalculatePath(a, l.start, NavMesh.AllAreas, first) || first.status != NavMeshPathStatus.PathComplete) continue;
            if (!NavMesh.CalculatePath(l.end, b, NavMesh.AllAreas, second) || second.status == NavMeshPathStatus.PathInvalid) continue;
            var tail = second.corners;
            if (tail.Length == 0 || (tail[tail.Length - 1] - b).sqrMagnitude > 9f) continue;
            corners.Clear();
            corners.AddRange(first.corners);
            corners.AddRange(tail);   // Starts at the move's end: the leg start → end is the move
            return true;
        }
        return false;
    }

    /// <summary>The move whose start and end are this leg of a path (a link), if it is one.</summary>
    public static bool LinkFor(Vector3 a, Vector3 b, out BotNavData.Link link, out int index)
    {
        link = default;
        index = -1;
        float best = 1.5f;
        for (int i = 0; i < links.Count; i++)
        {
            var l = links[i].link;
            float d = (l.start - a).sqrMagnitude + (l.end - b).sqrMagnitude;
            if (d < best) { best = d; link = l; index = i; }
        }
        return index >= 0;
    }

    /// <summary>
    /// A move that failed: off for <paramref name="seconds"/> (paths go round it meanwhile), with the same kind of move
    /// starting along the same few metres of edge (they'd fail the same way: a parapet, a gap too wide).
    /// </summary>
    public static void Disable(int index, float seconds)
    {
        if (index < 0 || index >= links.Count) return;
        var failed = links[index].link;
        for (int i = 0; i < links.Count; i++)
            if (i != index && links[i].link.kind == failed.kind && (links[i].link.start - failed.start).sqrMagnitude < 36f
                && !disabledUntil.ContainsKey(i)) DisableOne(i, seconds);
        DisableOne(index, seconds);
    }

    private static void DisableOne(int index, float seconds)
    {
        if (disabledUntil.ContainsKey(index)) { disabledUntil[index] = Mathf.Max(disabledUntil[index], Time.time + seconds); return; }
        var (l, instance) = links[index];
        NavMesh.RemoveLink(instance);
        links[index] = (l, default);
        disabledUntil[index] = Time.time + seconds;
    }

    private static void RestoreLinks()
    {
        if (disabledUntil.Count == 0) return;
        List<int> back = null;
        foreach (var pair in disabledUntil) if (Time.time >= pair.Value) (back ??= new List<int>()).Add(pair.Key);
        if (back == null) return;
        foreach (int i in back)
        {
            disabledUntil.Remove(i);
            links[i] = (links[i].link, AddLink(links[i].link));
        }
    }

    /// <summary>Headroom above a point (metres; 99 when open to the sky).</summary>
    public static float Headroom(Vector3 feet) =>
        Physics.Raycast(feet + Vector3.up * 0.2f, Vector3.up, out var hit, 6f, 1 << 6, QueryTriggerInteraction.Ignore) ? hit.distance + 0.2f : 99f;
}
