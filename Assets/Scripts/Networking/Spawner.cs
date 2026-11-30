using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;

/// <summary>
/// Spawns and respawns the local player in a level, and initialises the scene HUD and pause
/// menu once that player exists.
///
/// Spawn points: assign hider/hunter spawn transforms in the Inspector, or leave them empty to
/// spread players in a circle around this object (hunters in a tighter circle). Players that
/// fall below <see cref="killHeight"/> are respawned automatically.
/// Attach to: one Spawner GameObject per level scene.
/// </summary>
public class Spawner : MonoBehaviour
{
    // ─── Singleton ────────────────────────────────────────────────────────────
    private static Spawner _instance;
    public static Spawner Instance => _instance;

    private const string PlayerPrefab = "Player/ThePlayer";

    [Header("Scene UI (found automatically if left empty)")]
    [SerializeField] private GameObject playerHUD;
    [SerializeField] private GameObject pauseMenu;

    [Header("Spawn Points (optional)")]
    [SerializeField] private Transform[] hiderSpawns;
    [SerializeField] private Transform[] hunterSpawns;
    [SerializeField] private float spawnRadius       = 5f;
    [SerializeField] private float hunterSpawnRadius = 1f;

    [Header("Out of Bounds")]
    [Tooltip("Players below this height are respawned.")]
    [SerializeField] private float killHeight = -100f;

    private bool spawned;

    // ─── Unity Lifecycle ──────────────────────────────────────────────────────

    private void Awake()
    {
        _instance = this;
        Player.LocalPlayerSpawned += InitializeSceneUI;
    }

    private void OnDestroy()
    {
        Player.LocalPlayerSpawned -= InitializeSceneUI;
        if (_instance == this) _instance = null;
    }

    private void Start()
    {
        // In offline debug mode the room does not exist yet; DebugSceneBootstrapper calls us later
        if (PhotonNetwork.InRoom) SpawnLocalPlayer();
    }

    private void Update()
    {
        // Joining a match in progress: Photon starts loading the map the moment the join is accepted, a moment before
        // it counts this client as in the room, so Start found no room and skipped the spawn (Nov 16: joiners sat in
        // the map with no player and no camera). Spawn as soon as the room is ours. The offline editor bootstrapper
        // also spawns on joining; SpawnLocalPlayer only ever makes one player
        if (!spawned && Player.Local == null && PhotonNetwork.InRoom) SpawnLocalPlayer();

        var local = Player.Local;
        if (local != null && !local.IsCaught && local.transform.position.y < killHeight) LocalPlayerFell();
        // Bots this client runs (the host's) fall out of the level the same way
        foreach (var p in Player.All)
            if (p != null && p.IsBot && p.IsLocal && !p.IsCaught && p.transform.position.y < killHeight) { PlayerFell(p); break; }
    }

    /// <summary>A penguin this client simulates fell out (the local player, or one of the host's bots).</summary>
    public void PlayerFell(Player who)
    {
        if (who == null || who.IsCaught || !who.IsLocal) return;
        if (CombatManager.Instance != null) CombatManager.Instance.ReportFall(who);
        else
        {
            RespawnPlayer(who);
            if (GameModeManager.Instance != null) GameModeManager.Instance.ReportFall(who);
        }
    }

    /// <summary>
    /// The local player fell out of the level (below the kill height, or onto a <see cref="DeathZone"/>):
    /// in gun modes that's a death (a self destruction), otherwise a free trip back to a spawn.
    /// </summary>
    public void LocalPlayerFell()
    {
        PlayerFell(Player.Local);   // Back on solid ground first, so a catch's ragdoll isn't left in the void
    }

    // ─── Spawning ─────────────────────────────────────────────────────────────

    public void SpawnLocalPlayer()
    {
        // One local player per client, whatever spawns it: a second Spawner in a level used to create
        // a second player that read the same input (others saw two copies moving together)
        if (spawned || Player.Local != null) return;
        if (!PhotonNetwork.InRoom)
        {
            Debug.LogError("[Spawner] Not in a room — cannot spawn.");
            return;
        }

        spawned = true;
        AbilityLoadout.EnsureLocal();
        PenguinSkins.EnsureLocal(); Cosmetics.EnsureLocal();

        GetSpawnPoint(PhotonNetwork.LocalPlayer.ActorNumber, PlayerRoles.Get(PhotonNetwork.LocalPlayer), out Vector3 position, out Quaternion rotation);
        PhotonNetwork.Instantiate(PlayerPrefab, position, rotation);
    }

    /// <summary>Master: makes a bot's penguin (the host runs it; the bot's actor number rides in the instantiation data).</summary>
    public GameObject SpawnBot(int actor)
    {
        if (!PhotonNetwork.IsMasterClient) return null;
        GetSpawnPoint(actor, PlayerRoles.Get(actor), out Vector3 position, out Quaternion rotation);
        return PhotonNetwork.Instantiate(PlayerPrefab, position, rotation, 0, new object[] { BotIdentity.Marker, actor });
    }

    /// <summary>Moves the local player to the spawn point for their current role.</summary>
    public void RespawnLocalPlayer() => RespawnPlayer(Player.Local);

    /// <summary>
    /// Every penguin this client runs back to its spawn (a new round's countdown): the local player, and on the host
    /// every bot.
    /// </summary>
    public void RespawnOwnPlayers()
    {
        RespawnLocalPlayer();
        foreach (var p in new List<Player>(Player.All))
            if (p != null && p.IsBot && p.IsLocal && !p.IsCaught) RespawnPlayer(p);
    }

    /// <summary>Moves a penguin this client simulates to the spawn point for its current role.</summary>
    public void RespawnPlayer(Player who)
    {
        if (who == null || !who.IsLocal) return;

        // A Respawn Beacon of yours (or your team's) takes this respawn, once, mid-match
        Vector3 position; Quaternion rotation;
        if (who.IsBot && who.TryGetComponent(out BotBrain raceBrain) && raceBrain.TryRaceRespawn(out position, out rotation)) { }   // A bot's own last gate
        else if (!RespawnBeaconObject.TryUse(who, out position, out rotation))
            GetSpawnPoint(who.ActorNumber, who.Role, out position, out rotation);
        who.Teleport(position, rotation);
        if (!who.IsBot && PlayerCam.Local != null) PlayerCam.Local.SnapTo(rotation.eulerAngles.y);
        if (who.IsBot && who.TryGetComponent(out BotBrain brain)) brain.Respawned(rotation.eulerAngles.y);
        who.ProtectSpawn(); // 2 s without damage (a white flash on every screen, no message)
    }

    private void GetSpawnPoint(int actor, PlayerRole role, out Vector3 position, out Quaternion rotation)
    {
        var mode = GameModeManager.Instance != null ? GameModeManager.Instance.Mode : null;
        if (mode != null && mode.TryGetRespawn(role, GameModeManager.Instance.Phase, out position, out rotation)) return;   // Race: the last checkpoint
        if (mode != null && mode.InHunterRoom(role, GameModeManager.Instance.Phase))
        {
            HunterRoom.Spot(actor, out position, out rotation);   // Waiting off the map
            return;
        }
        if (mode != null && mode.UsesSpawnPoints && SpawnPoint.All.Count > 0)
        {
            SpawnPoint point = PickSpawnPoint(actor, role);
            position = point.transform.position;
            rotation = Quaternion.Euler(0f, point.transform.eulerAngles.y, 0f);
            return;
        }

        int index = PlayerIndex(actor, out int total);
        bool hunter = role == PlayerRole.Hunter;

        Transform[] points = hunter ? hunterSpawns : hiderSpawns;
        if (points != null && points.Length > 0)
        {
            Transform point = points[index % points.Length];
            position = point.position;
            rotation = point.rotation;
            return;
        }

        // Spread evenly in a circle, hiders facing in, hunters out; a spot on a bounce pad turns further round the circle
        float   radius = hunter ? hunterSpawnRadius : spawnRadius;
        float   angle  = 360f / Mathf.Max(1, total) * index;
        Vector3 dir    = Vector3.forward;
        for (int turn = 0; turn < 18; turn++, angle += 20f)
        {
            dir = new Vector3(Mathf.Cos(angle * Mathf.Deg2Rad), 0f, Mathf.Sin(angle * Mathf.Deg2Rad));
            if (!NearBouncePad(transform.position + dir * radius)) break;
        }
        position = transform.position + dir * radius;
        rotation = Quaternion.LookRotation(hunter ? dir : -dir, Vector3.up);   // Hiders face the middle, where the hunters count (Justin, Nov 14)
    }

    /// <summary>
    /// Where a hunter starts the hunt in modes with a hunter room (their decoy stands there meanwhile), the same on every
    /// screen: the level's hunter spawns if set, else one hunter in the middle of the hiders' ring facing the Spawner's
    /// way, several in a small circle round it facing out (by actor order).
    /// </summary>
    public void HunterStart(int actor, out Vector3 position, out Quaternion rotation)
    {
        int index = 0, count = 0;
        foreach (var p in Participants.All)   // Sorted by actor number
        {
            if (PlayerRoles.Get(p) != PlayerRole.Hunter) continue;
            if (p.ActorNumber == actor) index = count;
            count++;
        }
        if (hunterSpawns != null && hunterSpawns.Length > 0 && hunterSpawns[index % hunterSpawns.Length] != null)
        {
            Transform point = hunterSpawns[index % hunterSpawns.Length];
            position = point.position;
            rotation = Quaternion.Euler(0f, point.eulerAngles.y, 0f);
            return;
        }
        if (count <= 1)
        {
            position = transform.position;
            rotation = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            return;
        }
        float   radius = Mathf.Max(hunterSpawnRadius, 0.8f * count);
        float   angle  = 360f / count * index * Mathf.Deg2Rad;
        Vector3 dir    = new(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
        position = transform.position + dir * radius;
        rotation = Quaternion.LookRotation(dir, Vector3.up);
    }

    // A pad within reach of a spawning player's feet (Pinnacle's plaza pad sat on the first ring spot)
    private static bool NearBouncePad(Vector3 feet)
    {
        foreach (var hit in Physics.OverlapSphere(feet + Vector3.up, 3f, ~0, QueryTriggerInteraction.Collide))
            if (hit.GetComponentInParent<BouncePad>() != null) return true;
        return false;
    }

    private static SpawnPoint lastSpawnPoint;

    /// <summary>
    /// Before the match runs (Waiting, Countdown; every round's countdown too) everyone takes a different point, as
    /// far apart as the level allows: starting from a point picked with a seed every client shares (the phase start
    /// time, so each match differs), each next point is the one farthest from all already taken (farthest-point
    /// spread), dealt out by player index. Teams start on opposite halves of the map (the points split along the
    /// level's longer side, red one end, blue the other), spread the same way among teammates.
    /// Mid-match (respawns): the points are scored by their distance to the nearest living enemy (everyone in modes
    /// without teams; never the one you last used) and a random one of the safest is taken: any at least
    /// <see cref="SafeSpawnDistance"/> away and within 75% of the safest, else within 85% of the safest. On every
    /// spawn the player also gets <see cref="Player.SpawnProtectionSeconds"/> without damage.
    /// </summary>
    private static SpawnPoint PickSpawnPoint(int actor, PlayerRole role)
    {
        var points = new List<SpawnPoint>(SpawnPoint.All);
        points.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        bool team = PlayerRoles.IsTeam(role);

        var phase = GameModeManager.Instance != null ? GameModeManager.Instance.Phase : MatchPhase.Waiting;
        if (phase == MatchPhase.Waiting || phase == MatchPhase.Countdown)
        {
            if (team && points.Count >= 2)
            {
                var mode = GameModeManager.Instance != null ? GameModeManager.Instance.Mode : null;
                var chosen = mode?.TeamSpawns(points, role);
                points = chosen != null && chosen.Count > 0 ? chosen : TeamHalf(points, role);
            }
            // Seeded by the match and the round, not the phase's start time: arriving in the level (Waiting) and the
            // first countdown then deal the same points, so the map intro ends on the penguin where it will stay
            // (it used to be moved to a fresh spot the moment the countdown began). Each later round deals anew
            int match = NetProps.Room(RoomKeys.MatchId, 0);
            int round = Mathf.Max(1, NetProps.Room(RoomKeys.Round, 0));
            double start = NetProps.Room(RoomKeys.PhaseStart, 0.0);
            int seed = match != 0 ? unchecked(match * 31 + round) : (int)(start * 1000.0 % int.MaxValue);
            var seeded = new System.Random(seed);
            var spread = Spread(points, seeded.Next(points.Count));
            int index = team ? TeammateIndex(actor, role) : PlayerIndex(actor, out _);
            return lastSpawnPoint = spread[index % spread.Count];
        }

        var others = new List<Vector3>();
        foreach (var p in Player.All)
            if (p.ActorNumber != actor && !p.IsDownAfterTag && !p.IsCaught && !(team && p.Role == role)) others.Add(p.transform.position);

        float Safety(SpawnPoint point)
        {
            float nearest = float.MaxValue;
            foreach (var pos in others) nearest = Mathf.Min(nearest, Vector3.Distance(pos, point.transform.position));
            return nearest;
        }

        if (points.Count > 1) points.Remove(lastSpawnPoint);
        if (others.Count == 0) return lastSpawnPoint = points[Random.Range(0, points.Count)];
        float best = 0f;
        foreach (var point in points) best = Mathf.Max(best, Safety(point));
        var safe = points.FindAll(point => Safety(point) >= SafeSpawnDistance && Safety(point) >= best * 0.75f);
        if (safe.Count == 0) safe = points.FindAll(point => Safety(point) >= best * 0.85f);
        return lastSpawnPoint = safe[Random.Range(0, safe.Count)];
    }

    private const float SafeSpawnDistance = 25f; // Metres from the nearest living enemy

    // Every point, ordered so each is as far as possible from those before it, starting with points[first]
    private static List<SpawnPoint> Spread(List<SpawnPoint> points, int first)
    {
        var left = new List<SpawnPoint>(points);
        var order = new List<SpawnPoint> { left[first] };
        left.RemoveAt(first);
        while (left.Count > 0)
        {
            int pick = 0; float far = -1f;
            for (int i = 0; i < left.Count; i++)
            {
                float near = float.MaxValue;
                foreach (var taken in order) near = Mathf.Min(near, (taken.transform.position - left[i].transform.position).sqrMagnitude);
                if (near > far) { far = near; pick = i; }
            }
            order.Add(left[pick]);
            left.RemoveAt(pick);
        }
        return order;
    }

    // The half of the spawn points on this team's end: sorted along the axis the points spread out on most
    public static List<SpawnPoint> TeamHalf(List<SpawnPoint> points, PlayerRole role)
    {
        Bounds b = new(points[0].transform.position, Vector3.zero);
        foreach (var p in points) b.Encapsulate(p.transform.position);
        bool alongX = b.size.x >= b.size.z;
        var sorted = new List<SpawnPoint>(points);
        sorted.Sort((a, c) => (alongX ? a.transform.position.x : a.transform.position.z)
                             .CompareTo(alongX ? c.transform.position.x : c.transform.position.z));
        int half = Mathf.Max(1, sorted.Count / 2);
        return role == PlayerRole.TeamRed ? sorted.GetRange(0, half) : sorted.GetRange(sorted.Count - half, half);
    }

    // A player's place among their teammates (by actor number), so teammates take different points
    private static int TeammateIndex(int actor, PlayerRole role)
    {
        int index = 0;
        foreach (var p in Participants.All) // People by actor number, then bots
        {
            if (p.ActorNumber == actor) return index;
            if (PlayerRoles.Get(p) == role) index++;
        }
        return index;
    }

    // Stable 0-based index of a player among everyone in the match (people, then bots)
    private static int PlayerIndex(int actor, out int total)
    {
        var players = Participants.All;
        total = players.Length;
        for (int i = 0; i < players.Length; i++)
            if (players[i].ActorNumber == actor) return i;
        return 0;
    }

    // ─── Scene UI ─────────────────────────────────────────────────────────────

    private void InitializeSceneUI(Player local)
    {
        HUDManager hud = playerHUD != null ? playerHUD.GetComponent<HUDManager>() : HUDManager.Instance;
        if (hud != null)
        {
            hud.gameObject.SetActive(true);
            hud.Initialize(local);
        }
        else Debug.LogWarning("[Spawner] HUDManager not found.");

        PauseMenuManager pause = pauseMenu != null ? pauseMenu.GetComponent<PauseMenuManager>() : PauseMenuManager.Instance;
        if (pause != null) pause.Initialize();
        else Debug.LogWarning("[Spawner] PauseMenuManager not found.");
    }
}
