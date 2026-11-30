using System;
using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;
using Hashtable    = ExitGames.Client.Photon.Hashtable;
using PhotonPlayer = Photon.Realtime.Player;

/// <summary>
/// Owns every Ability component on a player. Equips the owner's loadout (enabling only those
/// abilities, on every client so their visuals run remotely), routes input from InputHandler,
/// enforces "one aim/place ability at a time", and manages cheat-mode extra key bindings.
/// Also hosts the single set of ability RPC endpoints for the player, avoiding PUN's
/// "method found N times" error when several abilities share a base class.
/// Attach to: ThePlayer prefab root.
/// </summary>
[RequireComponent(typeof(PhotonView))]
public class AbilityHandler : MonoBehaviourPunCallbacks
{
    public event Action LoadoutChanged;

    private readonly Dictionary<string, Ability>  byId           = new();
    private readonly Ability[]                    equipped       = new Ability[4];
    private readonly Dictionary<string, KeyCode>  customBindings = new();
    private readonly HashSet<string>              cheatAbilities = new();
    private Ability active;

    public IEnumerable<Ability>                  All            => byId.Values;
    public IReadOnlyDictionary<string, KeyCode>  CustomBindings => customBindings;

    public Ability GetEquipped(AbilitySlot slot) => equipped[(int)slot];

    public Ability Find(string id) =>
        id != null && byId.TryGetValue(id, out var ability) ? ability : null;

    public bool IsEquipped(Ability ability) => Array.IndexOf(equipped, ability) >= 0;

    // ─── Scoreboard: abilities used ───────────────────────────────────────────
    private int   usesThisMatch;
    private bool  usesDirty;
    private float nextUsesWrite;
    private const float UsesWriteInterval = 0.5f;

    /// <summary>
    /// Owner: an ability was used. The total goes to this player's stats a few times a second, and every
    /// screen plays the ability's sound and burst on this player (<see cref="Fx.Ability"/>).
    /// </summary>
    /// <summary>Owner: the local player used an ability (Search &amp; Destroy: it cancels a plant or defuse).</summary>
    // Whose abilities these are: the person at this screen, or one of the host's bots (its own properties)
    private Player Self => self != null ? self : self = GetComponent<Player>();
    private Photon.Realtime.Player Owner => Self != null ? Self.Owner : photonView.Owner;
    private bool IsHuman => photonView.IsMine && (Self == null || !Self.IsBot);

    /// <summary>Re-reads the loadout (a bot's is set by the host; bots get no property callbacks).</summary>
    public void ReapplyLoadout() => ApplyLoadout();

    public static event System.Action LocalUsed;

    public void CountUse(string abilityId)
    {
        if (IsHuman) LocalUsed?.Invoke();
        if (photonView.IsMine && TryGetComponent(out Player attacker)) attacker.EndSpawnProtectionNow(); // Attacking ends it
        usesThisMatch++;
        usesDirty = true;
        var used = Find(abilityId);
        // The local view: the flipper gestures for the slot (not for the grapples and Leaf Blower, whose left-hand
        // tool already shows in view)
        if (IsHuman && used != null && used.GestureOnUse && !used.ShowsGrappleGun && !(used is GrappleAbility) && !(used is LeafBlower))
        {
            float gesture = FirstPersonArms.For(GetComponent<Player>())?.Play(used) ?? 0f;
            // Quick, throw and trap uses: the right arm lifts the gun out of the way while the left one works, so it
            // can't fire until the gesture is over. Basic abilities leave the gun armed.
            if (used.Slot != AbilitySlot.Basic && TryGetComponent(out Player me) && me.Gun != null)
                me.Gun.HoldFire(Mathf.Max(gesture, 0.3f));
        }
        // A small camera beat on the user's screen: a flick up for a throw, a nudge for the rest (Dash, Teleport and
        // Bulldozer have their own bigger ones)
        if (IsHuman && used != null && PlayerCam.Local != null && !(used is Dash) && !(used is Teleport) && !(used is Bulldozer))
        {
            if (used.Slot == AbilitySlot.Throw) PlayerCam.Local.AddRecoil(0.6f);
            else if (used.Slot != AbilitySlot.Basic) PlayerCam.Local.AddShake(used.Slot == AbilitySlot.Quick ? 0.06f : 0.04f);
        }
        if (used == null || used.HasUseFx) photonView.RPC(nameof(RPC_AbilityFx), RpcTarget.All, abilityId);
        else photonView.RPC(nameof(RPC_AbilityFlick), RpcTarget.Others);
    }

    [PunRPC]
    private void RPC_AbilityFx(string abilityId)
    {
        if (!TryGetComponent(out Player player)) return;
        Fx.Ability(abilityId, player);
        if (player.Animation != null) player.Animation.FlickLeftArm();   // Everyone sees the flipper used
    }

    // An ability with no effect of its own: still a flick of the flipper on other screens
    [PunRPC]
    private void RPC_AbilityFlick()
    {
        if (TryGetComponent(out Player player) && player.Animation != null) player.Animation.FlickLeftArm();
    }

    private readonly bool[] slotBlocked = new bool[4];
    private Player self;

    // The mode's say on each equipped ability (GameMode.AllowsAbilityUse): one that becomes blocked while in use is
    // ended (Search & Destroy: taking the bomb out ends a movement ability; Keep Away: grabbing the disc ends a throw's
    // aim). Mode-specific rules live in the modes; this only asks
    private static bool ModeAllows(Player player, Ability ability)
    {
        var manager = GameModeManager.Instance;
        return manager == null || manager.Mode == null || player == null || manager.Mode.AllowsAbilityUse(player, ability);
    }

    private void WatchModeBlocks()
    {
        if (self == null && !TryGetComponent(out self)) return;
        for (int i = 0; i < equipped.Length; i++)
        {
            var a = equipped[i];
            bool blocked = a != null && !ModeAllows(self, a);
            if (blocked && !slotBlocked[i] && a.enabled)
            {
                a.Cancel();
                if (active == a) active = null;
            }
            slotBlocked[i] = blocked;
        }
    }

    // Modes without regeneration in a live round (Search & Destroy): every charge and meter full as it goes live
    private void OnPhaseChanged(MatchPhase phase)
    {
        var manager = GameModeManager.Instance;
        if (!photonView.IsMine || phase != MatchPhase.Active || manager == null || manager.Mode == null) return;
        if (manager.Mode.AbilitiesRegenerate(phase)) return;
        foreach (var a in byId.Values) a.RefillNow();
    }

    private void Update()
    {
        if (photonView.IsMine) WatchModeBlocks();
        if (!usesDirty || Time.time < nextUsesWrite || !photonView.IsMine) return;
        usesDirty     = false;
        nextUsesWrite = Time.time + UsesWriteInterval;
        NetProps.SetOwn(Owner, PlayerKeys.StatAbilitiesUsed, (float)usesThisMatch);
    }

    /// <summary>
    /// Every ability this player can use right now with its key: the starting abilities that have a key,
    /// then any extras bound in Cheats, in slot order. The HUD hotbar and timers show exactly this list.
    /// </summary>
    public List<(Ability ability, KeyCode key)> Usable()
    {
        var list = new List<(Ability, KeyCode)>();
        for (int i = 0; i < equipped.Length; i++)
        {
            KeyCode key = Keybinds.ForSlot((AbilitySlot)i);
            if (equipped[i] != null && key != KeyCode.None) list.Add((equipped[i], key)); // Unbound = unusable
        }

        var extras = new List<(Ability, KeyCode)>();
        foreach (var pair in customBindings)
        {
            var ability = Find(pair.Key);
            if (ability != null && !IsEquipped(ability)) extras.Add((ability, pair.Value));
        }
        extras.Sort((x, y) => x.Item1.Slot != y.Item1.Slot
            ? x.Item1.Slot.CompareTo(y.Item1.Slot)
            : string.CompareOrdinal(x.Item1.Id, y.Item1.Id));
        list.AddRange(extras);
        return list;
    }

    // ─── Unity Lifecycle ──────────────────────────────────────────────────────

    private void Awake()
    {
        foreach (var ability in GetComponents<Ability>())
        {
            if (!byId.ContainsKey(ability.Id)) byId.Add(ability.Id, ability);
            else Debug.LogWarning($"[AbilityHandler] Duplicate ability component '{ability.Id}' ignored.");
        }
    }

    private void Start()
    {
        if (IsHuman) Keybinds.ResetMatchBindings(); // Cheats key changes last one match
        if (IsHuman && MatchRules.CheatsEnabled) RestoreCustomBindings();
        if (IsHuman) Keybinds.AbilityKeyClaimed += ReleaseCustomBindingsUsing;
        if (photonView.IsMine && GameModeManager.Instance != null) GameModeManager.Instance.PhaseChanged += OnPhaseChanged;
        ApplyLoadout();
    }

    private void OnDestroy()
    {
        Keybinds.AbilityKeyClaimed -= ReleaseCustomBindingsUsing;
        if (GameModeManager.Instance != null) GameModeManager.Instance.PhaseChanged -= OnPhaseChanged;
    }

    // ─── Loadout ──────────────────────────────────────────────────────────────

    private void ApplyLoadout()
    {
        var loadout = AbilityLoadout.Of(Owner);
        for (int i = 0; i < equipped.Length; i++)
            equipped[i] = Find(loadout[(AbilitySlot)i]);

        cheatAbilities.Clear();
        foreach (var id in NetProps.Of(Owner, PlayerKeys.CheatAbilities, new string[0]))
            cheatAbilities.Add(id);

        RefreshEnabled();
        LoadoutChanged?.Invoke();
    }

    private void RefreshEnabled()
    {
        foreach (var ability in byId.Values)
        {
            bool shouldEnable = IsEquipped(ability) || cheatAbilities.Contains(ability.Id);
            if (ability.enabled != shouldEnable) ability.enabled = shouldEnable;
        }
        if (active != null && !active.enabled) active = null;
    }

    // ─── Input routing (local player) ─────────────────────────────────────────

    /// <summary>The local player pressed an ability that isn't ready (no charges, an empty meter).</summary>
    public static event System.Action<Ability> LocalDenied;

    public void Use(Ability ability, AbilityInputEvent inputEvent)
    {
        if (ability == null || !ability.enabled) return;
        // The mode may block starting it (the bomb in hand, the disc in hand: GameMode.AllowsAbilityUse)
        if (inputEvent == AbilityInputEvent.Down && (self != null || TryGetComponent(out self)) && !ModeAllows(self, ability)) return;

        // Starting a new aim/place ability cancels the one already in progress
        if (inputEvent == AbilityInputEvent.Down && ability.UsesActionKey
            && active != null && active != ability && active.IsAwaitingAction)
        {
            active.Cancel();
            active = null;
        }

        // Pressed with nothing left: the HUD shakes the card and buzzes (Nov 28)
        if (inputEvent == AbilityInputEvent.Down && IsHuman && !ability.IsAwaitingAction
            && (ability is BasicAbility basic ? basic.CurrentDuration <= 0.01f : !ability.IsReady))
            LocalDenied?.Invoke(ability);

        ability.HandleInput(inputEvent);

        if (ability.IsAwaitingAction)  active = ability;
        else if (active == ability)    active = null;
    }

    /// <summary>True while an aim/place ability waits for the Action key (guns don't fire then).</summary>
    public bool IsAwaitingAction => active != null && active.IsAwaitingAction;

    public void ConfirmDown()
    {
        if (active != null && active.IsAwaitingAction) active.OnActionDown();
    }

    public void ConfirmUp()
    {
        if (active == null || !active.IsAwaitingAction) return;
        active.OnActionUp();
        if (!active.IsAwaitingAction) active = null;
    }

    /// <summary>Ends every in-progress ability (pause, frozen, caught, teleport).</summary>
    public void CancelAll()
    {
        foreach (var ability in byId.Values)
            if (ability.enabled) ability.Cancel();
        active = null;
    }

    // ─── Cheat bindings (local player) ────────────────────────────────────────

    /// <summary>Binds an extra ability to a key. Requires cheats; <see cref="KeyCode.None"/> unbinds.</summary>
    public void SetCustomBinding(string id, KeyCode key)
    {
        if (!photonView.IsMine || Find(id) == null) return;
        if (key != KeyCode.None && !MatchRules.CheatsEnabled) return;

        if (key == KeyCode.None)
        {
            customBindings.Remove(id);
        }
        else
        {
            // A key drives one ability: other extras and any starting slot on this key let go
            foreach (var pair in new List<KeyValuePair<string, KeyCode>>(customBindings))
            {
                if (pair.Value != key || pair.Key == id) continue;
                customBindings.Remove(pair.Key);
                Keybinds.SetCustom(pair.Key, KeyCode.None);
            }
            Keybinds.ReleaseSlotsUsing(key);
            customBindings[id] = key;
        }

        Keybinds.SetCustom(id, key);
        PublishCheatAbilities();
    }

    /// <summary>Binds (or with <see cref="KeyCode.None"/> unbinds) a starting slot's key. Other uses of the key let go.</summary>
    public void SetSlotBinding(AbilitySlot slot, KeyCode key)
    {
        if (!photonView.IsMine) return;
        Keybinds.Set(Keybinds.SlotAction(slot), key, forMatch: true);
    }

    // A starting slot just took this key: cheat extras on it are dropped
    private void ReleaseCustomBindingsUsing(KeyCode key)
    {
        bool changed = false;
        foreach (var pair in new List<KeyValuePair<string, KeyCode>>(customBindings))
        {
            if (pair.Value != key) continue;
            customBindings.Remove(pair.Key);
            Keybinds.SetCustom(pair.Key, KeyCode.None);
            changed = true;
        }
        if (changed) PublishCheatAbilities();
    }

    // Brings back this match's extra bindings (after cheats are switched back on). A key drives one
    // ability: an extra on a starting slot's key, or one an earlier extra already took, is dropped.
    private void RestoreCustomBindings()
    {
        customBindings.Clear();
        var used = new HashSet<KeyCode>();
        foreach (AbilitySlot slot in Enum.GetValues(typeof(AbilitySlot)))
            used.Add(Keybinds.ForSlot(slot));

        foreach (var id in byId.Keys)
        {
            KeyCode key = Keybinds.GetCustom(id);
            if (key == KeyCode.None) continue;
            if (!used.Add(key)) { Keybinds.SetCustom(id, KeyCode.None); continue; }
            customBindings[id] = key;
        }
        PublishCheatAbilities();
    }

    // Undo everything the Cheats tab changed for this player
    private void ClearCheats()
    {
        customBindings.Clear();
        foreach (var ability in byId.Values) ability.ResetTunables();
        GetComponent<Player>().Modifiers.Clear(Cheats.ModifierSource);
        PublishCheatAbilities();
    }

    // Shares which extra abilities are active so remote copies enable them for visuals
    private void PublishCheatAbilities()
    {
        var ids = new string[customBindings.Count];
        customBindings.Keys.CopyTo(ids, 0);
        NetProps.SetLocal(PlayerKeys.CheatAbilities, ids);
    }

    // ─── Photon Callbacks ─────────────────────────────────────────────────────

    public override void OnPlayerPropertiesUpdate(PhotonPlayer target, Hashtable changed)
    {
        if (target != Owner) return;

        foreach (var key in changed.Keys)
        {
            if (key is string s && (AbilityLoadout.IsLoadoutKey(s) || s == PlayerKeys.CheatAbilities))
            {
                ApplyLoadout();
                return;
            }
        }
    }

    public override void OnRoomPropertiesUpdate(Hashtable changed)
    {
        // The Race's vote decides everyone's abilities: re-equip if the draw arrives after this player spawned
        if (changed.ContainsKey(RoomKeys.ForcedLoadout)) ApplyLoadout();
        if (!photonView.IsMine || !changed.ContainsKey(RuleKeys.CheatsEnabled)) return;

        if (MatchRules.CheatsEnabled) RestoreCustomBindings();
        else                          ClearCheats();
    }

    // ─── Ability RPC endpoints ────────────────────────────────────────────────

    /// <summary>Owner: shows or hides a throwable in hand on remote copies.</summary>
    public void BroadcastHeldVisual(string abilityId, bool visible) =>
        photonView.RPC(nameof(RPC_SetHeldVisual), RpcTarget.Others, abilityId, visible);

    [PunRPC]
    private void RPC_SetHeldVisual(string abilityId, bool visible)
    {
        if (Find(abilityId) is ThrowAbility throwAbility)
            throwAbility.SetHeldVisual(visible);
    }

    /// <summary>Owner: shows a Grow Ray shot (gun out, beam to <paramref name="end"/>) on remote copies.</summary>
    public void BroadcastBeam(Vector3 end) =>
        photonView.RPC(nameof(RPC_Beam), RpcTarget.Others, end);

    [PunRPC]
    private void RPC_Beam(Vector3 end)
    {
        if (Find(nameof(GrowRay)) is GrowRay ray) ray.ShowShot(end);
    }
}
