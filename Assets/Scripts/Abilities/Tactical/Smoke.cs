using UnityEngine;

/// <summary>Throw a canister that pours out a thick smoke cloud for 14 s. Nothing sees through it. Health modes only. Behaviour: AbilityObjects/Tactical/SmokeObject.</summary>
[AbilityInfo("Throw a canister that pours out a thick smoke cloud for 14 s. Nothing sees through it.", Pools = AbilityPool.Movement | AbilityPool.Guns | AbilityPool.SearchDestroy)]
public class Smoke : ThrowAbility
{}
