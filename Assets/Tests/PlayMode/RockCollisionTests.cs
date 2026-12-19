using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public class RockCollisionTests
{
    const float Radius = 36195.83f;
    const float HalfHeight = 0.15f;
    const float Burial = 0.2f;
    readonly List<Object> created = new();

    GameObject Make(string name)
    {
        var go = new GameObject(name);
        created.Add(go);
        return go;
    }

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        for (int i = created.Count - 1; i >= 0; i--)
            if (created[i] != null)
                Object.DestroyImmediate(created[i]);
        created.Clear();
        yield return null;
        GravityBody.Sources = null;
        SceneFrame.Reset();
    }

    // A level cube has a known top at (1 - burial) diameters above the terrain.
    RockInstance MakeRocks(out RockColliders colliders)
    {
        GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        created.Add(cube);
        cube.SetActive(false);
        Mesh mesh = cube.GetComponent<MeshFilter>().sharedMesh;
        var library = ScriptableObject.CreateInstance<RockLibrary>();
        created.Add(library);
        library.variants = new[] { new RockLibrary.Variant { lods = new[] { mesh, mesh, mesh } } };
        var settings = ScriptableObject.CreateInstance<RockFieldSettings>();
        created.Add(settings);
        settings.sizeClasses = 1;
        settings.minDiameter = 1f;
        settings.backgroundNoiseRange = Vector2.one;
        settings.slopeBoost = 0;
        settings.freshMaxTilt = settings.erodedMaxTilt = 0;
        settings.freshBurial = settings.erodedBurial = Vector2.one * Burial;

        RockField field = Make("Moon Rocks").AddComponent<RockField>();
        field.enabled = false; // No camera, streamed draw cells or GPU terrain generator.
        field.settings = settings;
        field.library = library;
        Assert.IsTrue(field.EnsureInitialized());
        colliders = field.gameObject.AddComponent<RockColliders>();

        var rocks = new List<RockInstance>();
        int resolution = field.Distribution.CellResolution(0);
        CubeSphereGrid.CellOf(Vector3.forward, resolution, out int face, out int i, out int j);
        field.Distribution.GenerateCell(0, CubeSphereGrid.Key(face, i, j), field.SurfaceQuery, rocks);
        Assert.IsNotEmpty(rocks);
        rocks.Sort((a, b) => b.diameter.CompareTo(a.diameter));
        return rocks[0];
    }

    static IEnumerator Settle(SimulationLoop loop)
    {
        int held = 0;
        for (int steps = 0; steps < 200;)
        {
            steps += loop.Advance(loop.PhysicsStep);
            if (loop.HeldLastFrame)
            {
                Assert.Less(++held, 1000, "A step gate never opened");
                yield return null;
            }
        }
    }

    static double Height(Rigidbody rb)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(rb.gameObject.scene);
        return (frame.anchor + new Vector3D(rb.position)).magnitude - Radius;
    }

    static void CheckSupport(Rigidbody rb, float expected)
    {
        Assert.AreEqual(expected, Height(rb), 0.03, $"Unexpected height in {rb.gameObject.scene.name}");
        Assert.Less(rb.linearVelocity.magnitude, 0.05f);

        // Sweep just beside the chassis, like a suspension wheel in this PhysX scene.
        PhysicsScene physics = PhysicsIsland.PhysicsOf(rb.gameObject.scene);
        var hits = new RaycastHit[4];
        Vector3 from = rb.position + rb.transform.right * 0.3f;
        int count = physics.SphereCast(from, 0.04f, -rb.transform.up, hits, 0.4f, ~0, QueryTriggerInteraction.Ignore);
        Assert.Greater(count, 0);
        Collider rock = hits[0].collider;
        Assert.AreEqual(Soil.Kind.Hard, rock.GetComponentInParent<GroundSurface>().soil.kind);
        Assert.IsNotNull(rock.GetComponentInParent<SurfaceAnchor>());
        Assert.IsNull(rock.GetComponentInParent<SaveId>());
    }

    MoonSurface MakeMoon(out SimulationLoop loop, out RockInstance rock, out RockColliders colliders)
    {
        SceneFrame.Reset();
        GameObject root = Make("Moon");
        root.SetActive(false);
        CelestialBody moon = root.AddComponent<CelestialBody>();
        moon.bodyName = "Moon";
        moon.radius = Radius;
        moon.skipGeneration = true;
        moon.initialRotationVector = Vector3D.zero;
        root.SetActive(true);
        GravityBody.Sources = new[] { moon };

        var controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        controller.SurfaceBody = moon;
        loop = Make("Simulation Loop").AddComponent<SimulationLoop>();
        loop.AdvanceInUpdate = false;
        loop.FloatingOrigin = controller;
        loop.SetSpeed(1f);
        var surface = Make("Moon Surface").AddComponent<MoonSurface>();
        surface.Initialise(moon, new MoonHeightField(new CraterData[0], 0, 0, null, null, null), true);
        controller.SwitchFrame(ReferenceFrame.BodyFixed(moon, Vector3D.forward * Radius));
        controller.Reference = Make("Reference").transform;
        surface.Director.focus = Make("Focus").transform;
        rock = MakeRocks(out colliders);

        return surface;
    }

    // A station without wheels lets the chassis collider alone support the body.
    GameObject MakeProbe(MoonSurface surface)
    {
        GameObject vehicle = Make("Probe");
        vehicle.AddComponent<BoxCollider>().size = Vector3.one * (2 * HalfHeight);
        vehicle.AddComponent<Rigidbody>();
        vehicle.AddComponent<GravityBody>();
        vehicle.AddComponent<DriveStation>().surface = surface;
        return vehicle;
    }

    [UnityTest]
    public IEnumerator BodyRestsOnRockAcrossIslandTransferThenFallsToTerrain()
    {
        MoonSurface surface = MakeMoon(out SimulationLoop loop, out RockInstance rock, out RockColliders colliders);
        GameObject vehicle = MakeProbe(surface);
        Vector3 dir = rock.position.normalized;
        Rigidbody rb = surface.Drop(vehicle, Mathf.Asin(dir.y) * Mathf.Rad2Deg,
            Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, 0, 3f, 1f);
        Assert.IsFalse(PhysicsIsland.IsIsland(vehicle.scene));
        yield return Settle(loop);
        float expected = HalfHeight + (1 - Burial) * rock.diameter;
        CheckSupport(rb, expected);

        surface.Director.focus.position = Vector3.right * 5000f;
        surface.Director.Check();
        Assert.IsTrue(PhysicsIsland.IsIsland(vehicle.scene));
        rb.WakeUp();
        yield return Settle(loop);
        CheckSupport(rb, expected);

        colliders.enabled = false;
        yield return null;
        rb.WakeUp();
        yield return Settle(loop);
        Assert.AreEqual(HalfHeight, Height(rb), 0.03, "With rocks removed the body should rest on terrain");
    }

    [UnityTest]
    public IEnumerator BodyStandingInRockIsNotThrownAndRockCollidesAfterItLeaves()
    {
        MoonSurface surface = MakeMoon(out SimulationLoop loop, out RockInstance rock, out RockColliders colliders);
        GameObject vehicle = MakeProbe(surface);
        Vector3 dir = rock.position.normalized;
        // On the ground at the rock's place: inside the rock, as after an old save.
        Rigidbody rb = surface.Drop(vehicle, Mathf.Asin(dir.y) * Mathf.Rad2Deg,
            Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, 0, HalfHeight + 0.02f, 1f);
        Assert.IsFalse(PhysicsIsland.IsIsland(vehicle.scene));

        PhysicsScene physics = PhysicsIsland.PhysicsOf(vehicle.scene);
        var hits = new RaycastHit[8];
        int held = 0;
        for (int steps = 0; steps < 100;)
        {
            int done = loop.Advance(loop.PhysicsStep);
            steps += done;
            if (loop.HeldLastFrame)
            {
                Assert.Less(++held, 1000, "A step gate never opened");
                yield return null;
            }
            // The drop lets the body fall the last centimetres (about 0.6 m/s down as it lands);
            // a rock appearing around it would throw it up and out.
            if (done > 0)
                Assert.Less(Vector3.Dot(rb.linearVelocity, rb.transform.up), 0.3f,
                    $"Thrown out of the rock at step {steps}");
        }
        Assert.AreEqual(HalfHeight, Height(rb), 0.03, "The body should stay on the terrain inside the rock");
        Assert.Less(rb.linearVelocity.magnitude, 0.05f);
        int count = physics.SphereCast(rb.position + rb.transform.up * 5f, 0.04f, -rb.transform.up, hits, 10f,
            ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            Assert.IsFalse(RockColliders.IsRock(hits[i].collider), "The rock got its collider around the body");

        // Lifted clear of the rock, the body falls back onto it.
        rb.transform.position += rb.transform.up * (rock.diameter + 1f);
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();
        rb.WakeUp();
        yield return Settle(loop);
        CheckSupport(rb, HalfHeight + (1 - Burial) * rock.diameter);
        count = physics.SphereCast(rb.position, 0.04f, -rb.transform.up, hits, 1f, ~0, QueryTriggerInteraction.Ignore);
        bool onRock = false;
        for (int i = 0; i < count; i++)
            onRock |= RockColliders.IsRock(hits[i].collider);
        Assert.IsTrue(onRock, "IsRock should know the collider under the body");
    }
}
