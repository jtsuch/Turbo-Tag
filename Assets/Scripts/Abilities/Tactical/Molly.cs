using UnityEngine;

/// <summary>A fire bottle: bursts into a pool of flames that burns anyone standing in it (30 a second, 5 s). Health modes only. Behaviour: AbilityObjects/Tactical/MollyObject.</summary>
[AbilityInfo("A fire bottle: bounces off walls, bursts on the floor into flames that burn anyone standing in them (30 a second, 5 s).", HealthModesOnly = true, Pools = AbilityPool.SearchDestroy)]
public class Molly : ThrowAbility
{}
