using UnityEngine;
using UnityEngine.Serialization;

/// <summary>
/// Base for instant abilities with a cooldown (dash, launch, shrink). Fires on key-down only
/// and never waits for the Action key, so it can be used while aiming a throw.
/// Subclasses implement <see cref="Activate"/>.
/// </summary>
public abstract class QuickAbility : Ability
{
    [Header("Cooldown")]
    [FormerlySerializedAs("dashCooldown")]
    [FormerlySerializedAs("launchCooldown")]
    [FormerlySerializedAs("shrinkCooldown")]
    [SerializeField] protected float cooldown = 3f;

    public override AbilitySlot Slot         => AbilitySlot.Quick;
    public override float       BaseCooldown => cooldown;

    /// <summary>
    /// Seconds between the press and the effect on the user's screen (Justin, Nov 29: the flipper's cast animation shows
    /// it being used first). The cooldown, sound and animation start on the press. Movement bursts keep it short.
    /// </summary>
    public virtual float CastDelay => 0.15f;

    public override void HandleInput(AbilityInputEvent inputEvent)
    {
        if (inputEvent != AbilityInputEvent.Down || !IsReady) return;
        StartCooldown();   // Uses, the cast animation and its sound: now
        float delay = IsLocal ? CastDelay : 0f;
        if (delay <= 0f) Activate();
        else StartCoroutine(ActivateAfter(delay));
    }

    private System.Collections.IEnumerator ActivateAfter(float delay)
    {
        yield return new WaitForSeconds(delay);
        // Not if it was switched off, or the user went down or got held in the meantime
        if (isActiveAndEnabled && Owner != null && !Owner.IsCaught && !Owner.IsHeld) Activate();
    }

    protected abstract void Activate();
}
