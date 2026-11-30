using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;
using Hashtable    = ExitGames.Client.Photon.Hashtable;
using PhotonPlayer = Photon.Realtime.Player;

/// <summary>
/// A bot as the game modes see it: a Photon player that isn't connected. Its properties (role, score, stats,
/// loadout, colour) live in a room property per bot (<see cref="RoomKeys.BotPrefix"/> + actor), mirrored here on
/// every client, so roles, scores, the scoreboard and the kill feed read bots exactly like people.
/// Actor numbers start at <see cref="BotRoster.FirstActor"/>, far above any real one.
/// </summary>
public sealed class BotPlayer : PhotonPlayer
{
    public BotPlayer(string nickName, int actorNumber) : base(nickName, actorNumber, false, new Hashtable()) { }

    internal void Mirror(Hashtable props)
    {
        CustomProperties.Clear();
        if (props == null) return;
        foreach (var pair in props) CustomProperties[pair.Key] = pair.Value;
    }
}

/// <summary>
/// The room's bots (Justin, Nov 29): the host adds and removes them in the lobby; they count toward the room's 12.
/// Room keys: <see cref="RoomKeys.Bots"/> (the actor numbers) and one Hashtable of properties per bot. Only the
/// master writes; every client mirrors the room into <see cref="BotPlayer"/>s (polled: cheap and never misses).
/// </summary>
public static class BotRoster
{
    public const int FirstActor = 9001;
    public const string Tag = "[BOT] ";

    private static readonly Dictionary<int, BotPlayer> bots = new();
    private static readonly List<BotPlayer> list = new();
    private static int[] seenActors = new int[0];
    private static int seenFrame = -1;

    // Master: writes not yet echoed back (read back at once, like PlayerRoles' pending roles)
    private static readonly Dictionary<int, Hashtable> local = new();

    /// <summary>Every bot in the room, by actor number.</summary>
    public static IReadOnlyList<BotPlayer> All { get { Refresh(); return list; } }

    public static int Count { get { Refresh(); return list.Count; } }

    public static bool IsBot(PhotonPlayer player) => player is BotPlayer;
    public static bool IsBotActor(int actor) => actor >= FirstActor;

    public static BotPlayer Find(int actor)
    {
        Refresh();
        return bots.TryGetValue(actor, out var bot) ? bot : null;
    }

    // ─── Reading the room ─────────────────────────────────────────────────────

    private static void Refresh()
    {
        if (seenFrame == Time.frameCount) return;
        seenFrame = Time.frameCount;
        var room = PhotonNetwork.CurrentRoom;
        if (room == null)
        {
            if (list.Count > 0) { bots.Clear(); list.Clear(); local.Clear(); }
            seenActors = new int[0];
            return;
        }

        int[] actors = PhotonNetwork.IsMasterClient ? CurrentActors() : NetProps.Room(RoomKeys.Bots, new int[0]);
        if (!Same(actors, seenActors))
        {
            seenActors = actors;
            var keep = new HashSet<int>(actors);
            foreach (var actor in new List<int>(bots.Keys))
                if (!keep.Contains(actor)) { bots.Remove(actor); local.Remove(actor); }
        }
        list.Clear();
        foreach (int actor in actors)
        {
            var props = NetProps.Room<Hashtable>(RoomKeys.BotPrefix + actor, null);
            string name = props != null && props.TryGetValue(BotKeys.Name, out var n) ? n as string : null;
            if (name == null && local.TryGetValue(actor, out var mineNow) && mineNow.TryGetValue(BotKeys.Name, out var n2)) name = n2 as string;   // Not echoed yet
            if (!bots.TryGetValue(actor, out var bot))
            {
                bot = new BotPlayer(Tag + (name ?? "Bot"), actor);
                bots[actor] = bot;
            }
            var merged = props != null ? new Hashtable() : null;
            if (props != null) foreach (var pair in props) merged[pair.Key] = pair.Value;
            // The master's own writes win until the room echoes them
            if (local.TryGetValue(actor, out var mine))
            {
                merged ??= new Hashtable();
                bool echoed = props != null;
                foreach (var pair in mine)
                {
                    if (props == null || !props.TryGetValue(pair.Key, out var v) || !Equals(v, pair.Value)) echoed = false;
                    merged[pair.Key] = pair.Value;
                }
                if (echoed) local.Remove(actor);
            }
            bot.Mirror(merged);
            list.Add(bot);
        }
    }

    private static bool Same(int[] a, int[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // ─── Writing (master) ─────────────────────────────────────────────────────

    // The master's own latest list, until the room echoes it (several adds in one go each saw the old list and
    // reused one actor number)
    private static int[] written;
    private static float writtenAt = -10f;

    private static int[] CurrentActors()
    {
        int[] room = NetProps.Room(RoomKeys.Bots, new int[0]);
        if (written != null && Time.realtimeSinceStartup - writtenAt < 5f && !Same(room, written)) return written;
        written = null;
        return room;
    }

    private static void WriteActors(int[] actors, ExitGames.Client.Photon.Hashtable props)
    {
        written = actors;
        writtenAt = Time.realtimeSinceStartup;
        props[RoomKeys.Bots] = actors;
        NetProps.SetRoom(props);
    }

    /// <summary>Master: sets one property of a bot (what <see cref="NetProps.SetPlayer"/> does for people).</summary>
    public static void Set(int actor, string key, object value) => Set(actor, new Hashtable { [key] = value });

    public static void Set(int actor, Hashtable values)
    {
        if (!PhotonNetwork.IsMasterClient || values == null) return;
        var current = NetProps.Room<Hashtable>(RoomKeys.BotPrefix + actor, null);
        if (current == null && !local.ContainsKey(actor)) return;   // Not a bot (any more)
        var next = new Hashtable();
        if (current != null) foreach (var pair in current) next[pair.Key] = pair.Value;
        if (local.TryGetValue(actor, out var pending)) foreach (var pair in pending) next[pair.Key] = pair.Value;
        if (!local.TryGetValue(actor, out var mine)) local[actor] = mine = new Hashtable();
        foreach (var pair in values)
        {
            if (pair.Value == null) { next.Remove(pair.Key); mine.Remove(pair.Key); }
            else { next[pair.Key] = pair.Value; mine[pair.Key] = pair.Value; }
        }
        NetProps.SetRoom(RoomKeys.BotPrefix + actor, next);
        seenFrame = -1;
    }

    /// <summary>Master: clears the given properties on every bot (a new match).</summary>
    public static void ClearAll(Hashtable keysToNull)
    {
        foreach (var bot in new List<BotPlayer>(All)) Set(bot.ActorNumber, keysToNull);
    }

    /// <summary>Master: adds a bot with a random name and colour. False if the room is full.</summary>
    public static bool Add()
    {
        var room = PhotonNetwork.CurrentRoom;
        if (room == null || !PhotonNetwork.IsMasterClient) return false;
        int[] actors = CurrentActors();
        if (room.PlayerCount + actors.Length >= RoomFactory.MaxPlayers) return false;
        int actor = FirstActor;
        foreach (int a in actors) actor = Mathf.Max(actor, a + 1);
        var used = new HashSet<string>();
        foreach (var bot in All) used.Add(NetProps.Of(bot, BotKeys.Name, ""));
        string name = BotNames.Pick(used);
        var props = new Hashtable
        {
            [BotKeys.Name] = name,
            [PlayerKeys.Skin] = PenguinSkins.All[Random.Range(0, PenguinSkins.All.Length)].Name,
            [BotKeys.Seed] = Random.Range(1, 100000),
            [PlayerKeys.Ready] = true,
        };
        var next = new int[actors.Length + 1];
        actors.CopyTo(next, 0);
        next[actors.Length] = actor;
        local[actor] = new Hashtable();
        foreach (var pair in props) local[actor][pair.Key] = pair.Value;   // Read back at once (the name, the colour)
        WriteActors(next, new Hashtable { [RoomKeys.BotPrefix + actor] = props });
        UpdateRoomSize(next.Length);
        seenFrame = -1;
        return true;
    }

    /// <summary>Master: removes a bot (its body goes with it).</summary>
    public static void Remove(int actor)
    {
        if (!PhotonNetwork.IsMasterClient) return;
        int[] actors = CurrentActors();
        var next = new List<int>(actors);
        if (!next.Remove(actor)) return;
        local.Remove(actor);
        WriteActors(next.ToArray(), new Hashtable { [RoomKeys.BotPrefix + actor] = null });
        UpdateRoomSize(next.Count);
        seenFrame = -1;
    }

    /// <summary>Master: the newest bot goes (the room filling with people pushes bots out).</summary>
    public static void RemoveNewest()
    {
        int[] actors = CurrentActors();
        if (actors.Length > 0) Remove(actors[actors.Length - 1]);
    }

    // Bots take seats: the room only lets in as many people as are left
    private static void UpdateRoomSize(int botCount)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (room == null || PhotonNetwork.OfflineMode) return;
        room.MaxPlayers = Mathf.Max(room.PlayerCount, RoomFactory.MaxPlayers - botCount);
    }
}

/// <summary>Keys inside a bot's property table that people don't have.</summary>
public static class BotKeys
{
    public const string Name = "BotName";
    public const string Seed = "BotSeed";   // Its personality (nerve, patience...) and loadout draw
}

/// <summary>
/// Everyone in the match: the room's people (by actor number) then its bots. Use this, not PhotonNetwork.PlayerList,
/// wherever bots take part (roles, scores, spawns, the scoreboard).
/// </summary>
public static class Participants
{
    private static PhotonPlayer[] cache = new PhotonPlayer[0];
    private static int cacheFrame = -1;

    public static PhotonPlayer[] All
    {
        get
        {
            if (cacheFrame == Time.frameCount) return cache;
            cacheFrame = Time.frameCount;
            var people = PhotonNetwork.PlayerList;
            var bots = BotRoster.All;
            if (cache.Length != people.Length + bots.Count) cache = new PhotonPlayer[people.Length + bots.Count];
            people.CopyTo(cache, 0);
            for (int i = 0; i < bots.Count; i++) cache[people.Length + i] = bots[i];
            return cache;
        }
    }

    public static int Count => (PhotonNetwork.CurrentRoom?.PlayerCount ?? 0) + BotRoster.Count;

    /// <summary>The person or bot with <paramref name="actor"/>; null if neither.</summary>
    public static PhotonPlayer Find(int actor) =>
        BotRoster.IsBotActor(actor) ? BotRoster.Find(actor) : PhotonNetwork.CurrentRoom?.GetPlayer(actor);

    public static bool IsBot(PhotonPlayer player) => player is BotPlayer;

    /// <summary>May be dealt a special role (Hunter, President): people always; bots when the room's Bots rule allows.</summary>
    public static bool CanTakeSpecialRole(PhotonPlayer player) => !(player is BotPlayer) || MatchRules.BotsTakeRoles;

    /// <summary>The ones who may take a special role, in the given order.</summary>
    public static List<PhotonPlayer> Eligible(IEnumerable<PhotonPlayer> players)
    {
        var list = new List<PhotonPlayer>();
        foreach (var p in players) if (CanTakeSpecialRole(p)) list.Add(p);
        return list;
    }
}

/// <summary>Random bot names, penguin-flavoured (labelled "[BOT] Name").</summary>
public static class BotNames
{
    private static readonly string[] Names =
    {
        "Waddles", "Pebbles", "Sir Flaps", "Captain Fish", "Noot", "Biscuit", "Tux", "Flipper", "Sleet", "Gumdrop",
        "Mumbles", "Puddles", "Snowcone", "Pickles", "Belly Slide", "Chilly", "Nugget", "Dumpling", "Ziggy", "Brrrian",
        "Iceberg", "Wobbles", "Frosty", "Sushi", "Marbles", "Pudding", "Squawk", "Tater", "Popsicle", "Beaky",
        "Slushie", "Cosmo", "Jellybean", "Kevin", "Professor Flap", "Muffin", "Glacier Gary", "Sprinkles", "Noodle",
    };

    public static string Pick(HashSet<string> used)
    {
        for (int tries = 0; tries < 40; tries++)
        {
            string name = Names[Random.Range(0, Names.Length)];
            if (!used.Contains(name)) return name;
        }
        return Names[Random.Range(0, Names.Length)] + " " + Random.Range(2, 99);
    }
}
