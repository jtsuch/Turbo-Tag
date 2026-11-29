using UnityEngine;

/// <summary>Gun modes with respawns (Justin, Nov 28): your team's next respawn can come back here, once. <see cref="RespawnBeaconObject"/>.</summary>
[AbilityInfo("Place a respawn beacon: the next of your team to respawn comes back at it instead (once). Enemies can shoot it.",
             DisplayName = "Respawn Beacon", HealthModesOnly = true, Pools = AbilityPool.Guns)]
public class RespawnBeacon : TrapAbility
{
    protected override bool IsValidSurface(Vector3 normal) => normal.y > 0.7f;

    protected override Quaternion PlacementRotation(RaycastHit hit, Transform view) =>
        Quaternion.Euler(0f, view.eulerAngles.y, 0f);
}
