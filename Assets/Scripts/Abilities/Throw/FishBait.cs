/// <summary>Throws a fish that makes every other penguin nearby stare at it (see <see cref="FishBaitObject"/>).</summary>
[AbilityInfo("Throw a fish. Every other penguin within 10 m can't stop staring at it.", Pools = AbilityPool.Movement | AbilityPool.Guns | AbilityPool.SearchDestroy)]
public class FishBait : ThrowAbility { }
