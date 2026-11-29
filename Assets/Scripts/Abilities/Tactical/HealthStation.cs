using UnityEngine;

/// <summary>Gun modes (Justin, Nov 28): place a station on the floor that heals you and your team nearby. <see cref="HealthStationObject"/>.</summary>
[AbilityInfo("Place a health station: it heals you and your teammates within 3 m, 10 a second for 30 s. It can be shot down.",
             DisplayName = "Health Station", HealthModesOnly = true, Pools = AbilityPool.Guns)]
public class HealthStation : TrapAbility
{
    protected override bool IsValidSurface(Vector3 normal) => normal.y > 0.7f;   // Floors only

    protected override Quaternion PlacementRotation(RaycastHit hit, Transform view) =>
        Quaternion.Euler(0f, view.eulerAngles.y, 0f);
}
