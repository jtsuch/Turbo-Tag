using UnityEngine;

/// <summary>
/// A bot's hands on the controls: what <see cref="BotBrain"/> holds this frame, read by InputHandler (movement and
/// ability keys), PlayerCam (where it looks) and PlayerGun (the trigger) in place of the keyboard and mouse.
/// Presses and releases are worked out from the last frame, like real keys.
/// </summary>
public class BotControls
{
    public Vector2 Move;              // x strafe, y forward (body-relative), like the raw axes
    public float Yaw, Pitch;          // Where it looks: yaw in world degrees, pitch down positive
    public bool Jump, Sprint, Crouch, Prone, Grab;
    public bool Fire, Reload;
    public bool Action;               // The Action key for abilities that wait for it (throws, trap placing)
    public readonly bool[] Slot = new bool[4];   // Basic, Quick, Throw, Trap keys

    private bool lastJump, lastCrouch, lastProne, lastGrab, lastFire, lastReload, lastAction;
    private readonly bool[] lastSlot = new bool[4];

    // This frame's edges (InputHandler calls Step once a frame before reading)
    public bool JumpDown { get; private set; }
    public bool CrouchDown { get; private set; }
    public bool ProneDown { get; private set; }
    public bool GrabDown { get; private set; }
    public bool FireDown { get; private set; }
    public bool ReloadDown { get; private set; }
    public bool ActionDown { get; private set; }
    public bool ActionUp { get; private set; }
    public readonly bool[] SlotDown = new bool[4];
    public readonly bool[] SlotUp = new bool[4];

    private int steppedFrame = -1;

    public void Step()
    {
        if (steppedFrame == Time.frameCount) return;
        steppedFrame = Time.frameCount;
        JumpDown = Jump && !lastJump; lastJump = Jump;
        CrouchDown = Crouch && !lastCrouch; lastCrouch = Crouch;
        ProneDown = Prone && !lastProne; lastProne = Prone;
        GrabDown = Grab && !lastGrab; lastGrab = Grab;
        FireDown = Fire && !lastFire; lastFire = Fire;
        ReloadDown = Reload && !lastReload; lastReload = Reload;
        ActionDown = Action && !lastAction; ActionUp = !Action && lastAction; lastAction = Action;
        for (int i = 0; i < 4; i++)
        {
            SlotDown[i] = Slot[i] && !lastSlot[i];
            SlotUp[i] = !Slot[i] && lastSlot[i];
            lastSlot[i] = Slot[i];
        }
    }

    /// <summary>Lets go of everything (a respawn, a phase change).</summary>
    public void Release()
    {
        Move = Vector2.zero;
        Jump = Sprint = Crouch = Prone = Grab = Fire = Reload = Action = false;
        for (int i = 0; i < 4; i++) Slot[i] = false;
    }
}
