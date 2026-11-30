using UnityEngine;

/// <summary>
/// Placed Health Station: every screen heals its own player while they stand within <see cref="radius"/> of it, if
/// they're the placer or on the placer's team (<see cref="Player.IsTeammateOf"/>; in Free for All only the placer).
/// Lasts <see cref="TacticalTrapObject.lifetime"/> (30 s); shootable (<see cref="Shootable"/>, 60).
/// Attach to: Resources/Object/HealthStation (PhotonView; built by NewAbilitySetup).
/// </summary>
public class HealthStationObject : TacticalTrapObject
{
    [TunableParam("Heal / s", 1f, 50f)]
    [SerializeField] private float healPerSecond = 10f;
    [TunableParam("Radius", 1f, 10f)]
    [SerializeField] private float radius = 3f;

    private float pulse;

    protected override void Awake()
    {
        base.Awake();
        Shootable.Ensure(gameObject, 60f, 0.7f);
    }

    protected override void Start()
    {
        base.Start();
        GroundRing.Show(transform.position, radius, new Color(0.35f, 1f, 0.5f), 1.2f);
    }

    private void Update()
    {
        bool pulseNow = (pulse -= Time.deltaTime) <= 0f;
        if (pulseNow) pulse = 0.6f;
        foreach (var local in Player.Simulated)   // The person and the host's bots
        {
            if (local.IsCaught || local.Health == null) continue;
            bool mine = local.ActorNumber == PlacerActor || local.IsTeammateOf(PlacerActor);
            if (!mine || (local.transform.position - transform.position).sqrMagnitude > radius * radius) continue;
            if (local.Health.Current >= local.Health.Max) continue;
            local.Health.Heal(healPerSecond * Time.deltaTime);
            if (!pulseNow) continue;
            if (local.IsHuman) Sfx.Here(SfxKind.Heal, 0.2f, 1.3f);
            Vfx.Burst(local.transform.position + Vector3.up * 1.2f, new Color(0.35f, 1f, 0.5f), 6, 1.5f, 0.12f, 0.5f);
        }
    }
}
