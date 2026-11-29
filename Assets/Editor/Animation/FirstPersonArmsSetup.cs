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
            take.loopTime = Loops.Contains(name);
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
        // The live tuning asset (placement and motion), made once and then left to Justin's tweaks
        const string tuningPath = "Assets/Resources/Player/FirstPersonArmsTuning.asset";
        if (AssetDatabase.LoadAssetAtPath<FirstPersonArmsTuning>(tuningPath) == null)
        {
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<FirstPersonArmsTuning>(), tuningPath);
            log.Add("tuning asset made");
        }
        foreach (var t in saved.GetComponentsInChildren<Transform>(true))
            if (t.name.StartsWith("Gun_") || t.name == "Prop_Mag") log.Add($"  socket {t.name}");
        AssetDatabase.SaveAssets();
        Write(log);
    }

    private static void Write(List<string> log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Report));
        File.WriteAllLines(Report, log);
        Debug.Log("[FirstPersonArmsSetup] " + string.Join(" | ", log));
    }
}
