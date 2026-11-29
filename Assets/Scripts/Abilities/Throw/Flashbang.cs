/// <summary>Throws a flashbang that blinds anyone looking at it when it pops.</summary>
// Gun modes only (Justin, Nov 14)
[AbilityInfo("Pops after a moment and blinds anyone looking at it. Up close it partly blinds you even if you look away.", Pools = AbilityPool.Movement | AbilityPool.Guns | AbilityPool.SearchDestroy)]
public class Flashbang : ThrowAbility { }
