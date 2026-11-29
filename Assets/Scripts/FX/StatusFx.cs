using UnityEngine;

/// <summary>
/// Readable states on every penguin, other players' screens (Nov 28), worked out from synced movement and flags:
///   - a speed trail behind anyone moving very fast (Dash, Launch, grapple flings, pads), in their penguin colour;
///   - little yellow stars circling the head of a stunned player (<see cref="PlayerFlag.Stunned"/>: StunnedEffect,
///     the Bulldozer's hit, the Decoy's touch).
/// Added to every copy by <see cref="Player"/> (with PlayerFx). Nothing is sent.
/// </summary>
[RequireComponent(typeof(Player))]
public class StatusFx : MonoBehaviour
{
    private const float TrailSpeed = 17f;   // m/s: faster than any run or slide, so only bursts trail

    private Player player;
    private TrailRenderer trail;
    private Transform stars;
    private string trailSkin;

    private void Awake() => player = GetComponent<Player>();

    private void LateUpdate()
    {
        if (player == null) return;
        bool others = !player.IsLocal;
        UpdateTrail(others);
        UpdateStars(others);
    }

    private void UpdateTrail(bool others)
    {
        bool fast = others && !player.IsDownAfterTag && !player.IsCaught && player.Velocity.magnitude > TrailSpeed;
        if (trail == null)
        {
            if (!fast) return;
            var go = new GameObject("Speed Trail");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.up * 1.3f;
            trail = go.AddComponent<TrailRenderer>();
            trail.time = 0.28f;
            trail.minVertexDistance = 0.15f;
            trail.widthCurve = new AnimationCurve(new Keyframe(0f, 0.9f), new Keyframe(1f, 0f));
            trail.material = new Material(Shader.Find("Sprites/Default"));
            trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            trail.emitting = false;
        }
        string skin = player.Owner != null ? PenguinSkins.Of(player.Owner) : PenguinSkins.Default;
        if (skin != trailSkin)
        {
            trailSkin = skin;
            Color c = new(0.85f, 0.9f, 1f);
            foreach (var s in PenguinSkins.All) if (s.Name == skin && s.Color.maxColorComponent > 0.2f) c = s.Color;
            trail.startColor = new Color(c.r, c.g, c.b, 0.45f);
            trail.endColor = new Color(c.r, c.g, c.b, 0f);
        }
        trail.emitting = fast;
    }

    private void UpdateStars(bool others)
    {
        bool stunned = others && player.Has(PlayerFlag.Stunned) && !player.IsCaught;
        if (stars == null)
        {
            if (!stunned) return;
            stars = new GameObject("Stun Stars").transform;
            stars.SetParent(transform, false);
            var mat = new Material(Shader.Find("Sprites/Default")) { color = new Color(1f, 0.88f, 0.2f) };
            for (int i = 0; i < 4; i++)
            {
                var star = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(star.GetComponent<Collider>());
                star.transform.SetParent(stars, false);
                float a = i * Mathf.PI * 0.5f;
                star.transform.localPosition = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 0.45f;
                star.transform.localScale = Vector3.one * 0.14f;
                var r = star.GetComponent<Renderer>();
                r.sharedMaterial = mat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }
        if (stars.gameObject.activeSelf != stunned) stars.gameObject.SetActive(stunned);
        if (!stunned) return;
        stars.position = new Vector3(transform.position.x, player.TopY + 0.25f, transform.position.z);
        stars.rotation = Quaternion.Euler(Mathf.Sin(Time.time * 3f) * 12f, Time.time * 240f, 0f);
    }
}
