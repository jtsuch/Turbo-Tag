using UnityEngine;

/// <summary>
/// Live tuning for the first-person arms (Resources/Player/FirstPersonArmsTuning). Changes made in the Inspector while
/// playing stay after Play stops (it's an asset), so placement and motion can be dialled in by feel.
/// </summary>
[CreateAssetMenu(menuName = "Turbo Tag/First-Person Arms Tuning")]
public class FirstPersonArmsTuning : ScriptableObject
{
    [Header("Placement (camera space, metres)")]
    [Tooltip("Moves the whole rig: x right, y up, z forward. Negative z pulls the arms back toward you.")]
    public Vector3 offset = new(0f, -0.035f, -0.07f);
    [Tooltip("Size of the whole rig.")]
    [Range(0.5f, 1.5f)] public float scale = 1f;

    [Header("Motion")]
    [Tooltip("Bob while walking and running (metres at full sprint).")]
    public float bob = 0.018f;
    [Tooltip("How far the arms lag behind when you turn (metres per 100 degrees a second).")]
    public float sway = 0.022f;
    [Tooltip("Dip on landing (metres for a hard landing).")]
    public float landDip = 0.06f;
    [Tooltip("How far the arms lift while falling and drop while rising (metres).")]
    public float airLift = 0.03f;
    [Tooltip("Lowered while crouching or prone (metres).")]
    public float crouchDrop = 0.025f;
    [Tooltip("Lowered while sprinting without a gun pose of its own (metres), and tilted.")]
    public float sprintDrop = 0.035f;

    private static FirstPersonArmsTuning cached;

    public static FirstPersonArmsTuning Current
    {
        get
        {
            if (cached == null) cached = Resources.Load<FirstPersonArmsTuning>("Player/FirstPersonArmsTuning");
            if (cached == null) cached = CreateInstance<FirstPersonArmsTuning>();
            return cached;
        }
    }
}
