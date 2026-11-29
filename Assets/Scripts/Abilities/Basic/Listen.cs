using UnityEngine;

/// <summary>
/// Search &amp; Destroy (Justin, Nov 28): hold to listen. Everything you hear carries 40% further (footsteps, abilities,
/// gunfire: <see cref="Hearing.Range"/>, which <c>Sfx</c> and the sound visualizer read), but you can't move or jump
/// while you do. Local only: nobody else can tell you're listening.
/// </summary>
[AbilityInfo("Hold to listen: you hear everything 40% further away, but you can't move while listening.", Pools = AbilityPool.SearchDestroy)]
public class Listen : BasicAbility
{
    private const float RangeBoost = 1.4f;

    public override bool LoudUse => false;   // Silent: not on anyone's sound visualizer
    public override bool HasUseFx => false;

    private bool held;

    protected override void OnPress()
    {
        if (CurrentDuration <= 0.01f) return;
        held = true;
        IsActive = true;
        Owner.Modifiers.Set(Stat.Speed, this, 0f);
        Owner.Modifiers.Set(Stat.Jump, this, 0f);
        Hearing.Range = RangeBoost;
        if (AudioManager.Instance != null) AudioManager.Instance.MuffleMusic(true);
        Sfx.Here(SfxKind.Heartbeat, 0.35f, 0.9f);
        if (Body != null) Body.linearVelocity = new Vector3(0f, Body.linearVelocity.y, 0f);
    }

    protected override void Deactivate()
    {
        held = false;
        IsActive = false;
        if (Owner == null || !IsLocal) return;
        Owner.Modifiers.Remove(Stat.Speed, this);
        Owner.Modifiers.Remove(Stat.Jump, this);
        Hearing.Range = 1f;
        if (AudioManager.Instance != null) AudioManager.Instance.MuffleMusic(false);
    }

    protected override void FixedUpdate()
    {
        if (IsLocal && held && Owner.IsCaught) Deactivate();
        base.FixedUpdate();
    }

    private void OnDestroy()
    {
        if (!IsLocal) return;
        Hearing.Range = 1f;
        if (AudioManager.Instance != null) AudioManager.Instance.MuffleMusic(false);
    }
}

/// <summary>
/// How far the local player hears, × every positional sound's range (1 = normal; Listen raises it while held).
/// Read by <c>Sfx.At</c>, <c>Sfx.ClipAt</c> and the sound visualizer.
/// </summary>
public static class Hearing
{
    public static float Range { get; set; } = 1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => Range = 1f;
}
