using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 1.4 acceptance: a vehicle on raycast suspension (<see cref="SuspensionVehicle"/>)
/// stays stable at lunar gravity after a skid, a hard brake and an unbalanced load, holds on
/// a slope within its friction, and slides past it. Also measures Unity's WheelCollider on
/// the same vehicle and joint error in a long jointed chassis at a high mass ratio, for the
/// decision in docs/yol-haritasi.md.
/// </summary>
public partial class VehicleStabilityTests
{
    const float MoonRadius = 36000f;
    const float MoonGravity = 1.62f;
    const float Step = 0.02f;
    const float Sag = 0.12f;
    const float MuStatic = 0.6f;
    const float MuKinetic = 0.5f;

    readonly List<GameObject> created = new();
    float fixedDeltaTime;
    Vector3 gravity;

    class Rig
    {
        public CelestialBody moon;
        public Transform ground;
        public FloatingOriginController controller;
        public SimulationLoop loop;
    }

    [SetUp]
    public void SetUp()
    {
        fixedDeltaTime = Time.fixedDeltaTime;
        gravity = Physics.gravity;
    }

    [TearDown]
    public void TearDown()
    {
        DestroyAll();
        Time.fixedDeltaTime = fixedDeltaTime;
        Physics.gravity = gravity;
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

    /// <summary>
    /// A Moon-sized body, a 2 km ground slab tilted <paramref name="slope"/> degrees about the
    /// scene x axis (uphill toward +z) through the scene origin, and a paused loop stepped by hand.
    /// </summary>
    Rig BuildWorld(float slope = 0f)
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
        GravityBody.Sources = new[] { rig.moon };

        GameObject slab = Make("Ground", PrimitiveType.Cube);
        slab.transform.localScale = new Vector3(2000f, 1f, 2000f);
        var anchor = slab.AddComponent<SurfaceAnchor>();
        anchor.body = rig.moon;
        Quaternion tilt = Quaternion.AngleAxis(-slope, Vector3.right);
        // The slab's top face passes through the surface point under the scene origin.
        anchor.bodyRotation = tilt;
        anchor.bodyPosition = new Vector3D(0, MoonRadius, 0) - new Vector3D(tilt * (Vector3.up * 0.5f));
        anchor.Place();
        rig.ground = slab.transform;

        rig.controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        rig.controller.SurfaceBody = rig.moon;
        // No shifts unless a test forces one: tests compare scene positions across steps.
        rig.controller.ShiftThreshold = 1000f;

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        rig.loop = loopObject.AddComponent<SimulationLoop>();
        rig.loop.FloatingOrigin = rig.controller;
        loopObject.SetActive(true);
        rig.loop.PhysicsStep = Step;
        rig.loop.Clock.Pause();
        return rig;
    }

    static Quaternion GroundRotation(Rig rig) => rig.ground.rotation;

    GameObject Part(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = Make(name, PrimitiveType.Cube);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        go.AddComponent<PartMass>().mass = mass;
        return go;
    }

    /// <summary>
    /// The stage 1.1 vehicle as one body: 500 kg chassis (2 × 0.3 × 3.6 m) and a 300 kg load
    /// at <paramref name="loadOffset"/> on four wheels, standing on the ground at the scene
    /// origin, turned <paramref name="yaw"/> degrees about the ground normal.
    /// </summary>
    Rigidbody MakeBody(Rig rig, Vector3 loadOffset, float yaw, Vector3 at)
    {
        Quaternion pose = GroundRotation(rig) * Quaternion.AngleAxis(yaw, Vector3.up);
        GameObject root = Make("Vehicle");
        root.transform.SetPositionAndRotation(at + GroundRotation(rig) * Vector3.up * 0.85f, pose);
        Part("Chassis", root.transform, Vector3.zero, new Vector3(2f, 0.3f, 3.6f), 500f);
        Part("Load", root.transform, new Vector3(0, 0.45f, 0) + loadOffset, new Vector3(1.6f, 0.6f, 1.6f), 300f);
        var rb = root.AddComponent<Rigidbody>();
        PartMass.Recompute(rb);
        rb.maxAngularVelocity = 50f;
        root.AddComponent<GravityBody>();
        rig.controller.Reference = root.transform;
        return rb;
    }

    static readonly Vector3[] Corners = { new(-1.2f, 0, 1.3f), new(1.2f, 0, 1.3f), new(-1.2f, 0, -1.3f), new(1.2f, 0, -1.3f) };

    SuspensionVehicle MakeVehicle(Rig rig, Vector3 loadOffset = default, float yaw = 0f, Vector3 at = default)
    {
        Rigidbody rb = MakeBody(rig, loadOffset, yaw, at);
        var vehicle = rb.gameObject.AddComponent<SuspensionVehicle>();
        var wheels = new SuspensionVehicle.Wheel[4];
        for (int i = 0; i < 4; i++)
            wheels[i] = new SuspensionVehicle.Wheel { mount = Corners[i], steer = i < 2, drive = true };
        vehicle.wheels = wheels;
        vehicle.wheelRadius = 0.4f;
        vehicle.restLength = 0.4f;
        // Stage 1.4 measured these on hard ground with fixed friction; regolith is in TyreSoilTests.
        vehicle.defaultSoil = Soil.Hard(MuStatic, MuKinetic);
        // Full throttle under the static limit of an evenly loaded wheel (0.6 × 324 N).
        vehicle.driveForce = 150f;
        vehicle.Tune(MoonGravity, Sag, 0.9f);
        return vehicle;
    }

    void Run(Rig rig, int steps)
    {
        for (int i = 0; i < steps; i++)
            rig.loop.Step(true);
    }

    static Vector3D World(Rigidbody rb) => SceneFrame.Current.SceneToWorld(new Vector3D(rb.worldCenterOfMass));

    static float Roll(Rigidbody rb, Vector3 groundUp) => Vector3.Angle(rb.transform.up, groundUp);

    /// <summary>Drive straight until <paramref name="speed"/> m/s, at most 30 s.</summary>
    void DriveTo(Rig rig, SuspensionVehicle vehicle, float speed)
    {
        vehicle.throttle = 1f;
        for (int i = 0; i < 1500 && vehicle.Body.linearVelocity.magnitude < speed; i++)
            rig.loop.Step(true);
        vehicle.throttle = 0f;
        Assert.AreEqual(speed, vehicle.Body.linearVelocity.magnitude, 0.1f, "did not reach the test speed");
    }

    [UnityTest]
    public IEnumerator SettlesWithAnUnbalancedLoad()
    {
        Rig rig = BuildWorld();
        // The load 0.6 m toward +x: the centre of mass is 0.225 m off the centre line.
        SuspensionVehicle vehicle = MakeVehicle(rig, new Vector3(0.6f, 0, 0));
        yield return null;
        Run(rig, 200);

        float right = vehicle.wheels[1].Load + vehicle.wheels[3].Load;
        float total = 0f, maxCompression = 0f;
        foreach (var w in vehicle.wheels)
        {
            Assert.IsTrue(w.Grounded, "a wheel is off the ground");
            total += w.Load;
            maxCompression = Mathf.Max(maxCompression, w.Compression);
        }
        float share = right / total;
        float expected = (1.2f + 300f * 0.6f / 800f) / 2.4f;
        Rigidbody rb = vehicle.Body;
        float roll = Roll(rb, Vector3.up);
        Debug.Log($"Unbalanced load: right share {share:P1} (statics {expected:P1}), load {total:F0} N (weight {800 * MoonGravity:F0} N), " +
                  $"compression max {maxCompression * 100:F1} cm, roll {roll:F2}°, speed {rb.linearVelocity.magnitude * 1000:F2} mm/s");

        Assert.AreEqual(expected, share, 0.03f, "wheel loads do not match the statics");
        Assert.AreEqual(800 * MoonGravity, total, 800 * MoonGravity * 0.02f, "wheels do not carry the weight");
        Assert.Less(maxCompression, vehicle.bumpStopStart * vehicle.restLength, "a wheel is on its bump stop at rest");
        Assert.Less(roll, 3f, "the vehicle leans too far");
        Assert.Less(rb.linearVelocity.magnitude, 1e-3f, "the vehicle has not settled");
    }

    [UnityTest]
    public IEnumerator RecoversFromASkid()
    {
        Rig rig = BuildWorld();
        SuspensionVehicle vehicle = MakeVehicle(rig, new Vector3(0.6f, 0, 0));
        yield return null;
        Run(rig, 100);
        DriveTo(rig, vehicle, 6f);

        // Kick it sideways (2 m/s) and spin it (30°/s): every tyre slides.
        Rigidbody rb = vehicle.Body;
        rb.linearVelocity += rb.transform.right * 2f;
        rb.angularVelocity += rb.transform.up * (30f * Mathf.Deg2Rad);
        float maxRoll = 0f, settledAt = -1f;
        int slidingSteps = 0;
        for (int i = 1; i <= 200; i++)
        {
            rig.loop.Step(true);
            maxRoll = Mathf.Max(maxRoll, Roll(rb, Vector3.up));
            foreach (var w in vehicle.wheels)
                if (w.Sliding)
                {
                    slidingSteps++;
                    break;
                }
            float lateral = Mathf.Abs(Vector3.Dot(rb.linearVelocity, rb.transform.right));
            float yawRate = Mathf.Abs(Vector3.Dot(rb.angularVelocity, rb.transform.up)) * Mathf.Rad2Deg;
            if (lateral < 0.2f && yawRate < 5f)
            {
                if (settledAt < 0f)
                    settledAt = i * Step;
            }
            else
                settledAt = -1f;
        }
        float finalLateral = Vector3.Dot(rb.linearVelocity, rb.transform.right);
        Debug.Log($"Skid: recovered after {settledAt:F2} s, {slidingSteps} steps with a sliding tyre, max roll {maxRoll:F1}°, " +
                  $"lateral {finalLateral:F3} m/s, speed {rb.linearVelocity.magnitude:F2} m/s");

        Assert.Greater(slidingSteps, 0, "the kick did not make the tyres slide");
        Assert.GreaterOrEqual(settledAt, 0f, "lateral speed or yaw rate did not settle within 4 s");
        Assert.Less(maxRoll, 25f, "the vehicle rolled too far");
        foreach (var w in vehicle.wheels)
            Assert.IsTrue(w.Grounded, "a wheel is off the ground after the skid");
    }

    [UnityTest]
    public IEnumerator HardBrakeStopsWithinTheFrictionDistance()
    {
        Rig rig = BuildWorld();
        SuspensionVehicle vehicle = MakeVehicle(rig, new Vector3(0.6f, 0, 0));
        yield return null;
        Run(rig, 100);
        DriveTo(rig, vehicle, 6f);

        Rigidbody rb = vehicle.Body;
        Vector3 start = rb.worldCenterOfMass;
        Vector3 heading = rb.transform.forward;
        float v0 = rb.linearVelocity.magnitude;
        vehicle.brake = 1f;
        float maxPitch = 0f;
        int steps = 0;
        while (rb.linearVelocity.magnitude > 1e-3f && steps < 1500)
        {
            rig.loop.Step(true);
            steps++;
            maxPitch = Mathf.Max(maxPitch, Roll(rb, Vector3.up));
        }
        Vector3 stop = rb.worldCenterOfMass;
        Vector3 travel = stop - start;
        float along = Vector3.Dot(travel, heading);
        float drift = Vector3.Dot(travel, Vector3.Cross(Vector3.up, heading));
        float expected = v0 * v0 / (2f * MuKinetic * MoonGravity);
        float yaw = Vector3.Angle(Vector3.ProjectOnPlane(rb.transform.forward, Vector3.up), Vector3.ProjectOnPlane(heading, Vector3.up));

        // Stopped means stopped: no creep or jitter afterwards.
        Run(rig, 100);
        float creep = (rb.worldCenterOfMass - stop).magnitude;
        Debug.Log($"Brake from {v0:F2} m/s: stopped in {along:F2} m over {steps * Step:F2} s (kinetic friction {expected:F2} m), " +
                  $"side drift {drift:F3} m, yaw {yaw:F2}°, max tilt {maxPitch:F1}°, creep after stop {creep * 1000:F2} mm");

        Assert.AreEqual(expected, along, expected * 0.1f, "stopping distance is not the friction distance");
        Assert.Less(Mathf.Abs(drift), 0.3f, "the vehicle drifted sideways");
        Assert.Less(yaw, 2f, "the vehicle turned while braking");
        Assert.Less(maxPitch, 10f, "the vehicle pitched too far");
        Assert.Less(creep, 1e-3f, "the stopped vehicle crept");
    }

    [UnityTest]
    public IEnumerator HoldsOnASlopeWithinFrictionAndSlidesPastIt()
    {
        // 15° facing uphill, 15° side-on, 35° facing uphill (tan 35° = 0.70 > 0.6).
        foreach (var (slope, yaw, holds) in new[] { (15f, 0f, true), (15f, 90f, true), (35f, 0f, false) })
        {
            Rig rig = BuildWorld(slope);
            SuspensionVehicle vehicle = MakeVehicle(rig, new Vector3(0.6f, 0, 0), yaw);
            vehicle.parkingBrake = true;
            yield return null;
            Run(rig, 150);

            Rigidbody rb = vehicle.Body;
            Vector3D start = World(rb);
            int shifts = rig.controller.TotalShifts;
            float maxStep = 0f;
            Vector3D last = start;
            for (int i = 0; i < 3000; i++)
            {
                if (i == 1500)
                    rig.controller.ForceOriginShift();
                rig.loop.Step(true);
                Vector3D now = World(rb);
                maxStep = Mathf.Max(maxStep, (float)(now - last).magnitude);
                last = now;
                if (!holds && (now - start).magnitude > 5)
                    break;
            }
            float moved = (float)(World(rb) - start).magnitude;
            Debug.Log($"Parked on {slope}° (yaw {yaw}°): moved {moved * 1000:F2} mm in 60 s, largest step {maxStep * 1000:F3} mm, " +
                      $"{rig.controller.TotalShifts - shifts} origin shifts, sliding {vehicle.wheels[0].Sliding}");

            if (holds)
            {
                Assert.Greater(rig.controller.TotalShifts - shifts, 0, "no origin shift during the hold");
                Assert.Less(moved, 0.01f, $"the vehicle crept on {slope}° at yaw {yaw}°");
            }
            else
                Assert.Greater(moved, 1f, $"the vehicle held on {slope}°, steeper than its friction");
            DestroyAll();
        }
    }

    /// <summary>
    /// The same vehicle on four Unity WheelColliders: settle, brake from 6 m/s, park on 15°.
    /// Run once with GravityBody (Physics.gravity zero, as in the game) and once with uniform
    /// Physics.gravity, against SuspensionVehicle. Logs the comparison; asserts nothing about
    /// the WheelCollider beyond finite numbers.
    /// </summary>
    [UnityTest]
    public IEnumerator CompareWithWheelCollider()
    {
        var lines = new List<string>();
        foreach (string kind in new[] { "SuspensionVehicle", "WheelCollider + GravityBody", "WheelCollider + Physics.gravity" })
        {
            // Settle and brake on the flat.
            Rig rig = BuildWorld();
            object vehicle = MakeComparison(rig, kind, 0f);
            yield return null;
            Run(rig, 150);
            Rigidbody rb = BodyOf(vehicle);
            float sag = SagOf(vehicle);
            float rest = rb.linearVelocity.magnitude;

            SetThrottle(vehicle, 1f);
            int steps = 0;
            while (rb.linearVelocity.magnitude < 6f && steps < 2500)
            {
                rig.loop.Step(true);
                steps++;
            }
            float reached = rb.linearVelocity.magnitude;
            SetThrottle(vehicle, 0f);
            SetBrake(vehicle, true);
            Vector3D start = World(rb);
            int brakeSteps = 0;
            while (rb.linearVelocity.magnitude > 0.01f && brakeSteps < 2500)
            {
                rig.loop.Step(true);
                brakeSteps++;
            }
            float distance = (float)(World(rb) - start).magnitude;
            DestroyAll();

            // Park on 15°.
            rig = BuildWorld(15f);
            vehicle = MakeComparison(rig, kind, 0f);
            SetBrake(vehicle, true);
            yield return null;
            Run(rig, 150);
            rb = BodyOf(vehicle);
            start = World(rb);
            var watch = Stopwatch.StartNew();
            Run(rig, 1000);
            double msPerStep = watch.Elapsed.TotalMilliseconds / 1000;
            float creep = (float)(World(rb) - start).magnitude;
            DestroyAll();

            string line = $"{kind}: sag {sag * 100:F1} cm (target {Sag * 100:F0}), rest speed {rest * 1000:F2} mm/s, " +
                          $"reached {reached:F2} m/s in {steps * Step:F1} s, braked in {distance:F2} m (μk distance {36f / (2 * MuKinetic * MoonGravity):F2}), " +
                          $"15° creep {creep * 1000:F1} mm in 20 s, {msPerStep:F3} ms/step";
            lines.Add(line);
            Assert.IsFalse(float.IsNaN(distance) || float.IsNaN(creep), line);
        }
        Physics.gravity = Vector3.zero;
        Debug.Log("Wheel comparison:\n" + string.Join("\n", lines));
    }

    object MakeComparison(Rig rig, string kind, float yaw)
    {
        if (kind == "SuspensionVehicle")
            return MakeVehicle(rig, Vector3.zero, yaw);

        bool uniform = kind.EndsWith("Physics.gravity");
        Physics.gravity = uniform ? Vector3.down * MoonGravity : Vector3.zero;
        Rigidbody rb = MakeBody(rig, Vector3.zero, yaw, Vector3.zero);
        if (uniform)
            Object.DestroyImmediate(rb.GetComponent<GravityBody>());
        rb.useGravity = uniform;
        float corner = rb.mass / 4f;
        float spring = corner * MoonGravity / Sag;
        var colliders = new WheelCollider[4];
        for (int i = 0; i < 4; i++)
        {
            GameObject go = Make("Wheel Collider");
            go.transform.SetParent(rb.transform, false);
            go.transform.localPosition = Corners[i];
            var wc = go.AddComponent<WheelCollider>();
            wc.radius = 0.4f;
            wc.suspensionDistance = 0.4f;
            wc.mass = 20f;
            // targetPosition 0: the spring is relaxed at full extension, as in SuspensionVehicle.
            wc.suspensionSpring = new JointSpring { spring = spring, damper = 0.9f * 2f * Mathf.Sqrt(spring * corner), targetPosition = 0f };
            wc.forwardFriction = new WheelFrictionCurve { extremumSlip = 0.4f, extremumValue = MuStatic, asymptoteSlip = 0.8f, asymptoteValue = MuKinetic, stiffness = 1f };
            wc.sidewaysFriction = new WheelFrictionCurve { extremumSlip = 0.2f, extremumValue = MuStatic, asymptoteSlip = 0.5f, asymptoteValue = MuKinetic, stiffness = 1f };
            wc.ConfigureVehicleSubsteps(5f, 12, 15);
            colliders[i] = wc;
        }
        return colliders;
    }

    static Rigidbody BodyOf(object vehicle) =>
        vehicle is SuspensionVehicle s ? s.Body : ((WheelCollider[])vehicle)[0].attachedRigidbody;

    static float SagOf(object vehicle)
    {
        if (vehicle is SuspensionVehicle s)
        {
            float sum = 0f;
            foreach (var w in s.wheels)
                sum += w.Compression;
            return sum / s.wheels.Length;
        }
        float total = 0f;
        foreach (WheelCollider wc in (WheelCollider[])vehicle)
        {
            // Compression measured from full extension, like SuspensionVehicle.
            Vector3 top = wc.transform.position;
            float extension = wc.GetGroundHit(out WheelHit hit)
                ? Vector3.Dot(top - hit.point, wc.transform.up) - wc.radius
                : wc.suspensionDistance;
            total += wc.suspensionDistance - extension;
        }
        return total / 4f;
    }

    static void SetThrottle(object vehicle, float throttle)
    {
        if (vehicle is SuspensionVehicle s)
        {
            s.throttle = throttle;
            return;
        }
        // The same 150 N per wheel as SuspensionVehicle, as torque on a 0.4 m wheel.
        foreach (WheelCollider wc in (WheelCollider[])vehicle)
            wc.motorTorque = throttle * 150f * wc.radius;
    }

    static void SetBrake(object vehicle, bool on)
    {
        if (vehicle is SuspensionVehicle s)
        {
            s.brake = on ? 1f : 0f;
            s.parkingBrake = on;
            return;
        }
        foreach (WheelCollider wc in (WheelCollider[])vehicle)
            wc.brakeTorque = on ? 5000f * wc.radius : 0f;
    }

    /// <summary>
    /// A 10 m chassis of ten 40 kg segments with a 5 t load on each of the middle two (125:1),
    /// driven over two 10 cm ridges and braked hard. Built as segments on FixedJoints (the end
    /// segments carry the wheels) at default and raised solver iterations, with and without
    /// joint mass scaling, and as the same
    /// parts merged into one body. Joint error is the largest anchor gap and relative turn
    /// between neighbouring segments.
    /// </summary>
    [UnityTest]
    public IEnumerator LongChassisJointErrorAtHighMassRatio()
    {
        const float SegmentMass = 40f, CargoMass = 5000f;
        const float Total = 10 * SegmentMass + 2 * CargoMass;
        var lines = new List<string>();
        foreach (var (label, jointed, iterations, scaled) in new[]
                 {
                     ("compound", false, 0, false),
                     ("joints, default iterations", true, 0, false),
                     ("joints, 40/20 iterations", true, 40, false),
                     ("joints, 40/20 iterations, mass scale 1:1", true, 40, true),
                 })
        {
            Rig rig = BuildWorld();
            for (int r = 0; r < 2; r++)
            {
                // A diamond log: its top edge 10 cm above the ground.
                GameObject ridge = Make("Ridge", PrimitiveType.Cube);
                ridge.transform.SetPositionAndRotation(new Vector3(0, -0.15f, 25f + 15f * r), Quaternion.Euler(45f, 0, 0));
                ridge.transform.localScale = new Vector3(6f, 0.3536f, 0.3536f);
            }

            var segments = new List<Rigidbody>();
            var joints = new List<FixedJoint>();
            var vehicles = new List<SuspensionVehicle>();
            Transform compoundRoot = null;
            if (!jointed)
            {
                compoundRoot = Make("Long Vehicle").transform;
                compoundRoot.position = new Vector3(0, 0.85f, 0);
            }
            for (int i = 0; i < 10; i++)
            {
                Transform segment = Make($"Segment {i}").transform;
                if (jointed)
                    segment.position = new Vector3(0, 0.85f, i - 4.5f);
                else
                {
                    segment.SetParent(compoundRoot, false);
                    segment.localPosition = new Vector3(0, 0, i - 4.5f);
                }
                Part("Frame", segment, Vector3.zero, new Vector3(2f, 0.3f, 1f), SegmentMass);
                if (i == 4 || i == 5)
                    Part("Cargo", segment, new Vector3(0, 0.65f, 0), new Vector3(1.6f, 1f, 0.95f), CargoMass);
                if (!jointed)
                    continue;

                var rb = segment.gameObject.AddComponent<Rigidbody>();
                PartMass.Recompute(rb);
                rb.maxAngularVelocity = 50f;
                if (iterations > 0)
                {
                    rb.solverIterations = iterations;
                    rb.solverVelocityIterations = iterations / 2;
                }
                segment.gameObject.AddComponent<GravityBody>();
                if (i > 0)
                {
                    var joint = segment.gameObject.AddComponent<FixedJoint>();
                    joint.autoConfigureConnectedAnchor = false;
                    joint.anchor = new Vector3(0, 0, -0.5f);
                    joint.connectedBody = segments[i - 1];
                    joint.connectedAnchor = new Vector3(0, 0, 0.5f);
                    if (scaled)
                    {
                        // The solver sees both sides as heavy as the heavier one.
                        float own = rb.mass, other = segments[i - 1].mass;
                        if (own < other)
                            joint.massScale = own / other;
                        else
                            joint.connectedMassScale = other / own;
                    }
                    joints.Add(joint);
                }
                segments.Add(rb);
            }

            Rigidbody lead;
            // Each wheel carries a quarter of the weight and drives at half its static grip.
            const float Corner = Total / 4f;
            if (jointed)
            {
                foreach (int i in new[] { 0, 9 })
                {
                    var v = segments[i].gameObject.AddComponent<SuspensionVehicle>();
                    v.wheels = new[]
                    {
                        new SuspensionVehicle.Wheel { mount = new Vector3(-1.2f, 0, 0), drive = true },
                        new SuspensionVehicle.Wheel { mount = new Vector3(1.2f, 0, 0), drive = true },
                    };
                    vehicles.Add(v);
                }
                lead = segments[9];
            }
            else
            {
                lead = compoundRoot.gameObject.AddComponent<Rigidbody>();
                PartMass.Recompute(lead);
                lead.maxAngularVelocity = 50f;
                compoundRoot.gameObject.AddComponent<GravityBody>();
                var v = compoundRoot.gameObject.AddComponent<SuspensionVehicle>();
                v.wheels = new[]
                {
                    new SuspensionVehicle.Wheel { mount = new Vector3(-1.2f, 0, -4.5f), drive = true },
                    new SuspensionVehicle.Wheel { mount = new Vector3(1.2f, 0, -4.5f), drive = true },
                    new SuspensionVehicle.Wheel { mount = new Vector3(-1.2f, 0, 4.5f), drive = true },
                    new SuspensionVehicle.Wheel { mount = new Vector3(1.2f, 0, 4.5f), drive = true },
                };
                vehicles.Add(v);
            }
            foreach (var v in vehicles)
            {
                v.defaultSoil = Soil.Hard(MuStatic, MuKinetic);
                v.Tune(MoonGravity, Sag, 0.9f, Corner);
                v.driveForce = 0.5f * MuStatic * Corner * MoonGravity;
            }
            rig.controller.Reference = lead.transform;
            yield return null;

            float maxGap = 0f, maxTurn = 0f;
            void Measure()
            {
                foreach (FixedJoint j in joints)
                {
                    Vector3 a = j.transform.TransformPoint(j.anchor);
                    Vector3 b = j.connectedBody.transform.TransformPoint(j.connectedAnchor);
                    maxGap = Mathf.Max(maxGap, (a - b).magnitude);
                    maxTurn = Mathf.Max(maxTurn, Quaternion.Angle(j.transform.rotation, j.connectedBody.transform.rotation));
                }
            }

            Run(rig, 150);
            Measure();
            float settleGap = maxGap, settleTurn = maxTurn;
            float startZ = lead.position.z;
            foreach (var v in vehicles)
                v.throttle = 1f;
            int steps = 0;
            float maxTilt = 0f;
            while (lead.position.z - startZ < 50f && steps < 3000)
            {
                rig.loop.Step(true);
                steps++;
                Measure();
                maxTilt = Mathf.Max(maxTilt, Roll(lead, Vector3.up));
            }
            float speed = lead.linearVelocity.magnitude;
            foreach (var v in vehicles)
            {
                v.throttle = 0f;
                v.brake = 1f;
            }
            int brakeSteps = 0;
            for (; brakeSteps < 1500 && lead.linearVelocity.magnitude > 1e-3f; brakeSteps++)
            {
                rig.loop.Step(true);
                Measure();
            }
            bool upright = Vector3.Dot(lead.transform.up, Vector3.up) > 0.9f;
            string rest = $"final {lead.linearVelocity.magnitude * 1000:F2} mm/s, {lead.angularVelocity.magnitude * Mathf.Rad2Deg:F3}°/s, " +
                          $"wheels sliding {vehicles.FindAll(v => System.Array.Exists(v.wheels, w => w.Sliding)).Count}, grounded {vehicles.ConvertAll(v => System.Array.FindAll(v.wheels, w => w.Grounded).Length).Sum()}, " +
                          $"local spin {lead.transform.InverseTransformDirection(lead.angularVelocity) * Mathf.Rad2Deg}, loads {string.Join("/", vehicles.SelectMany(v => v.wheels).Select(w => w.Load.ToString("F0")))}, " +
                          $"compressions {string.Join("/", vehicles.SelectMany(v => v.wheels).Select(w => (w.Compression * 100).ToString("F1")))}";
            string line = $"{label}: settled gap {settleGap * 1000:F2} mm / {settleTurn:F3}°, max over drive and brake {maxGap * 1000:F2} mm / {maxTurn:F3}°, " +
                      $"{speed:F2} m/s after {steps * Step:F1} s, stopped in {brakeSteps * Step:F1} s, max tilt {maxTilt:F1}°, upright {upright}, {rest}";
            Debug.Log("Long chassis, 125:1, " + line);
            lines.Add(line);
            // The merged body is the design; the jointed builds are measured for comparison.
            if (!jointed)
            {
                Assert.Greater(speed, 1f, "the compound chassis did not drive");
                Assert.IsTrue(upright, "the compound chassis overturned");
                Assert.Less(maxTilt, 20f, "the compound chassis tilted too far on the ridges");
            }
            DestroyAll();
        }
        Debug.Log("Long chassis, 125:1:\n" + string.Join("\n", lines));
    }
}
