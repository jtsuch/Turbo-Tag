using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Which abilities bots use, and when (Justin, Nov 29: a rule per ability rather than learning). Each rule scores the
/// moment from what the bot knows (running from a hunter, chasing, in a fight, hurt, mid-jump...) and says how to use
/// it: press it, aim it at someone, throw it on an arc, place it behind or at its feet, or hold it. Bots only bring
/// abilities that have a rule (<see cref="Supported"/>); add one here to teach them another.
/// </summary>
public static class BotAbilities
{
    public enum Use { Press, AimPress, Throw, PlaceBehind, PlaceFeet, Hold }

    /// <summary>The abilities bots can use, by slot (their loadouts come from these).</summary>
    public static readonly string[][] Supported =
    {
        new[] { "Flappy", "InfiniteClimb", "Chameleon", "Shield", "SilentStep" },                                              // Basic
        new[] { "Dash", "Launch", "Adrenaline", "Cloak", "Bulldozer", "Honk", "InkBlast", "EchoStomp", "HealOrb", "BubbleShield", "Shrink" }, // Quick
        new[] { "Frag", "Semtex", "Molly", "Snowball", "Flashbang", "Smoke", "BoomStick", "GravBall", "Rock", "ReconBolt" },  // Throw
        new[] { "Box", "IceWall", "IceTrap", "MouseTrap", "SlowField", "GravityWell", "TripWire", "Turret", "HealthStation", "DecoyClone" }, // Trap
    };

    /// <summary>What a bot knows when it weighs its abilities.</summary>
    public struct Moment
    {
        public bool fleeing, hiding, settled, chasing, fighting;
        public Player threat; public float threatDistance; public bool threatBehind;
        public Player target; public float targetDistance; public bool targetSeen; public bool targetAhead;
        public float health;            // 0..1
        public bool airborne, climbing, crossingGap;
        public float sinceTarget;       // Seconds since it last knew where an enemy was
    }

    /// <summary>How good a moment it is to use <paramref name="id"/> (0: no), and how.</summary>
    public static float Score(string id, in Moment m, out Use how)
    {
        how = Use.Press;
        switch (id)
        {
            // ── Basic (held while it helps) ──
            case "Flappy":        how = Use.Hold; return m.crossingGap || (m.fleeing && m.airborne) ? 1f : 0f;
            case "InfiniteClimb": how = Use.Hold; return m.climbing ? 1f : 0f;
            case "Chameleon":     how = Use.Hold; return m.settled && m.threat != null && m.threatDistance < 28f ? 0.9f : 0f;
            case "Shield":        how = Use.Hold; return (m.threat != null && m.threatDistance < 5f) || (m.fighting && m.health < 0.5f) ? 0.9f : 0f;
            case "SilentStep":    how = Use.Hold; return m.hiding && !m.settled && m.threat != null && m.threatDistance < 30f ? 0.8f : 0f;

            // ── Quick ──
            case "Dash":       how = Use.Press; return m.fleeing && m.threatDistance < 10f ? 0.9f : m.chasing && m.targetSeen && m.targetAhead && m.targetDistance > 5f && m.targetDistance < 14f ? 0.7f : 0f;
            case "Launch":     how = Use.Press; return m.fleeing && m.threatDistance < 6f ? 0.85f : 0f;
            case "Adrenaline": how = Use.Press; return m.fleeing && m.threatDistance < 15f ? 0.8f : m.chasing && m.targetDistance < 25f ? 0.6f : 0f;
            case "Cloak":      how = Use.Press; return (m.hiding || m.fleeing) && m.threat != null && m.threatDistance < 20f ? 0.75f : 0f;
            case "Bulldozer":  how = Use.AimPress; return (m.chasing || m.fighting) && m.targetSeen && m.targetDistance > 4f && m.targetDistance < 14f ? 0.8f : 0f;
            case "Honk":       how = Use.AimPress; return (m.targetSeen && m.targetDistance < 5.5f) || (m.threat != null && m.threatDistance < 5f) ? 0.85f : 0f;
            case "InkBlast":   how = Use.AimPress; return m.targetSeen && m.targetDistance < 25f ? 0.7f : m.fleeing && m.threatDistance < 12f ? 0.6f : 0f;
            case "EchoStomp":  how = Use.Press; return (m.chasing || m.fighting) && m.sinceTarget > 6f ? 0.6f : 0f;
            case "HealOrb":    how = Use.Press; return m.health < 0.55f ? 0.8f : 0f;
            case "BubbleShield": how = Use.Press; return (m.fighting && m.targetSeen) || (m.fleeing && m.threatDistance < 8f) ? 0.65f : 0f;
            case "Shrink":     how = Use.Press; return m.fleeing && m.threatDistance < 12f ? 0.55f : 0f;

            // ── Throw (on an arc at someone; smoke and flashes toward whoever chases) ──
            case "Frag": case "Semtex": case "Molly": case "Snowball": case "BoomStick": case "GravBall": case "Rock":
                how = Use.Throw;
                return (m.fighting || m.chasing) && m.targetSeen && m.targetDistance > 5f && m.targetDistance < 30f ? 0.6f
                     : m.fleeing && m.threat != null && m.threatDistance < 14f ? 0.45f : 0f;
            case "Flashbang": case "Smoke":
                how = Use.Throw;
                return m.fleeing && m.threat != null && m.threatDistance < 18f ? 0.7f : m.fighting && m.health < 0.4f ? 0.55f : 0f;
            case "ReconBolt":
                how = Use.Throw;
                return (m.fighting || m.chasing) && m.sinceTarget > 8f ? 0.45f : 0f;

            // ── Trap ──
            case "Box": case "IceWall":
                how = Use.PlaceBehind;
                return m.fleeing && m.threatBehind && m.threatDistance > 4f && m.threatDistance < 18f ? 0.75f : 0f;
            case "IceTrap": case "MouseTrap": case "SlowField": case "GravityWell": case "TripWire":
                how = Use.PlaceFeet;
                return m.fleeing && m.threatDistance > 5f && m.threatDistance < 22f ? 0.7f : m.settled ? 0.35f : 0f;
            case "Turret":
                how = Use.PlaceFeet;
                return m.fighting && m.targetSeen && m.targetDistance < 25f ? 0.5f : 0f;
            case "HealthStation":
                how = Use.PlaceFeet;
                return m.health < 0.5f && !m.targetSeen ? 0.6f : 0f;
            case "DecoyClone":
                how = Use.PlaceFeet;
                return m.fleeing && m.threatDistance < 20f ? 0.55f : 0f;
        }
        return 0f;
    }

    /// <summary>A loadout for a bot: one supported ability per slot that the mode allows (random by its seed).</summary>
    public static string[] PickLoadout(System.Random rng)
    {
        var ids = new string[4];
        for (int slot = 0; slot < 4; slot++)
        {
            var options = new List<string>();
            foreach (var id in Supported[slot]) if (AbilityCatalog.IsUsable(id)) options.Add(id);
            ids[slot] = options.Count > 0 ? options[rng.Next(options.Count)] : null;
        }
        return ids;
    }
}

// The bot's side: weighing the moment, then carrying the use out over a few frames
public partial class BotBrain
{
    private int planSlot = -1;
    private BotAbilities.Use planHow;
    private float planStarted;
    private int planStage;
    private Player planAt;
    private float nextAbilityThink;
    private float heldSince;
    private readonly bool[] holding = new bool[4];

    private void CancelPlan()
    {
        if (planSlot >= 0 && self != null && self.Abilities != null)
        {
            var a = self.Abilities.GetEquipped((AbilitySlot)planSlot);
            if (a != null && a.IsAwaitingAction) self.Abilities.CancelAll();
        }
        planSlot = -1;
        Controls.Action = false;
        for (int i = 0; i < 4; i++) holding[i] = false;
    }

    private BotAbilities.Moment Moment()
    {
        return new BotAbilities.Moment
        {
            fleeing = fleeing,
            hiding = plan == Plan.Hide,
            settled = settled,
            chasing = plan == Plan.Hunt || plan == Plan.Defend || plan == Plan.Ghost,
            fighting = plan == Plan.Combat,
            threat = threat,
            threatDistance = threat != null ? threatDistance : 999f,
            threatBehind = threat != null && Vector3.Dot(Flat(threat.transform.position - transform.position), Flat(moveDir == Vector3.zero ? transform.forward : moveDir)) < -0.2f,
            target = target,
            targetDistance = target != null ? targetDistance : 999f,
            targetSeen = targetSeen,
            targetAhead = target != null && Vector3.Dot(Flat(target.transform.position - transform.position), transform.forward) > 0.6f,
            health = self.Health != null && self.Health.Max > 0f ? self.Health.Current / self.Health.Max : 1f,
            airborne = !self.IsGrounded,
            climbing = linkActive && (link.kind == BotNavData.LinkKind.Climb || link.kind == BotNavData.LinkKind.LedgeGrab) && linkStage > 0,
            crossingGap = linkActive && (link.kind == BotNavData.LinkKind.SprintJump || link.kind == BotNavData.LinkKind.Jump) && linkStage == 2,
            sinceTarget = plan == Plan.Combat ? Time.time - lastEnemyTime : target != null ? 0f : 99f,
        };
    }

    // Each think: held Basics follow the moment; otherwise maybe start a use (less often for easy bots)
    private void ConsiderAbilities()
    {
        var abilities = self.Abilities;
        if (abilities == null || !self.CanUseAbilities) { CancelPlan(); return; }
        var m = Moment();

        var basic = abilities.GetEquipped(AbilitySlot.Basic);
        holding[0] = basic != null && basic.enabled && BotAbilities.Score(basic.Id, m, out var bhow) > 0.5f && bhow == BotAbilities.Use.Hold;

        if (planSlot >= 0 || Time.time < nextAbilityThink) return;
        nextAbilityThink = Time.time + (skill switch { 1 => 1.6f, 2 => 0.8f, _ => 0.45f });
        float best = 0.5f;
        int bestSlot = -1;
        var bestHow = BotAbilities.Use.Press;
        for (int slot = 1; slot < 4; slot++)
        {
            var a = abilities.GetEquipped((AbilitySlot)slot);
            if (a == null || !a.enabled || !a.IsReady) continue;
            float score = BotAbilities.Score(a.Id, m, out var how) * Rand(0.85f, 1.1f);
            if (score > best) { best = score; bestSlot = slot; bestHow = how; }
        }
        if (bestSlot < 0) return;
        planSlot = bestSlot;
        planHow = bestHow;
        planStarted = Time.time;
        planStage = 0;
        planAt = bestHow == BotAbilities.Use.PlaceBehind || (fleeing && bestHow == BotAbilities.Use.Throw) ? threat : target ?? threat;
    }

    private void UpdatePlan()
    {
        // Held Basic abilities (Flappy over a gap, Infinite Climb up a wall...)
        for (int i = 0; i < 4; i++) if (holding[i]) Controls.Slot[i] = true;
        if (planSlot < 0) return;
        var ability = self.Abilities != null ? self.Abilities.GetEquipped((AbilitySlot)planSlot) : null;
        float t = Time.time - planStarted;
        if (ability == null || t > 2.5f) { CancelPlan(); return; }

        switch (planHow)
        {
            case BotAbilities.Use.Press:
                if (planStage == 0) { Controls.Slot[planSlot] = true; planStage = 1; }
                else if (t > 0.3f) planSlot = -1;
                break;

            case BotAbilities.Use.AimPress:
                if (planAt != null) LookAt(Chest(planAt));
                if (planStage == 0 && (t > 0.18f || planAt == null)) { Controls.Slot[planSlot] = true; planStage = 1; }
                else if (planStage == 1 && t > 0.5f) planSlot = -1;
                break;

            case BotAbilities.Use.Throw:
            {
                // Aim up the arc for the distance, then hold the Action key a moment and let go
                if (planAt != null)
                {
                    Vector3 to = planAt.transform.position - transform.position;
                    float d = new Vector2(to.x, to.z).magnitude;
                    LookAt(Chest(planAt));
                    wantPitch -= Mathf.Clamp(d * 0.7f, 4f, 24f);
                }
                if (planStage == 0) { Controls.Slot[planSlot] = true; planStage = 1; planStageAt = Time.time; }
                else if (planStage == 1 && Time.time - planStageAt > 0.25f) { Controls.Action = true; planStage = 2; planStageAt = Time.time; }
                else if (planStage == 2)
                {
                    Controls.Action = Time.time - planStageAt < Mathf.Lerp(0.15f, 0.7f, planAt != null ? Mathf.Clamp01(Vector3.Distance(planAt.transform.position, transform.position) / 30f) : 0.5f);
                    if (!Controls.Action) { planStage = 3; planStageAt = Time.time; }
                }
                else if (planStage == 3 && Time.time - planStageAt > 0.2f) { if (ability.IsAwaitingAction) self.Abilities.CancelAll(); planSlot = -1; }
                break;
            }

            case BotAbilities.Use.PlaceBehind:
            case BotAbilities.Use.PlaceFeet:
            {
                // Look where it goes (back toward the chaser, or at its own feet), press, then click to place
                if (planHow == BotAbilities.Use.PlaceBehind && planAt != null)
                {
                    LookAt(Vector3.Lerp(transform.position, planAt.transform.position, 0.35f));
                    wantPitch = Mathf.Max(wantPitch, 18f);
                }
                else { wantYaw = yaw; wantPitch = 70f; hasLook = true; }
                if (planStage == 0 && t > 0.15f) { Controls.Slot[planSlot] = true; planStage = 1; planStageAt = Time.time; }
                else if (planStage == 1 && Time.time - planStageAt > 0.2f) { Controls.Action = true; planStage = 2; planStageAt = Time.time; }
                else if (planStage == 2) { Controls.Action = false; planStage = 3; planStageAt = Time.time; }
                else if (planStage == 3 && Time.time - planStageAt > 0.25f) { if (ability.IsAwaitingAction) Controls.Slot[planSlot] = true; planSlot = -1; }
                break;
            }
        }
    }

    private float planStageAt;

    // Over a gap: Flappy; up a wall: Infinite Climb (if it has them)
    private void WantAirHelp()
    {
        var basic = self.Abilities != null ? self.Abilities.GetEquipped(AbilitySlot.Basic) : null;
        if (basic != null && basic.Id == "Flappy" && basic.enabled && !self.IsGrounded) Controls.Slot[0] = true;
    }

    private void WantClimbHelp()
    {
        var basic = self.Abilities != null ? self.Abilities.GetEquipped(AbilitySlot.Basic) : null;
        if (basic != null && basic.Id == "InfiniteClimb" && basic.enabled) Controls.Slot[0] = true;
    }
}
