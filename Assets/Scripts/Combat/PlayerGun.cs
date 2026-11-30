using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;

/// <summary>
/// The gun in gun modes. The owner picks one per life (gun picker), shoots with the Action key (hitscan from
/// the crosshair) and reloads with the Reload key (or automatically when empty). Hits are decided on the
/// shooter's screen and sent to the target's owner as damage (PlayerHealth). The held gun is the "Gun" player
/// property, so every copy shows it: the built-in pistols for the Pistol, otherwise the gun's own prefab
/// (Resources/Guns) under the camera (owner) or in the right hand (others). Reloads are announced so other
/// screens animate them too (<see cref="GunViewModel"/>).
/// Added by Player on every copy; idle in modes without guns.
/// </summary>
[RequireComponent(typeof(PhotonView))]
public class PlayerGun : MonoBehaviourPun
{
    /// <summary>Local: (headshot) after a shot hit a player, for the hit marker.</summary>
    public static event System.Action<bool> LocalHit;

    /// <summary>Owner: this player just fired (Cloak ends on it).</summary>
    public event System.Action Fired;

    /// <summary>Owner: shots don't use ammo (the Bottomless Mag donut).</summary>
    public bool InfiniteAmmo { get; set; }

    // Owner: donut modifiers
    public float DamageMultiplier   { get; set; } = 1f; // Big Bullets, One Shot
    public float FireRateMultiplier { get; set; } = 1f; // Minigun

    /// <summary>Owner: no shooting for <paramref name="seconds"/> (an ability's use gesture, Justin Nov 29).</summary>
    public void HoldFire(float seconds) => holdFireUntil = Mathf.Max(holdFireUntil, Time.time + seconds);
    private float holdFireUntil;
    public bool  ForceAutomatic     { get; set; }       // Minigun
    public bool  Ricochet           { get; set; }       // Bullets bounce once off walls
    public bool  Wallbang           { get; set; }       // Bullets go through walls
    public bool  ExplosiveRounds    { get; set; }       // Each shot blasts where it lands

    /// <summary>The gun in hand (owner: set by Equip; other copies: the synced property). Null when none.</summary>
    public GunInfo Current { get; private set; }

    public int  Ammo        { get; private set; }

    /// <summary>Owner: looking through the scope (mouse wheel up on a gun with one; wheel down, reloading or
    /// anything taking the view drops it).</summary>
    public bool Scoped { get; private set; }
    public bool IsReloading => Current != null && Time.time < reloadEndsAt;
    /// <summary>Reload progress 0–1, or -1 when not reloading.</summary>
    public float ReloadProgress => IsReloading ? 1f - (reloadEndsAt - Time.time) / Mathf.Max(0.01f, Current.ReloadTime) : -1f;


    private Player player;
    private float  nextShotAt;
    private float  reloadEndsAt;
    private float  bloom;          // Extra spread from spraying (degrees), shrinking back between shots
    private float  lastShotAt = -10f;
    private bool   reloadPending;
    private readonly RaycastHit[] hits = new RaycastHit[32];
    private bool fireBlockedUntilRelease; // An ability used the Action key: no shot until it is let go
    private bool lastTraceHit; // The last Trace stopped on something (for impact sparks)
    private Shootable lastShootable; // ...and it was a breakable ability object
    private TrainingDummy lastDummy; // ...or the shooting range's dummy
    private Vector3 lastTraceNormal = Vector3.up;
    private readonly Dictionary<Player, (float damage, bool head, Vector3 point)> pending = new();

    // Visuals: first-person (owner) and third-person (others) models per gun id
    private readonly Dictionary<string, GameObject> viewModels  = new();
    private readonly Dictionary<string, GameObject> worldModels = new();
    private GunViewModel pistolView;   // On the built-in first-person pistol
    private GunViewModel pistolWorld;  // On the built-in third-person pistol
    private string killcamGun;         // Owner: gun shown on the killcam view (the killer's)

    private static bool GunsActive => CombatManager.Instance != null;

    // Something else is in the right hand (the S&D bomb): the gun is put away and can't fire
    private bool Stowed => player != null && (player.Has(PlayerFlag.HoldingBomb) || player.Has(PlayerFlag.OnLadder) || player.Has(PlayerFlag.RiotShield));

    private void Awake() => player = GetComponent<Player>();

    private void OnDestroy()
    {
        foreach (var model in worldModels.Values) if (model != null) Destroy(model);
    }

    // ─── Owner API ────────────────────────────────────────────────────────────

    /// <summary>Owner: takes <paramref name="gunId"/> in hand (null or "" puts the gun away), with
    /// <paramref name="ammo"/> rounds (-1: a full magazine); <paramref name="drawTime"/> seconds before it can fire
    /// (switching weapons).</summary>
    public void Equip(string gunId, int ammo = -1, float drawTime = 0f)
    {
        if (!photonView.IsMine) return;
        Current       = GunCatalog.Find(gunId);
        Ammo          = Current == null ? 0 : ammo < 0 ? Current.Magazine : Mathf.Min(ammo, Current.Magazine);
        reloadEndsAt  = 0f;
        reloadPending = false;
        nextShotAt    = Time.time + drawTime;
        drawStart     = Time.time;
        drawEnd       = Time.time + drawTime;
        // The arm animations (others see them through the Gun property changing: UpdateSwapAnimation)
        if (player != null && player.Animation != null)
        {
            player.Animation.CancelReload();
            if (FirstPersonArms.Current != null && !player.IsBot) FirstPersonArms.Current.StopGunClip();   // The last gun's reload stops
            if (drawTime > 0f && Current != null) player.Animation.PlayWeaponSwap(drawTime);
        }
        bloom         = 0f;
        Scoped        = false;
        if (PhotonNetwork.InRoom) NetProps.SetOwn(player.Owner, PlayerKeys.Gun, Current != null ? Current.Id : "");
    }

    private float drawStart, drawEnd;

    /// <summary>Owner: takes the gun in hand out again (after a Teleport): it rises into view and can't fire for
    /// <paramref name="seconds"/>.</summary>
    public void Draw(float seconds)
    {
        if (!photonView.IsMine || Current == null) return;
        nextShotAt = Mathf.Max(nextShotAt, Time.time + seconds);
        drawStart  = Time.time;
        drawEnd    = Time.time + seconds;
        if (player.Animation != null) player.Animation.PlayWeaponSwap(seconds);
    }

    /// <summary>0 while the gun is still coming out, 1 once it's up.</summary>
    private float DrawProgress => drawEnd > drawStart ? Mathf.Clamp01((Time.time - drawStart) / (drawEnd - drawStart)) : 1f;

    /// <summary>Owner: shows <paramref name="gunId"/> on the killcam view (null hides it).</summary>
    public void ShowKillcamGun(string gunId) => killcamGun = GunCatalog.Find(gunId) != null ? gunId : null;

    /// <summary>Owner: the killcam replayed a shot.</summary>
    public void KillcamKick()
    {
        var model = ViewModel(killcamGun);
        if (model != null) model.Kick();
    }

    // ─── Unity Lifecycle ──────────────────────────────────────────────────────

    private void Update()
    {
        if (!photonView.IsMine)
        {
            Current = GunsActive ? GunCatalog.Find(NetProps.Of(player.Owner, PlayerKeys.Gun, "")) : null;
            UpdateSwapAnimation();
        }

        bool shown = GunsActive && Current != null && !player.IsCaught && !player.IsDownAfterTag && !Stowed;
        UpdateGunSounds();
        if (player.Animation != null)
        {
            player.Animation.HoldingGun    = shown;
            player.Animation.HoldingPistol = shown && Current.Model == null;
        }

        if (photonView.IsMine && Current != null && Time.time - lastShotAt >= Current.BloomDelay)
            bloom = Mathf.MoveTowards(bloom, 0f, Current.BloomRecovery * Time.deltaTime);
        if (photonView.IsMine && !player.IsBot) UpdateScope(shown);
        if (!photonView.IsMine || !shown) return;
        if (reloadPending && !IsReloading) { Ammo = Current.Magazine; reloadPending = false; }

        // A click that places a trap or throws something never fires too: while an ability waits for the
        // Action key, firing is blocked until that key is let go (the place/throw can land before this runs)
        // The trigger: the mouse, or a bot's controls
        var bot = player.IsBot && player.Input != null ? player.Input.Bot : null;
        bot?.Step();
        KeyCode action = Keybinds.Get(InputAction.Action);
        bool fireHeld = bot != null ? bot.Fire : Input.GetKey(action);
        bool fireDown = bot != null ? bot.FireDown : Input.GetKeyDown(action);
        bool reloadDown = bot != null ? bot.ReloadDown : Input.GetKeyDown(Keybinds.Get(InputAction.Reload));
        if (player.Abilities != null && player.Abilities.IsAwaitingAction) fireBlockedUntilRelease = true;
        else if (!fireHeld) fireBlockedUntilRelease = false;
        if (fireBlockedUntilRelease) return;

        if (!CanShoot) return;

        if (Current.Melee)
        {
            if (fireDown && Time.time >= nextShotAt && (bot != null || GunPicker.ClosedFrame != Time.frameCount)) Swing();
            return;
        }

        if (reloadDown && Ammo < Current.Magazine && !IsReloading)
            StartReload();

        bool wantsShot = Current.Automatic || ForceAutomatic ? fireHeld : fireDown;
        if (wantsShot && !IsReloading && Time.time >= nextShotAt && (bot != null || GunPicker.ClosedFrame != Time.frameCount))
        {
            if (Ammo > 0) Shoot();
            else StartReload();
        }
    }

    private void LateUpdate()
    {
        if (photonView.IsMine && !player.IsBot) UpdateFirstPerson();
        else UpdateThirdPerson();   // Others' copies, and the host's bots
    }

    /// <summary>Where shots leave from: the local person's camera, or a bot's own view.</summary>
    public Transform ViewTransform
    {
        get
        {
            if (!player.IsBot) return PlayerCam.Local != null ? PlayerCam.Local.Camera.transform : transform;
            if (botView == null) { var pc = GetComponentInChildren<PlayerCam>(true); botView = pc != null && pc.Camera != null ? pc.Camera.transform : transform; }
            return botView;
        }
    }
    private Transform botView;

    private bool CanShoot
    {
        get
        {
            var manager = GameModeManager.Instance;
            bool live = manager != null && manager.Mode != null && manager.Mode.CanShoot(manager.Phase) && !manager.Clock.IsExpired
                && !player.IsHeld && !player.MovementLocked
                && !player.Abilities.IsAwaitingAction && Time.time >= holdFireUntil;
            if (player.IsBot) return live;   // The menus and the view below are the person's at this screen
            return live && !PauseMenuManager.IsPaused && !GunPicker.IsOpen && !Killcam.IsPlaying
                && PlayerCam.Local != null && !PlayerCam.Local.HasViewOverride;
        }
    }

    // ─── Scope (owner) ────────────────────────────────────────────────────────

    // Wheel up looks through the scope, wheel down comes back out; anything that takes the gun or the view away
    // (reloading, the picker, pausing, a killcam, a camera, being caught) drops it
    private void UpdateScope(bool shown)
    {
        var cam = PlayerCam.Local;
        bool can = shown && Current != null && Current.ScopeZoom > 1f && !IsReloading && cam != null && !cam.HasViewOverride
                   && !PauseMenuManager.IsPaused && !GunPicker.IsOpen && !Killcam.IsPlaying
                   && !PingWheel.IsOpen && !EmoteMenu.IsOpen;
        if (!can) Scoped = false;
        else
        {
            float wheel = Input.mouseScrollDelta.y;
            if (wheel > 0.01f && !Scoped) { Scoped = true; Sfx.Here(SfxKind.Snap, 0.35f, 1.6f); }
            else if (wheel < -0.01f && Scoped) { Scoped = false; Sfx.Here(SfxKind.Snap, 0.3f, 1.3f); }
        }
        if (cam != null) cam.Zoom = Scoped ? Current.ScopeZoom : 1f;
    }

    // ─── Reload ───────────────────────────────────────────────────────────────

    private void StartReload()
    {
        reloadEndsAt  = Time.time + Current.ReloadTime;
        reloadPending = true;
        reloadCue = 0;
        if (player.Animation != null) player.Animation.PlayReload(Current.ReloadTime);
        if (GunAudio.For(Current.Id) is not { HasReload: true }) { if (player.IsBot) Sfx.At(SfxKind.Reload, transform.position + Vector3.up, 0.6f, 20f); else Sfx.Here(SfxKind.Reload, 0.6f); }
        photonView.RPC(nameof(RPC_Reload), RpcTarget.Others);
    }

    [PunRPC]
    private void RPC_Reload()
    {
        var gun = GunCatalog.Find(NetProps.Of(player.Owner, PlayerKeys.Gun, ""));
        if (gun != null) reloadEndsAt = Time.time + gun.ReloadTime;
        reloadCue = 0;
        if (gun != null && player.Animation != null) player.Animation.PlayReload(gun.ReloadTime);
        if (gun == null || GunAudio.For(gun.Id) is not { HasReload: true }) Sfx.At(SfxKind.Reload, transform.position + Vector3.up, 0.6f, 20f);
    }

    // ─── Shooting (owner) ─────────────────────────────────────────────────────

    private void Shoot()
    {
        var gun = Current;
        if (!InfiniteAmmo) Ammo--;
        float interval = gun.FireInterval / Mathf.Max(0.1f, FireRateMultiplier);
        // A spray: shots following on within a beat of each other. A pause (or the bloom settling) starts afresh
        if (Time.time - lastShotAt > Mathf.Max(0.3f, interval * 1.8f) && bloom < 0.05f) { sprayShots = 0; sprayDrift = Vector2.zero; }
        sprayShots++;
        // The next shot is due one interval after this one was DUE, not after the frame it happened to land on (at
        // most a frame's worth carried over). Timing from the frame rounded every interval up to whole frames, so the
        // fire rate depended on the frame rate: at 60 fps the Squeak and Flurry fired 10% slow and the Avalanche 15%,
        // while a 144 fps player got nearly the full rate
        nextShotAt = Mathf.Max(nextShotAt + interval, Time.time + interval - Time.deltaTime);
        lastShotAt = Time.time;

        Transform view   = ViewTransform;
        // Spray (Justin, Nov 14: "the first couple of bullets fairly accurate, the spray wide and unpredictable"): the
        // first SprayGrace shots of a spray add no bloom; after that every shot adds the gun's bloom × SprayGrowth up to
        // its cap × SprayCap (× the mode's own scales), and the bloomed part lands round a wandering aim point and
        // favours the edge of the cone. Air/moving error only with the Movement Inaccuracy rule
        float     baseSpread = gun.Spread + (MatchRules.MovementSpread && !player.IsGrounded ? gun.AirSpread : 0f);
        float     sprayed    = bloom;
        var mode = GameModeManager.Instance != null ? GameModeManager.Instance.Mode : null;
        float bloomCap = gun.MaxBloom * SprayCap * (mode != null ? mode.MaxBloomScale : 1f);
        float bloomScale = mode != null ? mode.BloomScale : 1f;
        if (gun.SprayRampShots > 0)   // A custom spray: gentle from the first shot for a few, then wide
            bloom = Mathf.Min(bloomCap, bloom + (sprayShots <= gun.SprayRampShots ? gun.SprayRampBloom : gun.SprayLateBloom) * bloomScale);
        else if (sprayShots > SprayGrace)
            bloom = Mathf.Min(bloomCap, bloom + gun.Bloom * SprayGrowth * bloomScale);
        // The wandering aim point: a random walk inside the bloom (in shares of it), so successive shots don't centre
        if (sprayed > 0.01f) sprayDrift = Vector2.ClampMagnitude(sprayDrift + Random.insideUnitCircle * 0.45f, 0.75f);
        float     spread = baseSpread;
        float     damage = gun.Damage * MatchRules.DamageScale * DamageMultiplier;
        bool      firstLanded = false;

        pending.Clear();
        bool anyHit = false, anyHead = false;
        Vector3 firstEnd = view.position + view.forward * gun.Range;
        Vector3 muzzle   = Muzzle(!player.IsBot).position;

        for (int p = 0; p < Mathf.Max(1, gun.Pellets); p++)
        {
            Vector3 dir = SprayDirection(Spread(view, spread), view, sprayed);
            Vector3 end = Trace(view.position, dir, gun.Range, out Player target, out bool head);
            if (p == 0) { firstEnd = end; firstLanded = lastTraceHit; }
            GunFx.Tracer(muzzle, end);
            if (lastTraceHit) Fx.Impact(end, view.position, target != null);

            // Ricochet: off the wall once, on toward whoever is there
            if (Ricochet && target == null && lastTraceHit)
            {
                Vector3 bounce = Vector3.Reflect(dir, lastTraceNormal);
                Vector3 from = end + lastTraceNormal * 0.05f;
                Vector3 end2 = Trace(from, bounce, gun.Range * 0.6f, out target, out head);
                GunFx.Tracer(from, end2);
                if (lastTraceHit) Fx.Impact(end2, from, target != null);
                end = end2;
            }

            if (target == null)
            {
                // Ability objects bullets can break (Recon Bolt, Drone, Turret, Ice Wall)
                if (lastShootable != null) { lastShootable.Hit(damage); anyHit = true; }
                // The shooting range's dummy: the damage a player would take, headshots by height
                if (lastDummy != null && lastTraceHit)
                {
                    bool dummyHead = lastDummy.IsHead(end);
                    lastDummy.TakeHit(gun.HeadshotDamage(damage, dummyHead), dummyHead, end);
                    anyHit = true;
                    anyHead |= dummyHead;
                }
                continue;
            }
            anyHit = true;
            anyHead |= head;
            float amount = gun.HeadshotDamage(damage, head);
            pending.TryGetValue(target, out var sum);
            pending[target] = (sum.damage + amount, sum.head || head, end);
        }

        // Explosive Rounds: a small blast where the shot landed (pushes on every screen, splash damage from here)
        if (ExplosiveRounds && firstLanded)
        {
            photonView.RPC(nameof(RPC_Boom), RpcTarget.All, firstEnd);
            foreach (var other in Player.All)
            {
                if (other == null || other == player || pending.ContainsKey(other) || !CanHurt(other)) continue;
                if (Vector3.Distance(other.transform.position + Vector3.up, firstEnd) > 3.5f) continue;
                other.Health.RequestDamage(25f * MatchRules.DamageScale, gun.Id, false, (other.transform.position - firstEnd).normalized, player.ActorNumber);
            }
        }

        foreach (var pair in pending)
        {
            Vector3 shotDir = (pair.Value.point - view.position).normalized;
            pair.Key.Health.RequestDamage(pair.Value.damage, gun.Id, pair.Value.head, shotDir, player.ActorNumber);
            if (!player.IsBot) DamageNumber.Show(pair.Value.point, pair.Value.damage, pair.Value.head);
        }

        GunFx.Flash(muzzle);
        ShotSound(gun, muzzle, local: !player.IsBot);
        var model = ViewModel(gun.Id);
        if (model != null) model.Kick();
        if (player.IsBot) { if (player.Input?.Bot != null) player.Input.Bot.Pitch -= gun.Recoil; }   // Its view kicks up too
        else PlayerCam.Local.AddRecoil(gun.Recoil);
        if (Killcam.Instance != null) Killcam.Instance.RecordShot(player.ActorNumber, firstEnd);
        Highlights.RecordShot(player.ActorNumber, firstEnd);
        photonView.RPC(nameof(RPC_ShotFx), RpcTarget.Others, firstEnd, gun.Pellets);
        if (anyHit && !player.IsBot) LocalHit?.Invoke(anyHead);
        if (emotes != null || TryGetComponent(out emotes)) emotes.Interrupt(); // Shooting ends an emote
        Fired?.Invoke();
        if (player != null) player.EndSpawnProtectionNow(); // Attacking ends spawn protection

        if (Ammo <= 0) StartReload();
    }

    // ─── The knife (owner) ────────────────────────────────────────────────────

    // A swing hits the nearest hurtable player in front within reach (a 40° cone, line of sight): the knife's damage,
    // or its backstab damage when they face away from the swing
    private void Swing()
    {
        var gun = Current;
        nextShotAt = Time.time + gun.FireInterval;
        lastShotAt = Time.time;
        Transform view = ViewTransform;
        Player best = null;
        float bestDistance = float.MaxValue;
        Vector3 bestPoint = view.position;
        foreach (var other in Player.All)
        {
            if (other == null || other == player || other.IsDownAfterTag || other.IsCaught || !CanHurt(other)) continue;
            Vector3 centre = other.transform.position + Vector3.up * Mathf.Max(0.8f, other.EyeHeight * 0.6f);
            Vector3 to = centre - view.position;
            float distance = to.magnitude;
            if (distance > gun.Range + 0.8f || distance >= bestDistance) continue;
            if (Vector3.Angle(view.forward, to) > 40f) continue;
            if (Physics.Raycast(view.position, to / distance, out RaycastHit block, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                && block.collider.GetComponentInParent<Player>() != other) continue;
            best = other; bestDistance = distance; bestPoint = centre;
        }

        // The shooting range's dummies, if one is nearer than any player in reach
        TrainingDummy dummy = null;
        foreach (var d in TrainingDummy.All)
        {
            if (d == null) continue;
            Vector3 centre = d.transform.position + Vector3.up * 1.2f;
            Vector3 to = centre - view.position;
            float distance = to.magnitude;
            if (distance > gun.Range + 0.8f || distance >= bestDistance || Vector3.Angle(view.forward, to) > 40f) continue;
            dummy = d; bestDistance = distance; bestPoint = centre; best = null;
        }

        var model = ViewModel(gun.Id);
        if (model != null) model.Slash();
        if (player.Animation != null) player.Animation.PlayKnifeSwing();
        if (player.IsBot) Sfx.At(SfxKind.Whoosh, transform.position + Vector3.up, 0.7f, 25f, 1.4f);
        else Sfx.Here(SfxKind.Whoosh, 0.5f, 1.4f);
        photonView.RPC(nameof(RPC_SwingFx), RpcTarget.Others);
        if (emotes != null || TryGetComponent(out emotes)) emotes.Interrupt();
        Fired?.Invoke();
        if (player != null) player.EndSpawnProtectionNow();
        if (dummy != null)
        {
            Vector3 toDummy = Vector3.ProjectOnPlane(dummy.transform.position - player.transform.position, Vector3.up).normalized;
            bool fromBehind = Vector3.Dot(Vector3.ProjectOnPlane(dummy.transform.forward, Vector3.up).normalized, toDummy) > 0.5f;
            dummy.TakeHit((fromBehind ? gun.BackstabDamage : gun.Damage) * MatchRules.DamageScale * DamageMultiplier, fromBehind, bestPoint);
            Fx.Impact(bestPoint, view.position, true);
            LocalHit?.Invoke(fromBehind);
            return;
        }
        if (best == null) return;

        Vector3 flat = Vector3.ProjectOnPlane(best.transform.position - player.transform.position, Vector3.up).normalized;
        if (RiotShield.Blocks(best, flat))   // Straight into a Riot Shield: it clangs off
        {
            Fx.Impact(RiotShield.FacePoint(best), view.position, false);
            return;
        }
        bool behind = Vector3.Dot(Vector3.ProjectOnPlane(best.transform.forward, Vector3.up).normalized, flat) > 0.5f;
        float damage = (behind ? gun.BackstabDamage : gun.Damage) * MatchRules.DamageScale * DamageMultiplier;
        best.Health.RequestDamage(damage, gun.Id, false, flat, player.ActorNumber);
        if (!player.IsBot) DamageNumber.Show(bestPoint, damage, behind);
        Fx.Impact(bestPoint, view.position, true);
        if (!player.IsBot) LocalHit?.Invoke(behind);
    }

    [PunRPC]
    private void RPC_SwingFx()
    {
        if (Killcam.IsPlaying) return;
        var model = WorldModel(Current != null ? Current.Id : null);
        if (model != null) model.Slash();
        if (player.Animation != null) player.Animation.PlayKnifeSwing();
        Sfx.At(SfxKind.Whoosh, transform.position + Vector3.up, 0.7f, 25f, 1.4f);
    }

    // Others' copies: the held gun changed (a weapon switch) → the swap animation, over that gun's draw time
    private string shownGunId;
    private void UpdateSwapAnimation()
    {
        string id = Current != null ? Current.Id : null;
        if (id == shownGunId) return;
        bool swapped = shownGunId != null && id != null;
        shownGunId = id;
        if (swapped && player.Animation != null)
        {
            player.Animation.CancelReload();
            player.Animation.PlayWeaponSwap(Loadout.DrawTimeFor(Current));
        }
    }

    // ─── Recorded gun sounds (every copy) ─────────────────────────────────────

    private float  lastShotSoundAt = -10f;
    private bool   tailPending;
    private int    reloadCue = 3;
    private string tailGun;
    private float  cycleAt = -1f;   // When the pump/bolt after a shot plays (-1: none waiting)
    private string cycleGun;

    // A tap or the first shot of a spray: the full shot with its echo; every later shot of a held spray (automatic
    // guns): one short shot body (about the fire interval, so they run together); when the spray stops, the echo
    // (Tail). Pump and bolt guns work the action a moment after each shot (Cycle). Each gun's recipe sets the pitch
    // (GunAudio). Guns without recordings keep the code-made shot.
    private void ShotSound(GunInfo gun, Vector3 muzzle, bool local)
    {
        var bank = GunAudio.For(gun.Id);
        if (bank == null) { Fx.Shot(gun.Id, muzzle, local); return; }
        float interval = gun.FireInterval / Mathf.Max(0.1f, local ? FireRateMultiplier : 1f);
        bool automatic = gun.Automatic || (local && ForceAutomatic);
        bool spraying = automatic && Time.time - lastShotSoundAt < interval * 1.6f && bank.Autos.Count > 0;
        float range = gun.Id == "Sniper" ? 160f : gun.Id == "Shotgun" ? 90f : 85f;
        GunAudio.Play(spraying ? bank.Auto() : bank.Shot(), local, muzzle, local ? 0.5f : 1f, range, bank.Pitch);
        lastShotSoundAt = Time.time;
        tailPending = spraying && bank.Tail != null;
        tailGun = gun.Id;
        if (bank.Cycle != null) { cycleAt = Time.time + bank.CycleDelay; cycleGun = gun.Id; }
    }

    private void UpdateGunSounds()
    {
        bool local = photonView.IsMine;
        // The spray stopped (no shot for a fire interval): its echo, straight after the last shot's body
        if (tailPending)
        {
            var gun = GunCatalog.Find(tailGun);
            float interval = gun != null ? gun.FireInterval / Mathf.Max(0.1f, local ? FireRateMultiplier : 1f) : 0.1f;
            if (Time.time - lastShotSoundAt >= interval || Current == null || Current.Id != tailGun)
            {
                tailPending = false;
                var bank = GunAudio.For(tailGun);
                if (bank != null && !Killcam.IsPlaying)
                    GunAudio.Play(bank.Tail, local, Muzzle(local).position, local ? 0.5f : 1f, 85f, bank.Pitch);
            }
        }

        // The pump or bolt after a shot (not if the gun was put away or the player went down meanwhile)
        if (cycleAt >= 0f && Time.time >= cycleAt)
        {
            cycleAt = -1f;
            var bank = GunAudio.For(cycleGun);
            if (bank != null && Current != null && Current.Id == cycleGun && !player.IsCaught && !Killcam.IsPlaying)
                GunAudio.Play(bank.Cycle, local, transform.position + Vector3.up, local ? 0.5f : 0.8f, 25f, bank.Pitch);
        }

        // Reload: magazine out, magazine in, bolt, on the reload animation's beats (GunViewModel: the magazine drops
        // at 20-40% and is back by 80%); a cancelled reload (weapon switch, death) plays no more of it
        if (Current == null || !IsReloading) { reloadCue = 3; return; }
        var reload = GunAudio.For(Current.Id);
        if (reload == null || !reload.HasReload) return;
        float p = ReloadProgress;
        Vector3 at = transform.position + Vector3.up;
        while (reloadCue < 3 && p >= ReloadBeats[reloadCue])
        {
            var clip = reloadCue == 0 ? reload.ReloadOut : reloadCue == 1 ? reload.ReloadIn : reload.ReloadBolt;
            GunAudio.Play(clip, local, at, local ? 0.55f : 0.8f, 22f, reload.ReloadPitch);
            reloadCue++;
        }
    }

    private static readonly float[] ReloadBeats = { 0.12f, 0.6f, 0.8f };

    // ─── Spray ────────────────────────────────────────────────────────────────

    private const int   SprayGrace  = 2;      // Shots of a spray that stay as accurate as the first
    private const float SprayGrowth = 2.5f;   // × each gun's bloom per shot after that
    private const float SprayCap    = 2f;     // × each gun's bloom cap
    private int     sprayShots;
    private Vector2 sprayDrift;

    // Throws a shot off by the spray's bloom: round the wandering aim point, mostly toward the outside of the cone
    private Vector3 SprayDirection(Vector3 dir, Transform view, float bloomDegrees)
    {
        if (bloomDegrees <= 0.01f) return dir;
        float size = Mathf.Tan(bloomDegrees * Mathf.Deg2Rad);
        Vector2 jitter = Random.insideUnitCircle.normalized * Mathf.Pow(Random.value, 0.4f);   // Leans to the rim
        Vector2 offset = (sprayDrift * 0.55f + jitter * 0.6f) * size;
        return (dir + view.right * offset.x + view.up * offset.y).normalized;
    }

    private static Vector3 Spread(Transform view, float degrees)
    {
        if (degrees <= 0f) return view.forward;
        Vector2 offset = Random.insideUnitCircle * Mathf.Tan(degrees * Mathf.Deg2Rad);
        return (view.forward + view.right * offset.x + view.up * offset.y).normalized;
    }

    // The nearest thing the bullet meets, skipping the shooter's own colliders
    private Vector3 Trace(Vector3 origin, Vector3 dir, float range, out Player target, out bool head)
    {
        target = null;
        head   = false;
        lastDummy = null;
        int count = Physics.RaycastNonAlloc(origin, dir, hits, range, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

        float best = float.MaxValue;
        int   hitIndex = -1;
        for (int i = 0; i < count; i++)
        {
            if (hits[i].distance >= best) continue;
            var hitPlayer = hits[i].collider.GetComponentInParent<Player>();
            if (hitPlayer == player) continue;
            if (hitPlayer != null && !CanHurt(hitPlayer)) continue; // Ghosts and teammates: the shot passes through
            if (Wallbang && hitPlayer == null) continue;            // Wallbang: straight through the level
            best = hits[i].distance;
            hitIndex = i;
        }
        // The head sticks out of the capsule a little at the sides: a ray that clips it there (before whatever it
        // hit) is a headshot on that player, not a miss
        Player grazed = null;
        if (hitIndex < 0 || hits[hitIndex].collider.GetComponentInParent<Player>() == null)
        {
            float limit = hitIndex >= 0 ? best : range;
            foreach (var p in Player.All)
            {
                if (p == null || p == player || p.IsDownAfterTag || !CanHurt(p)) continue;
                if (!p.HitsHead(origin, dir, limit)) continue;
                float along = Vector3.Dot(p.HeadCentre - origin, dir);
                if (along < limit) { limit = along; grazed = p; }
            }
        }
        if (grazed != null && RiotShield.Blocks(grazed, dir)) return BlockedBy(grazed, dir, out target, out head);
        if (grazed != null)
        {
            lastTraceHit = true;
            lastShootable = null;
            lastTraceNormal = -dir;
            target = grazed;
            head = true;
            return origin + dir * Vector3.Dot(grazed.HeadCentre - origin, dir);
        }

        // Small traps with only trigger colliders (Ice Trap, Mouse Trap, the Trip Wire's box on the wall): a shot
        // passing within their hit radius (before anything else) hits them. The trip wire's line itself doesn't count
        {
            float limit = hitIndex >= 0 ? best : range;
            Shootable pointHit = null;
            float pointAt = limit;
            foreach (var shootable in Shootable.ByDistance)
            {
                if (shootable == null) continue;
                Vector3 c = shootable.Centre;
                float along = Vector3.Dot(c - origin, dir);
                if (along < 0f || along > pointAt) continue;
                if ((origin + dir * along - c).magnitude > shootable.hitRadius) continue;
                pointAt = along; pointHit = shootable;
            }
            if (pointHit != null)
            {
                lastTraceHit = true;
                lastShootable = pointHit;
                lastTraceNormal = -dir;
                return origin + dir * pointAt;
            }
        }

        lastTraceHit = hitIndex >= 0;
        lastShootable = null;
        if (hitIndex < 0) return origin + dir * range;
        if (hits[hitIndex].collider.GetComponentInParent<Player>() == null)
            lastShootable = hits[hitIndex].collider.GetComponentInParent<Shootable>();
        if (hits[hitIndex].collider.GetComponentInParent<Player>() == null)
            lastDummy = hits[hitIndex].collider.GetComponentInParent<TrainingDummy>();
        lastTraceNormal = hits[hitIndex].normal;

        var hit = hits[hitIndex];
        var other = hit.collider.GetComponentInParent<Player>();
        if (other != null && !other.IsDownAfterTag && RiotShield.Blocks(other, dir)) return BlockedBy(other, dir, out target, out head);
        if (other != null && !other.IsDownAfterTag)
        {
            target = other;
            // The head is a ball round the Head bone (the top half of a penguin), not a slice of the capsule
            head = other.HitsHead(origin, dir, hit.distance + other.BodyDepth);
        }
        return hit.point;
    }

    // A Riot Shield took the shot: it stops on the shield's face, like a wall
    private Vector3 BlockedBy(Player shielded, Vector3 dir, out Player target, out bool head)
    {
        target = null;
        head = false;
        lastTraceHit = true;
        lastShootable = null;
        lastDummy = null;
        lastTraceNormal = -dir;
        Vector3 face = RiotShield.FacePoint(shielded);
        // A clang off the shield (a recorded Sfx/Abilities/RiotShield_Hit wins)
        if (!RecordedAudio.PlayAbility("RiotShield", "Hit", face, false, 0.9f, 40f)) Sfx.At(SfxKind.Hit, face, 0.8f, 40f, 1.9f);
        return face;
    }

    // The point on segment a-b nearest the line through origin along dir
    private static Vector3 ClosestOnSegment(Vector3 a, Vector3 b, Vector3 origin, Vector3 dir)
    {
        Vector3 u = b - a, w = a - origin;
        float uu = Vector3.Dot(u, u), ud = Vector3.Dot(u, dir), uw = Vector3.Dot(u, w), dw = Vector3.Dot(dir, w);
        float denom = uu - ud * ud;
        float s = denom > 1e-6f ? Mathf.Clamp01((ud * dw - uw) / denom) : 0f;
        return a + u * s;
    }

    [PunRPC]
    private void RPC_Boom(Vector3 at)
    {
        Fx.Explosion(at, 2.5f);
        WorldFx.Explode(at, 3.5f, 14f, default, 1f, sourceActor: player.ActorNumber);
    }

    // Ghosts have no hitbox; the mode decides friendly fire
    private bool CanHurt(Player target)
    {
        if (target.Role == PlayerRole.Ghost) return false;
        var mode = GameModeManager.Instance != null ? GameModeManager.Instance.Mode : null;
        return mode == null || mode.CanDamage(player.Role, target.Role);
    }

    private PlayerEmotes emotes;

    // ─── Effects on other screens ─────────────────────────────────────────────

    [PunRPC]
    private void RPC_ShotFx(Vector3 end, int pellets)
    {
        if (emotes != null || TryGetComponent(out emotes)) emotes.Interrupt();
        if (Killcam.Instance != null) Killcam.Instance.RecordShot(player.ActorNumber, end);
        Highlights.RecordShot(player.ActorNumber, end);
        if (Killcam.IsPlaying) return; // The killcam replays the killer's shots itself

        var model = WorldModel(Current != null ? Current.Id : null);
        if (model != null) model.Kick();

        Minimap.NoteShot(player);

        Vector3 from = Muzzle(false).position;
        if (Current != null) ShotSound(Current, from, local: false);
        else Fx.Shot(null, from, local: false);
        if (Vector3.Distance(from, end) < (Current != null ? Current.Range : 150f) - 1f) Fx.Impact(end, from, false);
        GunFx.Tracer(from, end);
        for (int i = 1; i < pellets; i++)
            GunFx.Tracer(from, end + Random.insideUnitSphere * Vector3.Distance(from, end) * 0.05f);
        GunFx.Flash(from);
    }

    // ─── Models ───────────────────────────────────────────────────────────────

    /// <summary>Muzzle of the gun in hand: the first-person model (owner's view) or the third-person one.</summary>
    public Transform Muzzle(bool firstPerson)
    {
        string id = firstPerson && killcamGun != null ? killcamGun : Current != null ? Current.Id : null;
        var gun = GunCatalog.Find(id);
        if (gun != null && gun.Model != null)
        {
            var model = firstPerson ? ViewModel(id) : WorldModel(id);
            if (model != null)
            {
                var tip = model.transform.Find("GunTip");
                return tip != null ? tip : model.transform;
            }
        }
        var pistolTip = player.Animation != null ? player.Animation.GunTip(firstPerson) : null;
        return pistolTip != null ? pistolTip : transform;
    }

    // Owner: the gun under the camera (the killer's gun during their killcam)
    private void UpdateFirstPerson()
    {
        // Watching a Spy Camera moves the main camera onto it: the first-person gun mustn't come along
        bool watchingCamera = killcamGun == null && PlayerCam.Local != null && PlayerCam.Local.HasViewOverride;
        bool alive = GunsActive && Current != null && !player.IsCaught && !watchingCamera && !Stowed;
        string id  = killcamGun ?? (alive ? Current.Id : null);
        var gun    = GunCatalog.Find(id);

        if (player.Animation != null) player.Animation.ForceFirstPersonGun = killcamGun != null && gun != null && gun.Model == null;

        bool scopedIn = killcamGun == null && Scoped && Current != null && Current.ScopeLens;   // A light zoom keeps the gun
        foreach (var pair in viewModels)
            if (pair.Value != null) pair.Value.SetActive(gun != null && pair.Key == gun.Id && !scopedIn);

        var model = ViewModel(id);
        if (model != null)
        {
            PlaceInHand(gun, model, killcamGun == null);
            var arms = FirstPersonArms.Current;
            bool ownReload = arms != null && gun != null && arms.PlayingOwnReload(gun.Id);   // The arms' clip moves it
            bool inHand = killcamGun == null && arms != null && gun != null && arms.GunSocket(gun.Id) != null;
            model.Drawing = killcamGun != null || inHand ? 1f : DrawProgress;   // In the flipper the draw clip moves it
            model.Apply(killcamGun != null || ownReload ? -1f : ReloadProgress);
        }
        FirstPersonModel = model != null && model.gameObject.activeInHierarchy ? model.transform : null;
    }

    /// <summary>Owner: the gun model in first person right now (null when none is shown).</summary>
    public Transform FirstPersonModel { get; private set; }

    // A gun with a socket on the first-person arms (Gun_{id} under Hand_R, from Blender) is held there, drawn with the
    // arms; otherwise (or in the killcam) it floats under the camera where it always has
    private void PlaceInHand(GunInfo gun, GunViewModel model, bool mine)
    {
        if (gun == null || gun.Model == null || !viewModels.TryGetValue(gun.Id, out var go) || go == null) return;
        var arms = FirstPersonArms.Current;
        var socket = mine && arms != null ? arms.GunSocket(gun.Id) : null;
        var cam = PlayerCam.Local != null ? PlayerCam.Local.Camera : null;
        Transform want = socket != null ? socket : cam != null ? cam.transform : null;
        if (want == null || go.transform.parent == want) return;
        go.transform.SetParent(want, false);
        if (socket != null)
        {
            go.transform.SetLocalPositionAndRotation(Vector3.zero, FirstPersonArms.SocketRotation);
            go.transform.localScale = Vector3.one * gun.ViewLength / Mathf.Max(0.01f, socket.lossyScale.x);   // Its usual first-person size
            FirstPersonArms.SetLayer(go.transform);
        }
        else
        {
            go.transform.SetLocalPositionAndRotation(gun.ViewOffset, Quaternion.identity);
            go.transform.localScale = Vector3.one * gun.ViewLength;
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 0;
        }
        model.Capture();
    }

    // Others: the gun in the right hand
    private void UpdateThirdPerson()
    {
        bool shown = GunsActive && Current != null && !player.IsDownAfterTag && !player.IsCaught && !Stowed;
        string id  = shown ? Current.Id : null;
        foreach (var pair in worldModels)
            if (pair.Value != null) pair.Value.SetActive(pair.Key == id && !Killcam.IsPlaying);

        var model = WorldModel(id);
        if (model == null) return;

        // Custom guns sit in the hand (where the built-in pistol would be), pointing where the player looks
        var gun = Current;
        if (gun.Model != null)
        {
            var hand = player.Animation != null ? player.Animation.ThirdPersonPistol : null;
            float pitch = player.Animation != null ? player.Animation.LookPitch : 0f;
            Quaternion aim = transform.rotation * Quaternion.Euler(pitch, 0f, 0f); // Body rotation: follows Free Spin flips
            Vector3 grip = hand != null ? hand.transform.position : transform.position + transform.rotation * (Vector3.up * player.EyeHeight * 0.75f);
            model.SetBase(grip + aim * Vector3.forward * (gun.WorldLength * 0.15f), aim);
        }
        model.Apply(ReloadProgress);
    }

    private GunViewModel ViewModel(string id)
    {
        var gun = GunCatalog.Find(id);
        if (gun == null) return null;
        if (gun.Model == null)
        {
            var pistol = player.Animation != null ? player.Animation.FirstPersonPistol : null;
            if (pistol == null) return null;
            if (pistolView == null && !pistol.TryGetComponent(out pistolView)) pistolView = pistol.AddComponent<GunViewModel>();
            return pistolView;
        }

        if (!viewModels.TryGetValue(id, out var go) || go == null)
        {
            var cam = PlayerCam.Local != null ? PlayerCam.Local.Camera : null;
            var prefab = Resources.Load<GameObject>(gun.Model);
            if (cam == null || prefab == null) return null;
            go = Instantiate(prefab, cam.transform);
            go.name = $"{gun.Id} (view)";
            go.transform.SetLocalPositionAndRotation(gun.ViewOffset, Quaternion.identity);
            go.transform.localScale = Vector3.one * gun.ViewLength;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            go.AddComponent<GunViewModel>().Capture();
            viewModels[id] = go;
        }
        return go.GetComponent<GunViewModel>();
    }

    private GunViewModel WorldModel(string id)
    {
        var gun = GunCatalog.Find(id);
        if (gun == null) return null;
        if (gun.Model == null)
        {
            var pistol = player.Animation != null ? player.Animation.ThirdPersonPistol : null;
            if (pistol == null) return null;
            if (pistolWorld == null)
            {
                if (!pistol.TryGetComponent(out pistolWorld)) pistolWorld = pistol.AddComponent<GunViewModel>();
                pistolWorld.Capture();
            }
            return pistolWorld;
        }

        if (!worldModels.TryGetValue(id, out var go) || go == null)
        {
            var prefab = Resources.Load<GameObject>(gun.Model);
            if (prefab == null) return null;
            go = Instantiate(prefab);
            go.name = $"{gun.Id} ({player.DisplayName})";
            go.transform.localScale = Vector3.one * gun.WorldLength;
            go.AddComponent<GunViewModel>().Capture();
            worldModels[id] = go;
        }
        return go.GetComponent<GunViewModel>();
    }
}
