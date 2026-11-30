using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// The local player's flippers in first person (Nov 28): Justin's arms (Resources/Player/FirstPersonArms, from
/// Assets/Models/Player/FirstPersonArms.fbx; set up by FirstPersonArmsSetup), under the camera.
///
/// <b>Drawn by their own camera</b> (an overlay camera on layer <see cref="Layer"/>, stacked on the player's camera):
/// they never sink into walls, aren't cut by the main camera's 0.3 m near plane, and keep their 60° framing whatever
/// the field of view or scope zoom. Guns that have a socket on the arms (Gun_{id} under Hand_R) are drawn there too.
///
/// <b>Which clip plays</b> (cross-faded by name; optional clips are used only once the FBX has them, so new ones from
/// Blender work with no code change):
///   one-shots, back to the loop when done:
///     ability use → FP_Use_{AbilityId}, else FP_Cast / FP_ThrowRelease / FP_Place by slot (<see cref="Play"/>);
///     reload → FP_Reload_{GunId}, else FP_Reload; swap → FP_Draw_{GunId}, else FP_WeaponSwap; knife → FP_KnifeSwing;
///     jump → FP_Jump, landing → FP_Land (only without a gun out).
///   loops, by what's happening, first match wins:
///     planting/defusing FP_PlantDefuse · Riot Shield FP_ShieldHold · bomb FP_BombHold · a held ability FP_Hold_{AbilityId}
///     · a throw charging FP_ThrowWindup · grapple/Leaf Blower FP_AimLeft
///     · gun out: sprinting FP_{Class}Sprint, else FP_Hold_{GunId}, else FP_{Class}Hold
///     · no gun: ledge FP_LedgeHang · climbing FP_Climb · wall-run FP_WallRunLeft/Right · sliding FP_Slide · prone FP_Crawl
///       · in the air FP_Fall · sprinting FP_Sprint · walking FP_Walk · else FP_Idle
/// <b>Motion</b> on top (code, <see cref="FirstPersonArmsTuning"/>): bob, sway when turning, a dip on landing, lift in
/// the air, lowered while crouching or sprinting.
/// <b>Outfits:</b> a sleeve made for the worn outfit (Resources/Player/FirstPersonSleeves/FP_Sleeve_{OutfitId}) replaces
/// the bare flippers; without one, the flippers take the outfit's colour.
/// Hidden while the view isn't the player's own, they're down, watching a Spy Camera or looking through a scope.
/// </summary>
public class FirstPersonArms : MonoBehaviour
{
    public enum Gesture { Cast, Release, Place }

    /// <summary>The layer the arms (and only the arms) are drawn on (the preview penguins use 30).</summary>
    public const int Layer = 29;

    private static FirstPersonArms local;
    public static FirstPersonArms Current => local;

    private Player player;
    private Camera mainCam, armsCam;
    private Transform motion, root;
    private Animator animator;
    private Renderer[] bareRenderers;
    private MaterialPropertyBlock block;
    private readonly Dictionary<string, Transform> bones = new();
    private readonly HashSet<string> states = new();
    private readonly Dictionary<string, float> lengths = new();

    private string loopState, oneShot;
    private float oneShotUntil;

    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    public static FirstPersonArms For(Player player)
    {
        if (player != null && player.IsBot) return null;   // Bots have no view of their own
        if (local != null) return local;
        var cam = PlayerCam.Local != null ? PlayerCam.Local.Camera : null;
        if (player == null || !player.IsLocal || player.IsBot || cam == null) return null;
        local = cam.gameObject.AddComponent<FirstPersonArms>();
        local.player = player;
        local.mainCam = cam;
        local.Build();
        return local;
    }

    public static Gesture ForSlot(AbilitySlot slot) => slot switch
    {
        AbilitySlot.Throw => Gesture.Release,
        AbilitySlot.Trap  => Gesture.Place,
        _                 => Gesture.Cast,
    };

    /// <summary>The local player used <paramref name="ability"/>: its own clip if the arms have one, else the slot's.</summary>
    /// <summary>Plays the ability's use gesture; returns its length in seconds (0 if none played).</summary>
    public float Play(Ability ability)
    {
        if (ability == null) return 0f;
        if (Has("FP_Use_" + ability.Id)) return OneShot("FP_Use_" + ability.Id, 0f);
        return Play(ForSlot(ability.Slot));
    }

    public float Play(Gesture g) =>
        OneShot(g switch { Gesture.Release => "FP_ThrowRelease", Gesture.Place => "FP_Place", _ => "FP_Cast" }, 0f);

    /// <summary>Reload of <paramref name="gunId"/> over <paramref name="seconds"/>: its own clip if there is one.</summary>
    public void Reload(string gunId, float seconds) => OneShot(Has("FP_Reload_" + gunId) ? "FP_Reload_" + gunId : "FP_Reload", seconds);

    /// <summary>Drawing <paramref name="gunId"/> over <paramref name="seconds"/>.</summary>
    public void Draw(string gunId, float seconds) => OneShot(Has("FP_Draw_" + gunId) ? "FP_Draw_" + gunId : "FP_WeaponSwap", seconds);

    /// <summary>True while a reload clip made for <paramref name="gunId"/> is playing (the gun's own code reload then stays still).</summary>
    public bool PlayingOwnReload(string gunId) => oneShot == "FP_Reload_" + gunId && Time.time < oneShotUntil;

    /// <summary>Plays clip <paramref name="state"/> once, stretched to <paramref name="seconds"/> (0: its own length).</summary>
    public float OneShot(string state, float seconds)
    {
        if (animator == null || !Has(state)) return 0f;
        float length = lengths.TryGetValue(state, out float l) ? l : 0f;
        if (length <= 0f) return 0f;
        float speed = seconds > 0.05f ? length / seconds : 1f;
        animator.speed = speed;
        animator.CrossFadeInFixedTime(state, 0.05f, 0, 0f);
        oneShot = state;
        oneShotUntil = Time.time + length / speed - 0.06f;
        loopState = null;   // When it ends, blend back into the loop (it left the gun tilted on its last frame)
        return length / speed;
    }

    /// <summary>A new gun in hand (bought, picked up, swapped): any reload or draw of the last one stops at once.</summary>
    public void StopGunClip()
    {
        if (oneShot != null && (oneShot.StartsWith("FP_Reload") || oneShot.StartsWith("FP_Draw") || oneShot == "FP_WeaponSwap"))
        {
            oneShot = null;
            loopState = null;
        }
    }

    // ─── Holding things (guns use their sockets; everything else a hand) ───────

    /// <summary>
    /// Puts <paramref name="item"/> in a flipper (drawn with the arms): <paramref name="viewRotation"/> and
    /// <paramref name="viewOffset"/> are how it sits relative to the view when the flipper points ahead, as it was
    /// posed under the camera. False (nothing changed) without the arms.
    /// </summary>
    /// <param name="fit">If above 0: the item is shrunk so its largest side is at most this many metres (a Boom Stick
    /// came out bigger than the arms).</param>
    public bool Hold(Transform item, bool left, Quaternion viewRotation, Vector3 viewOffset, float scale = 1f, float fit = 0f)
    {
        if (item == null || !bones.TryGetValue(left ? "Hand_L" : "Hand_R", out var hand)) return false;
        if (item.parent != hand) item.SetParent(hand, false);
        item.SetLocalPositionAndRotation(SocketRotation * viewOffset, SocketRotation * viewRotation);
        item.localScale = Vector3.one * scale / Mathf.Max(0.01f, hand.lossyScale.x / transform.lossyScale.x);
        SetLayer(item);
        if (fit > 0f)
        {
            Bounds? b = null;
            foreach (var r in item.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (b == null) b = r.bounds; else { var x = b.Value; x.Encapsulate(r.bounds); b = x; }
            }
            float size = b != null ? Mathf.Max(b.Value.size.x, Mathf.Max(b.Value.size.y, b.Value.size.z)) : 0f;
            if (size > fit) item.localScale *= fit / size;
        }
        return true;
    }

    /// <summary>The local player's arms holding <paramref name="item"/> if they exist (see <see cref="Hold"/>).</summary>
    public static bool TryHold(Transform item, bool left, Quaternion viewRotation, Vector3 viewOffset, float scale = 1f, float fit = 0f)
    {
        if (local == null || local.root == null || item == null) return false;
        var owner = item.GetComponentInParent<Player>();
        if (owner != null && owner != local.player) return false;   // Never another penguin's (a host bot's) item
        return local.Hold(item, left, viewRotation, viewOffset, scale, fit);
    }

    /// <summary>World position of the local player's left flipper (null without the arms): abilities leave from it.</summary>
    public static Vector3? LeftHand =>
        local != null && local.root != null && local.motion.gameObject.activeInHierarchy && local.bones.TryGetValue("Hand_L", out var h)
            ? h.position : (Vector3?)null;

    /// <summary>
    /// A gun's turn inside its socket: the socket bones point down the barrel along their Y with Z up (Blender's bone
    /// axes), the gun prefabs along Z with Y up.
    /// </summary>
    public static readonly Quaternion SocketRotation = Quaternion.LookRotation(Vector3.up, Vector3.forward);

    /// <summary>Where gun <paramref name="gunId"/> sits in the right flipper (Gun_{id} under Hand_R), or null.</summary>
    public Transform GunSocket(string gunId) => bones.TryGetValue("Gun_" + gunId, out var t) ? t : null;

    private bool Has(string state) => states.Contains(state);

    // ─── Building ─────────────────────────────────────────────────────────────

    private void Build()
    {
        motion = new GameObject("First-Person Motion").transform;
        motion.SetParent(transform, false);

        var prefab = Resources.Load<GameObject>("Player/FirstPersonArms");
        if (prefab == null) return;
        root = Instantiate(prefab, motion, false).transform;
        root.name = "First-Person Arms";
        root.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        SetLayer(root);
        animator = root.GetComponentInChildren<Animator>();
        bareRenderers = root.GetComponentsInChildren<Renderer>(true);
        block = new MaterialPropertyBlock();
        foreach (var t in root.GetComponentsInChildren<Transform>(true)) bones[t.name] = t;
        if (animator != null && animator.runtimeAnimatorController != null)
            foreach (var clip in animator.runtimeAnimatorController.animationClips)
            {
                states.Add(clip.name);
                lengths[clip.name] = clip.length;
            }

        var camGo = new GameObject("First-Person Arms Camera");
        camGo.transform.SetParent(transform, false);
        armsCam = camGo.AddComponent<Camera>();
        armsCam.cullingMask = 1 << Layer;
        armsCam.clearFlags = CameraClearFlags.Depth;
        armsCam.nearClipPlane = 0.01f;
        armsCam.farClipPlane = 5f;
        armsCam.fieldOfView = 60f;
        var data = camGo.AddComponent<UniversalAdditionalCameraData>();
        data.renderType = CameraRenderType.Overlay;
        data.renderShadows = false;
        data.renderPostProcessing = false;
        mainCam.cullingMask &= ~(1 << Layer);
        var mainData = mainCam.GetUniversalAdditionalCameraData();
        if (mainData != null && !mainData.cameraStack.Contains(armsCam)) mainData.cameraStack.Add(armsCam);

        player.Landed += OnLanded;
        player.Jumped += OnJumped;
        if (player.Gun != null) player.Gun.Fired += OnFired;
    }

    public static void SetLayer(Transform t)
    {
        foreach (var c in t.GetComponentsInChildren<Transform>(true)) c.gameObject.layer = Layer;
    }

    // ─── Every frame ──────────────────────────────────────────────────────────

    private void LateUpdate()
    {
        if (player == null) { Destroy(this); return; }
        if (root == null) return;
        bool own = PlayerCam.Local != null && !PlayerCam.Local.HasViewOverride && !player.IsCaught && !player.IsDownAfterTag
                   && !player.ViewingCamera && !(player.Gun != null && player.Gun.Scoped);
        if (motion.gameObject.activeSelf != own) motion.gameObject.SetActive(own);
        if (armsCam != null && armsCam.enabled != own) armsCam.enabled = own;
        if (!own) { oneShot = null; loopState = null; return; }

        UpdateLook();
        basicLeft = BasicHoldState();
        UpdateMotion();
        PickClip();
        PickLeftClip();
        LowerRightArm();
        FollowMagazine();
    }

    private void PickClip()
    {
        if (oneShot != null && Time.time < oneShotUntil) return;
        oneShot = null;
        if (!animator.isActiveAndEnabled) { loopState = null; return; }
        string want = LoopFor();
        float speed = LoopSpeed(want);
        if (want == loopState) { animator.speed = speed; return; }
        animator.speed = speed;
        animator.CrossFadeInFixedTime(want, 0.15f, 0);
        loopState = want;
    }

    // Crawling plays at the crawl's pace: still while lying still (Justin, Nov 29)
    private float LoopSpeed(string state)
    {
        if (state != "FP_Crawl") return 1f;
        float flat = new Vector2(player.Velocity.x, player.Velocity.z).magnitude;
        return Mathf.Clamp01(flat / Mathf.Max(0.5f, player.Stats.proneSpeed));
    }

    // ─── Left arm alone (a Basic ability with a gun still up: a web from the left hand, the right arm armed) ──

    private const int LeftLayer = 1;
    private string basicLeft, leftState;
    private float leftWeight;

    private void PickLeftClip()
    {
        if (animator == null || !animator.isActiveAndEnabled || animator.layerCount <= LeftLayer) return;
        string want = HoldingGun && !player.Has(PlayerFlag.RiotShield) ? basicLeft : null;
        if (oneShot != null && Time.time < oneShotUntil) want = null;   // A use gesture has both arms
        leftWeight = Mathf.MoveTowards(leftWeight, want != null ? 1f : 0f, Time.deltaTime * 6f);
        animator.SetLayerWeight(LeftLayer, leftWeight);
        if (want != null && want != leftState)
        {
            animator.CrossFadeInFixedTime(want, 0.12f, LeftLayer);
            leftState = want;
        }
        else if (want == null && leftWeight <= 0f) leftState = null;
    }

    // The Basic ability in use whose clip the left flipper plays (null: none)
    private string BasicHoldState()
    {
        var abilities = player.Abilities;
        if (abilities == null) return null;
        var basic = abilities.GetEquipped(AbilitySlot.Basic);
        if (basic == null || !basic.enabled) return null;
        if (basic is RiotShield) return null;   // Its own hold, both arms (the gun is put away)
        bool inUse = basic.ShowsGrappleGun || (basic is LeafBlower && basic.RaisesArm) || (basic is BasicAbility b && b.InUse);
        if (!inUse) return null;
        // Its own clip, else the left flipper held out (a grapple's web, a magnet...): never left on the gun
        if (Has("FP_Hold_" + basic.Id)) return "FP_Hold_" + basic.Id;
        return Has("FP_AimLeft") ? "FP_AimLeft" : null;
    }

    // ─── Right arm lowered while a throw or trap is in the left hand: the gun can't fire (Justin, Nov 29) ──

    private float rightDown;
    private void LowerRightArm()
    {
        bool aiming = player.Abilities != null && player.Abilities.IsAwaitingAction;
        rightDown = Mathf.MoveTowards(rightDown, aiming ? 1f : 0f, Time.deltaTime * 5f);
        if (rightDown <= 0f || !bones.TryGetValue("Shoulder_R", out var shoulder)) return;
        float e = rightDown * rightDown * (3f - 2f * rightDown);
        // Swung down from the shoulder about the view's right axis, and a little out to the side
        shoulder.rotation = Quaternion.AngleAxis(e * 28f, transform.right) * Quaternion.AngleAxis(e * 10f, transform.forward) * shoulder.rotation;
    }

    private string GunClass(GunInfo gun) => gun.Id switch
    {
        "Pistol" or "AutoPistol" or "DesertEagle" => "Pistol",
        "Shotgun"                                 => "Shotgun",
        "Sniper" or "LongRifle"                   => "Sniper",
        _                                         => "Rifle",
    };

    private bool Sprinting => player.Velocity.magnitude > player.Stats.walkSpeed * 1.15f && Grounded;
    private bool Grounded => player.Movement != null ? player.Movement.OnGround : true;

    private string LoopFor()
    {
        if (player.Has(PlayerFlag.Planting) || player.Has(PlayerFlag.Defusing)) return "FP_PlantDefuse";
        if (player.Has(PlayerFlag.RiotShield)) return Pick("FP_Hold_RiotShield", "FP_ShieldHold");
        if (player.Has(PlayerFlag.HoldingBomb)) return "FP_BombHold";

        var abilities = player.Abilities;
        if (abilities != null)
        {
            // With a gun up, the Basic ability plays on the left arm alone (PickLeftClip) and the gun hold stays
            bool leftOnly = HoldingGun && animator.layerCount > LeftLayer;
            if (basicLeft != null && basicLeft != "FP_AimLeft" && !leftOnly) return basicLeft;
            var toss = abilities.GetEquipped(AbilitySlot.Throw);
            if (toss != null && toss.enabled && toss.IsAwaitingAction) return "FP_ThrowWindup";
            if (basicLeft == "FP_AimLeft" && !leftOnly) return basicLeft;
        }

        var gun = player.Gun != null ? player.Gun.Current : null;
        if (gun != null && player.Animation != null && player.Animation.HoldingGun)
        {
            if (gun.Id == GunCatalog.KnifeId) return Pick("FP_Hold_Knife", "FP_Idle");
            string cls = GunClass(gun);
            if (Sprinting && Has($"FP_{cls}Sprint")) return $"FP_{cls}Sprint";
            return Pick("FP_Hold_" + gun.Id, $"FP_{cls}Hold");
        }

        var state = player.State;
        if (state == Player.MovementState.Hang) return Pick("FP_LedgeHang", "FP_Idle");
        if (state == Player.MovementState.Climb) return Pick("FP_Climb", "FP_Idle");
        if (state == Player.MovementState.WallRun)
            return Pick(player.Movement != null && player.Movement.WallLeft ? "FP_WallRunLeft" : "FP_WallRunRight", "FP_Idle");
        if (state == Player.MovementState.Prone)
            return Pick(player.Velocity.magnitude > player.Stats.proneSpeed + 1f ? "FP_Slide" : "FP_Crawl", "FP_Idle");
        if (!Grounded) return Pick("FP_Fall", "FP_Idle");
        if (Sprinting) return Pick("FP_Sprint", "FP_Idle");
        if (player.Velocity.magnitude > 2f) return Pick("FP_Walk", "FP_Idle");
        return "FP_Idle";
    }

    private string Pick(string want, string fallback) => Has(want) ? want : fallback;


    private void OnJumped()
    {
        if (!HoldingGun && Has("FP_Jump")) OneShot("FP_Jump", 0f);
    }

    private float landKick;
    private void OnLanded()
    {
        float speed = Mathf.Clamp01(-lastVy / 25f);
        landKick = Mathf.Max(landKick, speed);
        if (!HoldingGun && speed > 0.3f && Has("FP_Land")) OneShot("FP_Land", 0f);
    }

    private bool HoldingGun => player.Gun != null && player.Gun.Current != null && player.Animation != null && player.Animation.HoldingGun;

    // ─── Motion (code) ────────────────────────────────────────────────────────

    private Vector3 swayPos, swayVel;
    private Quaternion lastLook;
    private bool lookSeen;
    private float bobPhase, lastVy, airLift;
    private Vector2 lookRate;

    private void UpdateLook()
    {
        Quaternion look = transform.rotation;
        if (lookSeen && Time.deltaTime > 0f)
        {
            Quaternion delta = Quaternion.Inverse(lastLook) * look;
            Vector3 e = delta.eulerAngles;
            float yaw = Mathf.DeltaAngle(0f, e.y) / Time.deltaTime, pitch = Mathf.DeltaAngle(0f, e.x) / Time.deltaTime;
            lookRate = Vector2.Lerp(lookRate, new Vector2(yaw, pitch), 1f - Mathf.Exp(-20f * Time.deltaTime));
        }
        lastLook = look;
        lookSeen = true;
    }

    private void UpdateMotion()
    {
        var tune = FirstPersonArmsTuning.Current;
        float dt = Time.deltaTime;
        Vector3 vel = player.Velocity;
        float flat = new Vector2(vel.x, vel.z).magnitude;
        bool grounded = Grounded;

        // Bob: a figure-eight while moving on the ground, faster and bigger when sprinting
        float run = grounded ? Mathf.Clamp01(flat / Mathf.Max(1f, player.Stats.sprintSpeed)) : 0f;
        bobPhase += dt * Mathf.Lerp(6f, 11f, run) * (run > 0.05f ? 1f : 0f);
        Vector3 bob = new Vector3(Mathf.Sin(bobPhase) * tune.bob, -Mathf.Abs(Mathf.Cos(bobPhase)) * tune.bob, 0f) * run;

        // Sway: lag behind the turn (a spring toward the turn's offset)
        Vector3 swayTarget = new Vector3(-lookRate.x, lookRate.y, 0f) * (tune.sway / 100f);
        swayTarget = Vector3.ClampMagnitude(swayTarget, 0.08f);
        swayPos = Vector3.SmoothDamp(swayPos, swayTarget, ref swayVel, 0.08f, Mathf.Infinity, dt);

        // In the air: lift while falling, drop while rising; a dip on landing that springs back
        float targetLift = grounded ? 0f : Mathf.Clamp(-vel.y / 20f, -1f, 1f) * tune.airLift;
        airLift = Mathf.Lerp(airLift, targetLift, 1f - Mathf.Exp(-8f * dt));
        landKick = Mathf.MoveTowards(landKick, 0f, dt * 4f);
        float dip = -Mathf.Sin(landKick * Mathf.PI) * tune.landDip;
        lastVy = vel.y;

        // Lowered when crouched or sprinting (when the clip doesn't already)
        var state = player.State;
        float low = state == Player.MovementState.Crouch || state == Player.MovementState.Prone ? tune.crouchDrop : 0f;
        bool sprintPose = Sprinting && (HoldingGun ? !Has($"FP_{GunClass(player.Gun.Current)}Sprint") : !Has("FP_Sprint"));
        float sprint = sprintPose ? tune.sprintDrop : 0f;
        sprintBlend = Mathf.MoveTowards(sprintBlend, sprint, dt * 0.3f);

        // The gun's kick, taken by the whole arms now that the gun sits in the hand (it used to kick on its own)
        recoil = Mathf.MoveTowards(recoil, 0f, dt * 8f);
        float kick = recoil;

        // Out of view while sliding; while crawling only looking down (more the lower you look), still when lying still
        bool sliding = !HoldingGun && loopState == "FP_Slide";
        bool crawling = !HoldingGun && loopState == "FP_Crawl";
        float pitchDown = mainCam != null ? -Mathf.Asin(Mathf.Clamp(mainCam.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg : 0f;
        float hideWant = sliding ? 1f : crawling ? 1f - Mathf.Clamp01(pitchDown / 35f) : 0f;
        hidden = Mathf.MoveTowards(hidden, hideWant, dt * 4f);
        // Each gun's hold brought to the same place on screen (FirstPersonArmsSetup measures them into the tuning)
        var held = HoldingGun ? player.Gun.Current : null;
        Vector3 gunWant = held != null ? tune.GunOffset(held.Id) : Vector3.zero;
        gunShift = Vector3.MoveTowards(gunShift, gunWant, dt * 0.8f);
        float gone = hidden * hidden * (3f - 2f * hidden);
        motion.localPosition = tune.offset + gunShift + bob + swayPos + Vector3.up * (airLift + dip - low - sprintBlend - gone * 0.45f)
                               + Vector3.back * (kick * 0.06f + gone * 0.1f);
        motion.localRotation = Quaternion.Euler(sprintBlend * 250f - kick * 6f + gone * 25f, 0f, -swayPos.x * 120f + kick * kickRoll);   // Tilt into the turn, down when sprinting, up on a shot
        bool show = gone < 0.98f;
        if (root.gameObject.activeSelf != show) { root.gameObject.SetActive(show); leftState = null; }   // The Animator restarts on enable
        motion.localScale = Vector3.one * tune.scale;
        GripLedge(dt);
        UpdateOutfit();
    }

    private float gripBlend;
    private Vector3 gripShift;
    private Quaternion gripTurn = Quaternion.identity;

    // Hanging: the flippers stay on the lip (Justin, Nov 30: they used to float out in front, following the view).
    // The arms turn square to the wall and slide so the hands' midpoint sits on the lip straight in front, whatever
    // the view does; easing in on the grab and out on the pull-up or letting go.
    private void GripLedge(float dt)
    {
        var mv = player.Movement;
        bool hanging = mv != null && player.State == Player.MovementState.Hang && !mv.ClimbingLedge;
        gripBlend = Mathf.MoveTowards(gripBlend, hanging ? 1f : 0f, dt * (hanging ? 8f : 5f));
        if (gripBlend <= 0f) return;
        if (hanging) gripTurn = Quaternion.LookRotation(mv.LedgeFacing, Vector3.up);
        motion.rotation = Quaternion.Slerp(motion.rotation, gripTurn, gripBlend);
        if (hanging && bones.TryGetValue("Hand_L", out var l) && bones.TryGetValue("Hand_R", out var r))
        {
            Vector3 mid = (l.position + r.position) * 0.5f;
            gripShift = Vector3.ClampMagnitude(ArmsSpace(mv.LedgeGrip(transform.position) + Vector3.up * 0.06f) - mid, 0.5f);   // The clip does most of the reach (shoulders mustn't leave the view)
        }
        motion.position += gripShift * gripBlend;
    }

    // The arms' camera has its own field of view: a world point drawn by it lands elsewhere on screen than the same
    // point seen by the player's camera. This is the point the arms' camera shows where the player's camera shows p.
    private Vector3 ArmsSpace(Vector3 p)
    {
        if (mainCam == null || armsCam == null || Mathf.Approximately(mainCam.fieldOfView, armsCam.fieldOfView)) return p;
        Vector3 vp = mainCam.WorldToViewportPoint(p);
        return vp.z > 0.05f ? armsCam.ViewportToWorldPoint(vp) : p;
    }

    private float sprintBlend, recoil, hidden, kickRoll;
    private Vector3 gunShift;

    // Each shot kicks the arms back and up with the gun (heavier guns kick more), springing back
    private void OnFired()
    {
        var gun = player.Gun != null ? player.Gun.Current : null;
        recoil = Mathf.Min(1.5f, recoil + (gun != null ? Mathf.Clamp(gun.Recoil, 0.6f, 1.4f) : 1f));
        kickRoll = Random.Range(-2f, 2f);
    }

    // ─── Magazine (a gun's own reload clip moves its Magazine with the Prop_Mag bone) ─

    private void FollowMagazine()
    {
        var gun = player.Gun;
        if (gun == null || gun.Current == null || !PlayingOwnReload(gun.Current.Id)) return;
        if (!bones.TryGetValue("Prop_Mag", out var prop)) return;
        var model = gun.FirstPersonModel;
        if (model == null) return;
        foreach (var t in model.GetComponentsInChildren<Transform>(true))
            if (t.name == "Magazine") { t.SetPositionAndRotation(prop.position, prop.rotation * SocketRotation); break; }   // Bone axes → gun axes
    }

    // ─── Skin and outfit ──────────────────────────────────────────────────────

    private string skinShown, outfitShown;
    private GameObject sleeve;

    private void UpdateOutfit()
    {
        string skin = player.Owner != null ? PenguinSkins.Of(player.Owner) : PenguinSkins.Default;
        string outfit = player.Owner != null ? Cosmetics.Of(player.Owner, CosmeticSlot.Outfit) : Cosmetics.None;
        if (skin == skinShown && outfit == outfitShown) return;
        skinShown = skin;
        outfitShown = outfit;

        if (sleeve != null) Destroy(sleeve);
        sleeve = null;
        bool wearing = !string.IsNullOrEmpty(outfit) && outfit != Cosmetics.None;
        if (wearing) sleeve = MakeSleeve(outfit);

        // Bare flippers: the skin's colour map; under an outfit with no sleeve yet, the outfit's colour
        Color? tint = wearing && sleeve == null ? OutfitColour(outfit) : null;
        var map = PenguinSkins.Texture(skin);
        foreach (var r in bareRenderers)
        {
            if (r == null) continue;
            r.enabled = sleeve == null;
            r.GetPropertyBlock(block);
            block.Clear();
            if (tint.HasValue) { block.SetTexture(BaseMapId, Texture2D.whiteTexture); block.SetColor(BaseColorId, tint.Value); }
            else if (map != null) block.SetTexture(BaseMapId, map);
            r.SetPropertyBlock(block);
        }
    }

    // The outfit's first-person sleeves (Resources/Player/FirstPersonSleeves/FP_Sleeve_{id}), on the arms' bones
    private GameObject MakeSleeve(string outfitId)
    {
        var prefab = Resources.Load<GameObject>("Player/FirstPersonSleeves/FP_Sleeve_" + outfitId);
        if (prefab == null) return null;
        var go = Instantiate(prefab, root, false);
        go.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.Euler(0f, 180f, 0f));   // Imports facing -Z, like the arms
        foreach (var smr in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mapped = new Transform[smr.bones.Length];
            for (int i = 0; i < mapped.Length; i++)
                mapped[i] = smr.bones[i] != null && bones.TryGetValue(smr.bones[i].name, out var b) ? b : smr.bones[i];
            smr.bones = mapped;
            if (smr.rootBone != null && bones.TryGetValue(smr.rootBone.name, out var rb)) smr.rootBone = rb;
            smr.updateWhenOffscreen = true;
            smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        foreach (var a in go.GetComponentsInChildren<Animator>(true)) Destroy(a);
        SetLayer(go.transform);
        // Bare flipper tips on a sleeve use the body's skin: the player's colour like the flippers
        var map = PenguinSkins.Texture(skinShown);
        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
        {
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null || !mats[i].name.StartsWith("PenguinSkin")) continue;
                r.GetPropertyBlock(block, i);
                if (map != null) block.SetTexture(BaseMapId, map); else block.Clear();
                r.SetPropertyBlock(block, i);
            }
        }
        return go;
    }

    private static Color OutfitColour(string outfitId)
    {
        var def = CosmeticRegistry.Find(outfitId);
        var r = def != null && def.prefab != null ? def.prefab.GetComponentInChildren<Renderer>(true) : null;
        var m = r != null ? r.sharedMaterial : null;
        if (m == null) return Color.white;
        return m.HasProperty(BaseColorId) ? m.GetColor(BaseColorId) : m.color;
    }

    private void OnDestroy()
    {
        if (local == this) local = null;
        if (player != null) { player.Landed -= OnLanded; player.Jumped -= OnJumped; if (player.Gun != null) player.Gun.Fired -= OnFired; }
        if (mainCam != null && armsCam != null)
        {
            var mainData = mainCam.GetUniversalAdditionalCameraData();
            if (mainData != null) mainData.cameraStack.Remove(armsCam);
        }
        if (armsCam != null) Destroy(armsCam.gameObject);
        if (motion != null) Destroy(motion.gameObject);
    }
}
