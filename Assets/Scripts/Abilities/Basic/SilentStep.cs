using UnityEngine;

/// <summary>
/// Search &amp; Destroy (Justin, Nov 28): hold to move without a sound: no footsteps on any screen and nothing on the
/// sound visualizer (<see cref="PlayerFlag.SilentSteps"/>, synced; <c>PlayerAudio</c> checks it). The meter only
/// lasts about 4 s, so it's for slipping past an angle or onto a site, not a whole round.
/// </summary>
[AbilityInfo("Hold for silent footsteps: nobody hears you move. Lasts about 4 seconds.",
             DisplayName = "Silent Step", Pools = AbilityPool.SearchDestroy)]
public class SilentStep : BasicAbility
{
    public override bool LoudUse => false;
    public override bool HasUseFx => false;

    private bool held;

    protected override void OnPress()
    {
        if (CurrentDuration <= 0.01f) return;
        held = true;
        IsActive = true;
        Owner.SetFlag(PlayerFlag.SilentSteps, true);
    }

    protected override void Deactivate()
    {
        held = false;
        IsActive = false;
        if (Owner != null && IsLocal) Owner.SetFlag(PlayerFlag.SilentSteps, false);
    }

    protected override void FixedUpdate()
    {
        if (IsLocal && held && Owner.IsCaught) Deactivate();
        base.FixedUpdate();
    }
}
