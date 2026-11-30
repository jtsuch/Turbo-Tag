using System;
using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;
using PhotonPlayer = Photon.Realtime.Player;

/// <summary>One kill, as announced to everyone (kill feed, killcam).</summary>
public readonly struct KillInfo
{
    public readonly int    Killer;       // Actor number; the victim themself for a self destruction
    public readonly int    Victim;
    public readonly string Weapon;       // GunCatalog id ("" for a fall)
    public readonly bool   Headshot;
    public readonly bool   SelfDestruct; // Fell off the map

    /// <summary>Weapon prefix for a fall right after an enemy's push ("knock:Honk"): a knock-off, credited to them.</summary>
    public const string KnockPrefix = "knock:";

    public bool   IsKnockOff  => Weapon != null && Weapon.StartsWith(KnockPrefix);
    public string KnockedWith => IsKnockOff ? Weapon.Substring(KnockPrefix.Length) : "";

    public KillInfo(int killer, int victim, string weapon, bool headshot, bool selfDestruct)
    {
        Killer = killer; Victim = victim; Weapon = weapon; Headshot = headshot; SelfDestruct = selfDestruct;
    }
}

/// <summary>
/// Scene-level gun-mode plumbing, added next to GameModeManager when the mode <see cref="GameMode.UsesGuns"/>.
///   - Deaths: the victim's client reports its own death (PlayerHealth at 0 hp, or a fall); the master scores it
///     (<see cref="GameMode.OnPlayerKilled"/>), announces it (<see cref="Killed"/>: kill feed, killcam), drops a
///     health pack where a shot player died, and runs the normal tag flow (ragdoll, caught view, respawn).
///   - Health drops: master-owned ids; the first player to touch one (and asked the master) gets full health.
///   - Local loop: full health and the gun picker on every spawn; the combat HUD and the killcam.
/// RPCs go through the GameModeManager's scene PhotonView (same GameObject).
/// </summary>
[RequireComponent(typeof(PhotonView))]
public class CombatManager : MonoBehaviourPun
{
    // ─── Singleton ────────────────────────────────────────────────────────────
    private static CombatManager _instance;
    public static CombatManager Instance => _instance;

    /// <summary>Every client: a player died.</summary>
    public event Action<KillInfo> Killed;

    private const float PickupRadius   = 1.6f;
    private const float PickupLifetime = 30f;
    private const float DeathDedupe    = 1f;

    // Local
    private bool  deathReported;
    private Player subscribed;
    private float  lastPickupRequest;
    private readonly Dictionary<int, HealthPickup> pickups = new();

    // Master
    private int nextPickupId = 1;
    private readonly Dictionary<int, float> livePickups = new(); // id → expiry (Time.time)
    private readonly Dictionary<int, float> lastDeath   = new(); // actor → Time.time

    // ─── Unity Lifecycle ──────────────────────────────────────────────────────

    private void Awake()
    {
        _instance = this;
        if (!TryGetComponent(out Killcam _)) gameObject.AddComponent<Killcam>();
        CombatHud.Create();
        CombatFeedback.Create(); // Kill confirms, streaks, low health, hit direction
    }

    private void OnEnable()
    {
        Player.LocalPlayerSpawned += HandleLocalSpawned;
        if (GameModeManager.Instance != null)
        {
            GameModeManager.Instance.PhaseChanged += HandlePhaseChanged;
            GameModeManager.Instance.RoleChanged  += HandleRoleChanged;
        }
    }

    private void OnDisable()
    {
        Player.LocalPlayerSpawned -= HandleLocalSpawned;
        if (GameModeManager.Instance != null)
        {
            GameModeManager.Instance.PhaseChanged -= HandlePhaseChanged;
            GameModeManager.Instance.RoleChanged  -= HandleRoleChanged;
        }
        if (subscribed != null)
        {
            subscribed.Respawned -= HandleLocalRespawned;
            subscribed.Caught    -= HandleLocalCaught;
        }
    }

    private void OnDestroy()
    {
        if (_instance == this) _instance = null;
    }

    private void Update()
    {
        // The local player may have spawned before this component existed
        if (subscribed == null && Player.Local != null) HandleLocalSpawned(Player.Local);

        UpdatePickups();
        FlushDamage();
        ResendLostDeathReport();
        AdoptPickupsIfNewMaster();
        if (PhotonNetwork.IsMasterClient) ExpirePickups();
    }

    // ─── Local spawn loop ─────────────────────────────────────────────────────

    private void HandleLocalSpawned(Player local)
    {
        if (subscribed == local) return;
        subscribed = local;
        local.Respawned += HandleLocalRespawned;
        local.Caught    += HandleLocalCaught;
        local.Health.Refill();
        if (Loadout.Instance != null) Loadout.Instance.OnSpawn();
    }

    // A role change can change the gun (Hunter: a hider turned ghost, a new hunter)
    private void HandleRoleChanged(Photon.Realtime.Player who, PlayerRole role)
    {
        if (who == null || !who.IsLocal || Player.Local == null || Player.Local.IsCaught) return;
        var mode = GameModeManager.Instance != null ? GameModeManager.Instance.Mode : null;
        if (mode != null && mode.FixedGun(role) != null && Loadout.Instance != null) Loadout.Instance.OnSpawn();
    }

    private void HandleLocalCaught()
    {
        if (Loadout.Instance != null) Loadout.Instance.OnCaught();
        else if (Player.Local != null) Player.Local.Gun.Equip(null);
    }

    private void HandleLocalRespawned()
    {
        deathReported = false;
        if (Player.Local == null) return;
        Player.Local.Health.Refill();
        if (Loadout.Instance != null) Loadout.Instance.OnSpawn();
    }

    private void HandlePhaseChanged(MatchPhase phase)
    {
        // New match: everyone starts full and picks again (the mode respawns them at a spawn point)
        if (phase != MatchPhase.Countdown || Player.Local == null) return;
        deathReported = false;
        Player.Local.Health.Refill();
        if (Loadout.Instance != null) Loadout.Instance.OnSpawn();
    }

    // ─── Deaths ───────────────────────────────────────────────────────────────

    /// <summary>How long after an enemy's push a fall still counts as their knock-off.</summary>
    public const float KnockOffWindow = 6f;

    /// <summary>
    /// Local player: fell off the map. Within <see cref="KnockOffWindow"/> s of a push from someone the mode lets
    /// hurt us, it's their kill (a knock-off, no fall penalty); otherwise a self destruction.
    /// </summary>
    public void ReportFall() => ReportFall(Player.Local);

    /// <summary>A penguin this client runs fell off the map (the local player, or one of the host's bots).</summary>
    public void ReportFall(Player who)
    {
        var mode  = GameModeManager.Instance != null ? GameModeManager.Instance.Mode : null;
        if (who != null && who.TryGetPusher(KnockOffWindow, out int by, out string cause))
        {
            var pusher = Participants.Find(by);
            if (pusher != null && (mode == null || mode.CanDamage(PlayerRoles.Get(pusher), who.Role)))
            {
                ReportDeath(who, by, KillInfo.KnockPrefix + cause, false);
                return;
            }
        }
        ReportDeath(who, -1, "", false);
    }

    /// <summary>Local player died (<paramref name="killerActor"/> -1 for a fall). Sent once per life.</summary>
    public void ReportLocalDeath(int killerActor, string weapon, bool headshot, int[] assists = null) =>
        ReportDeath(Player.Local, killerActor, weapon, headshot, assists);

    // The host's bots: who has reported this life's death (cleared on their respawn)
    private readonly HashSet<int> botDeaths = new();

    /// <summary>Host: a bot is back (its next death counts).</summary>
    public void BotRespawned(int actor) => botDeaths.Remove(actor);

    /// <summary>A penguin this client runs died (<paramref name="killerActor"/> -1 for a fall). Sent once per life.</summary>
    public void ReportDeath(Player who, int killerActor, string weapon, bool headshot, int[] assists = null)
    {
        if (who == null || who.IsCaught || !who.IsLocal) return;
        if (who.IsBot)
        {
            if (!botDeaths.Add(who.ActorNumber)) return;
            photonView.RPC(nameof(RPC_ReportDeath), RpcTarget.MasterClient, killerActor, weapon ?? "", headshot,
                assists ?? System.Array.Empty<int>(), who.transform.position, who.ActorNumber);
            return;
        }
        if (deathReported) return;
        deathReported = true;
        deathReportedAt = Time.time;
        lastReport = (killerActor, weapon ?? "", headshot, assists ?? System.Array.Empty<int>());
        photonView.RPC(nameof(RPC_ReportDeath), RpcTarget.MasterClient, killerActor, weapon ?? "", headshot, lastReport.assists, who.transform.position, who.ActorNumber);
    }

    // ─── Damage dealt: the victim's client batches what it took per attacker and sends it to the master ───

    private readonly Dictionary<int, float> pendingDamage = new();
    private float nextDamageFlush;

    /// <summary>Victim's owner: <paramref name="attacker"/> took <paramref name="amount"/> health off us.</summary>
    public void NoteDamage(int attacker, float amount)
    {
        if (amount <= 0f) return;
        pendingDamage.TryGetValue(attacker, out float sum);
        pendingDamage[attacker] = sum + amount;
    }

    private void FlushDamage()
    {
        if (pendingDamage.Count == 0 || Time.time < nextDamageFlush) return;
        nextDamageFlush = Time.time + 1f;
        var actors = new int[pendingDamage.Count];
        var amounts = new float[pendingDamage.Count];
        int i = 0;
        foreach (var pair in pendingDamage) { actors[i] = pair.Key; amounts[i] = pair.Value; i++; }
        pendingDamage.Clear();
        photonView.RPC(nameof(RPC_DamageDealt), RpcTarget.MasterClient, actors, amounts);
    }

    [PunRPC]
    private void RPC_DamageDealt(int[] actors, float[] amounts)
    {
        if (!PhotonNetwork.IsMasterClient || actors == null || amounts == null) return;
        for (int i = 0; i < actors.Length && i < amounts.Length; i++)
        {
            var p = Participants.Find(actors[i]);
            if (p != null) Tally(p, PlayerKeys.StatDamage, amounts[i]);
        }
    }

    // Master: adds to a stat from its own running total, so two adds before Photon echoes the first don't lose one
    private readonly Dictionary<(int, string), float> tallies = new();

    private void Tally(PhotonPlayer player, string key, float amount)
    {
        tallies.TryGetValue((player.ActorNumber, key), out float known);
        float total = Mathf.Max(known, MatchStats.Get(player, key)) + amount;
        tallies[(player.ActorNumber, key)] = total;
        NetProps.SetPlayer(player, key, total);
    }

    // A death report lost on the way (the host left as it was sent) would leave this player alive at 0 health
    // and unkillable: if no tag has come back after a few seconds, report it again.
    private float deathReportedAt;
    private (int killer, string weapon, bool headshot, int[] assists) lastReport;

    private void ResendLostDeathReport()
    {
        var local = Player.Local;
        if (!deathReported || local == null || local.IsCaught || Time.time - deathReportedAt < 3f) return;
        deathReportedAt = Time.time;
        photonView.RPC(nameof(RPC_ReportDeath), RpcTarget.MasterClient, lastReport.killer, lastReport.weapon, lastReport.headshot, lastReport.assists, local.transform.position, local.ActorNumber);
    }

    // A new host doesn't know the old host's health packs: it takes over every pack still on the ground
    private bool wasMaster;

    private void AdoptPickupsIfNewMaster()
    {
        bool master = PhotonNetwork.IsMasterClient;
        if (master && !wasMaster)
            foreach (var pair in pickups)
                if (pair.Value != null && !livePickups.ContainsKey(pair.Key))
                {
                    livePickups[pair.Key] = Time.time + PickupLifetime;
                    nextPickupId = Mathf.Max(nextPickupId, pair.Key + 1);
                }
        wasMaster = master;
    }

    [PunRPC]
    private void RPC_ReportDeath(int killerActor, string weapon, bool headshot, int[] assists, Vector3 position, int victimActor, PhotonMessageInfo info)
    {
        var manager = GameModeManager.Instance;
        if (!PhotonNetwork.IsMasterClient || manager == null || manager.Mode == null) return;

        // A bot's death is reported by the host, who runs it
        PhotonPlayer victim = BotRoster.IsBotActor(victimActor)
            ? (info.Sender != null && info.Sender.IsMasterClient ? Participants.Find(victimActor) : null)
            : info.Sender;
        if (victim == null) return;
        if (lastDeath.TryGetValue(victim.ActorNumber, out float at) && Time.time - at < DeathDedupe) return;
        lastDeath[victim.ActorNumber] = Time.time;

        PhotonPlayer killer = killerActor >= 0 ? Participants.Find(killerActor) : null;
        // Shot by someone who has since left: still a death, but not a self destruction (no fall penalty)
        bool killerLeft   = killerActor >= 0 && killer == null;
        if (killerLeft) killer = victim;
        bool selfDestruct = killer == null || killer == victim;
        bool live = manager.Phase == MatchPhase.Active && !manager.Clock.IsExpired;

        if (live && !killerLeft) manager.Mode.OnPlayerKilled(victim, selfDestruct ? null : killer, weapon, headshot);
        if (live && !selfDestruct && weapon.StartsWith(KillInfo.KnockPrefix)) MatchStats.Add(killer, PlayerKeys.StatKnockOffs);
        if (live && !selfDestruct && !killerLeft)
            Highlights.OfferKill(killer.ActorNumber, victim.ActorNumber, headshot, weapon.StartsWith(KillInfo.KnockPrefix));
        // Assists: everyone else who hurt the victim in the last few seconds (not the killer, not the victim)
        if (live && assists != null)
            foreach (int actor in assists)
            {
                var helper = Participants.Find(actor);
                if (helper != null && helper != victim && helper != killer) Tally(helper, PlayerKeys.StatAssists, 1f);
            }

        photonView.RPC(nameof(RPC_Killed), RpcTarget.All,
            selfDestruct ? victim.ActorNumber : killer.ActorNumber, victim.ActorNumber, weapon, headshot, selfDestruct);

        if (live && !selfDestruct && MatchRules.HealthDrops && manager.Mode.AllowsHealthDrops) DropHealth(position);

        manager.BroadcastTag(selfDestruct ? victim : killer, victim);
    }

    [PunRPC]
    private void RPC_Killed(int killer, int victim, string weapon, bool headshot, bool selfDestruct)
    {
        // Shot dead: watch it from the killer's eyes (the tag that follows starts the respawn wait)
        bool mine = victim == PhotonNetwork.LocalPlayer.ActorNumber;
        if (!selfDestruct && killer == PhotonNetwork.LocalPlayer.ActorNumber && !mine) Sfx.Here(SfxKind.Kill, 0.9f);
        if (mine && !selfDestruct && MatchRules.Killcam && Killcam.Instance != null)
        {
            var room  = PhotonNetwork.CurrentRoom;
            var who   = Participants.Find(killer);
            string by = who != null && !string.IsNullOrEmpty(who.NickName) ? who.NickName : $"Player {killer}";
            string gun = weapon.StartsWith(KillInfo.KnockPrefix)
                ? "knocked off" + (weapon.Length > KillInfo.KnockPrefix.Length ? $" with {AbilityCatalog.DisplayName(weapon.Substring(KillInfo.KnockPrefix.Length))}" : "")
                : GunCatalog.Find(weapon)?.Name ?? "";
            Killcam.Instance.Play(killer, $"Eliminated by <color=#FF8C1A>{by}</color>  ·  {gun}{(headshot ? "  ·  headshot" : "")}");
        }

        var info = new KillInfo(killer, victim, weapon, headshot, selfDestruct);
        KillStreaks.Record(info); // Before the event: the HUD reads streaks while handling it
        Killed?.Invoke(info);
    }

    // ─── Health drops ─────────────────────────────────────────────────────────

    // Master: a pack on the ground under where the player died (none if they died over the void)
    private void DropHealth(Vector3 position)
    {
        if (!Physics.Raycast(position + Vector3.up, Vector3.down, out RaycastHit hit, 30f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            return;

        int id = nextPickupId++;
        livePickups[id] = Time.time + PickupLifetime;
        photonView.RPC(nameof(RPC_SpawnPickup), RpcTarget.All, id, hit.point);
    }

    private void ExpirePickups()
    {
        if (livePickups.Count == 0) return;
        List<int> expired = null;
        foreach (var pair in livePickups)
            if (Time.time >= pair.Value) (expired ??= new List<int>()).Add(pair.Key);
        if (expired == null) return;
        foreach (int id in expired)
        {
            livePickups.Remove(id);
            photonView.RPC(nameof(RPC_RemovePickup), RpcTarget.All, id, -1);
        }
    }

    [PunRPC]
    private void RPC_SpawnPickup(int id, Vector3 position)
    {
        if (!pickups.ContainsKey(id)) pickups[id] = HealthPickup.Create(position);
    }

    // Local: touching a pack asks the master for it (at full health too: anyone can deny it to others)
    private void UpdatePickups()
    {
        var local = Player.Local;
        if (local == null || local.IsCaught || pickups.Count == 0) return;
        if (Time.time - lastPickupRequest < 0.3f) return;

        Vector3 body = local.transform.position + Vector3.up * 0.9f;
        foreach (var pair in pickups)
        {
            if (pair.Value == null || Vector3.Distance(body, pair.Value.transform.position) > PickupRadius) continue;
            lastPickupRequest = Time.time;
            photonView.RPC(nameof(RPC_RequestPickup), RpcTarget.MasterClient, pair.Key);
            return;
        }
    }

    [PunRPC]
    private void RPC_RequestPickup(int id, PhotonMessageInfo info)
    {
        if (!PhotonNetwork.IsMasterClient || info.Sender == null || !livePickups.Remove(id)) return;
        photonView.RPC(nameof(RPC_RemovePickup), RpcTarget.All, id, info.Sender.ActorNumber);
    }

    [PunRPC]
    private void RPC_RemovePickup(int id, int takenBy)
    {
        if (pickups.TryGetValue(id, out var pickup))
        {
            if (pickup != null && takenBy > 0)
                Fx.Heal(pickup.transform.position, takenBy == PhotonNetwork.LocalPlayer.ActorNumber);
            if (pickup != null) Destroy(pickup.gameObject);
            pickups.Remove(id);
        }
        if (takenBy == PhotonNetwork.LocalPlayer.ActorNumber && Player.Local != null)
        {
            Player.Local.Health.Refill();
            CombatHud.Healed();
        }
    }
}
