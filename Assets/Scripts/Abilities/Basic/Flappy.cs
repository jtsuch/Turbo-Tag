using UnityEngine;

/// <summary>
/// Glider: while held in the air, caps fall speed, boosts air control and lets you go a little faster across (×1.15); while still rising it holds up
/// part of gravity, so a jump (or launch) with Flappy held goes higher and further. Jumping off the ground with it
/// held adds an extra upward kick (<c>groundJumpBoost</c>). Drains duration only while actually airborne. In S&amp;D the
/// jump boost and lift start at half and are upgraded to full (<see cref="Ability.UpgradePower"/>). Going prone while
/// gliding gives no dive boost (PlayerMovement).
/// </summary>
[AbilityInfo("Hold in the air to glide: you fall slowly, steer much better and jumps carry higher.", Pools = AbilityPool.Movement | AbilityPool.Guns | AbilityPool.SearchDestroy)]
public class Flappy : BasicAbility
{
    // Search & Destroy upgrade path: the value at levels 0, 1 and 2 (AbilityUpgrades reads it; Justin's table, Nov 14)
    private static readonly AbilityUpgrades.Entry Upgrades = AbilityUpgrades.Power("jump boost", 0.5f, 0.75f, 1f, v => $"{v * 100f:0}%");
    public override AbilityUpgrades.Entry UpgradePath => Upgrades;
    // What every screen plays when this is used (each ability owns its own: Ability.PlayUseFx)
    public override void PlayUseFx(Player player, Vector3 feet, Vector3 chest, bool mine)
    {
        Sfx.At(SfxKind.Flap, chest, 0.8f);
        Vfx.Burst(chest, Color.white, 10, 3f, 0.25f, 0.5f);
    }

    [Header("Glide")]
    [TunableParam("Glide Fall Speed", 0f, 10f)]
    [SerializeField] private float glideFallSpeed = 2f;
    [TunableParam("Air Control Boost", 1f, 20f)]
    [SerializeField] private float airControlMultiplier = 5f;
    [Tooltip("Share of gravity the wings hold up while still rising, so a held jump carries higher and further.")]
    [TunableParam("Rising Lift", 0f, 1f)]
    [SerializeField] private float risingLift = 0.55f;
    [Tooltip("Extra upward speed (m/s) for a jump off the ground with Flappy already held.")]
    [TunableParam("Ground Jump Boost", 0f, 30f)]
    [SerializeField] private float groundJumpBoost = 6f;
    [Tooltip("Horizontal speed multiplier while gliding (air steering reaches this much more speed).")]
    [TunableParam("Glide Speed", 1f, 2f)]
    [SerializeField] private float glideSpeedMultiplier = 1.15f;

    private bool held, groundedLastStep;

    protected override void Awake()
    {
        base.Awake();
        if (Owner != null) Owner.Jumped += OnJumped;
    }

    private void OnDestroy()
    {
        if (Owner != null) Owner.Jumped -= OnJumped;
    }

    // Held on the ground, then jumped: flap hard (wall jumps and double jumps don't count)
    private void OnJumped()
    {
        if (!IsLocal || !held || !groundedLastStep || groundJumpBoost <= 0f) return;
        Vector3 v = Body.linearVelocity;
        Body.linearVelocity = new Vector3(v.x, v.y + groundJumpBoost * UpgradePower * Mathf.Sqrt(Owner.AbilityPower), v.z);
    }

    /// <summary>True while gliding (held in the air), on the owner. The animation controller syncs it.</summary>
    public bool IsGliding => IsActive;

    protected override void OnPress()   => held = true;
    protected override void OnRelease() => Deactivate();

    protected override void Deactivate()
    {
        held     = false;
        IsActive = false;
        if (Owner != null) { Owner.Modifiers.Remove(Stat.AirControl, this); Owner.Modifiers.Remove(Stat.Speed, this); }
    }

    // Runs at the physics rate so gliding feels the same at any frame rate
    protected override void FixedUpdate()
    {
        if (IsLocal && held)
        {
            groundedLastStep = Owner.IsGrounded;
            IsActive = !Owner.IsGrounded;
            if (IsActive)
            {
                // Air control stays boosted for the whole glide; falling is limited, rising is carried on
                Owner.Modifiers.Set(Stat.AirControl, this, airControlMultiplier);
                Owner.Modifiers.Set(Stat.Speed, this, glideSpeedMultiplier); // A little faster across while flapping
                if (Body.linearVelocity.y > 0f && Body.useGravity)
                    Body.AddForce(-Physics.gravity * risingLift * UpgradePower, ForceMode.Acceleration);
                if (Body.linearVelocity.y < -glideFallSpeed)
                    Body.linearVelocity = new Vector3(Body.linearVelocity.x, -glideFallSpeed, Body.linearVelocity.z);
            }
            else
            {
                Owner.Modifiers.Remove(Stat.AirControl, this);
                Owner.Modifiers.Remove(Stat.Speed, this);
            }
        }

        if (!held) groundedLastStep = false;
        base.FixedUpdate();
    }
}
