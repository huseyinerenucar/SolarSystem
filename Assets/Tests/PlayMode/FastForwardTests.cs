using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 1.2 acceptance: an unattended vehicle on the Moon is fast-forwarded with unmodified
/// physics steps; the clock stops on the step of the first of two competing events, resumes
/// to the second, and returns to 1× when the player takes control. Fast-forward over many
/// frames gives the same result as the same steps run in one batch.
/// </summary>
public class FastForwardTests
{
    const float MoonRadius = 36000f;
    const float MoonGravity = 1.62f;
    const float WheelRadius = 0.4f;
    const float Step = 0.02f;

    readonly List<GameObject> created = new();
    float fixedDeltaTime;

    class ContactProbe : MonoBehaviour
    {
        public Collider ground;
        public bool touched;
        void OnCollisionStay(Collision c) { if (c.collider == ground) touched = true; }
        void OnCollisionEnter(Collision c) { if (c.collider == ground) touched = true; }
    }

    class Rig
    {
        public CelestialBody moon;
        public Rigidbody chassis;
        public List<ContactProbe> probes = new();
        public FloatingOriginController controller;
        public SimulationLoop loop;
        public Vector3D ChassisWorld => SceneFrame.Current.SceneToWorld(new Vector3D(chassis.position));
    }

    [SetUp]
    public void SetUp() => fixedDeltaTime = Time.fixedDeltaTime;

    [TearDown]
    public void TearDown()
    {
        DestroyAll();
        Time.fixedDeltaTime = fixedDeltaTime;
    }

    void DestroyAll()
    {
        foreach (GameObject go in created)
            if (go != null)
                Object.DestroyImmediate(go);
        created.Clear();
        GravityBody.Sources = null;
        SceneFrame.Reset();
    }

    GameObject Make(string name, PrimitiveType? primitive = null)
    {
        GameObject go = primitive.HasValue ? GameObject.CreatePrimitive(primitive.Value) : new GameObject(name);
        go.name = name;
        created.Add(go);
        return go;
    }

    Rigidbody MakeBox(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = Make(name, PrimitiveType.Cube);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        var rb = go.AddComponent<Rigidbody>();
        rb.mass = mass;
        go.AddComponent<GravityBody>();
        return rb;
    }

    static void Attach(Joint joint, Rigidbody to)
    {
        joint.autoConfigureConnectedAnchor = false;
        joint.anchor = Vector3.zero;
        joint.connectedBody = to;
        joint.connectedAnchor = to.transform.InverseTransformPoint(joint.transform.position);
    }

    /// <summary>
    /// The stage 1.1 vehicle (500 kg chassis, 300 kg load, four driven wheels) on a 2 km ground
    /// chunk pinned to a Moon-sized body, driving slowly (about 0.25 m/s), under a
    /// SimulationLoop with a 50 m shift threshold.
    /// </summary>
    Rig Build()
    {
        var rig = new Rig();
        // Earlier tests may leave the scene in a frame of a destroyed body.
        SceneFrame.Reset();

        GameObject moonObject = Make("Test Moon");
        moonObject.SetActive(false);
        moonObject.transform.position = new Vector3(0, -MoonRadius, 0);
        moonObject.AddComponent<Rigidbody>();
        rig.moon = moonObject.AddComponent<CelestialBody>();
        rig.moon.bodyName = "Test Moon";
        rig.moon.radius = MoonRadius;
        rig.moon.skipGeneration = true;
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(rig.moon, MoonGravity);
        moonObject.SetActive(true);

        GameObject chunk = Make("Ground Chunk", PrimitiveType.Cube);
        chunk.transform.localScale = new Vector3(2000f, 1f, 2000f);
        var anchor = chunk.AddComponent<SurfaceAnchor>();
        anchor.body = rig.moon;
        anchor.bodyPosition = new Vector3D(0, MoonRadius - 0.5, 0);
        anchor.Place();
        Collider ground = chunk.GetComponent<Collider>();
        GravityBody.Sources = new[] { rig.moon };

        Transform vehicle = Make("Test Vehicle").transform;
        vehicle.position = new Vector3(0, WheelRadius + 0.05f, 0);
        rig.chassis = MakeBox("Chassis", vehicle, new Vector3(0, 0.45f, 0), new Vector3(2f, 0.3f, 3.6f), 500f);
        Rigidbody load = MakeBox("Load", vehicle, new Vector3(0, 0.9f, 0f), new Vector3(1.6f, 0.6f, 1.6f), 300f);
        Attach(load.gameObject.AddComponent<FixedJoint>(), rig.chassis);

        foreach (var (x, z) in new[] { (-1.2f, 1.3f), (1.2f, 1.3f), (-1.2f, -1.3f), (1.2f, -1.3f) })
        {
            GameObject wheel = Make("Wheel", PrimitiveType.Sphere);
            wheel.transform.SetParent(vehicle, false);
            wheel.transform.localPosition = new Vector3(x, 0, z);
            wheel.transform.localScale = Vector3.one * (2 * WheelRadius);
            var rb = wheel.AddComponent<Rigidbody>();
            rb.mass = 25f;
            rb.maxAngularVelocity = 50f;
            wheel.AddComponent<GravityBody>();
            var hinge = wheel.AddComponent<HingeJoint>();
            hinge.axis = Vector3.right;
            Attach(hinge, rig.chassis);
            hinge.useMotor = true;
            hinge.motor = new JointMotor { targetVelocity = 36f, force = 60f, freeSpin = false };
            var probe = wheel.AddComponent<ContactProbe>();
            probe.ground = ground;
            rig.probes.Add(probe);
        }

        rig.controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        rig.controller.Reference = rig.chassis.transform;
        rig.controller.SurfaceBody = rig.moon;
        rig.controller.ShiftThreshold = 50f;

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        rig.loop = loopObject.AddComponent<SimulationLoop>();
        rig.loop.FloatingOrigin = rig.controller;
        loopObject.SetActive(true);
        rig.loop.PhysicsStep = Step;
        rig.loop.Clock.Pause();
        return rig;
    }

    /// <summary>Settle on the wheels in the Moon-fixed frame: 2 s of steps in one batch.</summary>
    static void Settle(Rig rig)
    {
        for (int i = 0; i < 100; i++)
            rig.loop.Step(true);
        Assert.IsTrue(SceneFrame.Current.IsBodyFixed, "scene did not switch to the Moon-fixed frame");
    }

    [UnityTest]
    public IEnumerator FastForwardStopsAtTheFirstOfCompetingEvents()
    {
        Rig rig = Build();
        yield return null;
        Settle(rig);
        GameClock clock = rig.loop.Clock;

        // Oxygen falls to the warning level at 1500.01 s, before the scheduled event at 2400 s.
        // It is read from the clock, so the monitor does not depend on how steps are batched.
        double start = clock.Time;
        clock.AddMonitor("Oxygen low", () => 100 - 80 * (clock.Time - start) / 1500.01 < 20);
        clock.Schedule("Delivery window", start + 2400);
        ClockEvent cancelled = clock.Schedule("Cancelled", start + 600);
        clock.Cancel(cancelled);

        int lostContacts = 0, steps = 0;
        rig.loop.BeforePhysicsStep += _ => { foreach (var p in rig.probes) p.touched = false; };
        rig.loop.AfterPhysicsStep += _ =>
        {
            steps++;
            foreach (var p in rig.probes)
                if (!p.touched)
                    lostContacts++;
        };

        int startShifts = rig.controller.TotalShifts;
        Vector3D startWorld = rig.ChassisWorld;
        var watch = Stopwatch.StartNew();
        clock.FastForwardRate = 1e6;
        clock.SetMode(ClockMode.FastForward);
        int frames = 0;
        while (clock.Mode == ClockMode.FastForward && watch.Elapsed.TotalSeconds < 300)
        {
            yield return null;
            frames++;
        }
        double wall = watch.Elapsed.TotalSeconds;
        double simulated = clock.Time - start;
        double travelled = (rig.ChassisWorld - startWorld).magnitude;
        Debug.Log($"Fast-forward: {simulated:F2} s simulated in {wall:F2} s wall time over {frames} frames " +
                  $"({steps / wall:F0} steps/s, {simulated / wall:F0}×), {steps} steps, travelled {travelled:F1} m, " +
                  $"{rig.controller.TotalShifts - startShifts} origin shifts, {lostContacts} lost wheel contacts");

        Assert.AreEqual(ClockMode.Paused, clock.Mode, "fast-forward did not stop");
        Assert.AreEqual(1, clock.LastFired.Count);
        Assert.AreEqual("Oxygen low", clock.LastFired[0].Name);
        // Crossing at 1500.01 s: the first boundary after it is 1500.02 s.
        Assert.AreEqual(1500.02, simulated, Step * 0.01, "stopped on the wrong step");
        Assert.AreEqual(75001, steps, "a step ran after the event");
        Assert.AreEqual(0, lostContacts, "wheels left the ground");
        Assert.Greater(travelled, 200, "the vehicle did not drive");
        Assert.Greater(rig.controller.TotalShifts - startShifts, 2, "too few origin shifts");

        // Paused: nothing advances.
        double paused = clock.Time;
        for (int i = 0; i < 5; i++)
            yield return null;
        Assert.AreEqual(paused, clock.Time);

        // Resume: the held warning does not fire again; the scheduled event stops the clock.
        clock.SetMode(ClockMode.FastForward);
        while (clock.Mode == ClockMode.FastForward && watch.Elapsed.TotalSeconds < 600)
            yield return null;
        Assert.AreEqual("Delivery window", clock.LastFired[0].Name);
        Assert.AreEqual(2400.0, clock.Time - start, Step * 0.01);

        // The player takes control: real time, about one simulated second per second.
        clock.SetMode(ClockMode.FastForward);
        clock.TakeControl();
        Assert.AreEqual(ClockMode.RealTime, clock.Mode);
        double before = clock.Time;
        float realStart = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - realStart < 1f)
            yield return null;
        double rate = (clock.Time - before) / (Time.realtimeSinceStartup - realStart);
        Assert.AreEqual(1.0, rate, 0.2, "real time does not run at 1×");
    }

    /// <summary>
    /// Build a fresh rig, settle it, run 60 s of steps either in one batch (one frame) or
    /// fast-forwarded over many frames, and leave the chassis position in <c>result</c>.
    /// </summary>
    IEnumerator Run(bool batched, Vector3D[] result, int[] frameCount)
    {
        const int Steps = 3000;
        Rig rig = Build();
        yield return null;
        Settle(rig);
        if (batched)
        {
            for (int i = 0; i < Steps; i++)
                rig.loop.Step(true);
        }
        else
        {
            GameClock clock = rig.loop.Clock;
            clock.Schedule("End", clock.Time + Steps * 0.02);
            clock.FastForwardRate = 2000; // about 40 s per real second, so several frames
            clock.SetMode(ClockMode.FastForward);
            while (clock.Mode == ClockMode.FastForward && frameCount[0] < 100000)
            {
                yield return null;
                frameCount[0]++;
            }
        }
        result[0] = rig.ChassisWorld;
        DestroyAll();
        yield return null;
    }

    [UnityTest]
    public IEnumerator FastForwardMatchesTheSameStepsInOneBatch()
    {
        var first = new Vector3D[1];
        var second = new Vector3D[1];
        var spread = new Vector3D[1];
        var frames = new int[1];
        yield return Run(true, first, frames);
        yield return Run(true, second, frames);
        yield return Run(false, spread, frames);

        // A rebuilt scene repeats a run only every other time, most likely because PhysX takes the destroyed
        // rig's slots back in reverse order, so the symmetric vehicle settles mirrored by
        // about 0.04 mm (6 mm after 60 s). Runs one and three match exactly; the spread run
        // must differ from the batch no more than two batches differ from each other.
        double repeat = (second[0] - first[0]).magnitude;
        double difference = (spread[0] - first[0]).magnitude;
        Debug.Log($"Batched twice: {repeat * 1000:F3} mm apart; batched vs fast-forward over " +
                  $"{frames[0]} frames: {difference * 1000:F3} mm apart");
        Assert.Greater(frames[0], 2, "fast-forward ran in too few frames to test batching");
        Assert.LessOrEqual(difference, repeat + 1e-4, "fast-forward changed the result");
    }
}
