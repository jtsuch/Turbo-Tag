/// <summary>Places a bounce pad (the level BouncePad behaviour) on any surface; it launches along the surface's normal.</summary>
[AbilityInfo("Place a bounce pad anywhere: floors, walls, even ceilings. Anyone who touches it gets launched.",
             DisplayName = "Bounce Pad", Pools = AbilityPool.Movement | AbilityPool.Guns)]
public class BouncePadTrap : TrapAbility { }
