using Photon.Pun;
using UnityEngine;

/// <summary>
/// A shield that soaks up the next 50 damage (for up to 12 s): <see cref="BubbleShieldEffect"/> sets
/// <see cref="PlayerHealth.Shield"/>. Health modes only. (Named BubbleShield: the Bubble donut's visual already owns
/// the name ShieldBubble.)
/// </summary>
[AbilityInfo("A shield that soaks up the next 50 damage you take, for up to 10 s. You glow blue while it's up.", DisplayName = "Armored", HealthModesOnly = true, Pools = AbilityPool.Guns | AbilityPool.SearchDestroy)]
public class BubbleShield : QuickAbility
{
    // Search & Destroy upgrade path: the value at levels 0, 1 and 2 (AbilityUpgrades reads it; Justin's table, Nov 14)
    private static readonly AbilityUpgrades.Entry Upgrades = AbilityUpgrades.Power("soaks", 0.5f, 1f, 1.5f, v => $"{v * 50f:0}");
    public override AbilityUpgrades.Entry UpgradePath => Upgrades;

    [TunableParam("Lasts", 1f, 60f)]
    [SerializeField] private float seconds = 10f;

    protected override void Activate()
    {
        PlayerEffect.Apply(typeof(BubbleShieldEffect), Owner, seconds);
        // S&D upgrades: 25 → 50 → 75 soaked (the effect has just set the normal 50)
        if (Owner.Health != null) Owner.Health.Shield = BubbleShieldEffect.Amount * UpgradePower;
        Owner.photonView.RPC(nameof(RPC_BubbleFx), RpcTarget.All, Owner.transform.position + Vector3.up * 1.4f);
    }

    [PunRPC]
    private void RPC_BubbleFx(Vector3 at)
    {
        Sfx.At(SfxKind.ZapUp, at, 0.9f, 30f, 1.2f);
        Vfx.Ring(at, new Color(0.45f, 0.75f, 1f), 40, 4f, 0.35f, 0.5f);
        Vfx.Burst(at, new Color(0.45f, 0.75f, 1f, 0.7f), 20, 2.5f, 0.3f, 0.6f);
    }
}
