using System;

/// <summary>
/// Player-facing text for an ability, shown in Pregame (and anywhere else abilities are listed).
/// The display name comes from the class name ("ZipGrapple" → "Zip Grapple") unless set here.
/// Usage: [AbilityInfo("Hold to glide.", Pools = AbilityPool.Movement | AbilityPool.Guns | AbilityPool.SearchDestroy)] public class Flappy : BasicAbility { … }
/// </summary>
/// <summary>
/// The ability pools (Nov 28, Justin's ability review): Movement (Tag, Protect the President, Keep Away, Race), Guns
/// (Free for All, Team Deathmatch, Last Man Standing) and Search &amp; Destroy. Hunter takes Movement and Guns for now.
/// </summary>
[Flags]
public enum AbilityPool
{
    None          = 0,
    Movement      = 1 << 0,
    Guns          = 1 << 1,
    SearchDestroy = 1 << 2,
    All           = Movement | Guns | SearchDestroy,
}

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public class AbilityInfoAttribute : Attribute
{
    public readonly string Description;
    public string DisplayName { get; set; }

    /// <summary>Only offered in modes where players have health (gun modes): damage, blinds, smokes, healing.</summary>
    public bool HealthModesOnly { get; set; }

    /// <summary>Which modes' pools offer it (<see cref="GameMode.Pool"/>); every pool by default. Freeplay offers everything.</summary>
    public AbilityPool Pools { get; set; } = AbilityPool.All;

    public AbilityInfoAttribute(string description) => Description = description;
}
