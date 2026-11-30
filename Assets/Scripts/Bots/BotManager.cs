using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;
using UnityEngine.SceneManagement;
using Hashtable = ExitGames.Client.Photon.Hashtable;

/// <summary>
/// In a level, on the host: gives every bot in the room a penguin (and removes the penguins of bots taken out),
/// deals each bot a loadout of abilities it knows how to use (BotAbilities.Supported, allowed in the mode), and
/// makes room for people: when a person joins a full room, the newest bot leaves. A new host picks them all up (the
/// old host's bot penguins leave with it). Made for every level by <see cref="Install"/>.
/// </summary>
public class BotManager : MonoBehaviour
{
    private float nextCheck;
    private readonly HashSet<int> dealt = new();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        SceneManager.sceneLoaded += (_, _) => Ensure();
        Ensure();
    }

    private static void Ensure()
    {
        if (FindFirstObjectByType<GameModeManager>() == null || FindFirstObjectByType<BotManager>() != null) return;
        new GameObject("Bot Manager").AddComponent<BotManager>();
    }

    private void Update()
    {
        if (Time.time < nextCheck) return;
        nextCheck = Time.time + 0.25f;
        if (!PhotonNetwork.InRoom || !PhotonNetwork.IsMasterClient || Spawner.Instance == null) return;

        // People first: a full room loses its newest bot
        var room = PhotonNetwork.CurrentRoom;
        if (room.PlayerCount + BotRoster.Count > RoomFactory.MaxPlayers) BotRoster.RemoveNewest();

        var bots = new List<BotPlayer>(BotRoster.All);   // A copy: spawning and admitting change the roster as we go
        if (bots.Count > 0) BotNav.EnsureLoaded();

        // A penguin for every bot; none for bots that are gone
        var wanted = new HashSet<int>();
        foreach (var bot in bots) wanted.Add(bot.ActorNumber);
        foreach (var p in new List<Player>(Player.All))
            if (p != null && p.IsBot && p.IsLocal && !wanted.Contains(p.ActorNumber)) PhotonNetwork.Destroy(p.gameObject);
        foreach (var bot in bots)
        {
            if (Player.Find(bot.ActorNumber) != null) continue;
            // Added during a match: admitted like a person joining (a fresh score, the mode's role)
            // (Only once the match is running: arriving with everyone, they keep the roles Pregame dealt)
            var gm = GameModeManager.Instance;
            if (gm != null && gm.Phase != MatchPhase.Waiting && NetProps.Of(bot, PlayerKeys.MatchId, 0) != NetProps.Room(RoomKeys.MatchId, 0))
                JoinInProgress.AdmitBot(bot);
            DealLoadout(bot);
            Spawner.Instance.SpawnBot(bot.ActorNumber);   // All at once: they arrive during the fly-over
        }
        foreach (var p in Player.All)
            if (p != null && p.IsBot && p.IsLocal && dealt.Add(p.ActorNumber) && p.Abilities != null) p.Abilities.ReapplyLoadout();
    }

    // A loadout the bot can use, re-dealt each level (the mode decides what's allowed)
    private void DealLoadout(BotPlayer bot)
    {
        int seed = NetProps.Of(bot, BotKeys.Seed, bot.ActorNumber) ^ NetProps.Room(RoomKeys.MatchId, 0);
        var ids = BotAbilities.PickLoadout(new System.Random(seed));
        var props = new Hashtable();
        string[] keys = { PlayerKeys.AbilityBasic, PlayerKeys.AbilityQuick, PlayerKeys.AbilityThrow, PlayerKeys.AbilityTrap };
        for (int i = 0; i < 4; i++) if (!string.IsNullOrEmpty(ids[i])) props[keys[i]] = ids[i];
        if (props.Count > 0) BotRoster.Set(bot.ActorNumber, props);
        dealt.Remove(bot.ActorNumber);
    }

    private void OnDestroy() => BotNav.Unload();
}
