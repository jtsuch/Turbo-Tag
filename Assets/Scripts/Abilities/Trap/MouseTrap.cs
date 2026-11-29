/// <summary>Places a mouse trap. The first other player to touch it is held still for a few seconds.</summary>
[AbilityInfo("Place a mouse trap. The first player to step on it is stuck for 3 seconds. Can be shot.", Pools = AbilityPool.Movement | AbilityPool.Guns | AbilityPool.SearchDestroy)]
public class MouseTrap : TrapAbility { }
