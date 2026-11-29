/// <summary>Places a one-shot device on any surface that reels in the first player to cross the long column in front of it.</summary>
[AbilityInfo("Place it on a floor or wall: once an enemy or object enters its purple beam, it reels in everything in the beam for a second, then breaks.", Pools = AbilityPool.Movement | AbilityPool.Guns | AbilityPool.SearchDestroy)]
public class GravityWell : TrapAbility { }
