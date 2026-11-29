using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Sets up Justin's first-person arms (Nov 28; Assets/Models/Player/FirstPersonArms.fbx, made in Blender from the brief
/// in BlenderSource/FirstPersonArms_Spec.txt), re-runnable:
///   - the FBX's import: Generic rig, its 16 takes named without Blender's "FirstPersonArms|" prefix, the loops
///     looping, the body's skin material (Resources/Player/PenguinSkin_Mat) in place of the imported one;
///   - an Animator Controller (Assets/Animations/FirstPerson/FirstPersonArms.controller): one state per clip, no
///     transitions (FirstPersonArms cross-fades by name), FP_Idle by default;
///   - the prefab Resources/Player/FirstPersonArms (the model + an Animator with that controller, no shadows), which
///     <see cref="FirstPersonArms"/> puts under the local camera.
/// Menu: Turbo Tag/Animation/Set Up First-Person Arms (job SetupFirstPersonArms). Re-run after re-exporting the FBX.
/// </summary>
public static class FirstPersonArmsSetup
{
    private const string ModelPath = "Assets/Models/Player/FirstPersonArms.fbx";
    private const string SkinPath = "Assets/Resources/Player/PenguinSkin_Mat.mat";
    private const string ControllerFolder = "Assets/Animations/FirstPerson";
    private const string ControllerPath = ControllerFolder + "/FirstPersonArms.controller";
    private const string PrefabPath = "Assets/Resources/Player/FirstPersonArms.prefab";
    private const string Report = "Library/TurboTag/scratch/fp_arms.txt";

    private static readonly HashSet<string> Loops = new()
    {
        "FP_Idle", "FP_ThrowWindup", "FP_PistolHold", "FP_RifleHold", "FP_ShotgunHold", "FP_SniperHold",
        "FP_ShieldHold", "FP_AimLeft", "FP_BombHold", "FP_PlantDefuse",
    };

    // Round 2's loops: every hold, sprint and movement loop (one-shots are the uses, reloads, draws, jump, land…)
    private static bool IsLoop(string name) =>
        Loops.Contains(name) || name.StartsWith("FP_Hold_") || name.EndsWith("Sprint")
        || name is "FP_Walk" or "FP_Sprint" or "FP_Fall" or "FP_Slide" or "FP_Crawl" or "FP_Climb" or "FP_LedgeHang"
                or "FP_WallRunLeft" or "FP_WallRunRight";

    private const string SleeveFolder = "Assets/Resources/Player/FirstPersonSleeves";

    // Each outfit's first-person sleeve: its materials are the outfit's own (matched by name in the outfit's FBX or the
    // cosmetics' materials), the body's skin for any bare flipper tip; no animation import
    private static void SetUpSleeves(List<string> log)
    {
        if (!Directory.Exists(SleeveFolder)) return;
        var skin = AssetDatabase.LoadAssetAtPath<Material>(SkinPath);
        foreach (string path in Directory.GetFiles(SleeveFolder, "FP_Sleeve_*.fbx"))
        {
            string p = path.Replace('\\', '/');
            string id = Path.GetFileNameWithoutExtension(p).Substring("FP_Sleeve_".Length);
            if (!(AssetImporter.GetAtPath(p) is ModelImporter importer)) continue;
            importer.importAnimation = false;
            importer.importCameras = false;
            importer.importLights = false;
            importer.animationType = ModelImporterAnimationType.Generic;
            var candidates = new List<Material>();
            foreach (var a in AssetDatabase.LoadAllAssetsAtPath($"Assets/Resources/Cosmetics/Meshes/{id}.fbx")) if (a is Material m) candidates.Add(m);
            foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets/Resources/Cosmetics" }))
                candidates.Add(AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid)));
            int mapped = 0;
            foreach (var a in AssetDatabase.LoadAllAssetsAtPath(p))
            {
                if (!(a is Material own)) continue;
                // Blender adds ".001"-style suffixes to duplicated materials: match on the name without one
                string bare = System.Text.RegularExpressions.Regex.Replace(own.name, @"\.\d{3}$", "");
                Material target = own.name.StartsWith("PenguinSkin") ? skin
                                : candidates.Find(c => c != null && c.name == own.name) ?? candidates.Find(c => c != null && c.name == bare);
                if (target == null) { log.Add($"  ! sleeve {id}: no material named {own.name}"); continue; }
                importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), own.name), target);
                mapped++;
            }
            importer.SaveAndReimport();
            log.Add($"  sleeve {id}: {mapped} materials");
        }
    }

    [MenuItem("Turbo Tag/Animation/Set Up First-Person Arms")]
    public static void Run()
    {
        var log = new List<string>();
        var importer = AssetImporter.GetAtPath(ModelPath) as ModelImporter;
        if (importer == null) { log.Add("! no model at " + ModelPath); Write(log); return; }

        // Import: generic, clips renamed and looped, the body's skin material
        importer.animationType = ModelImporterAnimationType.Generic;
        importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        importer.importAnimation = true;
        importer.importCameras = false;
        importer.importLights = false;
        var clips = new List<ModelImporterClipAnimation>();
        foreach (var take in importer.defaultClipAnimations)
        {
            string name = take.takeName;
            int bar = name.LastIndexOf('|');
            if (bar >= 0) name = name.Substring(bar + 1);
            take.name = name;
            take.loopTime = IsLoop(name);
            take.loopPose = false;
            clips.Add(take);
        }
        importer.clipAnimations = clips.ToArray();
        var skin = AssetDatabase.LoadAssetAtPath<Material>(SkinPath);
        if (skin != null)
            foreach (var mat in AssetDatabase.LoadAllAssetsAtPath(ModelPath))
                if (mat is Material m) importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), m.name), skin);
        importer.SaveAndReimport();
        log.Add($"import: {clips.Count} clips");

        // Every clip by name
        var byName = new Dictionary<string, AnimationClip>();
        foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(ModelPath))
            if (asset is AnimationClip c && !c.name.StartsWith("__preview")) byName[c.name] = c;
        foreach (var pair in byName) log.Add($"  {pair.Key} {pair.Value.length:0.000}s loop={pair.Value.isLooping}");

        // Controller: one state per clip
        Directory.CreateDirectory(ControllerFolder);
        if (File.Exists(ControllerPath)) AssetDatabase.DeleteAsset(ControllerPath);
        var controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        var sm = controller.layers[0].stateMachine;
        foreach (var pair in byName)
        {
            var state = sm.AddState(pair.Key);
            state.motion = pair.Value;
            if (pair.Key == "FP_Idle") sm.defaultState = state;
        }
        // Layer 1 "Left": the same clips on the left arm only (a Basic ability with the gun still up), weight set by code
        var mask = new AvatarMask { name = "LeftArm" };
        var modelRoot = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath).transform;
        var all = modelRoot.GetComponentsInChildren<Transform>(true);
        mask.transformCount = all.Length;
        for (int i = 0; i < all.Length; i++)
        {
            mask.SetTransformPath(i, AnimationUtility.CalculateTransformPath(all[i], modelRoot));
            bool left = false;
            for (var t = all[i]; t != null; t = t.parent) if (t.name == "Shoulder_L") { left = true; break; }
            mask.SetTransformActive(i, left);
        }
        AssetDatabase.AddObjectToAsset(mask, controller);
        controller.AddLayer(new AnimatorControllerLayer
        {
            name = "Left", avatarMask = mask, defaultWeight = 0f, blendingMode = AnimatorLayerBlendingMode.Override,
            stateMachine = new AnimatorStateMachine { name = "Left", hideFlags = HideFlags.HideInHierarchy },
        });
        var leftSm = controller.layers[1].stateMachine;
        AssetDatabase.AddObjectToAsset(leftSm, controller);
        leftSm.defaultState = leftSm.AddState("None");
        foreach (var pair in byName)
            if (pair.Key.StartsWith("FP_Hold_") || pair.Key == "FP_AimLeft") leftSm.AddState(pair.Key).motion = pair.Value;
        log.Add($"  left-arm layer: {mask.transformCount} transforms in the mask");

        // Prefab
        // The model faces -Z once imported (the export's axis conversion): it sits turned 180° inside a wrapper, so the
        // wrapper's +Z is the camera's forward and FirstPersonArms just zeroes it under the camera
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        var arms = (GameObject)PrefabUtility.InstantiatePrefab(model);
        PrefabUtility.UnpackPrefabInstance(arms, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        arms.name = "Arms";
        var root = new GameObject("FirstPersonArms");
        arms.transform.SetParent(root.transform, false);
        arms.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
        var animator = arms.GetComponent<Animator>() ?? arms.AddComponent<Animator>();
        animator.runtimeAnimatorController = controller;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        foreach (var r in arms.GetComponentsInChildren<Renderer>(true))
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
            if (skin != null) r.sharedMaterial = skin;
        }
        PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);
        log.Add("prefab " + PrefabPath);

        // Where the hands sit, for the report
        var saved = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        foreach (var t in saved.GetComponentsInChildren<Transform>(true))
            if (t.name.StartsWith("Hand_")) log.Add($"  {t.name} at {t.position:F3}");
        var b = new Bounds();
        foreach (var r in saved.GetComponentsInChildren<Renderer>(true)) b.Encapsulate(r.bounds);
        log.Add($"  bounds {b.center:F2} size {b.size:F2}");
        SetUpSleeves(log);

        // The live tuning asset (placement and motion), made once and then left to Justin's tweaks
        const string tuningPath = "Assets/Resources/Player/FirstPersonArmsTuning.asset";
        if (AssetDatabase.LoadAssetAtPath<FirstPersonArmsTuning>(tuningPath) == null)
        {
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<FirstPersonArmsTuning>(), tuningPath);
            log.Add("tuning asset made");
        }
        foreach (var t in saved.GetComponentsInChildren<Transform>(true))
            if (t.name.StartsWith("Gun_") || t.name == "Prop_Mag") log.Add($"  socket {t.name}");
        MeasureGuns(saved, AssetDatabase.LoadAssetAtPath<FirstPersonArmsTuning>(tuningPath), log);
        AssetDatabase.SaveAssets();
        Write(log);
    }

    /// <summary>
    /// Every gun on the same spot on screen (Justin, Nov 29: the Blizzard, Avalanche and pistols sat higher, the pistols
    /// close to the face): each gun's hold is posed, the gun put in its socket, and its middle measured from the eye.
    /// The arms then move while that gun is held (the tuning's per-gun offsets) so every gun's middle sits in the same
    /// direction as the rifles' average across, its top at the same height on screen (TopSlope below the crosshair),
    /// and no gun's grip nearer the eye than MinGrip.
    /// </summary>
    private const float MinGrip = 0.6f;
    private const float TopSlope = -0.13f;   // tan of the angle below the crosshair the top of every gun reaches

    private static void MeasureGuns(GameObject armsPrefab, FirstPersonArmsTuning tuning, List<string> log)
    {
        if (tuning == null) return;
        var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
        var measured = new List<(string id, Vector3 grip, Vector3 middle, Vector3 top)>();
        try
        {
            var arms = (GameObject)Object.Instantiate(armsPrefab);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(arms, scene);
            var animator = arms.GetComponentInChildren<Animator>();
            foreach (var gun in GunCatalog.All)
            {
                if (gun.Model == null) continue;
                Transform socket = null;
                foreach (var t in arms.GetComponentsInChildren<Transform>(true)) if (t.name == "Gun_" + gun.Id) socket = t;
                AnimationClip hold = null;
                foreach (var c in animator.runtimeAnimatorController.animationClips) if (c.name == "FP_Hold_" + gun.Id) hold = c;
                var prefab = Resources.Load<GameObject>(gun.Model);
                if (socket == null || hold == null || prefab == null) continue;
                hold.SampleAnimation(animator.gameObject, 0f);
                var model = (GameObject)Object.Instantiate(prefab, socket, false);
                model.transform.localRotation = FirstPersonArms.SocketRotation;
                model.transform.localScale = Vector3.one * gun.ViewLength / socket.lossyScale.x;
                Bounds? b = null;
                foreach (var r in model.GetComponentsInChildren<Renderer>())
                {
                    if (b == null) b = r.bounds; else { var x = b.Value; x.Encapsulate(r.bounds); b = x; }
                }
                // The point of the model seen highest on screen (camera at the origin looking along +Z)
                Vector3 top = b != null ? b.Value.center : Vector3.forward; float best = float.MinValue;
                foreach (var mf in model.GetComponentsInChildren<MeshFilter>())
                {
                    if (mf.sharedMesh == null || !mf.sharedMesh.isReadable && mf.sharedMesh.vertexCount == 0) continue;
                    foreach (var vtx in mf.sharedMesh.vertices)
                    {
                        var w = mf.transform.TransformPoint(vtx);
                        if (w.z > 0.2f && w.y / w.z > best) { best = w.y / w.z; top = w; }
                    }
                }
                Object.DestroyImmediate(model);
                if (b == null) continue;
                measured.Add((gun.Id, socket.position, b.Value.center, top));
            }
        }
        finally { UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene); }
        if (measured.Count == 0) return;

        // The target direction: the rifles' average (they read best); the knife and pistols come to it
        var rifles = new HashSet<string> { "AR", "SMG", "LMG", "Shotgun", "LongRifle", "Sniper" };
        float u = 0f; int n = 0;
        foreach (var m in measured)
        {
            if (!rifles.Contains(m.id)) continue;
            u += m.middle.x / m.middle.z; n++;
        }
        if (n == 0) return;
        u /= n;
        var list = new List<FirstPersonArmsTuning.GunPlacement>();
        foreach (var (id, grip, middle, top) in measured)
        {
            float dz = Mathf.Max(0f, MinGrip - grip.z);                 // Nothing close to the face
            Vector3 c = middle + new Vector3(0f, 0f, dz);
            var offset = new Vector3(u * c.z - c.x, TopSlope * (top.z + dz) - top.y, dz);
            list.Add(new FirstPersonArmsTuning.GunPlacement { gunId = id, offset = offset });
            log.Add($"  gun {id}: middle {middle:F2} grip z {grip.z:F2} → offset {offset:F3}");
        }
        tuning.guns = list.ToArray();
        EditorUtility.SetDirty(tuning);
        log.Add($"  gun target: across {u:F2}, top {TopSlope:F2}");
    }

    private static void Write(List<string> log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Report));
        File.WriteAllLines(Report, log);
        Debug.Log("[FirstPersonArmsSetup] " + string.Join(" | ", log));
    }
}
