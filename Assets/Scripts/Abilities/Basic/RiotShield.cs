using UnityEngine;

/// <summary>
/// Search &amp; Destroy (Justin, Nov 28): hold to raise a riot shield in front of you. Bullets coming at your front stop
/// on it (<see cref="Blocks"/>, asked by <c>PlayerGun.Trace</c>); you slow to a walk and can't shoot (the gun is put
/// away: <see cref="PlayerFlag.RiotShield"/>, synced, so every screen draws the shield and every shooter's trace
/// respects it). Flanks and backs are open, and grenades and abilities still reach you.
/// </summary>
[AbilityInfo("Hold to raise a riot shield: bullets from the front stop on it. You walk slowly and can't shoot.",
             DisplayName = "Riot Shield", HealthModesOnly = true, Pools = AbilityPool.SearchDestroy)]
public class RiotShield : BasicAbility
{
    /// <summary>Shots from within this angle of where the shielded player faces are blocked (each side).</summary>
    public const float CoverAngle = 70f;
    private const float WalkSpeed = 0.35f;   // × normal speed while the shield is up

    public override void PlayUseFx(Player player, Vector3 feet, Vector3 chest, bool mine)
    {
        Sfx.At(SfxKind.Place, chest, 0.9f, 30f, 0.8f);
        Vfx.Burst(chest + player.transform.forward * 0.7f, Fx.Cyan, 14, 2.5f, 0.2f, 0.4f);
    }

    private bool held;

    protected override void OnPress()
    {
        if (CurrentDuration <= 0.01f) return;
        held = true;
        IsActive = true;
        Owner.SetFlag(PlayerFlag.RiotShield, true);
        Owner.Modifiers.Set(Stat.Speed, this, WalkSpeed);
    }

    protected override void Deactivate()
    {
        held = false;
        IsActive = false;
        if (Owner == null || !IsLocal) return;
        Owner.SetFlag(PlayerFlag.RiotShield, false);
        Owner.Modifiers.Remove(Stat.Speed, this);
    }

    protected override void FixedUpdate()
    {
        if (IsLocal && held && (Owner.IsCaught || Owner.IsHeld)) Deactivate();
        base.FixedUpdate();
    }

    // ─── Every screen ─────────────────────────────────────────────────────────

    /// <summary>True when a shot travelling along <paramref name="dir"/> meets <paramref name="target"/>'s shield.</summary>
    public static bool Blocks(Player target, Vector3 dir)
    {
        if (target == null || !target.Has(PlayerFlag.RiotShield)) return false;
        Vector3 facing = Vector3.ProjectOnPlane(target.transform.forward, Vector3.up);
        Vector3 incoming = Vector3.ProjectOnPlane(-dir, Vector3.up);
        if (facing.sqrMagnitude < 0.01f || incoming.sqrMagnitude < 0.01f) return false;
        return Vector3.Angle(facing, incoming) <= CoverAngle;
    }

    /// <summary>Where a blocked shot stops: the middle of the shield (half way up the body, in front).</summary>
    public static Vector3 FacePoint(Player target) =>
        target.transform.position + Vector3.up * (BodyHeight(target) * 0.5f)
        + Vector3.ProjectOnPlane(target.transform.forward, Vector3.up).normalized * 0.8f;

    // Feet to the top of the head (the collider, ~2.9 m): the shield covers all of it, since it blocks headshots too
    private static float BodyHeight(Player target) => Mathf.Max(0.5f, target.TopY - target.transform.position.y);

    private GameObject shield;

    private void LateUpdate()
    {
        bool up = Owner != null && Owner.Has(PlayerFlag.RiotShield) && !Owner.IsCaught;
        if (up && shield == null) shield = BuildShield();
        if (shield == null) return;
        if (shield.activeSelf != up) shield.SetActive(up);
        if (!up) return;
        // Your own view: on the left flipper's handle, at the arms' scale (other screens see it in front of the body)
        if (OnMyScreen && FirstPersonArms.TryHold(shield.transform, true, Quaternion.identity, new Vector3(0.12f, 0.05f, 0.08f), 0.42f)) return;
        // Held flat in front, upright whatever the body does
        Vector3 forward = Vector3.ProjectOnPlane(Owner.transform.forward, Vector3.up).normalized;
        shield.transform.SetPositionAndRotation(FacePoint(Owner), Quaternion.LookRotation(forward));
        float width = Mathf.Max(0.5f, Owner.Size);
        shield.transform.localScale = new Vector3(width, BodyHeight(Owner) * 0.95f / 1.9f, width);   // Built 1.9 tall
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        if (shield != null) shield.SetActive(false);
    }

    private void OnDestroy()
    {
        if (shield != null) Destroy(shield);
    }

    // A clear blue pane with a dark rim and a viewing slit; no collider (the gun trace decides what it stops)
    private GameObject BuildShield()
    {
        var root = new GameObject($"Riot Shield ({Owner.DisplayName})");
        var pane = MakePart(root.transform, new Vector3(0f, 0f, 0f), new Vector3(1.3f, 1.9f, 0.06f), new Color(0.55f, 0.8f, 1f, 0.32f), true);
        pane.name = "Pane";
        MakePart(root.transform, new Vector3(0f, 0.97f, 0f), new Vector3(1.36f, 0.08f, 0.1f), new Color(0.12f, 0.14f, 0.2f), false);
        MakePart(root.transform, new Vector3(0f, -0.97f, 0f), new Vector3(1.36f, 0.08f, 0.1f), new Color(0.12f, 0.14f, 0.2f), false);
        MakePart(root.transform, new Vector3(0.66f, 0f, 0f), new Vector3(0.08f, 1.94f, 0.1f), new Color(0.12f, 0.14f, 0.2f), false);
        MakePart(root.transform, new Vector3(-0.66f, 0f, 0f), new Vector3(0.08f, 1.94f, 0.1f), new Color(0.12f, 0.14f, 0.2f), false);
        if (OnMyScreen) foreach (var r in root.GetComponentsInChildren<Renderer>()) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return root;
    }

    private static Material clearMat, rimMat;

    private static GameObject MakePart(Transform parent, Vector3 pos, Vector3 scale, Color color, bool clear)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        var r = go.GetComponent<Renderer>();
        if (clear)
        {
            if (clearMat == null) clearMat = new Material(Shader.Find("Sprites/Default")) { color = color };
            r.sharedMaterial = clearMat;
        }
        else
        {
            if (rimMat == null)
            {
                rimMat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                rimMat.SetColor("_BaseColor", color);
            }
            r.sharedMaterial = rimMat;
        }
        return go;
    }
}
