using System.Collections.Generic;
using UnityEngine;

// Following paths, and the moves between pieces of the map (see BotNavData.LinkKind)
public partial class BotBrain
{
    private readonly List<Vector3> path = new();
    private readonly List<int> legLink = new();   // For each leg i (path[i] → path[i+1]): the move's index, or -1
    private int next;
    private Vector3 goal;
    private bool hasGoal;
    private float arriveRadius = 1f;
    private bool goalSprint;
    private Vector3 pathGoal;
    private float repathAt;
    private Vector3 moveDir;          // Where it's walking this frame (stance looks ahead along it)
    private bool facesMovement = true;

    /// <summary>True once within the arrive radius of the goal.</summary>
    private bool Arrived => hasGoal && Vector3.Distance(transform.position, goal) <= arriveRadius + 0.3f;

    /// <summary>Head for <paramref name="target"/> (the mode calls this each think).</summary>
    private void GoTo(Vector3 target, float radius = 1f, bool sprint = true, bool faceMovement = true)
    {
        if (!hasGoal || (target - goal).sqrMagnitude > 1f) goal = target;
        hasGoal = true;
        arriveRadius = radius;
        goalSprint = sprint;
        facesMovement = faceMovement;
    }

    private void Stop()
    {
        hasGoal = false;
        path.Clear();
    }

    private Player charge;   // A hunter's run straight through a nearby hider (set by the mode each think)

    private void Navigate()
    {
        moveDir = Vector3.zero;
        if (linkActive) { DoLink(); return; }
        if (charge != null && Alive(charge) && self.CanMove)
        {
            // Full speed at them and on past (aiming beyond them, so it never slows to "arrive" short of the touch)
            Vector3 to = Flat(charge.transform.position - transform.position);
            Vector3 through = charge.transform.position + charge.Velocity * 0.2f + to * 2.5f;
            Face(to, 0f);
            Steer(through, true, 1f, guard: true);
            Controls.Sprint = true;
            return;
        }
        if (!hasGoal || !self.CanMove) { CheckStuck(false); return; }
        if (Arrived) { CheckStuck(false); return; }

        // Plan: the walkable mesh and its moves, or straight at it without data
        if (BotNav.Ready)
        {
            if (path.Count == 0 || Time.time >= repathAt || (goal - pathGoal).sqrMagnitude > 6f) Repath();
            // No way there: never walk straight at it (on floating islands that's off the edge). Standing on the mesh
            // it's a bad goal (the mode picks another); in the air or mid-climb, wait to land
            if (path.Count == 0)
            {
                if (self.IsGrounded && BotNav.Snap(transform.position, 3f, out _)) MarkBad(goal);
                CheckStuck(false);
                return;
            }
        }
        Vector3 target = goal;
        if (path.Count > 0 && next < path.Count)
        {
            // A move starts at this corner: do it once there
            int link = next - 1 >= 0 && next - 1 < legLink.Count ? legLink[next - 1] : -1;
            if (link >= 0 && FlatDistance(transform.position, path[next - 1]) < 1.3f && Mathf.Abs(transform.position.y - path[next - 1].y) < 1.6f)
            {
                StartLink(link, path[next - 1], path[next]);
                return;
            }
            target = path[next];
            if (FlatDistance(transform.position, target) < 0.75f && Mathf.Abs(transform.position.y - target.y) < 2f)
            {
                next++;
                if (next < path.Count && next - 1 < legLink.Count && legLink[next - 1] >= 0) target = path[next - 1];
                else if (next < path.Count) target = path[next];
                else target = goal;
            }
        }
        Steer(target, goalSprint, 1f, guard: true);
        CheckStuck(true);
    }

    // Never step off into nothing outside a planned move: ground within a fall's reach just ahead
    private int edgeStops;
    private bool GroundAhead(Vector3 dir)
    {
        Vector3 ahead = transform.position + dir * 1.1f + Vector3.up * 0.6f;
        return Physics.Raycast(ahead, Vector3.down, 7f, 1 << 6, QueryTriggerInteraction.Ignore);
    }

    private void Repath()
    {
        repathAt = Time.time + (goalSprint ? 0.7f : 1.4f);
        pathGoal = goal;
        legLink.Clear();
        if (!BotNav.Path(transform.position, goal, path, out bool partial)) { path.Clear(); return; }
        // Stopped short (the goal is up on a roof, the room below is the nearest the mesh gets): go via a move that
        // lands near it (a climb, a ledge grab, a jump); none: that goal is out of reach for now
        if (partial && path.Count > 0)
        {
            Vector3 end = path[path.Count - 1];
            bool short_ = goal.y - end.y > 2f || FlatDistance(end, goal) > 4f;
            if (short_ && !BotNav.PathViaMove(transform.position, goal, path))
            {
                if (self.IsGrounded) MarkBad(goal);
                path.Clear();
                return;
            }
        }
        next = 1;
        for (int i = 0; i + 1 < path.Count; i++)
            legLink.Add(BotNav.LinkFor(path[i], path[i + 1], out _, out int index) ? index : -1);
        // The first leg is a move only if we're standing at its start
        if (legLink.Count > 0 && legLink[0] >= 0) next = 1;
    }

    // Goals it found no way to (a spot on another island with no move across): skipped for a while
    private readonly List<(Vector3 at, float time)> badGoals = new();

    private void MarkBad(Vector3 at)
    {
        badGoals.Add((at, Time.time));
        if (badGoals.Count > 24) badGoals.RemoveAt(0);
        hasGoal = false;
        repathAt = 0f;
    }

    /// <summary>A place it recently found no way to.</summary>
    private bool Unreachable(Vector3 at)
    {
        foreach (var (p, t) in badGoals)
            if (Time.time - t < 30f && (p - at).sqrMagnitude < 16f) return true;
        return false;
    }

    private static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

    // Walk toward a point: the movement keys relative to where the body faces
    private void Steer(Vector3 target, bool sprint, float speed = 1f, bool guard = false)
    {
        Vector3 dir = Flat(target - transform.position);
        if (dir == Vector3.zero) return;
        if (guard && self.IsGrounded && !GroundAhead(dir))
        {
            // An edge with no floor below: stop, plan again; keeps happening → that goal is out of reach this way
            Controls.Move = Vector2.zero;
            repathAt = 0f;
            if (++edgeStops > 40) { edgeStops = 0; MarkBad(goal); }
            return;
        }
        if (guard) edgeStops = Mathf.Max(0, edgeStops - 1);
        moveDir = dir;
        if (facesMovement && !aiming) Face(dir);
        float bodyYaw = Controls.Yaw * Mathf.Deg2Rad;
        Vector3 fwd = new(Mathf.Sin(bodyYaw), 0f, Mathf.Cos(bodyYaw));
        Vector3 right = new(fwd.z, 0f, -fwd.x);
        Controls.Move = new Vector2(Vector3.Dot(dir, right), Vector3.Dot(dir, fwd)) * speed;
        bool standing = self.State == Player.MovementState.Idle;
        Controls.Sprint = sprint && standing && Controls.Move.y > 0.5f && Time.time >= slowForStance;
        if (Time.time < slowForStance) Controls.Move *= 0.5f;   // Slowing to crouch (no slide)
    }

    // ─── Stuck ────────────────────────────────────────────────────────────────

    private float stuckSince;
    private Vector3 stuckFrom;
    private int stuckTries;

    private void CheckStuck(bool trying)
    {
        if (!trying) { stuckSince = Time.time; stuckFrom = transform.position; stuckTries = 0; return; }
        if ((transform.position - stuckFrom).sqrMagnitude > 0.8f) { stuckSince = Time.time; stuckFrom = transform.position; stuckTries = 0; return; }
        if (Time.time - stuckSince < 1.1f) return;
        stuckSince = Time.time;
        stuckTries++;
        Controls.Jump = true;   // Over the lip
        if (stuckTries >= 3)
        {
            // Give up on this way: the move it was heading for goes off for a while, then a fresh path
            int link = next - 1 >= 0 && next - 1 < legLink.Count ? legLink[next - 1] : -1;
            if (link >= 0) BotNav.Disable(link, 40f);
            path.Clear();
            stuckTries = 0;
        }
    }

    // ─── Moves ────────────────────────────────────────────────────────────────

    private bool linkActive;
    private int linkIndex = -1;
    private BotNavData.Link link;
    private float linkStarted;
    private int linkStage;
    private float linkStageAt;
    private Vector3 runUp;

    private void StartLink(int index, Vector3 from, Vector3 to)
    {
        if (!BotNav.LinkFor(from, to, out link, out _)) { next++; return; }
        linkActive = true;
        linkIndex = index;
        linkStarted = Time.time;
        linkStage = 0;
        linkStageAt = Time.time;
        Vector3 across = Flat(link.end - link.start);
        runUp = link.start - across * 5f;
        if (link.kind == BotNavData.LinkKind.SprintJump && BotNav.Snap(runUp, 1.2f, out var r)) runUp = r; else runUp = link.start - across * 2.5f;
    }

    private void EndLink(bool failed)
    {
        if (!linkActive) return;
        linkActive = false;
        if (failed && linkIndex >= 0) BotNav.Disable(linkIndex, 45f);
        linkIndex = -1;
        path.Clear();   // A fresh path from wherever it ended up
        StopZip();
    }

    private void Stage(int stage) { linkStage = stage; linkStageAt = Time.time; }

    private bool AtTop(float margin = 0.8f) => self.IsGrounded && transform.position.y > link.end.y - margin && FlatDistance(transform.position, link.end) < 3.5f;

    private void DoLink()
    {
        float elapsed = Time.time - linkStarted;
        Vector3 across = Flat(link.end - link.start);
        var state = self.State;
        switch (link.kind)
        {
            case BotNavData.LinkKind.Drop:
                Steer(link.end, false, 0.8f);
                if (self.IsGrounded && elapsed > 0.9f && FlatDistance(transform.position, link.start) < 1.6f && Time.frameCount % 20 == 0)
                    Controls.Jump = true;   // A curb along the edge: hop it
                if (self.IsGrounded && transform.position.y < link.start.y - 0.8f) EndLink(false);
                else if (elapsed > 4f) EndLink(!self.IsGrounded ? false : true);
                break;

            case BotNavData.LinkKind.Jump:
            case BotNavData.LinkKind.SprintJump:
            {
                bool sprint = link.kind == BotNavData.LinkKind.SprintJump;
                if (linkStage == 0)
                {
                    // Back up for a straight run-up (a running jump needs ~4 m of it), then square up to the edge
                    float back = -Vector3.Dot(transform.position - link.start, across);
                    if (sprint && back < 4f && FlatDistance(transform.position, runUp) > 0.8f) Steer(runUp, false);
                    else
                    {
                        Face(across, 0f);
                        if (Mathf.Abs(Mathf.DeltaAngle(yaw, wantYaw)) < 6f) Stage(1);
                    }
                    if (Time.time - linkStageAt > 5f) EndLink(true);
                }
                if (linkStage == 1)
                {
                    Face(across, 0f);
                    facesMovement = false;
                    // Straight along the line through the edge (not angled at it from wherever it stood)
                    Vector3 onLine = link.start + across * (Vector3.Dot(transform.position - link.start, across) + 2f);
                    Steer(onLine, sprint);
                    facesMovement = true;
                    bool atEdge = FlatDistance(transform.position, link.start) < 0.5f || Vector3.Dot(transform.position - link.start, across) > -0.15f;
                    if (atEdge && self.IsGrounded) { Controls.Jump = true; Stage(2); }
                    if (Time.time - linkStageAt > 4f) EndLink(true);
                }
                else if (linkStage == 2)
                {
                    Steer(link.end, sprint);
                    WantAirHelp();
                    if (Time.time - linkStageAt > 0.3f && self.IsGrounded)
                        EndLink(FlatDistance(transform.position, link.end) > 2.5f && transform.position.y < link.end.y - 1f);
                    else if (Time.time - linkStageAt > 3f) EndLink(true);
                }
                break;
            }

            case BotNavData.LinkKind.Climb:
            {
                Face(across, -20f);
                if (linkStage == 0)
                {
                    // Into the wall at a run, jump, keep pushing forward: the climb
                    Steer(link.start + across * 2f, true);
                    bool wallClose = Physics.Raycast(transform.position + Vector3.up * 1.2f, across, 1.2f, 1 << 6, QueryTriggerInteraction.Ignore);
                    if (wallClose && self.IsGrounded) { Controls.Jump = true; Stage(1); }
                    if (Time.time - linkStageAt > 4f) EndLink(true);
                }
                else
                {
                    Controls.Move = new Vector2(0f, 1f);
                    WantClimbHelp();
                    if (state == Player.MovementState.Hang) { /* hold forward: pulls up */ }
                    else if (!self.IsGrounded && state != Player.MovementState.Climb && Time.time - linkStageAt > 0.25f && Time.frameCount % 6 == 0)
                        Controls.Grab = true;   // Out of climb short of the top: grab the ledge
                    if (AtTop()) EndLink(false);
                    else if (self.IsGrounded && Time.time - linkStageAt > 0.8f && transform.position.y < link.end.y - 1.5f)
                    {
                        if (elapsed > 7f) EndLink(true);
                        else Stage(0);   // Back at the bottom: try once more
                    }
                    if (elapsed > 9f) EndLink(true);
                }
                break;
            }

            case BotNavData.LinkKind.LedgeGrab:
            {
                Face(across, -35f);
                if (linkStage == 0)
                {
                    Steer(link.start, false, 0.6f);
                    if (FlatDistance(transform.position, link.start) < 0.6f && self.IsGrounded) { Controls.Jump = true; Stage(1); }
                    if (Time.time - linkStageAt > 4f) EndLink(true);
                }
                else
                {
                    Controls.Move = new Vector2(0f, 1f);
                    if (state != Player.MovementState.Hang && Time.frameCount % 4 == 0) Controls.Grab = true;
                    if (AtTop()) EndLink(false);
                    else if (self.IsGrounded && Time.time - linkStageAt > 0.7f) { if (elapsed > 6f) EndLink(true); else Stage(0); }
                }
                break;
            }

            case BotNavData.LinkKind.Zip:
                if (linkStage == 0)
                {
                    Steer(link.start, false, 0.7f);
                    if (FlatDistance(transform.position, link.start) < 1f) { if (StartZip()) Stage(1); else EndLink(true); }
                    if (elapsed > 6f) EndLink(true);
                }
                else if (!RideZip()) EndLink(false);
                break;

            case BotNavData.LinkKind.Pad:
                Steer(Vector3.Distance(transform.position, link.start) < 1.2f || linkStage > 0 ? link.end : link.start, false);
                if (Vector3.Distance(transform.position, link.start) < 1.2f) Stage(1);
                if (linkStage > 0 && self.IsGrounded && Time.time - linkStageAt > 0.6f) EndLink(FlatDistance(transform.position, link.end) > 6f);
                if (elapsed > 7f) EndLink(true);
                break;
        }
    }

    // ─── Zip lines (the bot rides along the cable itself, like ZipLine does for the person) ───

    private ZipLine zip;
    private float zipAlong, zipHang;

    private bool StartZip()
    {
        zip = null;
        float best = 8f;
        foreach (var z in FindObjectsByType<ZipLine>(FindObjectsSortMode.None))
        {
            float d = z.DistanceFromCable(new Vector3(transform.position.x, self.TopY, transform.position.z), out _);
            if (d < best) { best = d; zip = z; }
        }
        if (zip == null || self.Body == null) return false;
        zip.DistanceFromCable(new Vector3(transform.position.x, self.TopY, transform.position.z), out zipAlong);
        zipHang = self.TopY - transform.position.y + 0.15f;
        self.OnZipLine = true;
        return true;
    }

    private bool RideZip()
    {
        if (zip == null || self.Body == null || self.IsCaught) return false;
        zipAlong += zip.Speed * Time.deltaTime;
        if (zipAlong >= zip.Length - 0.5f)
        {
            StopZip();
            self.Body.linearVelocity = Flat(zip.Direction) * zip.Speed * 0.5f;
            self.NotePushed();
            return false;
        }
        self.Body.position = zip.PointAt(zipAlong) - Vector3.up * zipHang;
        self.Body.linearVelocity = zip.Direction * zip.Speed;
        return true;
    }

    private void StopZip()
    {
        if (zip == null) return;
        zip = null;
        if (self != null) self.OnZipLine = false;
    }
}
