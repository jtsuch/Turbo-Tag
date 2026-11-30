using UnityEngine;

/// <summary>
/// Touching this kills: the local player who lands on (or enters) it has fallen out of the level, exactly like
/// dropping below the Spawner's kill height (a self destruction in gun modes, a respawn otherwise).
/// Works with solid colliders (a death plane terrain) and triggers. Each client only checks its own player.
/// Attach to: a level's death plane (Improvement's DeathPlane).
/// </summary>
public class DeathZone : MonoBehaviour
{
    private void OnCollisionEnter(Collision collision) => Touch(collision.collider);
    private void OnCollisionStay(Collision collision)  => Touch(collision.collider);
    private void OnTriggerEnter(Collider other)        => Touch(other);
    private void OnTriggerStay(Collider other)         => Touch(other);

    private static void Touch(Collider other)
    {
        var who = other.attachedRigidbody != null ? other.attachedRigidbody.GetComponent<Player>() : null;
        if (who == null || !who.IsLocal || who.IsCaught) return;   // The local player, or one of the host's bots
        if (Spawner.Instance != null) Spawner.Instance.PlayerFell(who);
    }
}
