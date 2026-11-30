using Photon.Pun;
using UnityEngine;

/// <summary>
/// In the air only: slam straight down at high speed. Landing sends out a shockwave that knocks nearby players
/// and loose objects outward and up (shielded players ignore it).
///   owner key (airborne) → fast fall → first touch → RPC_GroundPound (all: boom, dust ring, shake) → each client
///   pushes the bodies it has authority over.
/// On the ground the key does nothing and the cooldown isn't spent.
/// </summary>
[AbilityInfo("In the air: slam into the ground. The landing knocks everyone nearby away and stuns anyone within 5 m.", Pools = AbilityPool.Movement | AbilityPool.Guns)]
public class GroundPound : QuickAbility
{
    // What every screen plays when this is used (each ability owns its own: Ability.PlayUseFx)
    public override void PlayUseFx(Player player, Vector3 feet, Vector3 chest, bool mine)
    {
        Sfx.At(SfxKind.Whoosh, chest, 1f, 45f, 0.7f);
        Vfx.Burst(chest, Color.white, 12, 4f, 0.25f, 0.4f, direction: Vector3.up, spread: 0.4f);
    }

    [Header("Slam")]
    [TunableParam("Slam Speed", 10f, 150f)]
    [SerializeField] private float slamSpeed = 60f;
    [Tooltip("Share of sideways speed kept when the slam starts (0 = straight down).")]
    [SerializeField, Range(0f, 1f)] private float keepSideways = 0.15f;

    [Header("Shockwave")]
    [TunableParam("Shockwave Radius", 1f, 20f)]
    [SerializeField] private float radius = 6f;
    [TunableParam("Shockwave Push", 1f, 60f)]
    [SerializeField] private float push = 18f;
    [TunableParam("Shockwave Lift", 0f, 40f)]
    [SerializeField] private float lift = 10f;
    [TunableParam("Stun Radius", 0f, 15f)]
    [SerializeField] private float stunRadius = 5f;
    [Tooltip("Stun for the shortest slam (s); it grows with the height fallen.")]
    [TunableParam("Min Stun", 0f, 5f)]
    [SerializeField] private float minStun = 1f;
    [TunableParam("Max Stun", 0f, 8f)]
    [SerializeField] private float maxStun = 4f;
    [Tooltip("Metres fallen (from where the slam started) per extra second of stun: 8 → a jump-height slam stuns " +
             "~1.4 s, a ~8 m drop 2 s, 24 m or more the full 4 s.")]
    [SerializeField] private float metresPerSecond = 8f;

    private static readonly Collider[] overlap = new Collider[64];
    private bool  slamming;
    private float slamStarted, slamFromY;

    public override void HandleInput(AbilityInputEvent inputEvent)
    {
        if (inputEvent != AbilityInputEvent.Down || !IsReady || slamming) return;
        if (Owner.IsGrounded || Owner.IsMagnetized || Owner.IsAnchored) return; // Air only
        Activate();
        StartCooldown();
    }

    protected override void Activate()
    {
        Vector3 v = Body.linearVelocity;
        Body.linearVelocity = new Vector3(v.x * keepSideways, -slamSpeed, v.z * keepSideways);
        Owner.NotePushed();
        slamming    = true;
        slamStarted = Time.time;
        slamFromY   = transform.position.y;
    }

    public override void Cancel() => slamming = false;

    private void FixedUpdate()
    {
        if (!IsLocal || !slamming) return;

        // Keep slamming (nothing slows it), until something stops the fall
        float elapsed = Time.time - slamStarted;
        bool stopped = Owner.IsGrounded || (elapsed > 0.08f && Body.linearVelocity.y > -slamSpeed * 0.3f);
        if (!stopped)
        {
            if (Body.linearVelocity.y > -slamSpeed)
                Body.linearVelocity = new Vector3(Body.linearVelocity.x, -slamSpeed, Body.linearVelocity.z);
            if (elapsed > 4f) slamming = false; // Fell into the void
            return;
        }

        slamming = false;
        // The longer the fall, the longer the stun
        float fallen = Mathf.Max(0f, slamFromY - transform.position.y);
        float stun = Mathf.Clamp(minStun + fallen / Mathf.Max(0.1f, metresPerSecond), minStun, maxStun);
        Owner.photonView.RPC(nameof(RPC_GroundPound), RpcTarget.All, transform.position, stun);
    }

    [PunRPC]
    private void RPC_GroundPound(Vector3 at, float stunSeconds)
    {
        AoeDebug.Sphere(at, radius, new Color(1f, 0.6f, 0.15f), "Ground Pound push");
        AoeDebug.Sphere(at, stunRadius, new Color(1f, 0.9f, 0.3f), $"Ground Pound stun {stunSeconds:0.0} s (feet)");
        Sfx.At(SfxKind.Explosion, at, 0.6f, 60f, 1.4f);
        Sfx.At(SfxKind.Land, at, 1f, 40f, 0.7f);
        Vfx.Ring(at, new Color(0.85f, 0.85f, 0.9f, 0.85f), 40, radius * 2.2f, 0.7f, 0.6f);
        Vfx.Burst(at, new Color(1f, 0.79f, 0.24f), 18, 6f, 0.25f, 0.5f, direction: Vector3.up, spread: 0.8f);

        var local = Player.Local;
        if (local != null)
            Fx.Shake(local == Owner ? 0.45f : Mathf.Clamp01(1f - Vector3.Distance(local.transform.position, at) / (radius * 3f)) * 0.5f);

        // Anyone else within the stun radius is stunned (each screen checks its own player; a shield keeps it off)
        foreach (var p in new System.Collections.Generic.List<Player>(Player.Simulated))   // The person and the host's bots
            if (p != Owner && !p.IsCaught && !p.IsShielded && Vector3.Distance(p.transform.position, at) <= stunRadius)
                PlayerEffect.Apply(typeof(StunnedEffect), p, stunSeconds);

        // Each client pushes what it simulates: its own player and its own or loose props
        int count = Physics.OverlapSphereNonAlloc(at, radius, overlap, Physics.AllLayers, QueryTriggerInteraction.Ignore);
        var done = new System.Collections.Generic.HashSet<Rigidbody>();
        for (int i = 0; i < count; i++)
        {
            Rigidbody rb = overlap[i].attachedRigidbody;
            if (rb == null || rb == Body || rb.isKinematic || !done.Add(rb) || !WorldFx.HasAuthority(rb)) continue;

            Vector3 away = rb.position - at;
            away.y = 0f;
            float falloff = Mathf.Lerp(1f, 0.35f, away.magnitude / radius);
            Vector3 dir = away.sqrMagnitude > 0.01f ? away.normalized : Random.insideUnitSphere;
            dir.y = 0f;
            Vector3 kick = (dir.normalized * push + Vector3.up * lift) * falloff;

            if (rb.TryGetComponent(out Player target))
            {
                if (target.IsCaught) continue;
                WorldFx.Push(rb, kick, ForceMode.VelocityChange, Owner.ActorNumber, "GroundPound");
            }
            else
            {
                WorldFx.Push(rb, kick * rb.mass * 0.6f, ForceMode.Impulse, Owner.ActorNumber, "GroundPound");
            }
        }
    }
}
