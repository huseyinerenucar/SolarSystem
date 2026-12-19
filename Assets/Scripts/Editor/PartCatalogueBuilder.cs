using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Writes the part catalogue (stage 3.5): materials, parts and the two starter vehicles. The
/// numbers live here; running it again updates the assets in place, so references stay. Keep
/// the ids: saves name parts by them.
/// </summary>
public static class PartCatalogueBuilder
{
    const string Folder = "Assets/Vehicles";
    const string PartFolder = Folder + "/Parts";
    const string MaterialFolder = Folder + "/Materials";
    const string CataloguePath = Folder + "/Resources/Part Catalogue.asset";

    [MenuItem("Tools/Vehicles/Build Part Catalogue")]
    public static void Build()
    {
        foreach (string f in new[] { PartFolder, MaterialFolder, Folder + "/Resources" })
            Directory.CreateDirectory(f);
        AssetDatabase.Refresh();

        Material bare = Look("Aluminium", new Color(0.62f, 0.62f, 0.63f), 0.6f, 0.45f);
        Material steelLook = Look("Steel", new Color(0.42f, 0.43f, 0.45f), 0.6f, 0.4f);
        Material white = Look("White Paint", new Color(0.78f, 0.77f, 0.74f), 0f, 0.35f);
        Material foil = Look("Gold Foil", new Color(0.72f, 0.5f, 0.2f), 0.6f, 0.6f);
        Material dark = Look("Dark", new Color(0.1f, 0.1f, 0.11f), 0f, 0.5f);
        Material mesh = Look("Wire Mesh", new Color(0.36f, 0.36f, 0.37f), 0f, 0.3f);

        // Aluminium 6061-T6 and mild steel S235 at room temperature; the prices are the game's.
        MaterialDefinition al = Substance("al-6061-t6", "Aluminium 6061-T6", 2700, 68.9e9, 276e6, 4, 896, 167, 0.3, 0.1);
        MaterialDefinition steel = Substance("steel-s235", "Steel S235", 7850, 210e9, 235e6, 1, 490, 54, 0.6, 0.25);

        var parts = new List<PartDefinition>();

        // Frame members of 250 × 250 × 2.5 mm box section: one assembly cell wide.
        foreach ((MaterialDefinition m, string suffix, string prefix, Material look) in new[] { (al, "al", "Aluminium", bare), (steel, "st", "Steel", steelLook) })
        {
            parts.Add(Beam($"beam-box-250-2750-{suffix}", $"{prefix} Beam 2.75 m", m, 22, new[] { -10, -5, 0, 5, 10 }, look));
            parts.Add(Beam($"beam-box-250-1000-{suffix}", $"{prefix} Beam 1 m", m, 8, new[] { 0 }, look));
        }

        PartDefinition mast = Part("mast-tube-60-1250-al", "Mast 1.25 m");
        mast.massSource = PartMassSource.Profile;
        mast.material = al;
        mast.profile = Profile.Tube(0.06, 0.002);
        mast.length = 1.25;
        mast.cost = 40;
        mast.surface = white;
        mast.prop = "MastTube";
        mast.attachPoints = new[] { Point(0, 0, -5, Vector3.back, AttachKind.Mount), Point(0, 0, 5, Vector3.forward, AttachKind.Mount) };
        parts.Add(mast);

        // Both fill the square metre between the beams, flush with them.
        var bay = new Vector3(1, 0.25f, 1);
        PartDefinition deck = Fixed("deck-1000", "Deck Panel", 12, Vector3.zero, bay, 250);
        deck.shapes = new[] { Box(Vector3.zero, bay, white) };
        deck.prop = "Deck";
        deck.attachPoints = BayPoints();
        // A bare panel: cargo stands on it but nothing ties it down (stage 4.3).
        deck.cargoSpace = new Bounds(new Vector3(0, 0.125f + 0.4f, 0), new Vector3(1, 0.8f, 1));
        parts.Add(deck);
        PartDefinition battery = Fixed("battery-1000", "Battery Bay", 150, Vector3.zero, bay, 6000);
        battery.shapes = new[] { Box(Vector3.zero, bay, foil) };
        battery.prop = "Battery";
        battery.attachPoints = BayPoints();
        // Solid cargo stands on it, clear of a driver's backpack in front and a receiver at its corner;
        // a crated spare wheel (0.8 m lying down, 0.84 m with the crate) fits. The space reaches
        // back past the middle so its front edge stays behind the backpack.
        battery.cargoSpace = new Bounds(new Vector3(0, 0.125f + 0.4f, -0.02f), new Vector3(0.86f, 0.8f, 0.86f));
        // Four lashing points and two 25 mm ratchet straps of 4 kN direct capacity each
        // (a common 2-part lashing strap's rating, EN 12195-2).
        battery.cargoTieDown = 8000;
        parts.Add(battery);

        // A folding aluminium cargo rack for loads wider than a bay, bought for the second job:
        // a cradle with two lashing rails and telescoping outriggers. Folded it crates small enough
        // for a starter's own cargo space (0.83 × 0.21 × 0.58 m with the crate); fitted on a bay,
        // the outriggers carry cargo up to 1.25 m wide. The shapes are the folded cradle, which is
        // also what is packed; the outriggers are not drawn and take no part in collisions.
        var cradle = new Vector3(0.79f, 0.17f, 0.54f);
        PartDefinition rack = Fixed("cargo-rack", "Cargo Rack", 18, new Vector3(0, 0.085f, 0), cradle, 4000);
        rack.shapes = new[]
        {
            Box(new Vector3(0, 0.025f, 0), new Vector3(cradle.x, 0.05f, cradle.z), bare),
            Box(new Vector3(-0.37f, 0.11f, 0), new Vector3(0.05f, 0.12f, cradle.z), bare),
            Box(new Vector3(0.37f, 0.11f, 0), new Vector3(0.05f, 0.12f, cradle.z), bare),
        };
        rack.attachPoints = new[] { Point(0, 0, 0, Vector3.down, AttachKind.Mount) };
        // On the rails, 0.8 m deep: on a starter's battery bay it stays behind a seated driver.
        rack.cargoSpace = new Bounds(new Vector3(0, cradle.y + 0.4f, 0), new Vector3(1.25f, 0.8f, 0.8f));
        // Four lashing points and three 4 kN straps (EN 12195-2, as the battery bay's).
        rack.cargoTieDown = 12000;
        parts.Add(rack);

        parts.Add(Wheel("wheel-mesh-400", "Wheel", false, bare, mesh));
        parts.Add(Wheel("wheel-mesh-400-steer", "Steered Wheel", true, bare, mesh));

        PartDefinition seat = Fixed("seat", "Seat", 25, new Vector3(0, 0.35f, -0.08f), new Vector3(0.6f, 0.9f, 0.5f), 400);
        seat.role = PartRole.Seat;
        // In front of a seated driver's visor.
        seat.functionPoint = new Vector3(0, 1.15f, 0.3f);
        // The driver from the boots to the helmet, with the backpack behind the backrest.
        seat.clearance = new Bounds(new Vector3(0, 0.66f, 0.07f), new Vector3(0.76f, 1.3f, 1.3f));
        seat.shapes = new[]
        {
            Box(new Vector3(0, 0.15f, 0), new Vector3(0.6f, 0.3f, 0.6f), dark),
            Box(new Vector3(0, 0.65f, -0.25f), new Vector3(0.6f, 0.7f, 0.1f), dark),
        };
        seat.attachPoints = new[] { Point(0, 0, 0, Vector3.down, AttachKind.Mount) };
        seat.prop = "Seat";
        parts.Add(seat);

        PartDefinition camera = Fixed("camera", "Camera", 15, new Vector3(0, 0.125f, 0), new Vector3(0.3f, 0.2f, 0.25f), 2500);
        camera.role = PartRole.Camera;
        camera.functionPoint = new Vector3(0, 0.125f, 0.2f);
        camera.shapes = new[]
        {
            Box(new Vector3(0, 0.125f, 0), new Vector3(0.3f, 0.2f, 0.25f), white),
            new PartShape { kind = PartShapeKind.Cylinder, position = new Vector3(0, 0.125f, 0.14f), rotation = new Vector3(90, 0, 0), size = new Vector3(0.12f, 0.04f, 0.12f), material = dark },
            new PartShape { kind = PartShapeKind.Cylinder, position = new Vector3(0, 0.0125f, 0), size = new Vector3(0.06f, 0.025f, 0.06f), material = dark },
        };
        camera.attachPoints = new[] { Point(0, 0, 0, Vector3.down, AttachKind.Mount) };
        camera.prop = "Camera";
        parts.Add(camera);

        PartDefinition receiver = Fixed("receiver", "Receiver", 10, new Vector3(0, 0.2f, 0), new Vector3(0.2f, 0.5f, 0.2f), 1800);
        receiver.role = PartRole.Receiver;
        receiver.functionPoint = new Vector3(0, 1.525f, 0);
        receiver.shapes = new[]
        {
            Box(new Vector3(0, 0.08f, 0), new Vector3(0.2f, 0.16f, 0.2f), white),
            new PartShape { kind = PartShapeKind.Cylinder, position = new Vector3(0, 0.83f, 0), size = new Vector3(0.03f, 1.34f, 0.03f), collider = true, material = dark },
        };
        receiver.attachPoints = new[] { Point(0, 0, 0, Vector3.down, AttachKind.Mount) };
        receiver.prop = "Receiver";
        parts.Add(receiver);

        PartCatalogue catalogue = Asset<PartCatalogue>(CataloguePath);
        catalogue.parts = parts.ToArray();
        catalogue.cargoMaterial = Look("Orange Paint", new Color(0.8f, 0.25f, 0.04f), 0f, 0.35f);
        catalogue.strapMaterial = dark;
        catalogue.starters = new[]
        {
            new VehicleDesign("starter-manned", "Manned Rover", Chassis(new PlacedPart("seat", new(0, 1, 3)))),
            new VehicleDesign("starter-unmanned", "Unmanned Rover", Chassis(
                new PlacedPart("mast-tube-60-1250-al", new(0, 6, 10), new(-1, 0, 0)),
                new PlacedPart("camera", new(0, 11, 10)),
                new PlacedPart("receiver", new(5, 1, -10)))),
        };
        catalogue.Reindex();
        foreach (PartDefinition p in parts)
            EditorUtility.SetDirty(p);
        EditorUtility.SetDirty(catalogue);
        AssetDatabase.SaveAssets();

        List<string> errors = catalogue.Validate();
        foreach (string e in errors)
            Debug.LogError(e, catalogue);
        foreach (VehicleDesign s in catalogue.starters)
            Debug.Log($"{s.displayName}: {s.parts.Count} parts, {s.Mass(catalogue):F1} kg, cost {s.Cost(catalogue):F0}.");
    }

    /// <summary>The frame both starters share: two long beams, three cross beams, a deck in front, the battery behind, four wheels.</summary>
    static List<PlacedPart> Chassis(params PlacedPart[] equipment)
    {
        var across = new Vector3Int(0, 1, 0);
        var left = new Vector3Int(0, 2, 0);
        var parts = new List<PlacedPart>
        {
            new("beam-box-250-2750-al", new(-5, 0, 0)),
            new("beam-box-250-2750-al", new(5, 0, 0)),
            new("beam-box-250-1000-al", new(0, 0, 10), across),
            new("beam-box-250-1000-al", new(0, 0, 0), across),
            new("beam-box-250-1000-al", new(0, 0, -10), across),
            new("deck-1000", new(0, 0, 5)),
            new("battery-1000", new(0, 0, -5)),
            new("wheel-mesh-400-steer", new(-6, 0, 10), left),
            new("wheel-mesh-400-steer", new(6, 0, 10)),
            new("wheel-mesh-400", new(-6, 0, -10), left),
            new("wheel-mesh-400", new(6, 0, -10)),
        };
        parts.AddRange(equipment);
        return parts;
    }

    static PartDefinition Beam(string id, string name, MaterialDefinition material, int cells, int[] stations, Material look)
    {
        PartDefinition p = Part(id, name);
        p.massSource = PartMassSource.Profile;
        p.material = material;
        p.profile = Profile.HollowBox(0.25, 0.25, 0.0025);
        p.length = cells * PartDefinition.GridSnap;
        p.cost = 30;
        p.surface = look;
        p.prop = material.id.StartsWith("steel") ? "BeamSteel" : "Beam";
        var points = new List<AttachPoint>
        {
            Point(0, 0, -cells / 2, Vector3.back, AttachKind.Structural),
            Point(0, 0, cells / 2, Vector3.forward, AttachKind.Structural),
        };
        foreach (int z in stations)
            foreach (Vector3Int n in new Vector3Int[] { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0) })
                points.Add(Point(n.x, n.y, z, n, AttachKind.Structural));
        p.attachPoints = points.ToArray();
        return p;
    }

    /// <summary>
    /// The rival rovers' running gear on an arm: a flexible wire-mesh wheel like the LRV's, with
    /// spring, hub motor and brake. It attaches at its inner end and reaches out along x.
    /// </summary>
    static PartDefinition Wheel(string id, string name, bool steer, Material arm, Material tyre)
    {
        PartDefinition p = Fixed(id, name, 30, new Vector3(0.35f, -0.2f, 0), new Vector3(0.4f, 0.7f, 0.7f), 1500);
        p.role = PartRole.Wheel;
        p.surface = tyre;
        // The arm and damper; the wheel itself is WheelVisuals' "Wheel" prop.
        p.prop = "WheelArm";
        p.wheel = new WheelSpec
        {
            mount = new Vector3(0.45f, 0, 0),
            radius = 0.4f,
            width = 0.23f,
            restLength = 0.4f,
            sag = 0.12f,
            tyrePressure = 7000,
            inertia = 0.5f,
            driveForce = 100,
            topSpeed = 10,
            brakeForce = 5000,
            steer = steer,
        };
        p.shapes = new[]
        {
            Box(new Vector3(0.14f, 0, 0), new Vector3(0.28f, 0.14f, 0.16f), arm),
            new PartShape { kind = PartShapeKind.Cylinder, position = new Vector3(0.24f, -0.16f, 0), size = new Vector3(0.07f, 0.32f, 0.07f), material = arm },
        };
        p.attachPoints = new[] { Point(0, 0, 0, Vector3.left, AttachKind.Axle) };
        return p;
    }

    /// <summary>A square metre held by its four sides, with mounting points all over its top.</summary>
    static AttachPoint[] BayPoints()
    {
        var points = new List<AttachPoint>
        {
            Point(-4, 0, 0, Vector3.left, AttachKind.Structural), Point(4, 0, 0, Vector3.right, AttachKind.Structural),
            Point(0, 0, -4, Vector3.back, AttachKind.Structural), Point(0, 0, 4, Vector3.forward, AttachKind.Structural),
        };
        for (int x = -3; x <= 3; x++)
            for (int z = -3; z <= 3; z++)
                points.Add(Point(x, 1, z, Vector3.up, AttachKind.Mount));
        return points.ToArray();
    }

    static AttachPoint Point(int x, int y, int z, Vector3 normal, AttachKind kind) =>
        new(new Vector3(x, y, z) * PartDefinition.GridSnap, normal, kind);

    static PartShape Box(Vector3 position, Vector3 size, Material look) =>
        new() { kind = PartShapeKind.Box, position = position, size = size, collider = true, material = look };

    static PartDefinition Part(string id, string name)
    {
        PartDefinition p = Asset<PartDefinition>($"{PartFolder}/{id}.asset");
        p.id = id;
        p.displayName = name;
        p.role = PartRole.Structure;
        p.joint = PartJoint.Fixed;
        return p;
    }

    /// <summary>A bought component; its inertia is that of a solid box of the given size.</summary>
    static PartDefinition Fixed(string id, string name, double mass, Vector3 centre, Vector3 size, double cost)
    {
        PartDefinition p = Part(id, name);
        p.massSource = PartMassSource.Fixed;
        p.material = null;
        p.fixedMass = mass;
        p.fixedCentreOfMass = centre;
        Vector3 s = Vector3.Scale(size, size);
        p.fixedInertia = (float)(mass / 12) * new Vector3(s.y + s.z, s.x + s.z, s.x + s.y);
        p.cost = cost;
        return p;
    }

    static MaterialDefinition Substance(string id, string name, double density, double youngs, double yield, double cost,
        double heat, double conductivity, double absorptivity, double emissivity)
    {
        MaterialDefinition m = Asset<MaterialDefinition>($"{MaterialFolder}/{id}.asset");
        m.id = id;
        m.displayName = name;
        m.density = density;
        m.youngsModulus = youngs;
        m.yieldStrength = yield;
        m.costPerKg = cost;
        m.specificHeat = heat;
        m.conductivity = conductivity;
        m.absorptivity = absorptivity;
        m.emissivity = emissivity;
        EditorUtility.SetDirty(m);
        return m;
    }

    static Material Look(string name, Color colour, float metallic, float smoothness)
    {
        string path = $"{MaterialFolder}/{name}.mat";
        Shader shader = Shader.Find("SolarSystem/Vehicle");
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(shader);
            AssetDatabase.CreateAsset(m, path);
        }
        m.shader = shader;
        m.SetColor("_BaseColor", colour);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smoothness);
        EditorUtility.SetDirty(m);
        return m;
    }

    static T Asset<T>(string path) where T : ScriptableObject
    {
        var asset = AssetDatabase.LoadAssetAtPath<T>(path);
        if (asset == null)
        {
            asset = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(asset, path);
        }
        return asset;
    }
}
