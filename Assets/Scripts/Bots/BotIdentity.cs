using Photon.Pun;

/// <summary>
/// How a penguin knows it's a bot: the host spawns bots with instantiation data { <see cref="Marker"/>, actor }
/// (<see cref="Spawner.SpawnBot"/>), which every client receives with the PhotonView before any Awake runs.
/// </summary>
public static class BotIdentity
{
    public const string Marker = "bot";

    public static bool TryGet(PhotonView view, out int actor)
    {
        actor = 0;
        var data = view != null ? view.InstantiationData : null;
        if (data == null || data.Length < 2 || !(data[0] is string tag) || tag != Marker) return false;
        actor = System.Convert.ToInt32(data[1]);
        return actor > 0;
    }

    public static bool IsBot(PhotonView view) => TryGet(view, out _);
}
