using Photon.Pun;
using UnityEngine;

/// <summary>
/// Sends out a small recon drone (Resources/Object/Drone, <see cref="DroneObject"/>) that flies where you look for a few
/// seconds, scanning: enemies near it show for you and your team. Can be shot down. Health modes only.
/// </summary>
[AbilityInfo("Send out a little drone that flies where you look, revealing enemies near it to your team. Can be shot down.", HealthModesOnly = true, Pools = AbilityPool.SearchDestroy)]
public class Drone : QuickAbility
{
    // Search & Destroy upgrade path: the value at levels 0, 1 and 2 (AbilityUpgrades reads it; Justin's table, Nov 14)
    private static readonly AbilityUpgrades.Entry Upgrades = AbilityUpgrades.Power("scan radius", 0.75f, 1f, 1.25f, v => $"{v * 15f:0.#} m");
    public override AbilityUpgrades.Entry UpgradePath => Upgrades;

    [TunableParam("Flight Speed", 2f, 40f)]
    [SerializeField] private float flightSpeed = 13f;

    protected override void Activate()
    {
        var cam = PlayerCam.Local != null ? PlayerCam.Local.Camera.transform : transform;
        FromLeftHand(cam, 1.2f, out Vector3 start, out Vector3 dir);   // Let go from the left flipper
        PhotonNetwork.Instantiate(ResourcePath, start, Quaternion.LookRotation(dir), 0,
            SpawnData.Create(dir * flightSpeed, UpgradePower, Owner.photonView.ViewID));   // S&D: the scan radius ×
        Sfx.Here(SfxKind.ZapUp, 0.6f, 1.4f);
    }
}
