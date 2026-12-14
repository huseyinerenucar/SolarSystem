using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

/// <summary>
/// Stage 2 acceptance (Aşama 2.2): a rover dropped anywhere on a spinning, moving Moon stands
/// on the streamed ground with the right weight, holds still through six hours of
/// fast-forward, saves and loads bit-exactly, and wakes up where it was. Sites cover the near
/// and far side, both poles, a cube-sphere corner and face edge; the camera's site is in the
/// main scene, the others in islands. A second test climbs the main scene out of the
/// Moon-fixed frame and checks that the rover on the ground is handed to an island first.
/// </summary>
public class SurfaceDropTests
{
    const double MoonRadius = 36195.83;
    const float MoonGravity = 1.62f;
    // As in OrbitTransferTests: fast enough that the frame's turning matters (centrifugal
    // about 9 % of gravity on the spin equator); the real Moon turns about 100 times slower.
    const double MoonSpin = 0.002;
    const float Step = 0.02f;
    const float Clearance = 1.0f;

    readonly List<GameObject> created = new();
    MoonHeightField field;

    class Rig
    {
        public CelestialBody moon;
        public SimulationLoop loop;
        public FloatingOriginController controller;
        public MoonSurface surface;
        public Transform focus;
    }

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        foreach (PhysicsIsland island in new List<PhysicsIsland>(PhysicsIsland.All))
            island.Close();
        foreach (GameObject go in created)
            if (go != null)
                Object.DestroyImmediate(go);
        created.Clear();
        yield return null;
        field?.Dispose();
        field = null;
        GravityBody.Sources = null;
        SceneFrame.Reset();
    }

    GameObject Make(string name)
    {
        var go = new GameObject(name);
        created.Add(go);
        return go;
    }

    /// <summary>Gentle ground: 1.4 m bumps about 90 m across, as in the terrain tests.</summary>
    static MoonHeightField GentleField() => new(
        new[] { new CraterData { centre = math.normalize(new float3(1, 1, 0.03f)), radius = 0.004f, floor = -0.3f, smoothness = 0.8f } },
        0.42f, 1.23f,
        new float[] { 0, 0, 0, 4, 0.5f, 2, 400, 0.004f, 0 },
        null, null);

    /// <summary>A spinning, drifting Moon; a loop with orbits; the main scene Moon-fixed at 0°, 0°; a surface service.</summary>
    Rig Build()
    {
        var rig = new Rig();
        SceneFrame.Reset();
        field = GentleField();

        GameObject moonObject = Make("Test Moon");
        moonObject.SetActive(false);
        moonObject.AddComponent<Rigidbody>();
        rig.moon = moonObject.AddComponent<CelestialBody>();
        rig.moon.bodyName = "Test Moon";
        rig.moon.radius = (float)MoonRadius;
        rig.moon.skipGeneration = true;
        rig.moon.initialVelocityVector = new Vector3D(300, 0, 120);
        rig.moon.initialRotationVector = new Vector3D(0, 0, MoonSpin * Mathf.Rad2Deg);
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(rig.moon, MoonGravity);
        moonObject.SetActive(true);
        GravityBody.Sources = new[] { rig.moon };

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        NBodySimulation nBody = loopObject.AddComponent<NBodySimulation>();
        rig.loop = loopObject.AddComponent<SimulationLoop>();
        rig.controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        rig.controller.SurfaceBody = rig.moon;
        rig.controller.ShiftThreshold = 1e7f;
        rig.loop.NBody = nBody;
        rig.loop.FloatingOrigin = rig.controller;
        loopObject.SetActive(true);
        rig.loop.PhysicsStep = Step;
        rig.loop.Clock.Pause();

        GameObject surfaceObject = Make("Moon Surface");
        rig.surface = surfaceObject.AddComponent<MoonSurface>();
        rig.surface.Initialise(rig.moon, field, false);
        created.Add(rig.surface.Streamer.gameObject);
        created.Add(rig.surface.Director.gameObject);

        // The camera stands on the ground at 0°, 0°, the origin of the Moon-fixed main scene.
        double3 site = rig.surface.Ground(MoonSurface.Direction(0, 0));
        rig.controller.SwitchFrame(ReferenceFrame.BodyFixed(rig.moon, new Vector3D(site.x, site.y, site.z)));
        rig.focus = Make("Focus").transform;
        rig.surface.Director.focus = rig.focus;
        return rig;
    }

    /// <summary>The rival test rover: 800 kg on four sprung wheels, parking brake on.</summary>
    SuspensionVehicle MakeRover(string name)
    {
        GameObject root = Make(name);
        Part("Chassis", root.transform, Vector3.zero, new Vector3(2f, 0.3f, 3.6f), 500f);
        Part("Load", root.transform, new Vector3(0, 0.45f, 0), new Vector3(1.6f, 0.6f, 1.6f), 300f);
        var rb = root.AddComponent<Rigidbody>();
        PartMass.Recompute(rb);
        rb.maxAngularVelocity = 50f;
        root.AddComponent<GravityBody>();
        var vehicle = root.AddComponent<SuspensionVehicle>();
        var wheels = new SuspensionVehicle.Wheel[4];
        Vector3[] corners = { new(-1.2f, 0, 1.3f), new(1.2f, 0, 1.3f), new(-1.2f, 0, -1.3f), new(1.2f, 0, -1.3f) };
        for (int i = 0; i < 4; i++)
            wheels[i] = new SuspensionVehicle.Wheel { mount = corners[i], steer = i < 2, drive = true };
        vehicle.wheels = wheels;
        vehicle.wheelRadius = 0.4f;
        vehicle.restLength = 0.4f;
        vehicle.staticFriction = 0.6f;
        vehicle.kineticFriction = 0.5f;
        vehicle.Tune(MoonGravity, 0.12f, 0.9f);
        vehicle.parkingBrake = true;
        return vehicle;
    }

    static void Part(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        go.AddComponent<PartMass>().mass = mass;
    }

    /// <summary>A rigidbody's position in the body's axes, from its scene's frame.</summary>
    static Vector3D BodyPoint(Rigidbody rb)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(rb.gameObject.scene);
        Assert.IsTrue(frame.IsBodyFixed, $"{rb.name} is in a scene that does not turn with the body");
        return new Vector3D(rb.position) + frame.anchor;
    }

    static int Grounded(SuspensionVehicle v)
    {
        int n = 0;
        foreach (SuspensionVehicle.Wheel w in v.wheels)
            if (w.Grounded)
                n++;
        return n;
    }

    /// <summary>Real-time steps through <see cref="SimulationLoop.Advance"/>, so step gates hold them until the ground is baked.</summary>
    static IEnumerator RunSteps(Rig rig, int steps, System.Action afterStep = null)
    {
        rig.loop.Clock.TakeControl();
        int frames = 0;
        for (int done = 0; done < steps;)
        {
            int n = rig.loop.Advance(Step);
            done += n;
            if (n > 0)
                afterStep?.Invoke();
            if (rig.loop.HeldLastFrame || done % 50 == 0)
            {
                Assert.Less(++frames, 20000, "a step gate never opened");
                yield return null;
            }
        }
        rig.loop.Clock.Pause();
    }

    static readonly (string name, double lat, double lon)[] Sites =
    {
        ("Near side", 0.0, 0.0),
        ("Far side", 0.0, 180.0),
        ("North pole", 90.0, 0.0),
        ("South pole", -90.0, 45.0),
        // The +X/+Y/+Z cube corner (three faces meet), and 155 m off it into one face.
        ("Cube corner", 35.26438968, 45.0),
        ("Off the corner", 35.26438968, 45.3),
        // The edge between the +Y and +Z faces.
        ("Face edge", 45.0, 0.0),
        ("Mid latitude", -30.0, -100.0),
    };

    [UnityTest]
    [Timeout(900000)]
    public IEnumerator DroppedRoversRestThroughSixHoursAndSaves()
    {
        Rig rig = Build();
        yield return null;

        var rovers = new List<SuspensionVehicle>();
        foreach (var (name, lat, lon) in Sites)
        {
            SuspensionVehicle v = MakeRover(name);
            SaveId id = v.gameObject.AddComponent<SaveId>();
            id.id = name;
            id.Register();
            rig.surface.Drop(v.gameObject, lat, lon, 30, Clearance, 3f);
            rovers.Add(v);
        }
        Assert.IsFalse(PhysicsIsland.IsIsland(rovers[0].gameObject.scene), "the rover at the camera should be in the main scene");
        for (int i = 1; i < rovers.Count; i++)
            Assert.IsTrue(PhysicsIsland.IsIsland(rovers[i].gameObject.scene), $"{rovers[i].name} should be in an island");
        Assert.AreEqual(rovers[4].gameObject.scene, rovers[5].gameObject.scene, "rovers 155 m apart should share an island");

        // Settle: each rover's last awake load against its weight.
        var load = new double[rovers.Count];
        var weight = new double[rovers.Count];
        yield return RunSteps(rig, 600, () =>
        {
            for (int i = 0; i < rovers.Count; i++)
            {
                SuspensionVehicle v = rovers[i];
                if (v.Body.IsSleeping() || Grounded(v) < 4)
                    continue;
                double total = 0;
                foreach (SuspensionVehicle.Wheel w in v.wheels)
                    total += w.Load;
                load[i] = total;
                weight[i] = v.Body.mass * v.GetComponent<GravityBody>().Acceleration.magnitude;
            }
        });

        var rest = new Vector3D[rovers.Count];
        for (int i = 0; i < rovers.Count; i++)
        {
            SuspensionVehicle v = rovers[i];
            rest[i] = BodyPoint(v.Body);
            double altitude = rig.surface.Altitude(new double3(rest[i].x, rest[i].y, rest[i].z));
            var wheelText = new System.Text.StringBuilder();
            foreach (SuspensionVehicle.Wheel w in v.wheels)
                wheelText.Append($" [{w.Compression:F3} {w.Load:F0} N {Vector3.Angle(w.ContactNormal, rest[i].normalized.ToVector3()):F1}° {(w.Sliding ? "slide" : "")}]");
            Debug.Log($"{v.name} wheels:{wheelText}");
            Vector3 radial = rest[i].normalized.ToVector3();
            Vector3 normal = Vector3.zero;
            foreach (SuspensionVehicle.Wheel w in v.wheels)
                normal += w.ContactNormal;
            Debug.Log($"{v.name}: {v.gameObject.scene.name}, altitude {altitude:F3} m, load {load[i]:F1} N for weight {weight[i]:F1} N, " +
                      $"tilt {Vector3.Angle(v.transform.up, radial):F2}°, ground slope {Vector3.Angle(normal, radial):F2}°, " +
                      $"{Grounded(v)} wheels down, {(v.Body.IsSleeping() ? "asleep" : "awake")}");
            Assert.AreEqual(4, Grounded(v), $"{v.name} does not stand on four wheels");
            Assert.IsTrue(v.Body.IsSleeping(), $"{v.name} did not come to rest");
            Assert.That(altitude, Is.InRange(0.5, 1.0), $"{v.name} sank or floats");
            Assert.Greater(weight[i], 0, $"{v.name} never stood awake on four wheels");
            // Tyre loads are normal to each wheel's ground: on level ground they carry the
            // weight, on rough ground at least its share along the steepest wheel's normal.
            float steepest = 0;
            foreach (SuspensionVehicle.Wheel w in v.wheels)
                steepest = Mathf.Max(steepest, Vector3.Angle(w.ContactNormal, radial));
            if (steepest < 10f)
                Assert.AreEqual(weight[i], load[i], weight[i] * 0.05, $"{v.name}'s wheels do not carry its weight");
            else
                Assert.That(load[i], Is.InRange(weight[i] * Mathf.Cos(steepest * Mathf.Deg2Rad), weight[i] * 1.05),
                    $"{v.name}'s wheels do not carry its weight on {steepest:F1}° ground");
        }

        // Six hours of fast-forward: the sleeping scenes skip PhysX, the orbits go on.
        long idleBefore = rig.loop.IdleSteps;
        double start = rig.loop.Clock.Time;
        rig.loop.SetSpeed(10000f);
        var watch = Stopwatch.StartNew();
        for (int frame = 0; rig.loop.Clock.Time - start < 6 * 3600; frame++)
        {
            rig.loop.Advance(1.0 / 30.0);
            Assert.Less(frame, 200000, "fast-forward made no progress");
            if (frame % 10 == 0)
                yield return null;
        }
        rig.loop.Clock.Pause();
        Debug.Log($"6 h fast-forward: {watch.Elapsed.TotalSeconds:F1} s real, {rig.loop.IdleSteps - idleBefore} idle steps");
        Assert.Greater(rig.loop.IdleSteps - idleBefore, 100000, "the sleeping scenes were stepped by PhysX");
        for (int i = 0; i < rovers.Count; i++)
            Assert.Less((BodyPoint(rovers[i].Body) - rest[i]).magnitude, 0.01, $"{rovers[i].name} moved over six hours");

        // Save, disturb, load: the same poses. A sleeping body's quaternion can sit an ulp off
        // unit length in PhysX, and Unity renormalises it on the way in, so its rotation (and the
        // save's bytes) can come back an ulp apart; the rotation is checked to 1e-4 degrees.
        byte[] save = GameSave.Capture(rig.loop);
        var saved = new Vector3[rovers.Count];
        var savedTurn = new Quaternion[rovers.Count];
        for (int i = 0; i < rovers.Count; i++)
        {
            saved[i] = rovers[i].transform.position;
            savedTurn[i] = rovers[i].Body.rotation;
        }
        foreach (SuspensionVehicle v in rovers)
        {
            v.transform.position += v.transform.up * 0.3f;
            v.Body.position = v.transform.position;
            v.Body.WakeUp();
        }
        GameSave.Restore(rig.loop, save);
        for (int i = 0; i < rovers.Count; i++)
        {
            Assert.AreEqual(saved[i], rovers[i].transform.position, $"{rovers[i].name} was not put back");
            Assert.Less(Quaternion.Angle(savedTurn[i], rovers[i].Body.rotation), 1e-4f, $"{rovers[i].name} was not turned back");
            Assert.IsTrue(rovers[i].Body.IsSleeping(), $"{rovers[i].name} did not go back to sleep");
        }
        Assert.AreEqual(save.Length, GameSave.Capture(rig.loop).Length, "the loaded game saves a different length");

        // Woken, each rover stays on its ground.
        foreach (SuspensionVehicle v in rovers)
            v.Body.WakeUp();
        yield return RunSteps(rig, 150);
        for (int i = 0; i < rovers.Count; i++)
        {
            Assert.AreEqual(4, Grounded(rovers[i]), $"{rovers[i].name} lost the ground after the load");
            Assert.Less((BodyPoint(rovers[i].Body) - rest[i]).magnitude, 0.02, $"{rovers[i].name} moved after waking");
        }
    }

    [UnityTest]
    public IEnumerator LeavingTheSurfaceFrameHandsRoversToIslands()
    {
        Rig rig = Build();
        yield return null;
        IslandDirector director = rig.surface.Director;
        SuspensionVehicle v = MakeRover("Rover");
        rig.surface.Drop(v.gameObject, 0.01, 0.01, 0, Clearance, 3f);
        Assert.IsFalse(PhysicsIsland.IsIsland(v.gameObject.scene));
        yield return RunSteps(rig, 300);
        Assert.AreEqual(4, Grounded(v));
        Vector3D rest = BodyPoint(v.Body);

        // The camera climbs into the orbit frame: the rover must not stay in a scene whose ground does not turn.
        ReferenceFrame orbit = ReferenceFrame.BodyCentred(rig.moon, Vector3D.zero);
        orbit.anchor = orbit.WorldToScene(SceneFrame.Current.SceneToWorld(Vector3D.zero));
        rig.controller.SwitchFrame(orbit);
        Assert.IsTrue(PhysicsIsland.IsIsland(v.gameObject.scene), "the rover stayed in the orbit-frame main scene");
        Assert.Less((BodyPoint(v.Body) - rest).magnitude, 0.001, "the hand-off moved the rover");
        yield return RunSteps(rig, 200);
        Assert.IsTrue(PhysicsIsland.IsIsland(v.gameObject.scene), "the rover rejoined a main scene that does not turn");
        Assert.AreEqual(4, Grounded(v));
        Assert.Less((BodyPoint(v.Body) - rest).magnitude, 0.01, "the rover slid in its island");

        // Back down into the Moon-fixed frame: the next check brings it home.
        ReferenceFrame surface = ReferenceFrame.BodyFixed(rig.moon, Vector3D.zero);
        surface.anchor = surface.WorldToScene(SceneFrame.Current.SceneToWorld(Vector3D.zero));
        rig.controller.SwitchFrame(surface);
        int joins = director.Joins;
        director.Check();
        Assert.AreEqual(joins + 1, director.Joins);
        Assert.IsFalse(PhysicsIsland.IsIsland(v.gameObject.scene), "the rover did not rejoin the Moon-fixed main scene");
        yield return RunSteps(rig, 200);
        Assert.AreEqual(4, Grounded(v));
        Assert.Less((BodyPoint(v.Body) - rest).magnitude, 0.01, "the rover moved on the way back");
    }

    static List<SaveId> SavedRovers()
    {
        var list = new List<SaveId>();
        foreach (SaveId e in SaveId.All)
            if (e.kind == RivalFleet.RoverKind)
                list.Add(e);
        list.Sort((a, b) => string.CompareOrdinal(a.id, b.id));
        return list;
    }

    /// <summary>
    /// Stage 2.4: a rival fleet's rovers are saved entities. A load rebuilds them where the save
    /// put them, the fleet takes them over (one director registration each, the right streamer)
    /// and their drivers go on along their routes; loading twice leaves one fleet.
    /// </summary>
    [UnityTest]
    public IEnumerator RivalFleetSavesAndLoads()
    {
        Rig rig = Build();
        GameObject fleetObject = Make("Rival Fleet");
        fleetObject.SetActive(false);
        RivalFleet fleet = fleetObject.AddComponent<RivalFleet>();
        fleet.bodyName = rig.moon.bodyName;
        fleet.rovers = 2;
        fleet.latitude = 0.5f;
        fleet.longitude = 0.5f;
        fleet.spacing = 150f;
        fleet.circleRadius = 50f;
        fleet.searchRadius = 1500f;
        fleet.maxSlope = 10f;
        fleetObject.SetActive(true);
        for (int i = 0; i < 100 && !fleet.Ready; i++)
            yield return null;
        Assert.IsTrue(fleet.Ready, "the fleet did not start");
        Assert.AreEqual(2, fleet.Fleet.Count);
        foreach (SuspensionVehicle v in fleet.Fleet)
            created.Add(v.gameObject);
        CollectionAssert.AreEqual(new[] { "rival-1", "rival-2" }, SavedRovers().ConvertAll(e => e.id));

        yield return RunSteps(rig, 500);
        IslandDirector director = rig.surface.Director;
        var savedAt = new System.DateTime(2026, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);
        byte[] save = GameSave.Capture(rig.loop, savedUtc: savedAt);
        var progress = new double[2];
        var where = new Vector3D[2];
        var scenes = new string[2];
        for (int i = 0; i < 2; i++)
        {
            SuspensionVehicle v = fleet.Fleet[i];
            progress[i] = v.GetComponent<RouteDriver>().Progress;
            where[i] = new Vector3D(v.Body.position) + PhysicsIsland.FrameOf(v.gameObject.scene).anchor;
            scenes[i] = v.gameObject.scene.name;
            Assert.Greater(progress[i], 5.0, $"{v.name} did not drive before the save");
        }
        var before = new List<SuspensionVehicle>(fleet.Fleet);
        yield return RunSteps(rig, 300);

        for (int load = 0; load < 2; load++)
        {
            GameSave.Restore(rig.loop, save);
            yield return null; // the rovers a load replaced are destroyed
            Assert.AreEqual(2, fleet.Fleet.Count, $"load {load + 1}: the fleet did not take two rovers over");
            Assert.AreEqual(2, SavedRovers().Count, $"load {load + 1}: rovers of an earlier run are left");
            int managed = 0;
            foreach (Rigidbody rb in director.Vehicles)
                managed++;
            Assert.AreEqual(2, managed, $"load {load + 1}: the director manages old or doubled rovers");
            for (int i = 0; i < 2; i++)
            {
                SuspensionVehicle v = fleet.Fleet[i];
                created.Add(v.gameObject);
                Assert.IsFalse(before.Contains(v), "a spawned rover was not rebuilt");
                Assert.AreEqual($"rival-{i + 1}", v.GetComponent<SaveId>().id);
                Assert.AreEqual($"Rival {i + 1}", v.name);
                Assert.IsTrue(director.Manages(v.Body));
                Assert.AreEqual(scenes[i], v.gameObject.scene.name, "the rover is in another scene than at the save");
                Vector3D at = new Vector3D(v.Body.position) + PhysicsIsland.FrameOf(v.gameObject.scene).anchor;
                Assert.Less((at - where[i]).magnitude, 1e-3, "the rover moved in the load");
                RouteDriver driver = v.GetComponent<RouteDriver>();
                Assert.AreEqual(progress[i], driver.Progress, "the route progress was not restored");
                Assert.AreSame(rig.moon, driver.body);
            }
            CollectionAssert.AreEqual(save, GameSave.Capture(rig.loop, savedUtc: savedAt), "the loaded game saves differently");
            before = new List<SuspensionVehicle>(fleet.Fleet);
        }

        yield return RunSteps(rig, 500);
        for (int i = 0; i < 2; i++)
        {
            SuspensionVehicle v = fleet.Fleet[i];
            Assert.Greater(v.GetComponent<RouteDriver>().Progress, progress[i] + 5.0, $"{v.name} did not drive on after the load");
            Assert.GreaterOrEqual(Grounded(v), 3, $"{v.name} lost the ground after the load");
        }
    }
}
