using System;
using System.Collections.Generic;
using System.IO;
using Photon.Pun;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Sets up the Nov 28 abilities (Justin's ability review), re-runnable:
///   - S&amp;D Basics: Riot Shield, Listen, Silent Step, Tracker (meter lengths and refill rates below);
///   - gun-mode traps: Health Station, Respawn Beacon; Movement + gun trap: Decoy (class DecoyClone);
///   - placeholder prefabs from primitives in Resources/Object for the three traps (materials in
///     Assets/Materials/Abilities/Tactical), the components on ThePlayer (trap references copied from IceTrap),
///     and placeholder icons (TacticalAbilitySetup.BuildIcons).
/// Replace a prefab or icon with a real one later under the same name (same script on the root).
/// Menu: Turbo Tag/Abilities/Set Up Nov 28 Abilities (editor job SetupNewAbilities).
/// </summary>
public static class NewAbilitySetup
{
    private const string PlayerPrefab = "Assets/Resources/Player/ThePlayer.prefab";
    private const string ObjectFolder = "Assets/Resources/Object/";
    private const string MaterialFolder = "Assets/Materials/Abilities/Tactical";
    private const string Report = "Library/TurboTag/scratch/new_abilities.txt";

    // Basics: id, meter seconds, refill rate (seconds of meter per second of rest), icon letters
    private static readonly (string id, float meter, float refill, string letters)[] Basics =
    {
        ("RiotShield", 6f, 0.5f, "RS"),
        ("Listen",     8f, 0.6f, "LI"),
        ("SilentStep", 4f, 0.4f, "SS"),
        ("Tracker",    5f, 0.5f, "TR"),
    };

    // Traps: id, cooldown, uses, most out at once, placing distance, icon letters
    private static readonly (string id, float cooldown, int charges, int maxPlaced, float distance, string letters)[] Traps =
    {
        ("HealthStation", 40f, 1, 1, 8f,  "HS"),
        ("RespawnBeacon", 45f, 1, 1, 8f,  "RB"),
        ("DecoyClone",    15f, 2, 2, 10f, "DC"),
    };

    private static readonly string[] TrapRefs = { "placementLayers", "hologramMaterial", "cameraHolder", "validColor", "invalidColor" };
    private static readonly List<string> log = new();

    [MenuItem("Turbo Tag/Abilities/Set Up Nov 28 Abilities")]
    public static void Run()
    {
        log.Clear();
        Directory.CreateDirectory(MaterialFolder);
        BuildPrefabs();
        AddToPlayer();
        var icons = new List<(string, AbilitySlot, string)>();
        foreach (var b in Basics) icons.Add((b.id, AbilitySlot.Basic, b.letters));
        foreach (var t in Traps) icons.Add((t.id, AbilitySlot.Trap, t.letters));
        icons.Add(("SnowScreen", AbilitySlot.Throw, "SN"));   // Its icon in the Throw colour now
        TacticalAbilitySetup.BuildIcons(icons);
        AssetDatabase.SaveAssets();
        Directory.CreateDirectory(Path.GetDirectoryName(Report));
        File.WriteAllLines(Report, log);
        Debug.Log("[NewAbilitySetup] " + string.Join(" | ", log));
    }

    // ─── Prefabs ──────────────────────────────────────────────────────────────

    private static void BuildPrefabs()
    {
        var white = Solid("NewStationWhite", new Color(0.92f, 0.94f, 0.96f));
        var red   = Solid("NewStationRed", new Color(0.9f, 0.15f, 0.18f));
        var dark  = Solid("TacDark", new Color(0.15f, 0.16f, 0.2f));
        var blue  = Clear("NewBeaconBlue", new Color(0.35f, 0.75f, 1f, 0.85f));

        // Health Station: a white box with red crosses on a green-glowing pad
        var station = Root("HealthStation");
        Part(station.transform, PrimitiveType.Cylinder, "Pad", new Vector3(0f, 0.03f, 0f), new Vector3(1.4f, 0.03f, 1.4f), Clear("NewStationGlow", new Color(0.35f, 1f, 0.5f, 0.35f)));
        Part(station.transform, PrimitiveType.Cube, "Body", new Vector3(0f, 0.45f, 0f), new Vector3(0.7f, 0.8f, 0.7f), white);
        Part(station.transform, PrimitiveType.Cube, "Cross V", new Vector3(0f, 0.5f, 0.36f), new Vector3(0.14f, 0.45f, 0.02f), red);
        Part(station.transform, PrimitiveType.Cube, "Cross H", new Vector3(0f, 0.5f, 0.36f), new Vector3(0.45f, 0.14f, 0.02f), red);
        Part(station.transform, PrimitiveType.Cube, "Top V", new Vector3(0f, 0.86f, 0f), new Vector3(0.14f, 0.02f, 0.45f), red);
        Part(station.transform, PrimitiveType.Cube, "Top H", new Vector3(0f, 0.86f, 0f), new Vector3(0.45f, 0.02f, 0.14f), red);
        Box(station, new Vector3(0f, 0.45f, 0f), new Vector3(0.7f, 0.85f, 0.7f), false);
        SetFloat(station.AddComponent<HealthStationObject>(), "lifetime", 30f);
        Save(station);

        // Respawn Beacon: a post with a blinking blue light on a small base
        var beacon = Root("RespawnBeacon");
        Part(beacon.transform, PrimitiveType.Cylinder, "Base", new Vector3(0f, 0.08f, 0f), new Vector3(0.9f, 0.08f, 0.9f), dark);
        Part(beacon.transform, PrimitiveType.Cylinder, "Post", new Vector3(0f, 0.75f, 0f), new Vector3(0.12f, 0.6f, 0.12f), Solid("TacMetal", new Color(0.6f, 0.63f, 0.68f)));
        Part(beacon.transform, PrimitiveType.Sphere, "Light", new Vector3(0f, 1.45f, 0f), Vector3.one * 0.32f, blue);
        Part(beacon.transform, PrimitiveType.Cylinder, "Ring", new Vector3(0f, 0.02f, 0f), new Vector3(1.6f, 0.01f, 1.6f), Clear("NewBeaconRing", new Color(0.35f, 0.75f, 1f, 0.3f)));
        Box(beacon, new Vector3(0f, 0.8f, 0f), new Vector3(0.6f, 1.6f, 0.6f), false);
        SetFloat(beacon.AddComponent<RespawnBeaconObject>(), "lifetime", 0f);   // Until used, shot or the round resets
        Save(beacon);

        // Decoy: a trigger capsule the size of a penguin; the body is a copy of the placer made at runtime. The see-
        // through capsule is only for the placing hologram (hidden once placed)
        var decoy = Root("DecoyClone");
        var ghost = Part(decoy.transform, PrimitiveType.Capsule, "Placeholder", new Vector3(0f, 1.45f, 0f), new Vector3(1.4f, 1.45f, 1.4f), Clear("NewDecoyGhost", new Color(1f, 1f, 1f, 0.3f)));
        ghost.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        var capsule = decoy.AddComponent<CapsuleCollider>();
        capsule.isTrigger = true;
        capsule.center = new Vector3(0f, 1.45f, 0f);
        capsule.radius = 0.75f;
        capsule.height = 2.9f;
        var rb = decoy.AddComponent<Rigidbody>();
        rb.isKinematic = true;
        rb.useGravity = false;
        SetFloat(decoy.AddComponent<DecoyCloneObject>(), "lifetime", 12f);
        Save(decoy);
    }

    // ─── The player prefab ────────────────────────────────────────────────────

    private static void AddToPlayer()
    {
        var root = PrefabUtility.LoadPrefabContents(PlayerPrefab);
        try
        {
            var template = root.GetComponent<IceTrap>();
            bool enabled = template == null || template.enabled;
            foreach (var (id, meter, refill, _) in Basics)
            {
                var c = Component(root, id);
                if (c == null) continue;
                var so = new SerializedObject(c);
                Set(so, id, "maxDuration", meter);
                Set(so, id, "rechargeRate", refill);
                so.ApplyModifiedPropertiesWithoutUndo();
                ((Behaviour)c).enabled = enabled;
            }
            foreach (var (id, cooldown, charges, maxPlaced, distance, _) in Traps)
            {
                var c = Component(root, id);
                if (c == null) continue;
                var so = new SerializedObject(c);
                if (template != null)
                {
                    var from = new SerializedObject(template);
                    foreach (string field in TrapRefs)
                    {
                        var src = from.FindProperty(field);
                        if (src != null) so.CopyFromSerializedProperty(src);
                    }
                }
                Set(so, id, "cooldown", cooldown);
                so.FindProperty("maxCharges").intValue = charges;
                so.FindProperty("maxPlaced").intValue = maxPlaced;
                Set(so, id, "placingDistance", distance);
                so.ApplyModifiedPropertiesWithoutUndo();
                ((Behaviour)c).enabled = enabled;
            }
            PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefab);
            log.Add($"ThePlayer: {Basics.Length} basics, {Traps.Length} traps");
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    private static Component Component(GameObject root, string id)
    {
        var type = typeof(Ability).Assembly.GetType(id);
        if (type == null) { log.Add($"! no class {id}"); return null; }
        return root.GetComponent(type) ?? root.AddComponent(type);
    }

    private static void Set(SerializedObject so, string id, string field, float value)
    {
        var prop = so.FindProperty(field);
        if (prop != null) prop.floatValue = value; else log.Add($"! {id}.{field} not found");
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static GameObject Root(string id)
    {
        var root = new GameObject(id);
        root.AddComponent<PhotonView>();
        return root;
    }

    private static GameObject Part(Transform parent, PrimitiveType type, string name, Vector3 pos, Vector3 scale, Material mat)
    {
        var go = GameObject.CreatePrimitive(type);
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        go.GetComponent<Renderer>().sharedMaterial = mat;
        return go;
    }

    private static void Box(GameObject root, Vector3 center, Vector3 size, bool trigger)
    {
        var box = root.AddComponent<BoxCollider>();
        box.center = center;
        box.size = size;
        box.isTrigger = trigger;
    }

    private static Material Solid(string name, Color color) => Mat(name, color, false);
    private static Material Clear(string name, Color color) => Mat(name, color, true);

    private static Material Mat(string name, Color color, bool clear)
    {
        string path = $"{MaterialFolder}/{name}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        var shader = Shader.Find(clear ? "Sprites/Default" : "Universal Render Pipeline/Lit");
        bool created = mat == null;
        if (created) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, path); }
        // Ours (New*) and new ones take these values; shared Tac* materials are left as they are
        if (created || name.StartsWith("New"))
        {
            mat.shader = shader;
            if (clear) mat.color = color; else mat.SetColor("_BaseColor", color);
        }
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static void SetFloat(Component c, string field, float value)
    {
        var so = new SerializedObject(c);
        var prop = so.FindProperty(field);
        if (prop == null) { log.Add($"! {c.GetType().Name}.{field} not found"); return; }
        prop.floatValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void Save(GameObject root)
    {
        PrefabUtility.SaveAsPrefabAsset(root, ObjectFolder + root.name + ".prefab");
        log.Add("prefab " + root.name);
        Object.DestroyImmediate(root);
    }
}
