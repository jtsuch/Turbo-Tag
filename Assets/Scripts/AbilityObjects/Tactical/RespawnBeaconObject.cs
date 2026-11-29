using System.Collections.Generic;
using Photon.Pun;
using UnityEngine;

/// <summary>
/// Placed Respawn Beacon: the next respawn of its placer or a teammate during a live match comes back here instead of
/// a spawn point (<see cref="TryUse"/>, asked by <c>Spawner.RespawnLocalPlayer</c>), then it's used up. Stays until used,
/// shot (<see cref="Shootable"/>, 50) or the round resets. The respawning client uses it at once and tells everyone;
/// two teammates respawning in the same instant could both come back here (harmless: rare, and it's still used up).
/// Attach to: Resources/Object/RespawnBeacon (PhotonView; built by NewAbilitySetup).
/// </summary>
public class RespawnBeaconObject : TacticalTrapObject
{
    private static readonly List<RespawnBeaconObject> all = new();
    private bool used;

    protected override void Awake()
    {
        base.Awake();
        Shootable.Ensure(gameObject, 50f, 0.6f);
    }

    private void OnEnable() => all.Add(this);
    private void OnDisable() => all.Remove(this);

    /// <summary>
    /// Local player respawning: a beacon of theirs or their team's to come back at (their own first), during a live
    /// match. Marks it used here at once and tells everyone; the placer removes it.
    /// </summary>
    public static bool TryUse(Player local, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = default;
        var manager = GameModeManager.Instance;
        if (local == null || manager == null || manager.Phase != MatchPhase.Active) return false;

        RespawnBeaconObject best = null;
        foreach (var beacon in all)
        {
            if (beacon == null || beacon.used) continue;
            bool own = beacon.PlacerActor == local.ActorNumber;
            if (!own && !local.IsTeammateOf(beacon.PlacerActor)) continue;
            if (best == null || own) best = beacon;
            if (own) break;
        }
        if (best == null) return false;

        best.used = true;
        best.photonView.RPC(nameof(RPC_Used), RpcTarget.All, local.ActorNumber);
        position = best.transform.position + Vector3.up * 0.2f;
        rotation = Quaternion.Euler(0f, best.transform.eulerAngles.y, 0f);
        return true;
    }

    [PunRPC]
    private void RPC_Used(int actor)
    {
        used = true;
        Sfx.At(SfxKind.Respawn, transform.position + Vector3.up, 0.9f, 40f);
        Vfx.Burst(transform.position + Vector3.up, new Color(0.4f, 0.8f, 1f), 30, 5f, 0.25f, 0.7f);
        if (photonView.IsMine) Invoke(nameof(Remove), 0.3f);
    }

    private Transform blinkLight;

    private void Update()
    {
        // A slow blink so the placer's team (and anyone looking) can spot it
        if (blinkLight == null) blinkLight = transform.Find("Light");
        if (blinkLight == null) return;
        bool on = Mathf.Repeat(Time.time, 1.2f) < 0.6f;
        if (on && !blinkLight.gameObject.activeSelf) Sfx.At(SfxKind.Tick, transform.position + Vector3.up * 1.4f, 0.25f, 14f, 1.6f);
        blinkLight.gameObject.SetActive(on);
    }
}
