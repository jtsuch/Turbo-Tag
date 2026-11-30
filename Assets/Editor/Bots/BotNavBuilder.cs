using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Builds every map's bot navigation (job BuildBotNav; menu Turbo Tag/Bots/Build Bot Navigation): for each level scene,
/// <list type="number">
/// <item>bakes a walkable mesh from the structure-layer colliders, for a penguin lying down (1.4 m), so crawl spaces
/// and crouch tunnels are in it (bots pick their stance from the headroom as they go);</item>
/// <item>finds the moves between its pieces from the movement numbers (jump 3.2 m up, sprint jump ~9.6 m, ledge grab
/// 6.8 m, climb ~6.3 m + the jump): drops off edges, jumps across gaps, climbs up wall faces, ledge grabs through
/// hatches, zip lines, bounce/boost/teleport pads; each is checked against the geometry (a body-sized sweep along the
/// jump, a climbable wall under the edge, room to stand at the top) and kept to 80% of the limits (the level rules);</item>
/// <item>scores hiding spots (how little of the map sees them, walls round them, ways out, the stance that fits) and
/// spreads waypoints over the reachable mesh.</item>
/// </list>
/// Output: Resources/BotNav/{Map}.asset (BotNavData) and {Map}_Mesh.asset (NavMeshData). Re-run after changing a map.
/// It reads the level geometry only; it doesn't watch anyone play.
/// </summary>
public static class BotNavBuilder
{
    private const string Folder = "Assets/Resources/BotNav";
    private const int StructureLayer = 6;

    // Movement numbers (CLAUDE.md "Movement reference"), with the 80% rule for required moves
    private const float JumpUp = 2.6f;          // Plain jump onto a step (3.2 max)
    private const float LedgeGrab = 5.4f;       // Ledge grab top above the feet (6.8 max)
    private const float ClimbTop = 10.5f;       // A sprint into the wall: jump 3.2 + climb ~9.5, a ledge grab finishes it
    private const float WalkGap = 4.2f;         // Walking jump across (6.4 max)
    private const float SprintGap = 6.8f;       // Sprint jump across (9.6 max; a miss over the void is a death)
    private const float MaxDrop = 24f;

    [MenuItem("Turbo Tag/Bots/Build Bot Navigation")]
    public static void BuildAll()
    {
        var log = new List<string>();
        var scenes = Directory.GetFiles("Assets/Scenes/Levels", "*.unity", SearchOption.AllDirectories)
            .Select(p => p.Replace('\\', '/')).Where(p => !Path.GetFileName(p).StartsWith("_")).ToList();
        foreach (var path in scenes)
        {
            try { BuildScene(path, log); }
            catch (System.Exception e) { log.Add($"! {Path.GetFileNameWithoutExtension(path)}: {e.Message}"); Debug.LogException(e); }
        }
        Directory.CreateDirectory("Library/TurboTag/scratch");
        File.WriteAllLines("Library/TurboTag/scratch/botnav_report.txt", log);
        AssetDatabase.SaveAssets();
        Debug.Log("[BotNav] " + string.Join("\n", log));
    }

    /// <summary>Builds the open scene only (menu).</summary>
    [MenuItem("Turbo Tag/Bots/Build Bot Navigation (Open Map)")]
    public static void BuildOpen()
    {
        var log = new List<string>();
        var path = EditorSceneManager.GetActiveScene().path;
        BuildScene(path, log, openIt: false);
        Directory.CreateDirectory("Library/TurboTag/scratch");
        File.WriteAllLines("Library/TurboTag/scratch/botnav_report.txt", log);
        AssetDatabase.SaveAssets();
    }

    private static void BuildScene(string scenePath, List<string> log, bool openIt = true)
    {
        string map = Path.GetFileNameWithoutExtension(scenePath);
        if (openIt) EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        var started = System.DateTime.Now;

        // ─── 1. The walkable mesh ───
        var sources = new List<NavMeshBuildSource>();
        var markups = new List<NavMeshBuildMarkup>();
        // Nothing that moves or isn't a floor: movers, props with bodies, triggers, the spawn barriers
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsSortMode.None))
        {
            bool skip = t.GetComponent<MovingPlatform>() != null || t.GetComponent<Rigidbody>() != null
                        || t.GetComponent<SpawnBarrier>() != null || t.GetComponent<DeathZone>() != null;
            if (skip) markups.Add(new NavMeshBuildMarkup { root = t, ignoreFromBuild = true });
        }
        var bounds = new Bounds();
        bool any = false;
        foreach (var c in Object.FindObjectsByType<Collider>(FindObjectsSortMode.None))
        {
            if (c.isTrigger || !c.enabled || c.gameObject.layer != StructureLayer) continue;
            if (c.bounds.size.magnitude > 2000f) continue;
            if (!any) { bounds = c.bounds; any = true; } else bounds.Encapsulate(c.bounds);
        }
        if (!any) { log.Add($"{map}: no structure-layer colliders, skipped"); return; }
        bounds.Expand(4f);
        NavMeshBuilder.CollectSources(bounds, 1 << StructureLayer, NavMeshCollectGeometry.PhysicsColliders, 0, markups, sources);
        sources.RemoveAll(s => s.component is Collider col && (col.isTrigger || !col.enabled));

        var settings = NavMesh.GetSettingsByID(0);
        settings.agentRadius = 0.5f;
        settings.agentHeight = 1.4f;     // Lying down: every crawl space is in the mesh
        settings.agentClimb = 0.45f;     // No step-up in this game: small lips only
        settings.agentSlope = 34f;       // Ramps are ≤ 30°
        settings.minRegionArea = 3f;
        settings.overrideVoxelSize = true;
        settings.voxelSize = 0.16f;
        var data = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
        if (data == null) { log.Add($"{map}: the bake failed"); return; }
        data.name = map + "_Mesh";

        NavMesh.RemoveAllNavMeshData();
        var instance = NavMesh.AddNavMeshData(data);
        try
        {
            var tri = NavMesh.CalculateTriangulation();
            var links = new List<BotNavData.Link>();
            var linkInstances = new List<NavMeshLinkInstance>();
            FindEdgeMoves(tri, links);
            FindInteractables(links);
            Dedupe(links);
            foreach (var l in links)
                linkInstances.Add(NavMesh.AddLink(new NavMeshLinkData { startPosition = l.start, endPosition = l.end, width = 0f, bidirectional = false, costModifier = 1f + l.cost, area = 0, agentTypeID = 0 }));

            // ─── 3. Reachable area: from the spawns ───
            var starts = new List<Vector3>();
            foreach (var sp in Object.FindObjectsByType<SpawnPoint>(FindObjectsSortMode.None)) starts.Add(sp.transform.position);
            var spawner = Object.FindFirstObjectByType<Spawner>();
            if (spawner != null) starts.Add(spawner.transform.position);
            var origin = Vector3.zero;
            bool haveOrigin = false;
            foreach (var s in starts)
                if (NavMesh.SamplePosition(s, out var h, 4f, NavMesh.AllAreas)) { origin = h.position; haveOrigin = true; break; }

            int dropped = 0;
            bool oneWay = scenePath.Contains("/Race/");
            var candidates = SamplePoints(tri, 2.2f);
            var reachable = new List<Vector3>();
            var path = new NavMeshPath();
            foreach (var p in candidates)
            {
                if (!haveOrigin) { reachable.Add(p); continue; }
                if (NavMesh.CalculatePath(origin, p, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete) reachable.Add(p);
            }

            // Only moves within the reachable area: a drop onto a ledge under an island (no way back) is a trap
            if (haveOrigin)
            {
                int before = links.Count;
                var keep = new List<BotNavData.Link>();
                foreach (var l in links)
                {
                    bool startOk = NavMesh.CalculatePath(origin, l.start, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete;
                    // A race runs one way: anything reachable from the start is fine (there's no coming back anyway)
                    bool endOk = startOk && (oneWay || NavMesh.CalculatePath(l.end, origin, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete);
                    if (endOk) keep.Add(l);
                }
                foreach (var li in linkInstances) NavMesh.RemoveLink(li);
                linkInstances.Clear();
                links.Clear();
                links.AddRange(keep);
                foreach (var l in links)
                    linkInstances.Add(NavMesh.AddLink(new NavMeshLinkData { startPosition = l.start, endPosition = l.end, width = 0f, bidirectional = false, costModifier = 1f + l.cost, area = 0, agentTypeID = 0 }));
                dropped = before - links.Count;
            }

            var spots = ScoreSpots(reachable);
            var waypoints = Spread(reachable, 9f, 160);

            foreach (var li in linkInstances) NavMesh.RemoveLink(li);

            // ─── Save ───
            Directory.CreateDirectory(Folder);
            string meshPath = $"{Folder}/{map}_Mesh.asset";
            string dataPath = $"{Folder}/{map}.asset";
            AssetDatabase.DeleteAsset(meshPath);
            AssetDatabase.CreateAsset(data, meshPath);
            var nav = AssetDatabase.LoadAssetAtPath<BotNavData>(dataPath);
            if (nav == null) { nav = ScriptableObject.CreateInstance<BotNavData>(); AssetDatabase.CreateAsset(nav, dataPath); }
            nav.links = links.ToArray();
            nav.spots = spots.ToArray();
            nav.waypoints = waypoints.ToArray();
            nav.builtFrom = $"{scenePath} {System.DateTime.Now:yyyy-MM-dd HH:mm}";
            EditorUtility.SetDirty(nav);

            var kinds = links.GroupBy(l => l.kind).Select(g => $"{g.Key} {g.Count()}");
            log.Add($"{map}: {tri.indices.Length / 3} tris, links [{string.Join(", ", kinds)}], spots {spots.Count}, waypoints {waypoints.Count}, " +
                    $"reachable {reachable.Count}/{candidates.Count}, {dropped} dead-end moves left out{(haveOrigin ? "" : " (no spawn found)")}, {(System.DateTime.Now - started).TotalSeconds:0.0}s");
        }
        finally
        {
            NavMesh.RemoveNavMeshData(instance);
        }
    }

    // ─── 2. Moves off the mesh's edges ───────────────────────────────────────

    private static void FindEdgeMoves(NavMeshTriangulation tri, List<BotNavData.Link> links)
    {
        // Boundary edges: used by one triangle only (vertices merged by position)
        var key = new Dictionary<Vector3Int, int>();
        int Id(Vector3 v)
        {
            var k = Vector3Int.RoundToInt(v * 20f);
            if (!key.TryGetValue(k, out int id)) { id = key.Count; key[k] = id; }
            return id;
        }
        var edgeCount = new Dictionary<(int, int), (int count, Vector3 a, Vector3 b, Vector3 centre)>();
        for (int i = 0; i < tri.indices.Length; i += 3)
        {
            Vector3 a = tri.vertices[tri.indices[i]], b = tri.vertices[tri.indices[i + 1]], c = tri.vertices[tri.indices[i + 2]];
            Vector3 centre = (a + b + c) / 3f;
            void Add(Vector3 p, Vector3 q)
            {
                int ip = Id(p), iq = Id(q);
                var k = ip < iq ? (ip, iq) : (iq, ip);
                edgeCount[k] = edgeCount.TryGetValue(k, out var e) ? (e.count + 1, e.a, e.b, e.centre) : (1, p, q, centre);
            }
            Add(a, b); Add(b, c); Add(c, a);
        }

        foreach (var e in edgeCount.Values)
        {
            if (e.count != 1) continue;
            Vector3 along = e.b - e.a;
            float length = new Vector2(along.x, along.z).magnitude;
            if (length < 0.6f) continue;
            Vector3 dir = new Vector3(along.x, 0f, along.z).normalized;
            Vector3 outward = new Vector3(dir.z, 0f, -dir.x);
            Vector3 mid = (e.a + e.b) * 0.5f;
            if (Vector3.Dot(outward, mid - e.centre) < 0f) outward = -outward;
            int samples = Mathf.Max(1, Mathf.FloorToInt(length / 2.5f));
            for (int s = 0; s < samples; s++)
            {
                Vector3 p = Vector3.Lerp(e.a, e.b, (s + 0.5f) / samples);
                TryDrop(p, outward, links);
                TryGap(p, outward, links);
            }
        }
    }

    private static bool OnMesh(Vector3 p, float range, out Vector3 at)
    {
        if (NavMesh.SamplePosition(p, out var hit, range, NavMesh.AllAreas)) { at = hit.position; return true; }
        at = p;
        return false;
    }

    // Off the edge and down: a drop; and back up the same face if it's a climbable wall low enough
    private static void TryDrop(Vector3 edge, Vector3 outward, List<BotNavData.Link> links)
    {
        int mask = 1 << StructureLayer;
        // A rail or low rim along the edge: nobody walks off here (a hop clears a 0.5 m curb), but a climb from below
        // carries you over a rim up to ~1.5 m; anything taller is a wall, not an edge
        bool rim = Physics.SphereCast(edge + Vector3.up * 1.1f - outward * 0.2f, 0.35f, outward, out _, 1.3f, mask, QueryTriggerInteraction.Ignore);
        bool tall = Physics.SphereCast(edge + Vector3.up * 1.9f - outward * 0.2f, 0.35f, outward, out _, 1.3f, mask, QueryTriggerInteraction.Ignore);
        if (tall) return;
        // Past the edge (the mesh stops short of it, and a wall's top can sit just beyond): the first real drop
        RaycastHit floor = default;
        bool found = false;
        foreach (float d in new[] { 0.9f, 1.5f, 2.1f })
        {
            Vector3 p = edge + outward * d + Vector3.up * (rim ? 1.8f : 0.5f);
            if (!Physics.Raycast(p, Vector3.down, out var h, MaxDrop + 2f, mask, QueryTriggerInteraction.Ignore)) return;
            if (edge.y - h.point.y >= 1.1f) { floor = h; found = true; break; }
        }
        if (!found) return;
        float drop = edge.y - floor.point.y;
        if (!OnMesh(floor.point, 0.8f, out var landing) || Mathf.Abs(landing.y - floor.point.y) > 0.6f) return;
        if (!rim) links.Add(new BotNavData.Link { start = edge, end = landing, kind = BotNavData.LinkKind.Drop, cost = 0.5f + drop * 0.05f });

        // Back up: only to an edge with room to stand on top, and enough of it (the pull-up needs a body's width)
        if (drop > ClimbTop) return;
        if (!OnMesh(edge - outward * 0.9f, 0.35f, out var deep) || Mathf.Abs(deep.y - edge.y) > 0.4f) return;   // The mesh stops ~0.5 m short of the face: ~1.4 m of top
        if (Physics.Raycast(edge + Vector3.up * 0.2f, Vector3.up, 1.6f, 1 << StructureLayer, QueryTriggerInteraction.Ignore)) return;
        // The face under the edge: a wall (climb), or nothing (an overhang or a hatch: a ledge grab from below)
        Vector3 low = landing + Vector3.up * 1.2f;
        bool wall = Physics.Raycast(low, -outward, out var face, 3.5f, 1 << StructureLayer, QueryTriggerInteraction.Ignore) && Mathf.Abs(face.normal.y) < 0.3f;
        if (drop <= JumpUp + 0.4f)
        {
            Vector3 foot = wall ? face.point + outward * 0.8f : landing;
            if (OnMesh(new Vector3(foot.x, landing.y, foot.z), 0.8f, out var from))
                links.Add(new BotNavData.Link { start = from, end = edge - outward * 0.4f, kind = BotNavData.LinkKind.Jump, cost = 1f });
            return;
        }
        if (wall)
        {
            Vector3 foot = face.point + face.normal * 0.9f;
            if (OnMesh(new Vector3(foot.x, landing.y, foot.z), 1f, out var from))
                links.Add(new BotNavData.Link { start = from, end = edge - outward * 0.5f, kind = BotNavData.LinkKind.Climb, cost = 2f + drop * 0.3f });
        }
        else if (drop <= LedgeGrab)
        {
            // Under an edge with nothing below it: stand under it and jump for the edge
            Vector3 under = new Vector3(edge.x, landing.y, edge.z) + outward * 0.5f;
            if (OnMesh(under, 1f, out var from))
                links.Add(new BotNavData.Link { start = from, end = edge - outward * 0.5f, kind = BotNavData.LinkKind.LedgeGrab, cost = 3f });
        }
    }

    // Straight across a gap to mesh at about the same height (or a little lower)
    private static void TryGap(Vector3 edge, Vector3 outward, List<BotNavData.Link> links)
    {
        // Must be a real gap: nothing walkable right past the edge at this height
        if (OnMesh(edge + outward * 1.2f, 0.5f, out var near) && Mathf.Abs(near.y - edge.y) < 0.6f) return;
        for (float d = 1.6f; d <= SprintGap; d += 0.4f)
        {
            Vector3 target = edge + outward * d;
            if (!OnMesh(target, 0.7f, out var land)) continue;
            float rise = land.y - edge.y;
            if (rise > 1.4f || rise < -3.5f) continue;
            if (Vector3.Distance(new Vector3(land.x, 0, land.z), new Vector3(edge.x, 0, edge.z)) < 1.2f) continue;
            // A body-sized sweep along the arc (two legs: up to the top, down to the landing)
            Vector3 top = Vector3.Lerp(edge, land, 0.5f) + Vector3.up * (1.6f + Mathf.Max(0f, rise));
            int mask = 1 << StructureLayer;
            if (Blocked(edge + Vector3.up * 1f, top + Vector3.up * 0.5f, mask) || Blocked(top + Vector3.up * 0.5f, land + Vector3.up * 1f, mask)) return;
            bool sprint = d > WalkGap;
            links.Add(new BotNavData.Link { start = edge, end = land, kind = sprint ? BotNavData.LinkKind.SprintJump : BotNavData.LinkKind.Jump, cost = sprint ? 6f : 2f });
            return;
        }
    }

    private static bool Blocked(Vector3 a, Vector3 b, int mask)
    {
        Vector3 d = b - a;
        return Physics.SphereCast(a, 0.45f, d.normalized, out _, d.magnitude, mask, QueryTriggerInteraction.Ignore);
    }

    // Zip lines, pads: from their own settings
    private static void FindInteractables(List<BotNavData.Link> links)
    {
        foreach (var zip in Object.FindObjectsByType<ZipLine>(FindObjectsSortMode.None))
        {
            var so = new SerializedObject(zip);
            Vector3 from = so.FindProperty("from").vector3Value, to = so.FindProperty("to").vector3Value;
            Vector3 dir = (to - from).normalized;
            // Get on just past the high anchor, standing under the cable; get off below the low end
            Vector3 on = from + dir * 3f;
            if (!Physics.Raycast(on, Vector3.down, out var below, 8f, 1 << StructureLayer, QueryTriggerInteraction.Ignore)) continue;
            if (on.y - below.point.y > 4.2f) continue;   // Too high to reach from there
            if (!OnMesh(below.point, 1.2f, out var start)) continue;
            Vector3 off = to - dir * 2f;
            if (!Physics.Raycast(off, Vector3.down, out var landHit, 30f, 1 << StructureLayer, QueryTriggerInteraction.Ignore)) continue;
            if (!OnMesh(landHit.point, 2f, out var end)) continue;
            links.Add(new BotNavData.Link { start = start, end = end, kind = BotNavData.LinkKind.Zip, cost = 1f });
        }
        foreach (var pad in Object.FindObjectsByType<TeleportPad>(FindObjectsSortMode.None))
        {
            if (pad.Partner == null) continue;
            if (OnMesh(pad.transform.position, 2f, out var a) && OnMesh(pad.Partner.transform.position + Quaternion.Euler(0, pad.Partner.ExitYaw, 0) * Vector3.forward * 2f, 3f, out var b))
                links.Add(new BotNavData.Link { start = a, end = b, kind = BotNavData.LinkKind.Pad, cost = 1f });
        }
        foreach (var pad in Object.FindObjectsByType<BoostPad>(FindObjectsSortMode.None))
        {
            var so = new SerializedObject(pad);
            Vector3 v = pad.LaunchDirection * so.FindProperty("boostSpeed").floatValue + Vector3.up * so.FindProperty("hop").floatValue;
            AddBallistic(pad.transform.position + Vector3.up * 0.5f, v, links);
        }
        foreach (var pad in Object.FindObjectsByType<BouncePad>(FindObjectsSortMode.None))
        {
            var so = new SerializedObject(pad);
            var force = so.FindProperty("bounceForce");
            if (force == null) continue;
            AddBallistic(pad.transform.position + Vector3.up * 0.5f, pad.transform.forward * force.floatValue, links);
        }
    }

    // Flies the launch (gravity 40) until it lands on the mesh; a link if it does
    private static void AddBallistic(Vector3 from, Vector3 velocity, List<BotNavData.Link> links)
    {
        if (!OnMesh(from, 2f, out var start)) return;
        Vector3 p = from;
        for (int i = 0; i < 400; i++)
        {
            Vector3 next = p + velocity * 0.02f;
            velocity += Vector3.down * 40f * 0.02f;
            if (Physics.Linecast(p, next, out var hit, 1 << StructureLayer, QueryTriggerInteraction.Ignore))
            {
                if (hit.normal.y > 0.6f && OnMesh(hit.point, 1f, out var land) && Vector3.Distance(land, start) > 4f)
                    links.Add(new BotNavData.Link { start = start, end = land, kind = BotNavData.LinkKind.Pad, cost = 1.5f });
                return;
            }
            p = next;
            if (p.y < from.y - 60f) return;
        }
    }

    private static void Dedupe(List<BotNavData.Link> links)
    {
        var kept = new List<BotNavData.Link>();
        foreach (var l in links.OrderBy(l => l.cost))
        {
            bool dup = false;
            foreach (var k in kept)
                if (k.kind == l.kind && (k.start - l.start).sqrMagnitude < 4f && (k.end - l.end).sqrMagnitude < 9f) { dup = true; break; }
            if (!dup) kept.Add(l);
        }
        links.Clear();
        links.AddRange(kept);
    }

    // ─── Points and spots ────────────────────────────────────────────────────

    // Points spread over the mesh, about one per `spacing` metres
    private static List<Vector3> SamplePoints(NavMeshTriangulation tri, float spacing)
    {
        var points = new List<Vector3>();
        var grid = new HashSet<Vector3Int>();
        var rng = new System.Random(7);
        for (int i = 0; i < tri.indices.Length; i += 3)
        {
            Vector3 a = tri.vertices[tri.indices[i]], b = tri.vertices[tri.indices[i + 1]], c = tri.vertices[tri.indices[i + 2]];
            float area = Vector3.Cross(b - a, c - a).magnitude * 0.5f;
            int n = Mathf.Max(1, Mathf.CeilToInt(area / (spacing * spacing)));
            for (int k = 0; k < n; k++)
            {
                float r1 = (float)rng.NextDouble(), r2 = (float)rng.NextDouble();
                if (r1 + r2 > 1f) { r1 = 1f - r1; r2 = 1f - r2; }
                Vector3 p = a + (b - a) * r1 + (c - a) * r2;
                var cell = Vector3Int.FloorToInt(p / spacing);
                if (grid.Add(cell)) points.Add(p);
            }
        }
        return points;
    }

    private static List<Vector3> Spread(List<Vector3> points, float minGap, int max)
    {
        var picked = new List<Vector3>();
        foreach (var p in points.OrderBy(p => ((int)(p.x * 7f) * 73856093) ^ ((int)(p.z * 7f) * 19349663)))
        {
            if (picked.Count >= max) break;
            bool far = true;
            foreach (var q in picked) if ((q - p).sqrMagnitude < minGap * minGap) { far = false; break; }
            if (far) picked.Add(p);
        }
        return picked;
    }

    private static List<BotNavData.Spot> ScoreSpots(List<Vector3> reachable)
    {
        int mask = 1 << StructureLayer;
        var lookouts = Spread(reachable, 12f, 48);
        var scored = new List<BotNavData.Spot>();
        foreach (var p in reachable)
        {
            // Stance from the headroom (lying-down mesh: low ceilings are crouch or crawl spots)
            float head = Physics.Raycast(p + Vector3.up * 0.2f, Vector3.up, out var roof, 6f, mask, QueryTriggerInteraction.Ignore) ? roof.distance + 0.2f : 99f;
            var stance = head < 2.0f ? BotNavData.Stance.Prone : head < 2.95f ? BotNavData.Stance.Crouch : BotNavData.Stance.Stand;
            float eye = stance == BotNavData.Stance.Prone ? 0.6f : stance == BotNavData.Stance.Crouch ? 1.2f : 1.7f;

            // Walls round it (16 rays at chest height) and open directions
            int walls = 0, open = 0;
            bool lastOpen = false, firstOpen = false;
            for (int i = 0; i < 16; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, i * 22.5f, 0f) * Vector3.forward;
                bool hitWall = Physics.Raycast(p + Vector3.up * Mathf.Min(1f, eye), dir, 3f, mask, QueryTriggerInteraction.Ignore);
                if (hitWall) walls++;
                bool isOpen = !hitWall;
                if (i == 0) firstOpen = isOpen;
                else if (isOpen && !lastOpen) open++;
                lastOpen = isOpen;
            }
            if (lastOpen && !firstOpen) open++;
            if (open == 0 && walls < 16) open = 1;
            float enclosed = walls / 16f;

            // How many lookouts see it
            int seen = 0, tried = 0;
            foreach (var l in lookouts)
            {
                float dist = (l - p).magnitude;
                if (dist > 60f || dist < 3f) continue;
                tried++;
                if (!Physics.Linecast(l + Vector3.up * 1.7f, p + Vector3.up * eye, mask, QueryTriggerInteraction.Ignore)) seen++;
            }
            float hidden = tried > 0 ? 1f - (float)seen / tried : 0.5f;
            if (roof.collider != null && head < 6f) hidden = Mathf.Min(1f, hidden + 0.1f);   // A roof hides from above
            if (open == 0) continue;   // A sealed box isn't a hide (a runner needs a way out)
            scored.Add(new BotNavData.Spot { position = p, stance = stance, hidden = hidden, enclosed = enclosed, exits = open });
        }
        // The best, spread out (6 m apart), up to 90
        var best = new List<BotNavData.Spot>();
        foreach (var s in scored.OrderByDescending(s => s.hidden * 0.65f + s.enclosed * 0.2f + (int)s.stance * 0.08f + Mathf.Min(2, s.exits) * 0.04f))
        {
            if (best.Count >= 90) break;
            if (s.hidden < 0.45f) break;
            bool far = true;
            foreach (var b in best) if ((b.position - s.position).sqrMagnitude < 36f) { far = false; break; }
            if (far) best.Add(s);
        }
        return best;
    }
}
