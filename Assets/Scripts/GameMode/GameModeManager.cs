using System;
using Photon.Pun;
using UnityEngine;
using Hashtable    = ExitGames.Client.Photon.Hashtable;
using PhotonPlayer = Photon.Realtime.Player;

/// <summary>
/// Scene-level match driver. Creates the active <see cref="GameMode"/> from the room's
/// "GameMode" property, forwards scene/network events to it, and owns the networked match
/// state (phase, round, roles) stored in room and player properties.
///
/// Every client reads the same properties, so movement locks, timers, roles and scores agree
/// without per-frame RPCs. RPCs are only used for discrete moments (tag requests/announcements).
///
/// Attach to: one GameObject per level, alongside MatchTimerController, ScoreController and a
/// scene PhotonView.
/// </summary>
[RequireComponent(typeof(MatchTimerController))]
[RequireComponent(typeof(ScoreController))]
[RequireComponent(typeof(PhotonView))]
public class GameModeManager : MonoBehaviourPunCallbacks
{
    // ─── Singleton ────────────────────────────────────────────────────────────
    private static GameModeManager _instance;
    public static GameModeManager Instance => _instance;

    // ─── Events ───────────────────────────────────────────────────────────────
    public event Action<MatchPhase>               PhaseChanged;
    public event Action<PhotonPlayer, PlayerRole> RoleChanged;
    /// <summary>(tagger, target)</summary>
    public event Action<PhotonPlayer, PhotonPlayer> PlayerTagged;

    // ─── State ────────────────────────────────────────────────────────────────
    public GameMode             Mode       { get; private set; }
    public GameModeDefinition   Definition { get; private set; }
    public MatchTimerController Clock      { get; private set; }
    public ScoreController      Scores     { get; private set; }

    /// <summary>
    /// Current phase. On the master client a just-written phase is returned immediately, before
    /// Photon echoes the property back, so master logic never acts twice on a stale phase.
    /// </summary>
    public MatchPhase Phase => pendingPhase ?? (MatchPhase)NetProps.Room(RoomKeys.Phase, (int)MatchPhase.Waiting);
    public int        Round => NetProps.Room(RoomKeys.Round, 0);
    public int        WinnerActorNumber => NetProps.Room(RoomKeys.Winner, -1);

    [Tooltip("Longest the master waits for every player to spawn before starting anyway.")]
    [SerializeField] private float maxWaitForPlayers = 6f;

    private MatchPhase? pendingPhase;
    private bool        leavingLevel; // A scene change was started: never start another (each call restarted it)
    private float       pendingSince;
    private MatchPhase  lastAnnouncedPhase;
    private float       sceneStartTime;
    private float       introStartedAt = -1f; // Master: when this level's map intro began (−1: not yet)

    private const float PendingTimeout = 3f;

    // The same on every client, and above the ids handed out to other scene objects.
    private const int FallbackViewId = 999;

    // ─── Unity Lifecycle ──────────────────────────────────────────────────────

    private void Awake()
    {
        if (_instance != null && _instance != this) { Destroy(gameObject); return; }
        _instance = this;

        // A level whose scene PhotonView never got an id would fail every RPC ("Illegal view ID:0").
        // Turbo Tag > Levels > Assign Scene PhotonView IDs fixes the scene; this keeps play working meanwhile.
        if (photonView.ViewID == 0)
        {
            Debug.LogWarning($"[GameModeManager] Scene PhotonView has no id in '{gameObject.scene.name}'. " +
                             "Run Turbo Tag > Levels > Assign Scene PhotonView IDs. Using a fallback id.");
            photonView.ViewID = FallbackViewId;
        }

        ScoreOverlay.Create(); // Hold Tab for the standings, in every mode
        AdminConsole.Create(); // ` for admins (AdminConsole.Admins)
        if (!TryGetComponent(out AdminCommands _)) gameObject.AddComponent<AdminCommands>(); // Shares this scene PhotonView
        if (!TryGetComponent(out DonutManager _)) gameObject.AddComponent<DonutManager>();   // Random-effect donuts
        if (!TryGetComponent(out TrailHistory _)) gameObject.AddComponent<TrailHistory>();   // Bloodhound's footprints
        if (!TryGetComponent(out RoundModifiers _)) gameObject.AddComponent<RoundModifiers>(); // Round Modifiers rule
        if (!TryGetComponent(out DangerScore _)) gameObject.AddComponent<DangerScore>();       // Tag's points for a hunter close by
        if (!TryGetComponent(out TagRoundSummary _)) gameObject.AddComponent<TagRoundSummary>(); // Tag's card between rounds
        if (!TryGetComponent(out PingWheel _)) gameObject.AddComponent<PingWheel>();             // Middle mouse: team pings
        if (!TryGetComponent(out PingMarkers _)) gameObject.AddComponent<PingMarkers>();         // ...and where they are
        if (!TryGetComponent(out SoundVisualizer _)) gameObject.AddComponent<SoundVisualizer>(); // Faint edge glows for loud sounds
        if (!TryGetComponent(out HunterClassPicker _)) gameObject.AddComponent<HunterClassPicker>(); // Hunters pick a class while hiders hide
        if (!TryGetComponent(out HunterRoom _)) gameObject.AddComponent<HunterRoom>();               // ...in their own room, a decoy counting
        if (!TryGetComponent(out HunterToolHud _)) gameObject.AddComponent<HunterToolHud>();     // ...and its tool on the HUD
        if (!TryGetComponent(out LastHiderCam _)) gameObject.AddComponent<LastHiderCam>();       // Tag: hunters can watch the last hider
        if (!TryGetComponent(out ControlsHint _)) gameObject.AddComponent<ControlsHint>();       // The less obvious keys, on the right
        if (!TryGetComponent(out ModifierHud _)) gameObject.AddComponent<ModifierHud>();         // The round modifier: announced, then beside the clock
        if (!TryGetComponent(out ScopeOverlay _)) gameObject.AddComponent<ScopeOverlay>();       // The view through a scope
        if (!TryGetComponent(out MatchCinematics _)) gameObject.AddComponent<MatchCinematics>(); // Fly-over, final slow-mo
        if (!TryGetComponent(out MapIntro _)) gameObject.AddComponent<MapIntro>();               // The pan round the map before a match
        if (!TryGetComponent(out ProfileRecorder _)) gameObject.AddComponent<ProfileRecorder>(); // This player's match into their profile
        if (!TryGetComponent(out Highlights _)) gameObject.AddComponent<Highlights>();           // The match's best moment, replayed at the end
        Sfx.Prewarm();
        Clock  = GetComponent<MatchTimerController>();
        Scores = GetComponent<ScoreController>();
        lastAnnouncedPhase = MatchPhase.Waiting;
        sceneStartTime     = Time.time;

        TryInitialize();
    }

    private bool gunSystemsOn;

    // Adds the gun systems when the mode uses guns, and takes them away again when it stops (Freeplay's Guns switch):
    // CombatManager (health, deaths, kill feed, killcam, HUD), Loadout (slots and shop) and GunDrops. They share this
    // PhotonView, so its RPC list is refreshed after a change.
    private void SyncGunSystems()
    {
        gunSystemsOn = Mode.UsesGuns;
        if (gunSystemsOn)
        {
            if (!TryGetComponent(out CombatManager _)) gameObject.AddComponent<CombatManager>();
            if (!TryGetComponent(out Loadout _)) gameObject.AddComponent<Loadout>();
            if (!TryGetComponent(out GunDrops _)) gameObject.AddComponent<GunDrops>();
        }
        else
        {
            var local = Player.Local;
            if (local != null)
            {
                local.Gun.Equip(null);
                local.Health.Armor = 0f;
                local.Health.Refill();
            }
            if (TryGetComponent(out GunDrops drops)) Destroy(drops);
            if (TryGetComponent(out Loadout loadout)) Destroy(loadout);
            if (TryGetComponent(out CombatManager combat)) Destroy(combat);
            if (TryGetComponent(out Killcam killcam)) Destroy(killcam);
            CombatHud.Remove();
            CombatFeedback.Remove();
            ShopMenu.Remove();
        }
        if (photonView != null) photonView.RefreshRpcMonoBehaviourCache();
    }

    // The room may not exist yet when a level is opened directly in the editor (offline debug
    // mode), so the mode is created as soon as it does.
    private bool TryInitialize()
    {
        if (Mode != null) return true;
        if (PhotonNetwork.CurrentRoom == null) return false;

        Definition = GameModeRegistry.Find(MatchRules.GameModeKey);
        Mode       = GameModeRegistry.Create(MatchRules.GameModeKey);
        Mode.Attach(this);

        // Gun modes: health, guns, kill feed, health drops and killcam (RPCs share this scene PhotonView)
        SyncGunSystems();
        // Search & Destroy: the bomb, planting/defusing, its HUD and spectating (shares this PhotonView too)
        if (Mode is SearchDestroyMode && !TryGetComponent(out SearchDestroyController _)) gameObject.AddComponent<SearchDestroyController>();
        // Modes that keep dead players out (Last Man Standing): watch a survivor
        if (Mode.SpectatesWhenDead && !TryGetComponent(out DeadSpectator _)) gameObject.AddComponent<DeadSpectator>();

        // A freshly loaded level always starts from a clean match state
        if (PhotonNetwork.IsMasterClient) ResetMatchState();
        // Not the host, and the match is already past its start: this client joined a game in progress
        else joinedInProgress = (MatchPhase)NetProps.Room(RoomKeys.Phase, (int)MatchPhase.Waiting) != MatchPhase.Waiting;
        return true;
    }

    private void OnDestroy()
    {
        if (_instance == this) _instance = null;
    }

    private void Update()
    {
        if (!TryInitialize()) return;
        if (Mode.UsesGuns != gunSystemsOn) SyncGunSystems();   // Freeplay's Guns switch, mid-session
        NetworkConfig.FitToRoom();
        Mode.ClientUpdate();
        JoinerUpdate();
        if (!PhotonNetwork.IsMasterClient) return;

        // The room's door follows the mode: open (and listed as IN PROGRESS) while it takes joiners, shut once the
        // match is over (the Scoreboard; the lobby or the next match opens it again)
        JoinInProgress.SetOpen(Mode.AllowsJoining && Phase != MatchPhase.MatchEnd);

        // Wait for our own phase write to round-trip before making further decisions
        if (pendingPhase.HasValue)
        {
            if (Time.time - pendingSince < PendingTimeout) return;
            pendingPhase = null;
        }

        if (Phase == MatchPhase.Waiting)
        {
            // The look round the map (MapIntro) starts as soon as the host is in (Justin, Nov 29: it used to wait for
            // everyone, a pause on the opening shot); everyone else (people loading, the bots) arrives during it, and
            // the match starts when it ends and they're all in (or the wait runs out)
            if (Mode.PlaysMapIntro && introStartedAt < 0f && (Player.Local != null || Time.time - sceneStartTime > 1.5f))
            {
                introStartedAt = Time.time;
                NetProps.SetRoom(new Hashtable { [RoomKeys.IntroStart] = PhotonNetwork.Time });
            }
            bool everyone = AllPlayersSpawned() || Time.time - sceneStartTime > maxWaitForPlayers;
            bool introDone = !Mode.PlaysMapIntro || (introStartedAt >= 0f && Time.time - introStartedAt >= MapIntro.Seconds);
            if (everyone && introDone) Mode.StartMatch();
            return;
        }

        Mode.MasterUpdate();
    }

    // ─── Arriving in a match that's already running (this client) ─────────────

    private bool       joinedInProgress;   // This client loaded the level with the match already on
    private bool       joinAnnounced;
    private PlayerRole lastLocalRole = PlayerRole.None;

    // A joiner never saw the phase start, so nothing told this screen's listeners (the HUD, abilities, the mode) what
    // phase it is: once their player exists, the current phase is announced here once, as if it had just begun
    private void JoinerUpdate()
    {
        if (!joinedInProgress || joinAnnounced || Player.Local == null) return;
        joinAnnounced = true;
        var phase = Phase;
        if (phase == lastAnnouncedPhase) return;
        lastAnnouncedPhase = phase;
        if (phase != MatchPhase.Countdown) Mode.OnPhaseChanged(phase);   // (A countdown's own start respawns and clears: not theirs to redo)
        PhaseChanged?.Invoke(phase);
    }

    private static bool AllPlayersSpawned() =>
        PhotonNetwork.CurrentRoom != null && Player.All.Count >= Participants.Count;

    // ─── Queries used by gameplay systems ─────────────────────────────────────

    public bool CanMove(Player player) => Mode == null || Mode.CanMove(player.Role, Phase);

    public bool CanUseAbilities(Player player) => Mode == null || Mode.CanUseAbilities(Mode.AbilityRole(player.Owner), Phase);

    /// <summary>Combined mode and rule multiplier applied to the player's ability cooldowns.</summary>
    public float SpeedMultiplier(Player player) => Mode != null ? Mode.SpeedMultiplier(player.Role) : 1f;

    public float CooldownMultiplier(Player player) =>
        (Mode != null ? Mode.CooldownMultiplier(Mode.AbilityRole(player.Owner)) : 1f) * MatchRules.GlobalCooldownMultiplier;

    public string PhaseLabel => Mode != null ? Mode.GetPhaseLabel(Phase) : "";

    /// <summary>True when the local player shouldn't be able to tell who <paramref name="target"/> is (silhouette, no name).</summary>
    public bool HidesIdentityFromLocal(Player target) =>
        Mode != null && Player.Local != null && target != Player.Local
        && Mode.HidesIdentity(Player.Local.Role, target.Role, Phase);

    /// <summary>True when <paramref name="target"/> should show a crown on this screen (the President, or the leader).</summary>
    public bool ShowsCrown(Player target) =>
        Mode != null && !HidesIdentityFromLocal(target)
        && (Mode.WearsCrown(target.Role, Phase) || (Mode.CrownsLeader && IsLeader(target.Owner)));

    /// <summary>Strictly ahead of everyone else, with points (modes with <see cref="GameMode.CrownsLeader"/>).</summary>
    public bool IsLeader(Photon.Realtime.Player who)
    {
        if (who == null || Phase == MatchPhase.Waiting || Phase == MatchPhase.Countdown) return false;
        float mine = Scores.GetLive(who);
        if (mine <= 0f) return false;
        foreach (var other in Participants.All)
            if (other != who && Scores.GetLive(other) >= mine) return false;
        return true;
    }

    // ─── Master-client API ────────────────────────────────────────────────────

    /// <summary>Master: moves the match to <paramref name="phase"/> and restarts the clock.</summary>
    public void SetPhase(MatchPhase phase, float duration, Hashtable extra = null)
    {
        if (!PhotonNetwork.IsMasterClient) return;
        float countdownLead = 0f;

        // Every round's countdown: a new random modifier when the rule is on (a mode may pick its own: Sudden Death),
        // announced at the countdown's start, which is that much longer so the numbers still get their full time
        string modifier = null;
        if (phase == MatchPhase.Countdown)
        {
            modifier = MatchRules.Modifiers ? RoundModifiers.PickNext(NetProps.Room(RoomKeys.Modifier, "")) : "";
            if (extra != null && extra.ContainsKey(RoomKeys.Modifier)) modifier = extra[RoomKeys.Modifier] as string ?? "";
            // The countdown's silent lead: the modifier's announcement, then the buy pause (Mode.BuyPauseSeconds). The
            // clock holds and no numbers pop through it (MatchTimerController.DisplayTime, HUDManager), so the
            // countdown players see still runs its full length after it
            float lead = 0f;
            if (modifier.Length > 0) lead += RoundModifiers.AnnounceSeconds;
            if (Mode != null) lead += Mode.BuyPauseSeconds;
            if (duration <= 0f) lead = 0f;
            duration += lead;
            if (extra == null || !extra.ContainsKey(RoomKeys.CountdownLead)) countdownLead = lead;
        }
        else countdownLead = 0f;
        Hashtable props = Clock.BuildRestart(duration);
        props[RoomKeys.Phase] = (int)phase;
        if (modifier != null) props[RoomKeys.Modifier] = modifier;
        props[RoomKeys.CountdownLead] = countdownLead;
        // The end of the match: room for its best moment after the wander (Highlights names it nearer the time)
        if (phase == MatchPhase.MatchEnd && Highlights.Instance != null && Highlights.Instance.HasMoments)
            props[RoomKeys.PhaseDuration] = (float)props[RoomKeys.PhaseDuration] + Highlights.PlaySeconds;
        if (extra != null)
            foreach (var entry in extra) props[entry.Key] = entry.Value;

        pendingPhase = phase;
        pendingSince = Time.time;
        NetProps.SetRoom(props);
    }

    /// <summary>
    /// Every client, when a round's countdown starts: each round starts fresh. Ragdolls go (they're local), and this
    /// client removes every ability object it owns (traps, ladders, stuck bombs, bait: anything spawned with
    /// <see cref="SpawnData"/>), whichever ability placed it, so nothing carries over from the last round.
    /// </summary>
    private static void ClearRoundLeftovers()
    {
        PlayerCorpse.ClearAll();
        HunterKit.ClearAll();
        foreach (var view in FindObjectsByType<PhotonView>(FindObjectsSortMode.None))
        {
            if (view == null || !view.IsMine || view.IsRoomView || view.GetComponent<Player>() != null) continue;
            var data = view.InstantiationData;
            if (data == null || data.Length < 3 || data[2] is not int) continue; // Not an ability object
            PhotonNetwork.Destroy(view.gameObject);
        }
    }

    /// <summary>Master: clears phase, round, roles and scores ready for a new match.</summary>
    public void ResetMatchState()
    {
        if (!PhotonNetwork.IsMasterClient) return;

        // A new match: its own id, stamped on everyone here, so a later joiner carrying it is known to be rejoining
        int matchId = UnityEngine.Random.Range(1, int.MaxValue);

        // Treat it as Waiting at once: until Photon echoes this back, the room still says the last match's phase
        // (MatchEnd, with its clock run out), and the mode would send everyone straight back to the Scoreboard
        pendingPhase = MatchPhase.Waiting;
        pendingSince = Time.time;

        NetProps.SetRoom(new Hashtable
        {
            [RoomKeys.Phase]          = (int)MatchPhase.Waiting,
            [RoomKeys.Round]          = 0,
            [RoomKeys.Winner]         = -1,
            [RoomKeys.WinningTeam]    = "",
            [RoomKeys.ServedAsHunter] = new int[0],
            [RoomKeys.PausedAt]       = -1d,
            [RoomKeys.DiscHolder]     = -1,
            [RoomKeys.Modifier]       = "",
            [RoomKeys.CountdownLead]  = 0f,
            [RoomKeys.Highlight]      = 0,
            [RoomKeys.IntroStart]     = 0d,
            [RoomKeys.MatchId]        = matchId,
            [RoomKeys.Stage]          = JoinInProgress.StageMatch,   // Also when a level is opened directly (editor tests)
        });
        introStartedAt = -1f;

        PlayerRoles.ClearPending();
        bool keepRoles = NetProps.Room(RoomKeys.RolesDealt, false); // Dealt in Pregame: StartMatch keeps them
        foreach (var player in Participants.All)
        {
            var props = new Hashtable { [PlayerKeys.Score] = 0f, [PlayerKeys.DangerPoints] = 0f, [PlayerKeys.MatchId] = matchId };
            if (!keepRoles) props[PlayerKeys.Role] = (int)PlayerRole.None;
            foreach (string stat in MatchStats.All) props[stat] = 0f;
            NetProps.SetPlayer(player, props);   // Bots too
        }
    }

    /// <summary>
    /// Master: the match is over; everyone moves to the Scoreboard scene (stats stay in player properties).
    /// Modes call this every frame once their end timer runs out, so only the first call loads: calling
    /// LoadLevel again each frame kept restarting the host's own load (everyone else arrived, the host didn't).
    /// </summary>
    public void GoToScoreboard()
    {
        if (!PhotonNetwork.IsMasterClient || leavingLevel) return;
        leavingLevel = true;
        PhotonNetwork.LoadLevel(SceneNames.Scoreboard);
    }

    /// <summary>Master: reopens the room and takes everyone back to the lobby.</summary>
    public void ReturnToLobby()
    {
        if (!PhotonNetwork.IsMasterClient || leavingLevel) return;
        leavingLevel = true;

        ResetMatchState();
        MatchLauncher.ReturnToLobby();
    }

    /// <summary>Master: tells every client that a tag happened (feedback + caught state).</summary>
    public void BroadcastTag(PhotonPlayer tagger, PhotonPlayer target)
    {
        // A real tag in a chase mode is a highlight candidate (gun modes' deaths come through here too: they offer kills)
        if (tagger != null && tagger != target && Mode != null && !Mode.UsesGuns) Highlights.OfferTag(tagger, target);
        photonView.RPC(nameof(RPC_PlayerTagged), RpcTarget.All, tagger != null ? tagger.ActorNumber : 0, target.ActorNumber);
    }

    // ─── Client API ───────────────────────────────────────────────────────────

    /// <summary>Asks the master to validate a tag on <paramref name="target"/> by the local player.</summary>
    public void RequestTag(Player tagger, Player target) =>
        photonView.RPC(nameof(RPC_RequestTag), RpcTarget.MasterClient, target.ActorNumber, tagger.ActorNumber);

    /// <summary>A penguin this client runs fell off the map (non-gun modes): the mode may count it (Tag: a hider is caught).</summary>
    public void ReportFall(Player who) => photonView.RPC(nameof(RPC_ReportFall), RpcTarget.MasterClient, who != null ? who.ActorNumber : PhotonNetwork.LocalPlayer.ActorNumber);

    // Who a request is from: the sender, or a bot when the host (who runs every bot) sends it for one
    private static Photon.Realtime.Player Claimed(int actor, PhotonMessageInfo info) =>
        BotRoster.IsBotActor(actor) ? (info.Sender != null && info.Sender.IsMasterClient ? Participants.Find(actor) : null) : info.Sender;

    // ─── RPCs ─────────────────────────────────────────────────────────────────

    [PunRPC]
    private void RPC_ReportFall(int actor, PhotonMessageInfo info)
    {
        if (!PhotonNetwork.IsMasterClient || Mode == null) return;
        var who = Claimed(actor, info);
        if (who != null) Mode.HandleFall(who);
    }

    [PunRPC]
    private void RPC_RequestTag(int targetActor, int taggerActor, PhotonMessageInfo info)
    {
        if (!PhotonNetwork.IsMasterClient || Mode == null) return;
        var tagger = Claimed(taggerActor, info);
        if (tagger != null) Mode.HandleTagRequest(tagger, Participants.Find(targetActor));
    }

    [PunRPC]
    private void RPC_PlayerTagged(int taggerActor, int targetActor)
    {
        var room   = PhotonNetwork.CurrentRoom;
        var tagger = Participants.Find(taggerActor);
        var target = Participants.Find(targetActor);

        // Everyone leaves a ragdoll where the tagged player was; the tagged player then runs the caught flow
        var tagged = Player.Find(targetActor);
        if (tagged != null)
        {
            Fx.Tagged(tagged.transform.position, Mode != null && Mode.UsesGuns);
            tagged.LeaveCorpse();
        }

        // A bot this client runs (the host's) goes through the same caught flow (respawn, the hunter's turn)
        if (tagged != null && tagged.IsBot && tagged.IsLocal) tagged.OnTagged(tagger);

        if (targetActor == PhotonNetwork.LocalPlayer.ActorNumber && Player.Local != null)
        {
            Player.Local.OnTagged(tagger);
            if (Mode != null && !Mode.UsesGuns) Announcer.Play("Tagged");   // "You're it!" (gun modes: a death, not a tag)
        }

        PlayerTagged?.Invoke(tagger, target);
    }

    // ─── Photon Callbacks ─────────────────────────────────────────────────────

    public override void OnRoomPropertiesUpdate(Hashtable changed)
    {
        if (!changed.ContainsKey(RoomKeys.Phase)) return;

        var confirmed = (MatchPhase)NetProps.Get(changed, RoomKeys.Phase, (int)MatchPhase.Waiting);
        if (pendingPhase == confirmed) pendingPhase = null;

        if (confirmed == lastAnnouncedPhase) return;
        lastAnnouncedPhase = confirmed;
        Mode?.OnPhaseChanged(confirmed);
        PhaseChanged?.Invoke(confirmed);
        if (confirmed == MatchPhase.Countdown) ClearRoundLeftovers();
    }

    public override void OnPlayerPropertiesUpdate(PhotonPlayer target, Hashtable changed)
    {
        if (!changed.ContainsKey(PlayerKeys.Role)) return;
        var role = PlayerRoles.Get(target);
        RoleChanged?.Invoke(target, role);

        // A joiner spawns before the host has placed them (no role yet: any spot). When their first role arrives they
        // start again from that role's own spawn (their team's end, the hunters' spot)
        if (!target.IsLocal) return;
        bool first = lastLocalRole == PlayerRole.None && role != PlayerRole.None;
        lastLocalRole = role;
        if (first && joinedInProgress && Player.Local != null && !Player.Local.IsCaught && Spawner.Instance != null && role != PlayerRole.Ghost)
            Spawner.Instance.RespawnLocalPlayer();
    }

    public override void OnPlayerLeftRoom(PhotonPlayer otherPlayer)
    {
        if (PhotonNetwork.IsMasterClient) Mode?.OnPlayerLeft(otherPlayer);
    }
}
