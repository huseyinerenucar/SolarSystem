using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Stage 1.2 follow-up: a vehicle stepped at 50 Hz is drawn smoothly at 144 Hz by
/// <see cref="InterpolatedBody"/>, through origin shifts, without changing its physics.
/// </summary>
public class InterpolatedBodyTests
{
    const float MoonRadius = 36000f;
    const float MoonGravity = 1.62f;
    const float WheelRadius = 0.4f;
    const float Step = 0.02f;
    const double Frame = 1.0 / 144.0;

    readonly List<GameObject> created = new();
    float fixedDeltaTime;

    class Rig
    {
        public CelestialBody moon;
        public Rigidbody chassis;
        public InterpolatedBody drawn;
        public FloatingOriginController controller;
        public SimulationLoop loop;
    }

    [SetUp]
    public void SetUp() => fixedDeltaTime = Time.fixedDeltaTime;

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in created)
            if (go != null)
                Object.DestroyImmediate(go);
        created.Clear();
        GravityBody.Sources = null;
        SceneFrame.Reset();
        Time.fixedDeltaTime = fixedDeltaTime;
    }

    GameObject Make(string name, PrimitiveType? primitive = null)
    {
        GameObject go = primitive.HasValue ? GameObject.CreatePrimitive(primitive.Value) : new GameObject(name);
        go.name = name;
        created.Add(go);
        return go;
    }

    static void Attach(Joint joint, Rigidbody to)
    {
        joint.autoConfigureConnectedAnchor = false;
        joint.anchor = Vector3.zero;
        joint.connectedBody = to;
        joint.connectedAnchor = to.transform.InverseTransformPoint(joint.transform.position);
    }

    /// <summary>
    /// The stage 1.1 vehicle with a faster motor (about 2 m/s) on a ground chunk pinned to a
    /// Moon-sized body, under a paused SimulationLoop; the chassis is drawn interpolated.
    /// </summary>
    Rig Build(float shiftThreshold)
    {
        var rig = new Rig();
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
        GravityBody.Sources = new[] { rig.moon };

        Transform vehicle = Make("Test Vehicle").transform;
        vehicle.position = new Vector3(0, WheelRadius + 0.05f, 0);
        GameObject chassis = Make("Chassis", PrimitiveType.Cube);
        chassis.transform.SetParent(vehicle, false);
        chassis.transform.localPosition = new Vector3(0, 0.45f, 0);
        chassis.transform.localScale = new Vector3(2f, 0.3f, 3.6f);
        rig.chassis = chassis.AddComponent<Rigidbody>();
        rig.chassis.mass = 500f;
        chassis.AddComponent<GravityBody>();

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
            hinge.motor = new JointMotor { targetVelocity = 290f, force = 200f, freeSpin = false };
        }
        rig.drawn = chassis.AddComponent<InterpolatedBody>();

        rig.controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        rig.controller.Reference = rig.chassis.transform;
        rig.controller.SurfaceBody = rig.moon;
        rig.controller.ShiftThreshold = shiftThreshold;

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        rig.loop = loopObject.AddComponent<SimulationLoop>();
        rig.loop.FloatingOrigin = rig.controller;
        loopObject.SetActive(true);
        rig.loop.PhysicsStep = Step;
        rig.loop.Clock.Pause();
        return rig;
    }

    static Vector3D World(Vector3 scene) => SceneFrame.Current.SceneToWorld(new Vector3D(scene));

    /// <summary>
    /// Run <paramref name="frames"/> frames of 1/144 s at 1×, all inside one Unity frame, and
    /// return the world distance the chassis moved per frame as drawn and as simulated.
    /// </summary>
    static (List<double> drawn, List<double> simulated) Frames(Rig rig, int frames)
    {
        var drawn = new List<double>();
        var simulated = new List<double>();
        rig.loop.Clock.SetMode(ClockMode.RealTime);
        // One frame first: steps run by hand before it left no alpha to draw at.
        rig.loop.Advance(Frame);
        rig.drawn.Draw(rig.loop.InterpolationAlpha);
        Vector3D lastDrawn = World(rig.drawn.DrawnPosition);
        Vector3D lastSimulated = World(rig.chassis.position);
        for (int i = 0; i < frames; i++)
        {
            rig.loop.Advance(Frame);
            rig.drawn.Draw(rig.loop.InterpolationAlpha);
            Vector3D d = World(rig.drawn.DrawnPosition), s = World(rig.chassis.position);
            drawn.Add((d - lastDrawn).magnitude);
            simulated.Add((s - lastSimulated).magnitude);
            lastDrawn = d;
            lastSimulated = s;
        }
        rig.loop.Clock.Pause();
        return (drawn, simulated);
    }

    [UnityTest]
    public IEnumerator VehicleMovesSmoothlyAt144HzThroughOriginShifts()
    {
        Rig rig = Build(3f);
        yield return null;
        for (int i = 0; i < 250; i++)
            rig.loop.Step(true);
        Assert.IsTrue(SceneFrame.Current.IsBodyFixed, "scene did not switch to the Moon-fixed frame");

        int startShifts = rig.controller.TotalShifts;
        var (drawn, simulated) = Frames(rig, 144 * 5);
        int shifts = rig.controller.TotalShifts - startShifts;

        double mean = drawn.Average();
        double still = simulated.Count(d => d < 1e-6) / (double)simulated.Count;
        // Frame-to-frame change of the drawn step: the vehicle's speed changes slowly, so a
        // smooth drawing changes little; a stepped one jumps between 0 and a whole step.
        double worst = drawn.Zip(drawn.Skip(1), (a, b) => System.Math.Abs(b - a)).Max() / mean;
        double worstSimulated = simulated.Zip(simulated.Skip(1), (a, b) => System.Math.Abs(b - a)).Max() / mean;
        Debug.Log($"144 Hz over 5 s: {shifts} origin shifts, mean {mean * 1000:F2} mm per frame " +
                  $"({mean * 144:F2} m/s); drawn steps change by up to {worst:P0} of the mean from frame to frame " +
                  $"(simulated pose: {worstSimulated:P0}, still in {still:P0} of frames)");

        Assert.Greater(mean * 144, 1.0, "the vehicle did not drive");
        Assert.GreaterOrEqual(shifts, 2, "too few origin shifts");
        // Without interpolation the pose moves in one of every 2.88 frames; with it every frame
        // moves about the same distance, shift frames included.
        Assert.Greater(still, 0.5, "the test should step slower than it draws");
        Assert.Less(worst, 0.25, "drawn motion stutters");
        Assert.IsNull(rig.drawn.Visual.GetComponentInChildren<Collider>(), "the visual must have no colliders");
        Assert.IsFalse(rig.chassis.GetComponent<MeshRenderer>().enabled, "the original renderer still draws");
    }

    [UnityTest]
    public IEnumerator FastForwardDrawsTheLatestStep()
    {
        Rig rig = Build(50f);
        yield return null;
        for (int i = 0; i < 250; i++)
            rig.loop.Step(true);

        rig.loop.Clock.FastForwardRate = 100;
        rig.loop.Clock.SetMode(ClockMode.FastForward);
        rig.loop.Advance(0.05);
        rig.drawn.Draw(rig.loop.InterpolationAlpha);
        Assert.AreEqual(1f, rig.loop.InterpolationAlpha);
        Assert.Less((rig.drawn.DrawnPosition - rig.chassis.position).magnitude, 1e-5f);
        Assert.Less(Quaternion.Angle(rig.drawn.DrawnRotation, rig.chassis.rotation), 0.01f);

        // Paused: the drawn pose stays.
        rig.loop.Clock.Pause();
        float alpha = rig.loop.InterpolationAlpha;
        rig.loop.Advance(0.05);
        Assert.AreEqual(alpha, rig.loop.InterpolationAlpha);
    }
}
