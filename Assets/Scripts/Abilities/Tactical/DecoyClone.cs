using UnityEngine;

/// <summary>
/// Movement and gun modes (Justin, Nov 28): place a copy of yourself that walks straight ahead. Shot, it pops; an enemy
/// who touches it is stunned 3 s. Named DecoyClone because the Decoys donut's walker already has the name Decoy.
/// <see cref="DecoyCloneObject"/>.
/// </summary>
[AbilityInfo("Place a clone of yourself that walks straight ahead. Shoot it and it pops; an enemy who touches it is stunned for 3 s.",
             DisplayName = "Decoy", Pools = AbilityPool.Movement | AbilityPool.Guns)]
public class DecoyClone : TrapAbility
{
    protected override bool IsValidSurface(Vector3 normal) => normal.y > 0.7f;

    // Faces where you look, so it walks that way
    protected override Quaternion PlacementRotation(RaycastHit hit, Transform view) =>
        Quaternion.Euler(0f, view.eulerAngles.y, 0f);

    protected override bool NeedsFreeSpace => false;   // Its box is the body: a trigger, it can start against a wall
}
