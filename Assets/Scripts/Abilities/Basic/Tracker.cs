using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Search &amp; Destroy (Justin, Nov 28): hold to see enemies' recent footsteps. The local player's copy keeps a short
/// trail for every enemy it can see moving on the ground (a print every stride, the last <see cref="KeepSeconds"/>);
/// while held, the prints glow on the floor, fading with age, pointing the way each enemy walked. Local only.
/// Crouch walking leaves no prints (it's silent too), so careful players can't be tracked.
/// </summary>
[AbilityInfo("Hold to see enemies' footprints within 40 m from the last few seconds. Crouch walking and Silent Step leave none.", Pools = AbilityPool.SearchDestroy)]
public class Tracker : BasicAbility
{
    private const float KeepSeconds = 6f;
    private const float Stride = 1.1f;   // Metres between prints
    private const float ShowRange = 40f; // Prints further than this from you don't show

    public override bool LoudUse => false;
    public override bool HasUseFx => false;

    private struct Print
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public float Time;
        public bool Left;
    }

    private readonly Dictionary<int, List<Print>> prints = new();
    private readonly Dictionary<int, Vector3> lastPrint = new();
    private readonly Dictionary<int, bool> lastFoot = new();
    private readonly List<GameObject> shown = new();
    private bool held;

    protected override void OnPress()
    {
        if (CurrentDuration <= 0.01f) return;
        held = true;
        IsActive = true;
        if (!RecordedAudio.PlayAbility(Id, "Use", Owner.transform.position, true, 0.6f)) Sfx.Here(SfxKind.Shimmer, 0.35f, 0.7f);
    }

    protected override void Deactivate()
    {
        held = false;
        IsActive = false;
        foreach (var go in shown) if (go != null) go.SetActive(false);
    }

    private void Update()
    {
        if (!IsLocal) return;
        RecordEnemies();
        if (held) ShowPrints();
    }

    private void RecordEnemies()
    {
        var mode = GameModeManager.Instance != null ? GameModeManager.Instance.Mode : null;
        foreach (var p in Player.All)
        {
            if (p == null || p == Owner || p.IsCaught || p.IsDownAfterTag) continue;
            if (mode != null && mode.UsesRoles && mode.SameTeam(Owner.Role, p.Role)) continue;   // Enemies only
            var state = p.State;
            bool grounded = p.Animation == null || p.Animation.GroundedParam;
            if (!grounded || state == Player.MovementState.Crouch || state == Player.MovementState.Prone) continue;
            if (p.Has(PlayerFlag.SilentSteps)) continue;   // Silent Step: no sound, no prints

            int actor = p.ActorNumber;
            Vector3 feet = p.transform.position;
            if (lastPrint.TryGetValue(actor, out Vector3 last) && (feet - last).sqrMagnitude < Stride * Stride) continue;
            Vector3 heading = lastPrint.ContainsKey(actor) ? feet - last : p.transform.forward;
            heading = Vector3.ProjectOnPlane(heading, Vector3.up);
            if (heading.sqrMagnitude < 0.0001f) heading = Vector3.forward;
            lastPrint[actor] = feet;

            // On the floor under the feet
            if (!Physics.Raycast(feet + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 1.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
            if (hit.collider.GetComponentInParent<Player>() != null) continue;
            lastFoot.TryGetValue(actor, out bool left);
            left = !left;
            lastFoot[actor] = left;
            Vector3 side = Vector3.Cross(Vector3.up, heading.normalized) * (left ? -0.18f : 0.18f);
            if (!prints.TryGetValue(actor, out var list)) prints[actor] = list = new List<Print>();
            list.Add(new Print
            {
                Position = hit.point + hit.normal * 0.03f + side,
                Rotation = Quaternion.LookRotation(heading.normalized, hit.normal),
                Time = Time.time,
                Left = left,
            });
        }
        foreach (var list in prints.Values) list.RemoveAll(x => Time.time - x.Time > KeepSeconds);
    }

    private void ShowPrints()
    {
        block ??= new MaterialPropertyBlock();
        int n = 0;
        Vector3 me = Owner.transform.position;
        foreach (var list in prints.Values)
            foreach (var print in list)
            {
                if ((print.Position - me).sqrMagnitude > ShowRange * ShowRange) continue;   // Not across the whole map
                if (n >= shown.Count) shown.Add(MakePrint());
                var go = shown[n++];
                go.SetActive(true);
                go.transform.SetPositionAndRotation(print.Position, print.Rotation * Quaternion.Euler(90f, 0f, 0f));
                float fresh = 1f - (Time.time - print.Time) / KeepSeconds;
                var r = go.GetComponent<Renderer>();
                r.GetPropertyBlock(block);
                block.SetColor(ColorId, new Color(1f, 0.55f, 0.15f, Mathf.Lerp(0.15f, 0.95f, fresh)));
                r.SetPropertyBlock(block);
            }
        for (int i = n; i < shown.Count; i++) if (shown[i] != null) shown[i].SetActive(false);
    }

    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private MaterialPropertyBlock block;   // Made on first use: Unity refuses one in a field initializer
    private static Material printMat;

    private static GameObject MakePrint()
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Destroy(go.GetComponent<Collider>());
        go.name = "Tracker Print";
        go.transform.localScale = new Vector3(0.28f, 0.42f, 1f);
        if (printMat == null) printMat = new Material(Shader.Find("Sprites/Default")) { color = Color.white };
        var r = go.GetComponent<Renderer>();
        r.sharedMaterial = printMat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return go;
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        prints.Clear();
        lastPrint.Clear();
    }

    private void OnDestroy()
    {
        foreach (var go in shown) if (go != null) Destroy(go);
    }
}
