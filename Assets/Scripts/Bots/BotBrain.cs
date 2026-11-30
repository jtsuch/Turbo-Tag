using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A bot's mind, on the host (which runs every bot): it works the same controls a person does (BotControls: movement
/// keys, look, jump, crouch, the ability keys, the trigger), so movement, wall-runs, climbs, guns and abilities all run
/// through the normal player code. Split over several files:
/// <list type="bullet">
/// <item>BotBrain.cs: senses, looking and aiming, stance from the headroom, guns, respawns;</item>
/// <item>BotBrain.Nav.cs: following paths and doing the moves between pieces of the map (jumps, climbs, ledge grabs,
/// zip lines);</item>
/// <item>BotBrain.Modes.cs: what it wants in each mode (Tag hiding and hunting, gun fights, racing, defending);</item>
/// <item>BotAbilities.cs: when each ability is worth using and how.</item>
/// </list>
/// Skill (the room's Bot Skill rule) sets reaction time, aim, turning speed and how often it uses abilities; each bot
/// also has its own nerve and patience from its seed, so they don't all act alike.
/// </summary>
[DefaultExecutionOrder(-60)]   // Before InputHandler, PlayerGun and PlayerCam read the controls
public partial class BotBrain : MonoBehaviour
{
    public BotControls Controls { get; } = new();

    private Player self;
    private PlayerCam view;
    private System.Random rng;

    // Personality (from the bot's seed) and skill (the room rule)
    private int skill = 2;
    private float nerve;       // Metres a hunter can get before a hider runs
    private float patience;    // Seconds before a quiet hider thinks about moving
    private float reaction;    // Seconds from seeing to shooting
    private float aimError;    // Degrees of error when a target is first acquired
    private float turnSpeed;   // Degrees a second

    // Look: where the brain wants to look this frame
    private float yaw, pitch;
    private bool hasLook;
    private float wantYaw, wantPitch;
    private Vector3 aimJitter;

    private float nextThink;
    private string preferredGun;
    private int shotsFired;

    private void Start()
    {
        self = GetComponent<Player>();
        if (self == null || !self.IsLocal || !self.IsBot) { enabled = false; return; }
        if (self.Input != null) self.Input.Bot = Controls;
        view = GetComponentInChildren<PlayerCam>(true);
        if (view != null) view.FollowBot(Controls);
        yaw = transform.eulerAngles.y;
        Controls.Yaw = yaw;

        int seed = NetProps.Of(self.Owner, BotKeys.Seed, self.ActorNumber);
        rng = new System.Random(seed);
        skill = MatchRules.BotSkill;
        nerve = Mathf.Lerp(7f, 16f, (float)rng.NextDouble());
        patience = Mathf.Lerp(12f, 35f, (float)rng.NextDouble());
        reaction = skill switch { 1 => 0.55f, 2 => 0.32f, _ => 0.18f } * Mathf.Lerp(0.85f, 1.2f, (float)rng.NextDouble());
        aimError = skill switch { 1 => 9f, 2 => 5f, _ => 2.5f };
        turnSpeed = skill switch { 1 => 260f, 2 => 420f, _ => 650f };
        preferredGun = PickGun();

        BotNav.EnsureLoaded();
        self.Respawned += OnRespawned;
        if (self.Gun != null) self.Gun.Fired += () => shotsFired++;
        self.Caught += OnCaught;
        if (GameModeManager.Instance != null) GameModeManager.Instance.PhaseChanged += OnPhaseChanged;
        Arm();
    }

    /// <summary>What it's up to (the test log; a debug overlay later).</summary>
    public string Describe()
    {
        string l = linkActive ? $" move:{link.kind}/{linkStage}" : "";
        string who = target != null ? $" target:{target.DisplayName}@{targetDistance:0}{(targetSeen ? "(seen)" : "")}" : "";
        string danger = threat != null ? $" threat@{threatDistance:0}" : "";
        string goalText = hasGoal ? $" goal@{Vector3.Distance(transform.position, goal):0}m path{path.Count}" : " still";
        string ab = planSlot >= 0 ? $" using:{self.Abilities.GetEquipped((AbilitySlot)planSlot)?.Id}" : "";
        string gun = self.Gun != null && self.Gun.Current != null ? $" gun:{self.Gun.Current.Id}/{self.Gun.Ammo} shots:{shotsFired} hp:{(self.Health != null ? self.Health.Current : 0):0} score:{NetProps.Of(self.Owner, PlayerKeys.Score, 0f):0}" : "";
        return $"{plan}{(fleeing ? " FLEE" : "")}{(settled ? " HIDDEN" : "")} {self.State}{goalText}{l}{who}{danger}{ab}{gun}";
    }

    private void OnDestroy()
    {
        if (self != null) { self.Respawned -= OnRespawned; self.Caught -= OnCaught; }
        if (GameModeManager.Instance != null) GameModeManager.Instance.PhaseChanged -= OnPhaseChanged;
    }

    // ─── Every frame ──────────────────────────────────────────────────────────

    private void Update()
    {
        if (self == null) return;
        var manager = GameModeManager.Instance;
        // Momentary keys are pressed for one frame at a time; held ones are set again by whoever wants them
        Controls.Jump = Controls.Crouch = Controls.Prone = Controls.Grab = Controls.Reload = false;
        Controls.Fire = false;
        Controls.Sprint = false;
        Controls.Move = Vector2.zero;
        for (int i = 0; i < 4; i++) Controls.Slot[i] = false;

        if (self.IsCaught || self.IsDownAfterTag || manager == null || manager.Mode == null)
        {
            CancelPlan();
            Controls.Action = false;
            path.Clear();
            Look();
            return;
        }

        if (Time.time >= nextThink)
        {
            nextThink = Time.time + 0.12f + (float)rng.NextDouble() * 0.06f;
            Think(manager);
        }
        Navigate();
        LetGoOfLongHangs();
        Stance();
        UpdatePlan();
        UpdateFire();
        Look();
    }

    // Hanging off a ledge is only ever a moment on the way up (Justin, Nov 30: hunters hung on ledges for ages, when a
    // ledge had no room to pull up onto). A hunter lets go at once off a move; anyone lets go after a beat on one
    private float hangingSince = -1f;

    private void LetGoOfLongHangs()
    {
        if (self.State != Player.MovementState.Hang) { hangingSince = -1f; return; }
        if (hangingSince < 0f) hangingSince = Time.time;
        bool onAMove = linkActive && (link.kind == BotNavData.LinkKind.Climb || link.kind == BotNavData.LinkKind.LedgeGrab);
        float limit = onAMove ? 1.3f : self.Role == PlayerRole.Hunter ? 0.2f : 0.8f;
        if (Time.time - hangingSince < limit) return;
        Controls.Move = new Vector2(0f, -1f);   // S: drop off
        Controls.Grab = false;
        if (onAMove) EndLink(true);             // That ledge can't be pulled up onto: off for a while
        hangingSince = Time.time;
    }

    // ─── Respawns and phases ──────────────────────────────────────────────────

    /// <summary>Moved somewhere new (a respawn, the hunter room): face that way and forget the old path.</summary>
    public void Respawned(float newYaw)
    {
        yaw = wantYaw = newYaw;
        pitch = wantPitch = 0f;
        Controls.Yaw = yaw;
        Controls.Pitch = 0f;
        path.Clear();
        EndLink(false);
        CancelPlan();
        stuckSince = Time.time;
    }

    private void OnRespawned()
    {
        if (CombatManager.Instance != null) CombatManager.Instance.BotRespawned(self.ActorNumber);
        if (self.Health != null) self.Health.Refill();
        Arm();
        ForgetMode();
    }

    private void OnCaught()
    {
        CancelPlan();
        path.Clear();
        EndLink(false);
    }

    private void OnPhaseChanged(MatchPhase phase)
    {
        if (phase == MatchPhase.Countdown)
        {
            if (self.Health != null) self.Health.Refill();
            if (CombatManager.Instance != null) CombatManager.Instance.BotRespawned(self.ActorNumber);
            ForgetMode();
            raceGate = 0;
            raceFinish = -1f;
        }
        Arm();
    }

    // ─── Guns ─────────────────────────────────────────────────────────────────

    // A gun by temperament: easy bots stay off the scoped ones
    private string PickGun()
    {
        string[] pool = skill switch
        {
            1 => new[] { "AR", "SMG", "Shotgun", "AutoPistol" },
            2 => new[] { "AR", "SMG", "Shotgun", "LMG", "LongRifle" },
            _ => new[] { "AR", "SMG", "Shotgun", "LMG", "LongRifle", "Sniper" },
        };
        return pool[rng.Next(pool.Length)];
    }

    // The mode's gun for this role, else the bot's own pick (every life starts armed: no shop for bots)
    private void Arm()
    {
        var mode = GameModeManager.Instance != null ? GameModeManager.Instance.Mode : null;
        if (self.Gun == null || mode == null || !mode.UsesGuns) return;
        string fixedGun = mode.FixedGun(self.Role);
        string id = fixedGun == null ? preferredGun : fixedGun;
        if (string.IsNullOrEmpty(id)) { self.Gun.Equip(null); return; }
        if (GunCatalog.Find(id) == null) id = "AR";
        if (self.Gun.Current == null || self.Gun.Current.Id != id) self.Gun.Equip(id, -1, 0.4f);
    }

    // ─── Senses ───────────────────────────────────────────────────────────────

    private Vector3 Eye => view != null && view.Camera != null ? view.Camera.transform.position : transform.position + Vector3.up * self.EyeHeight;

    private static Vector3 Chest(Player p) => p.transform.position + Vector3.up * Mathf.Max(0.6f, p.EyeHeight * 0.65f);
    private static Vector3 Head(Player p) => p.transform.position + Vector3.up * Mathf.Max(0.8f, p.EyeHeight * 0.95f);

    private const int SightMask = (1 << 6) | 1;   // Structure and Default (walls, props)

    /// <summary>A clear line from this bot's eye to <paramref name="other"/> (chest or head).</summary>
    private bool LineTo(Player other)
    {
        Vector3 eye = Eye;
        return !Physics.Linecast(eye, Chest(other), out var hit, SightMask, QueryTriggerInteraction.Ignore) || hit.collider.GetComponentInParent<Player>() == other
            || !Physics.Linecast(eye, Head(other), out hit, SightMask, QueryTriggerInteraction.Ignore) || hit.collider.GetComponentInParent<Player>() == other;
    }

    private float blindUntil;

    /// <summary>Flashed: sees nothing past arm's reach for a while (a flashbang; ink does the same while it lasts).</summary>
    public void Blind(float seconds) => blindUntil = Mathf.Max(blindUntil, Time.time + seconds);

    private bool Blinded => Time.time < blindUntil || GetComponent<InkedEffect>() != null;

    /// <summary>Seen: in front (a wide cone), in range, nothing in the way.</summary>
    private bool CanSee(Player other, float range = 70f, float halfAngle = 70f)
    {
        if (other == null || other == self) return false;
        if (Blinded && (other.transform.position - transform.position).sqrMagnitude > 9f) return false;
        Vector3 to = Chest(other) - Eye;
        if (to.sqrMagnitude > range * range) return false;
        Vector3 look = Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward;
        if (to.sqrMagnitude > 16f && Vector3.Angle(look, to) > halfAngle) return false;
        if (other.Appearance != null && other.Appearance.Cloaked && to.sqrMagnitude > 25f) return false;
        return LineTo(other);
    }

    /// <summary>Heard: running nearby, or anything close by.</summary>
    private bool CanHear(Player other)
    {
        float d = Vector3.Distance(other.transform.position, transform.position);
        if (d < 6f) return true;
        float speed = new Vector2(other.Velocity.x, other.Velocity.z).magnitude;
        return d < 30f && speed > 7.5f && !other.Has(PlayerFlag.SilentSteps);
    }

    private bool Alive(Player p) => p != null && !p.IsCaught && !p.IsDownAfterTag && p.Role != PlayerRole.Ghost;

    // ─── Looking and aiming ───────────────────────────────────────────────────

    /// <summary>Wants to look at a point this frame (aim, watch).</summary>
    private void LookAt(Vector3 point)
    {
        Vector3 d = point - Eye;
        if (d.sqrMagnitude < 0.01f) return;
        wantYaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
        wantPitch = -Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;
        hasLook = true;
    }

    /// <summary>Wants to face a flat direction (walking).</summary>
    private void Face(Vector3 dir, float downPitch = 4f)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f) return;
        wantYaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        wantPitch = downPitch;
        hasLook = true;
    }

    private void Look()
    {
        float dt = Time.deltaTime;
        if (hasLook)
        {
            float speed = turnSpeed * (aiming ? 1.15f : 0.8f);
            // Ease in: fast when far off, slower close to the mark (a spring, not a snap)
            float dyaw = Mathf.DeltaAngle(yaw, wantYaw);
            yaw += Mathf.Clamp(dyaw * Mathf.Min(1f, dt * 9f), -speed * dt, speed * dt);
            float dp = wantPitch - pitch;
            pitch += Mathf.Clamp(dp * Mathf.Min(1f, dt * 9f), -speed * dt, speed * dt);
        }
        hasLook = false;
        Controls.Yaw = yaw;
        Controls.Pitch = Mathf.Clamp(pitch, -80f, 80f);
        pitch = Controls.Pitch;
    }

    // ─── Shooting ─────────────────────────────────────────────────────────────

    private Player shootAt;          // Set by the mode each think (null: hold fire)
    private Player acquired;         // The one the aim is settling on
    private float acquiredAt;
    private bool aiming;
    private float nextTap;
    private bool aimHead;

    private void UpdateFire()
    {
        aiming = false;
        var gun = self.Gun != null ? self.Gun.Current : null;
        if (gun == null) { acquired = null; return; }
        if (shootAt == null || !Alive(shootAt))
        {
            acquired = null;
            // Top up between fights
            if (!self.Gun.IsReloading && self.Gun.Ammo < gun.Magazine * 0.45f && !gun.Melee) Controls.Reload = true;
            return;
        }
        if (acquired != shootAt)
        {
            acquired = shootAt;
            acquiredAt = Time.time;
            aimJitter = Random.insideUnitSphere * aimError;
            aimHead = skill >= 3 ? Random.value < 0.45f : skill == 2 ? Random.value < 0.2f : false;
        }
        // The error shrinks while tracking (settling on the target)
        aimJitter = Vector3.MoveTowards(aimJitter, Random.insideUnitSphere * aimError * 0.12f, Time.deltaTime * aimError * 1.4f);
        Vector3 point = (aimHead ? Head(shootAt) : Chest(shootAt)) + shootAt.Velocity * (skill >= 2 ? 0.06f : 0f);
        LookAt(point);
        wantYaw += aimJitter.x;
        wantPitch += aimJitter.y * 0.6f;
        aiming = true;

        if (Time.time - acquiredAt < reaction) return;
        if (self.Gun.IsReloading) return;
        if (self.Gun.Ammo <= 0 && !gun.Melee) { Controls.Reload = true; return; }
        float dist = Vector3.Distance(Eye, point);
        if (gun.Melee && dist > 3f) return;
        if (dist > gun.Range * 0.95f) return;
        // On target: the angle between where it looks and the target, allowing more for close targets
        Vector3 look = Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward;
        float off = Vector3.Angle(look, point - Eye);
        float allow = Mathf.Max(1.6f, Mathf.Atan2(0.55f, dist) * Mathf.Rad2Deg) + (skill == 1 ? 2f : 0f);
        if (off > allow) return;
        if (!LineTo(shootAt)) return;
        if (gun.Automatic) Controls.Fire = true;
        else if (Time.time >= nextTap)
        {
            Controls.Fire = true;   // One frame down: a tap
            nextTap = Time.time + Mathf.Max(gun.FireInterval, skill switch { 1 => 0.55f, 2 => 0.32f, _ => 0.2f });
        }
    }

    // ─── Stance from the headroom ─────────────────────────────────────────────

    private BotNavData.Stance wantStance;     // The mode's wish (a hiding spot)
    private float slowForStance;              // Walking (not running) a moment to crouch without sliding
    private float nextStanceChange;

    private void Stance()
    {
        // Sliding at an edge with nothing below: stand up out of it (a slide ignores the movement keys)
        if (self.Movement != null && self.Movement.IsSliding)
        {
            Vector3 heading = Flat(self.Velocity);
            if (heading != Vector3.zero && !Physics.Raycast(transform.position + heading * 1.6f + Vector3.up * 0.6f, Vector3.down, 7f, 1 << 6, QueryTriggerInteraction.Ignore))
            { Controls.Prone = true; nextStanceChange = Time.time + 0.3f; }
            return;
        }
        if (Time.time < nextStanceChange || !self.IsGrounded) return;
        if (linkActive && (link.kind == BotNavData.LinkKind.Climb || link.kind == BotNavData.LinkKind.LedgeGrab || linkStage > 0)) return;
        var state = self.State;
        if (state == Player.MovementState.Climb || state == Player.MovementState.WallRun || state == Player.MovementState.Hang) return;
        Vector3 ahead = transform.position + Flat(moveDir) * 0.9f;
        float room = Mathf.Min(BotNav.Headroom(transform.position), BotNav.Headroom(ahead));
        var need = room < 2.0f ? BotNavData.Stance.Prone : room < 2.95f ? BotNavData.Stance.Crouch : BotNavData.Stance.Stand;
        var want = (BotNavData.Stance)Mathf.Max((int)need, (int)wantStance);
        var now = state == Player.MovementState.Prone ? BotNavData.Stance.Prone : state == Player.MovementState.Crouch ? BotNavData.Stance.Crouch : BotNavData.Stance.Stand;
        if (want == now) return;
        // Crouching at a run starts a slide (it carries on whatever the keys say): slow down first
        float flatSpeed = new Vector2(self.Velocity.x, self.Velocity.z).magnitude;
        if (now == BotNavData.Stance.Stand && flatSpeed > self.Stats.walkSpeed * 0.9f) { Controls.Sprint = false; slowForStance = Time.time + 0.4f; return; }
        // Sliding counts as prone with speed: leave it be
        if (now == BotNavData.Stance.Prone && self.Movement != null && self.Movement.IsSliding) return;
        nextStanceChange = Time.time + 0.45f;
        if (want == BotNavData.Stance.Prone) Controls.Prone = true;
        else if (want == BotNavData.Stance.Crouch) { if (now == BotNavData.Stance.Prone) Controls.Prone = true; else Controls.Crouch = true; }
        else { if (now == BotNavData.Stance.Prone) Controls.Prone = true; else Controls.Crouch = true; }
    }

    private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 0.0001f ? v.normalized : Vector3.zero; }

    private float Rand(float a, float b) => Mathf.Lerp(a, b, (float)rng.NextDouble());
}
