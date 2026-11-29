using Photon.Pun;
using UnityEngine;

/// <summary>
/// Placed Decoy: a copy of the placer (their colour, outfit, skeleton and Animator, walking) that walks straight ahead
/// along the floor at a walk, stopping at walls, for <see cref="TacticalTrapObject.lifetime"/> (12 s). Every screen
/// walks its own copy from the spawn (same start, facing and time, so they agree). Shot, it pops
/// (<see cref="Shootable"/>, 1 health); an enemy whose own screen sees them touch it is stunned 3 s
/// (<see cref="Player.HoldFor"/>), then it pops.
/// Attach to: Resources/Object/DecoyClone (PhotonView + a trigger capsule; built by NewAbilitySetup).
/// </summary>
public class DecoyCloneObject : TacticalTrapObject
{
    [TunableParam("Walk Speed", 1f, 12f)]
    [SerializeField] private float walkSpeed = 4.5f;
    [TunableParam("Stun Seconds", 0.5f, 8f)]
    [SerializeField] private float stunSeconds = 3f;

    private Transform body;
    private Animator animator;
    private bool popped;
    private Vector3 heading;

    protected override void Awake()
    {
        base.Awake();
        Shootable.Ensure(gameObject, 1f, 0.8f);
    }

    protected override void Start()
    {
        base.Start();
        var placeholder = transform.Find("Placeholder");   // Only for the placing hologram
        if (placeholder != null) placeholder.gameObject.SetActive(false);
        heading = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        if (heading.sqrMagnitude < 0.01f) heading = Vector3.forward;
        var source = Player.Find(PlacerActor);
        if (source == null) return;
        body = PlayerCorpse.CreateCopy(source, $"Decoy Body ({source.DisplayName})", out _);
        if (body == null) return;
        foreach (var j in body.GetComponentsInChildren<Joint>(true)) Destroy(j);
        foreach (var c in body.GetComponentsInChildren<Collider>(true)) Destroy(c);
        foreach (var r in body.GetComponentsInChildren<Rigidbody>(true)) Destroy(r);
        body.SetParent(transform, false);
        body.localPosition = Vector3.zero;
        body.localRotation = Quaternion.identity;
        var anim = source.Animation != null ? source.Animation.Animator : null;
        if (anim != null && anim.runtimeAnimatorController != null)
        {
            animator = body.gameObject.AddComponent<Animator>();
            animator.avatar = anim.avatar;
            animator.runtimeAnimatorController = anim.runtimeAnimatorController;
            animator.applyRootMotion = false;
            animator.Rebind();
        }
    }

    private bool walking = true;
    private float stepTimer;
    private static AudioClip[] steps;

    private void Update()
    {
        if (popped) return;
        if (animator != null)
        {
            animator.SetFloat("MovementSpeed", walking ? 0.45f : 0f);
            animator.SetBool("onGround", true);
        }
        if (!walking) return;

        // Straight ahead; stop at a wall, follow the floor (and walk off edges)
        Vector3 pos = transform.position;
        if (Physics.Raycast(pos + Vector3.up * 1f, heading, out RaycastHit wall, 0.9f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
            && wall.collider.GetComponentInParent<Player>() == null)   // Players don't stop it: it walks into them
        {
            walking = false;
            return;
        }
        stepTimer -= Time.deltaTime;
        if (stepTimer <= 0f)
        {
            stepTimer = 0.36f;
            steps ??= Resources.LoadAll<AudioClip>("Sfx/PenguinSteps");
            if (steps.Length > 0) Sfx.ClipAt(steps[Random.Range(0, steps.Length)], pos + Vector3.up * 0.1f, 0.6f, 32f, Random.Range(0.95f, 1.08f));
        }
        Vector3 next = pos + heading * walkSpeed * Time.deltaTime;
        if (Physics.Raycast(next + Vector3.up * 1.2f, Vector3.down, out RaycastHit ground, 2.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
            && ground.collider.GetComponentInParent<Player>() == null)
            next.y = ground.point.y;
        else next.y -= 12f * Time.deltaTime;   // (a player under it: keeps falling past, never stands on heads)
        transform.SetPositionAndRotation(next, Quaternion.LookRotation(heading));
        if (next.y < pos.y - 30f) Pop();
    }

    private void OnTriggerEnter(Collider other) => TryStun(other);
    private void OnTriggerStay(Collider other) => TryStun(other);

    private void TryStun(Collider other)
    {
        if (popped) return;
        var player = other.GetComponentInParent<Player>();
        if (player == null || !player.IsLocal || player.IsCaught) return;
        if (player.ActorNumber == PlacerActor || !player.AffectedByTrap(PlacerActor)) return;   // The placer and their team walk through it
        player.HoldFor(stunSeconds);
        PlayerEffect.Apply(typeof(StunnedEffect), player, stunSeconds);
        photonView.RPC(nameof(RPC_Pop), RpcTarget.All);
    }

    private void Pop() => photonView.RPC(nameof(RPC_Pop), RpcTarget.All);

    [PunRPC]
    private void RPC_Pop()
    {
        if (popped) return;
        popped = true;
        Vector3 at = transform.position + Vector3.up * 1.2f;
        Vfx.Burst(at, Color.white, 24, 3.5f, 0.35f, 0.5f);
        Sfx.At(SfxKind.Pop, at, 0.8f, 35f);
        if (body != null) body.gameObject.SetActive(false);
        foreach (var c in GetComponentsInChildren<Collider>()) c.enabled = false;
        if (photonView.IsMine) Invoke(nameof(Remove), 0.2f);
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        // Popped by a shot (Shootable breaks it) or its time ran out: a puff either way
        if (!popped && body != null && gameObject.scene.isLoaded)
        {
            Vfx.Burst(transform.position + Vector3.up * 1.2f, Color.white, 18, 3f, 0.3f, 0.45f);
            Sfx.At(SfxKind.Pop, transform.position + Vector3.up, 0.6f, 30f);
        }
    }
}
