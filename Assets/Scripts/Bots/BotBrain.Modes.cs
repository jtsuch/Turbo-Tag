using System.Collections.Generic;
using UnityEngine;

// What a bot wants, mode by mode
public partial class BotBrain
{
    private enum Plan { Wander, Hide, Hunt, Combat, Defend, Race, Ghost }

    // What the abilities read (BotAbilities)
    private Plan plan;
    private Player threat;          // The nearest danger (a hunter chasing a hider; an enemy shooting)
    private float threatDistance = 999f;
    private Player target;          // Who it's after (a hider, an enemy, the hunter near the President)
    private float targetDistance = 999f;
    private bool targetSeen;
    private bool fleeing;
    private bool settled;           // Hiding still at its spot

    private PlayerRole lastRole = PlayerRole.None;

    private void ForgetMode()
    {
        hideSpot = null;
        fleeing = false;
        settled = false;
        known.Clear();
        checkedSpots.Clear();
        shootAt = null;
        wantStance = BotNavData.Stance.Stand;
        Stop();
    }

    private void Think(GameModeManager manager)
    {
        var mode = manager.Mode;
        var role = self.Role;
        shootAt = null;
        target = null; targetSeen = false; targetDistance = 999f;
        threat = null; threatDistance = 999f;

        // The map fly-over (and everything before the match starts): stand still with everyone else
        if (manager.Phase == MatchPhase.Waiting && mode.PlaysMapIntro) { Stop(); CancelPlan(); return; }
        if (!self.CanMove)   // Frozen (a countdown, the hunt not started): look about, nothing else
        {
            Stop();
            return;
        }
        // A new role (tagged and turned hunter, a new round): start afresh
        if (role != lastRole) { lastRole = role; ForgetMode(); }
        // Waiting in the hunter room: mill about, the map is far away
        if (mode.InHunterRoom(role, manager.Phase)) { plan = Plan.Wander; Stop(); return; }

        if (mode is RaceMode) plan = Plan.Race;
        else if (role == PlayerRole.Ghost) plan = Plan.Ghost;
        else if (mode.UsesGuns && !(mode is HunterMode)) plan = Plan.Combat;
        else if (role == PlayerRole.Hunter) plan = Plan.Hunt;
        else if (mode is PresidentMode && role == PlayerRole.Hider) plan = Plan.Defend;
        else if (role == PlayerRole.Hider || role == PlayerRole.President) plan = Plan.Hide;
        else if (mode.UsesGuns) plan = Plan.Combat;
        else plan = Plan.Wander;

        switch (plan)
        {
            case Plan.Hide:   ThinkHide(manager); break;
            case Plan.Hunt:   ThinkHunt(manager, mode is HunterMode); break;
            case Plan.Combat: ThinkCombat(manager); break;
            case Plan.Defend: ThinkDefend(manager); break;
            case Plan.Race:   ThinkRace(manager); break;
            case Plan.Ghost:  ThinkGhost(); break;
            default:          ThinkWander(); break;
        }
        ConsiderAbilities();
    }

    // ─── Hiding (Tag hiders, the President, Hunter mode's hiders) ─────────────
    // Bots see hunters through walls (as hiders do in these modes), so no line of sight is needed to know where they are.

    private BotNavData.Spot? hideSpot;
    private float settledAt, fleeSince, calmSince;
    private Vector3 fleeTo;
    private float nextFleePick;

    private static readonly List<Player> others = new();

    private void ThinkHide(GameModeManager manager)
    {
        // The nearest hunter, and whether it's coming or can see us
        foreach (var p in Player.All)
        {
            if (p == self || !Alive(p) || p.Role != PlayerRole.Hunter) continue;
            float d = Vector3.Distance(p.transform.position, transform.position);
            if (d < threatDistance) { threatDistance = d; threat = p; }
        }
        bool hunting = manager.Phase == MatchPhase.Active;
        bool seenByThreat = threat != null && threatDistance < 45f && Seen(threat);
        bool coming = threat != null && Vector3.Dot(Flat(threat.Velocity), Flat(transform.position - threat.transform.position)) > 2f;
        bool danger = hunting && threat != null &&
                      (threatDistance < nerve * 0.55f || (threatDistance < nerve && (coming || seenByThreat)) || (seenByThreat && coming && threatDistance < nerve * 1.8f));

        if (danger) { if (!fleeing) { fleeing = true; fleeSince = Time.time; nextFleePick = 0f; settled = false; } calmSince = Time.time; }
        else if (fleeing && (threat == null || threatDistance > nerve * 2f) && Time.time - calmSince > 2.5f && !seenByThreat)
        {
            fleeing = false;
            hideSpot = PickSpot(threat != null ? threat.transform.position : transform.position, 28f);   // Somewhere new, away from it
        }
        else if (fleeing && danger == false && threatDistance < nerve * 2f) calmSince = Time.time;

        if (fleeing)
        {
            wantStance = BotNavData.Stance.Stand;
            if (Time.time >= nextFleePick || (fleeTo - transform.position).sqrMagnitude < 9f)
            {
                fleeTo = PickFlee(threat);
                nextFleePick = Time.time + 1.4f;
            }
            GoTo(fleeTo, 2f, true);
            if (threat != null) { threatSeenAt = Time.time; }
            return;
        }

        // Hide: pick a spot (away from hunters, not shared with another bot), go there quietly, stay still
        if (hideSpot == null || HunterNear(hideSpot.Value.position, 12f) || Unreachable(hideSpot.Value.position))
        { hideSpot = PickSpot(threat != null ? threat.transform.position : (Vector3?)null, 0f); settled = false; }
        if (hideSpot == null) { ThinkWander(); return; }
        var spot = hideSpot.Value;
        bool near = Vector3.Distance(transform.position, spot.position) < 1.4f;
        if (!near)
        {
            settled = false;
            wantStance = BotNavData.Stance.Stand;
            bool quiet = threat != null && threatDistance < 30f;   // Close to a hunter: walk (footsteps carry)
            GoTo(spot.position, 0.8f, !quiet);
        }
        else
        {
            if (!settled) { settled = true; settledAt = Time.time; }
            Stop();
            wantStance = spot.stance == BotNavData.Stance.Stand ? BotNavData.Stance.Crouch : spot.stance;
            // Watch the hunter if it's about; else look out of the most open side now and then
            if (threat != null && threatDistance < 50f) LookAt(Head(threat));
            // A long quiet wait: sometimes move on (nobody near), so it isn't found by elimination
            if (Time.time - settledAt > patience * 2.5f && (threat == null || threatDistance > 45f) && rng.NextDouble() < 0.02)
                hideSpot = PickSpot(null, 0f);
        }
    }

    private float threatSeenAt;

    // The hunter has a line to us (roughly what they could see)
    private bool Seen(Player hunter)
    {
        Vector3 from = hunter.transform.position + Vector3.up * hunter.EyeHeight;
        return !Physics.Linecast(from, Chest(self), out var hit, SightMask, QueryTriggerInteraction.Ignore) || hit.collider.GetComponentInParent<Player>() == self;
    }

    private bool HunterNear(Vector3 at, float range)
    {
        foreach (var p in Player.All)
            if (p != self && Alive(p) && p.Role == PlayerRole.Hunter && Vector3.Distance(p.transform.position, at) < range) return true;
        return false;
    }

    // Other bots' spots (they spread out)
    private static readonly Dictionary<int, Vector3> claimedSpots = new();

    private BotNavData.Spot? PickSpot(Vector3? awayFrom, float minAway)
    {
        claimedSpots.Remove(self.ActorNumber);
        var data = BotNav.Data;
        if (data == null || data.spots.Length == 0) return null;
        BotNavData.Spot? best = null;
        float bestScore = float.MinValue;
        for (int i = 0; i < data.spots.Length; i++)
        {
            var s = data.spots[i];
            float d = Vector3.Distance(s.position, transform.position);
            if (d > 110f) continue;
            if (awayFrom.HasValue && Vector3.Distance(s.position, awayFrom.Value) < Mathf.Max(minAway, 14f)) continue;
            if (Unreachable(s.position)) continue;
            bool taken = false;
            foreach (var pair in claimedSpots) if (pair.Key != self.ActorNumber && (pair.Value - s.position).sqrMagnitude < 64f) { taken = true; break; }
            if (taken) continue;
            float score = s.hidden * 3f + s.enclosed + (int)s.stance * 0.4f + Mathf.Min(2, s.exits) * 0.3f - d * 0.012f
                          + (awayFrom.HasValue ? Mathf.Min(40f, Vector3.Distance(s.position, awayFrom.Value)) * 0.03f : 0f)
                          + (float)rng.NextDouble() * 1.2f;   // Not every bot picks the same favourite
            if (score > bestScore) { bestScore = score; best = s; }
        }
        if (best != null) claimedSpots[self.ActorNumber] = best.Value.position;
        return best;
    }

    // Somewhere to run: away from the hunter, preferring far spots and waypoints that break its line to us
    private Vector3 PickFlee(Player from)
    {
        Vector3 me = transform.position;
        Vector3 away = from != null ? Flat(me - from.transform.position) : Flat(transform.forward);
        var data = BotNav.Data;
        Vector3 best = me + away * 15f;
        float bestScore = float.MinValue;
        if (data != null)
        {
            void Consider(Vector3 p, float bonus)
            {
                Vector3 to = p - me;
                float d = to.magnitude;
                if (d < 8f || d > 45f) return;
                float dot = Vector3.Dot(Flat(to), away);
                if (dot < -0.1f || Unreachable(p)) return;
                float fromThreat = from != null ? Vector3.Distance(p, from.transform.position) : 30f;
                float score = dot * 10f + fromThreat * 0.5f - d * 0.15f + bonus + (float)rng.NextDouble() * 3f;
                if (from != null && Physics.Linecast(from.transform.position + Vector3.up * 1.6f, p + Vector3.up * 1.2f, SightMask, QueryTriggerInteraction.Ignore)) score += 4f;
                if (score > bestScore) { bestScore = score; best = p; }
            }
            foreach (var w in data.waypoints) Consider(w, 0f);
            foreach (var s in data.spots) Consider(s.position, s.exits >= 2 ? 1.5f : -2f);
        }
        return best;
    }

    // ─── Hunting (Tag and President hunters; Hunter mode's hunter shoots too) ──

    private struct Sighting { public Vector3 at; public float time; public bool seen; }
    private readonly Dictionary<int, Sighting> known = new();
    private readonly Dictionary<int, float> checkedSpots = new();   // Spot index → when it was looked at
    private float nextHunch;
    private Vector3 searchCentre;
    private int searchSpot = -1;

    private void ThinkHunt(GameModeManager manager, bool armed)
    {
        // What it knows: who it sees or hears, plus a rough hunch now and then (the radar sweeps, a hunter's instinct)
        Player best = null;
        float bestAge = float.MaxValue, bestDist = float.MaxValue;
        foreach (var p in Player.All)
        {
            if (p == self || !Alive(p) || (p.Role != PlayerRole.Hider && p.Role != PlayerRole.President)) continue;
            if (manager.Mode is PresidentMode && p.Role != PlayerRole.President && !armed) { /* defenders aren't taggable: only the President */ }
            float d = Vector3.Distance(p.transform.position, transform.position);
            bool sees = CanSee(p, 80f, 75f);
            if (sees || CanHear(p) || HunterReveal.IsRevealed(p.ActorNumber))
                known[p.ActorNumber] = new Sighting { at = p.transform.position + p.Velocity * 0.4f, time = Time.time, seen = sees };
            if (manager.Mode is PresidentMode && p.Role != PlayerRole.President) continue;
            if (!known.TryGetValue(p.ActorNumber, out var s)) continue;
            if (Unreachable(s.at)) continue;
            float age = Time.time - s.time;
            if (age < bestAge - 0.5f || (Mathf.Abs(age - bestAge) <= 0.5f && d < bestDist)) { best = p; bestAge = age; bestDist = d; }
        }
        if (Time.time >= nextHunch)
        {
            nextHunch = Time.time + Rand(16f, 26f);
            var hiders = new List<Player>();
            foreach (var p in Player.All) if (p != self && Alive(p) && (p.Role == PlayerRole.Hider || p.Role == PlayerRole.President)) hiders.Add(p);
            if (hiders.Count > 0)
            {
                var h = hiders[rng.Next(hiders.Count)];
                if (!known.ContainsKey(h.ActorNumber) || Time.time - known[h.ActorNumber].time > 10f)
                    known[h.ActorNumber] = new Sighting { at = h.transform.position + Random.insideUnitSphere * 12f, time = Time.time - 4f };
            }
        }

        if (best != null && bestAge < 15f)
        {
            var s = known[best.ActorNumber];
            target = best;
            targetDistance = Vector3.Distance(best.transform.position, transform.position);
            targetSeen = s.seen && bestAge < 0.3f;
            if (targetSeen && targetDistance < 4f && Mathf.Abs(best.transform.position.y - transform.position.y) < 1.5f)
            {
                // Right on them: straight in for the touch
                Stop();
                Steer(best.transform.position + best.Velocity * 0.25f, true);
                Face(best.transform.position - transform.position, 0f);
            }
            else if (bestAge < 2f) GoTo(targetSeen ? best.transform.position + best.Velocity * 0.5f : s.at, 0.5f, true);
            else
            {
                // Lost them: the last place, then the spots around it
                if (Vector3.Distance(transform.position, s.at) > 3f && bestAge < 6f) GoTo(s.at, 1.5f, true);
                else Search(s.at);
            }
            if (armed && targetSeen) shootAt = best;
            return;
        }
        Search(searchCentre == Vector3.zero ? transform.position : searchCentre);
    }

    // Look in the hiding spots near a place, nearest first; nothing left: roam the map
    private void Search(Vector3 around)
    {
        var data = BotNav.Data;
        if (data == null || data.spots.Length == 0) { ThinkWander(); return; }
        if ((around - searchCentre).sqrMagnitude > 100f) { searchCentre = around; searchSpot = -1; }
        if (searchSpot >= 0)
        {
            var spot = data.spots[searchSpot].position;
            if (Vector3.Distance(transform.position, spot) < 3.5f && !Physics.Linecast(Eye, spot + Vector3.up * 0.5f, SightMask, QueryTriggerInteraction.Ignore))
            {
                checkedSpots[searchSpot] = Time.time;
                searchSpot = -1;
            }
            else { GoTo(spot, 2.5f, true); LookAt(spot + Vector3.up * 0.6f); return; }
        }
        float best = float.MaxValue;
        for (int i = 0; i < data.spots.Length; i++)
        {
            if (checkedSpots.TryGetValue(i, out float t) && Time.time - t < 70f) continue;
            if (Unreachable(data.spots[i].position)) { checkedSpots[i] = Time.time; continue; }
            float d = Vector3.Distance(data.spots[i].position, searchCentre) + Vector3.Distance(data.spots[i].position, transform.position) * 0.5f;
            if (d < best) { best = d; searchSpot = i; }
        }
        if (searchSpot < 0) { checkedSpots.Clear(); ThinkWander(); return; }
        GoTo(data.spots[searchSpot].position, 2.5f, true);
    }

    // ─── Gun fights (Free for All, Team Deathmatch, Last Man Standing, Search & Destroy) ──

    private float strafeSign = 1f, nextStrafeFlip;
    private Vector3 lastEnemyAt;
    private float lastEnemyTime = -99f;
    private float nextHunch2;

    private void ThinkCombat(GameModeManager manager)
    {
        var mode = manager.Mode;
        var myRole = self.Role;
        Player seen = null;
        float seenDist = float.MaxValue;
        Player nearest = null;
        float nearestDist = float.MaxValue;
        foreach (var p in Player.All)
        {
            if (p == self || !Alive(p) || p.IsSpawnProtected) continue;
            if (mode.SameTeam(myRole, p.Role) && PlayerRoles.IsTeam(myRole)) continue;
            if (!mode.CanDamage(myRole, p.Role)) continue;
            float d = Vector3.Distance(p.transform.position, transform.position);
            if (d < nearestDist) { nearestDist = d; nearest = p; }
            if (d < seenDist && CanSee(p, 90f, skill >= 3 ? 80f : 65f)) { seenDist = d; seen = p; }
        }
        // Shot at: they know who did it
        if (seen == null && self.Health != null && Time.time - self.Health.LastDamageTime < 1.5f)
        {
            var by = Player.Find(self.Health.LastAttacker);
            if (by != null && Alive(by)) { lastEnemyAt = by.transform.position; lastEnemyTime = Time.time; LookAt(Chest(by)); }
        }
        if (seen != null)
        {
            target = seen; targetSeen = true; targetDistance = seenDist;
            threat = seen; threatDistance = seenDist;
            lastEnemyAt = seen.transform.position;
            lastEnemyTime = Time.time;
            shootAt = seen;
            // Hold a distance that suits the gun, strafing round them
            var gun = self.Gun != null ? self.Gun.Current : null;
            float range = gun == null ? 10f : gun.Pellets > 1 ? 7f : gun.ScopeZoom > 1.5f ? 28f : gun.Automatic ? 14f : 18f;
            if (Time.time >= nextStrafeFlip) { strafeSign = rng.NextDouble() < 0.5 ? -1f : 1f; nextStrafeFlip = Time.time + Rand(0.9f, 2.4f); }
            Vector3 from = Flat(transform.position - seen.transform.position);
            if (from == Vector3.zero) from = transform.forward;
            Vector3 side = Quaternion.Euler(0f, 35f * strafeSign, 0f) * from;
            Vector3 spot = seen.transform.position + side * range;
            GoTo(spot, 1.5f, false, faceMovement: false);
            if (skill >= 3 && rng.NextDouble() < 0.04) Controls.Jump = true;
            // Hurt and losing: back off to cover
            if (self.Health != null && self.Health.Current < self.Health.Max * 0.3f && seenDist < 15f)
                GoTo(PickFlee(seen), 2f, true, faceMovement: false);
            return;
        }
        // Nobody in sight: where one was, else toward the nearest (shots show on the map in these modes)
        if (Time.time - lastEnemyTime < 8f && Vector3.Distance(transform.position, lastEnemyAt) > 4f)
        {
            GoTo(lastEnemyAt, 3f, true);
            return;
        }
        if (nearest != null && Time.time >= nextHunch2)
        {
            nextHunch2 = Time.time + Rand(5f, 9f);
            lastEnemyAt = nearest.transform.position + Random.insideUnitSphere * 8f;
            lastEnemyTime = Time.time;
        }
        if (nearest != null) GoTo(lastEnemyAt, 4f, true);
        else ThinkWander();
    }

    // ─── Defending the President ──────────────────────────────────────────────

    private void ThinkDefend(GameModeManager manager)
    {
        Player president = null;
        foreach (var p in Player.All) if (p.Role == PlayerRole.President && Alive(p)) { president = p; break; }
        if (president == null) { ThinkHide(manager); return; }
        foreach (var p in Player.All)
        {
            if (p == self || !Alive(p) || p.Role != PlayerRole.Hunter) continue;
            float d = Vector3.Distance(p.transform.position, president.transform.position);
            if (d < threatDistance) { threatDistance = d; threat = p; }
        }
        if (threat != null && threatDistance < 18f)
        {
            // Get between them and push the hunter away (the abilities do the pushing)
            target = threat;
            targetDistance = Vector3.Distance(threat.transform.position, transform.position);
            targetSeen = CanSee(threat, 40f, 90f);
            GoTo(Vector3.Lerp(president.transform.position, threat.transform.position, 0.6f), 1.5f, true);
            if (targetSeen) LookAt(Chest(threat));
            return;
        }
        // Stay near, not on top
        Vector3 offset = Quaternion.Euler(0f, (self.ActorNumber * 67) % 360, 0f) * Vector3.forward * 6f;
        GoTo(president.transform.position + offset, 3f, Vector3.Distance(transform.position, president.transform.position) > 14f);
    }

    // ─── Ghosts (Hunter mode): haunt the hunter with abilities ─────────────────

    private void ThinkGhost()
    {
        foreach (var p in Player.All)
            if (p != self && p.Role == PlayerRole.Hunter && !p.IsCaught)
            {
                float d = Vector3.Distance(p.transform.position, transform.position);
                if (d < targetDistance) { target = p; targetDistance = d; }
            }
        if (target == null) { ThinkWander(); return; }
        targetSeen = CanSee(target, 40f, 90f);
        GoTo(target.transform.position + Flat(transform.position - target.transform.position) * 7f, 2f, true);
        if (targetSeen) LookAt(Chest(target));
    }

    // ─── Race ─────────────────────────────────────────────────────────────────

    private int raceGate;
    private float raceFinish = -1f;

    private void ThinkRace(GameModeManager manager)
    {
        if (raceFinish >= 0f) { ThinkWander(); return; }
        var gate = RaceCheckpoint.Find(raceGate + 1);
        if (gate == null) { ThinkWander(); return; }
        GoTo(gate.transform.position, 1f, true);
    }

    /// <summary>A gate this bot passed (RaceCheckpoint tells the bot, not the person's own progress).</summary>
    public void ReachedGate(RaceCheckpoint gate)
    {
        var manager = GameModeManager.Instance;
        if (manager == null || manager.Mode is not RaceMode || manager.Phase != MatchPhase.Active || raceFinish >= 0f) return;
        if (gate.index != raceGate + 1) return;
        raceGate = gate.index;
        var props = new ExitGames.Client.Photon.Hashtable { [PlayerKeys.RaceCheckpoint] = raceGate };
        if (gate.IsFinish)
        {
            raceFinish = manager.Clock.Elapsed;
            props[PlayerKeys.RaceFinish] = raceFinish;
        }
        NetProps.SetOwn(self.Owner, props);
    }

    /// <summary>Where a fallen bot comes back in a race: its own last gate.</summary>
    public bool TryRaceRespawn(out Vector3 position, out Quaternion rotation)
    {
        position = default; rotation = Quaternion.identity;
        var manager = GameModeManager.Instance;
        if (manager == null || manager.Mode is not RaceMode) return false;
        var gate = RaceCheckpoint.Find(raceGate);
        if (gate == null) return false;
        var at = gate.respawn != null ? gate.respawn : gate.transform;
        position = at.position;
        var next = RaceCheckpoint.Find(raceGate + 1);
        Vector3 fwd = next != null ? Flat(next.transform.position - at.position) : at.forward;
        rotation = Quaternion.LookRotation(fwd == Vector3.zero ? Vector3.forward : fwd, Vector3.up);
        return true;
    }

    // ─── Wandering (Freeplay, and anything with no better idea) ───────────────

    private Vector3 wanderTo;
    private float wanderUntil, pauseUntil;

    private void ThinkWander()
    {
        if (Time.time < pauseUntil) { Stop(); return; }
        if (Time.time >= wanderUntil || (hasGoal && Arrived))
        {
            if (hasGoal && Arrived && rng.NextDouble() < 0.6) { pauseUntil = Time.time + Rand(1.5f, 4f); wanderUntil = 0f; hasGoal = false; return; }
            var data = BotNav.Data;
            wanderTo = data != null && data.waypoints.Length > 0
                ? data.waypoints[rng.Next(data.waypoints.Length)]
                : transform.position + Quaternion.Euler(0f, Rand(0f, 360f), 0f) * Vector3.forward * Rand(8f, 25f);
            wanderUntil = Time.time + 25f;
        }
        if (Unreachable(wanderTo)) { wanderUntil = 0f; return; }
        GoTo(wanderTo, 2f, rng.NextDouble() < 0.5);
    }
}
