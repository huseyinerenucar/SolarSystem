using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 1.9 experiment: a servo-driven arm with a heavy load at its tip at lunar gravity, as
/// jointed rigidbodies (<see cref="HingeJoint"/> motors) and as an <see cref="ArticulationBody"/>
/// tree, on an 800 kg base resting on the ground; then the jointed arm on a rover that drives,
/// brakes, parks and moves to a physics island and back. The servo is the same for both: a
/// velocity motor with a torque limit, its target speed set every step from the angle error.
/// Results and the decision are in docs/yol-haritasi.md, stage 1.9.
/// </summary>
public partial class VehicleStabilityTests
{
    const float ServoGain = 3f;      // target speed per degree of error, 1/s
    const float ServoSpeed = 20f;    // fastest target speed, degrees per second
    const float ServoIntegral = 2f;  // target speed per degree-second of error near the target, 1/s²
    const float ServoIntegralBand = 2f; // degrees of error inside which the integral runs
    const float ArticulationDamping = 1e6f;

    class Arm
    {
        public Transform root;
        public Transform[] links;
        public float[] lengths;
        public Vector3 shoulder;     // the first hinge in the root's axes
        public Transform tip;
        public HingeJoint[] hinges;
        public ArticulationBody[] articulations; // one per link; null for jointed arms
        public List<Rigidbody> bodies = new();
        public List<ArticulationBody> allArticulations = new();
        public float[] targets;
        public float[] integral;
        public float torque;
    }

    /// <summary>Elevation of a link above its parent's forward axis, degrees, positive up.</summary>
    static float Elevation(Transform parent, Transform link) => Vector3.SignedAngle(parent.forward, link.forward, -parent.right);

    static float JointAngle(Arm arm, int i) => Elevation(i == 0 ? arm.root : arm.links[i - 1], arm.links[i]);

    /// <summary>Where the tip would be, in the root's axes, with the links at <paramref name="angles"/> and the joints exact.</summary>
    static Vector3 IdealTip(Arm arm, IReadOnlyList<float> angles)
    {
        Vector3 p = arm.shoulder;
        float e = 0f;
        for (int i = 0; i < arm.links.Length; i++)
        {
            e += angles[i] * Mathf.Deg2Rad;
            p += arm.lengths[i] * new Vector3(0, Mathf.Sin(e), Mathf.Cos(e));
        }
        return p;
    }

    static float[] Angles(Arm arm) => Enumerable.Range(0, arm.links.Length).Select(i => JointAngle(arm, i)).ToArray();

    /// <summary>Set every joint's target speed from its angle error, before the step.</summary>
    static void Servo(Arm arm)
    {
        for (int i = 0; i < arm.links.Length; i++)
        {
            float e = arm.targets[i] - JointAngle(arm, i);
            arm.integral ??= new float[arm.links.Length];
            if (Mathf.Abs(e) < ServoIntegralBand)
                arm.integral[i] += e * Step;
            float w = Mathf.Clamp(ServoGain * e + ServoIntegral * arm.integral[i], -ServoSpeed, ServoSpeed);
            if (arm.hinges != null)
            {
                JointMotor m = arm.hinges[i].motor;
                m.targetVelocity = w;
                m.force = arm.torque;
                arm.hinges[i].motor = m;
            }
            else
            {
                ArticulationDrive d = arm.articulations[i].xDrive;
                d.targetVelocity = w;
                arm.articulations[i].xDrive = d;
            }
        }
    }

    /// <summary>A link: pivot at its hinge, a beam along +z and optionally a load at the far end.</summary>
    Transform Link(string name, Transform parent, Vector3 local, float length, float mass, float load)
    {
        Transform t = Make(name).transform;
        t.SetParent(parent, false);
        t.localPosition = local;
        Part("Beam", t, new Vector3(0, 0, length * 0.5f), new Vector3(0.15f, 0.15f, length), mass);
        if (load > 0f)
            Part("Load", t, new Vector3(0, 0, length), Vector3.one * 0.6f, load);
        return t;
    }

    /// <summary>
    /// Bodies for an arm on <paramref name="root"/>: rigidbodies joined by motor hinges, or an
    /// articulation tree with the same mass properties. The root keeps an existing rigidbody.
    /// </summary>
    void MakeBodies(Arm arm, bool articulated, int iterations)
    {
        int n = arm.links.Length;
        var objects = new List<Transform> { arm.root };
        objects.AddRange(arm.links);
        // Every body exists before any is weighed, so each weighs only its own parts.
        var temporary = new List<Rigidbody>();
        foreach (Transform t in objects)
            if (!t.TryGetComponent(out Rigidbody _))
                temporary.Add(t.gameObject.AddComponent<Rigidbody>());
        var mass = new List<(float m, Vector3 com, Vector3 inertia, Quaternion axes)>();
        foreach (Transform t in objects)
        {
            var rb = t.GetComponent<Rigidbody>();
            PartMass.Recompute(rb);
            mass.Add((rb.mass, rb.centerOfMass, rb.inertiaTensor, rb.inertiaTensorRotation));
        }

        if (!articulated)
        {
            arm.hinges = new HingeJoint[n];
            foreach (Transform t in objects)
            {
                var rb = t.GetComponent<Rigidbody>();
                rb.maxAngularVelocity = 50f;
                if (iterations > 0)
                {
                    rb.solverIterations = iterations;
                    rb.solverVelocityIterations = iterations / 3;
                }
                if (!t.TryGetComponent(out GravityBody _))
                    t.gameObject.AddComponent<GravityBody>();
                arm.bodies.Add(rb);
            }
            for (int i = 0; i < n; i++)
            {
                var hinge = arm.links[i].gameObject.AddComponent<HingeJoint>();
                hinge.connectedBody = (i == 0 ? arm.root : arm.links[i - 1]).GetComponent<Rigidbody>();
                hinge.anchor = Vector3.zero;
                hinge.axis = Vector3.left; // positive angles raise the link
                hinge.useMotor = true;
                hinge.motor = new JointMotor { targetVelocity = 0f, force = arm.torque };
                arm.hinges[i] = hinge;
            }
            return;
        }

        foreach (Rigidbody rb in temporary)
            Object.DestroyImmediate(rb);
        if (arm.root.TryGetComponent(out Rigidbody own))
            Object.DestroyImmediate(own);
        arm.articulations = new ArticulationBody[n];
        for (int i = 0; i < objects.Count; i++)
        {
            var ab = objects[i].gameObject.AddComponent<ArticulationBody>();
            ab.automaticCenterOfMass = false;
            ab.automaticInertiaTensor = false;
            ab.mass = mass[i].m;
            ab.centerOfMass = mass[i].com;
            ab.inertiaTensor = mass[i].inertia;
            ab.inertiaTensorRotation = mass[i].axes;
            ab.linearDamping = 0f;
            ab.angularDamping = 0.05f;
            ab.jointFriction = 0f;
            ab.maxAngularVelocity = 50f;
            if (iterations > 0)
            {
                ab.solverIterations = iterations;
                ab.solverVelocityIterations = iterations / 3;
            }
            if (i > 0)
            {
                ab.jointType = ArticulationJointType.RevoluteJoint;
                ab.anchorPosition = Vector3.zero;
                ab.anchorRotation = Quaternion.Euler(0, 180, 0); // revolve about -x: positive raises
                ab.twistLock = ArticulationDofLock.FreeMotion;
                ab.xDrive = new ArticulationDrive { stiffness = 0f, damping = ArticulationDamping, forceLimit = arm.torque, driveType = ArticulationDriveType.Force };
                arm.articulations[i - 1] = ab;
            }
            arm.allArticulations.Add(ab);
        }
    }

    /// <summary>
    /// An 800 kg base (2 × 0.6 × 3.6 m) resting on the ground with a shoulder hinge on its front
    /// edge, the arm straight out ahead. One link of 3 m and 40 kg, or two of 1.5 m and 20 kg
    /// each; <paramref name="load"/> kg at the tip.
    /// </summary>
    Arm BuildBaseArm(Rig rig, bool articulated, int iterations, int linkCount, float load)
    {
        var arm = new Arm { torque = 3000f };
        GameObject root = Make("Arm Base");
        root.transform.position = new Vector3(0, 0.31f, 0);
        Part("Chassis", root.transform, Vector3.zero, new Vector3(2f, 0.6f, 3.6f), 800f);
        arm.root = root.transform;
        arm.shoulder = new Vector3(0, 0.45f, 1.8f);
        float length = 3f / linkCount, linkMass = 40f / linkCount;
        arm.links = new Transform[linkCount];
        arm.lengths = new float[linkCount];
        Transform parent = root.transform;
        Vector3 at = arm.shoulder;
        for (int i = 0; i < linkCount; i++)
        {
            arm.links[i] = Link($"Link {i}", parent, at, length, linkMass, i == linkCount - 1 ? load : 0f);
            arm.lengths[i] = length;
            parent = arm.links[i];
            at = new Vector3(0, 0, length);
        }
        Transform tip = Make("Tip").transform;
        tip.SetParent(parent, false);
        tip.localPosition = new Vector3(0, 0, length);
        arm.tip = tip;
        arm.targets = new float[linkCount];
        MakeBodies(arm, articulated, iterations);
        rig.controller.Reference = root.transform;
        return arm;
    }

    /// <summary>Gravity for articulation bodies, which <see cref="GravityBody"/> does not handle.</summary>
    static System.Action<float> ArticulationGravity(Arm arm) => dt =>
    {
        foreach (ArticulationBody ab in arm.allArticulations)
            ab.AddForce(SceneFrame.SceneGravity(PhysicsIsland.FrameOf(ab.gameObject.scene), ab.worldCenterOfMass, ab.linearVelocity, GravityBody.Sources) * ab.mass);
    };

    /// <summary>Largest gap between a hinge's two anchors, metres.</summary>
    static float AnchorGap(Arm arm)
    {
        if (arm.hinges == null)
            return 0f;
        float gap = 0f;
        foreach (HingeJoint h in arm.hinges)
            gap = Mathf.Max(gap, (h.transform.TransformPoint(h.anchor) - h.connectedBody.transform.TransformPoint(h.connectedAnchor)).magnitude);
        return gap;
    }

    class Hold
    {
        public float error, jitter, stretch, gap, tipError;
        readonly List<Vector3> tips = new();

        public void Sample(Arm arm)
        {
            float[] angles = Angles(arm);
            for (int i = 0; i < angles.Length; i++)
                error = Mathf.Max(error, Mathf.Abs(angles[i] - arm.targets[i]));
            Vector3 tip = arm.root.InverseTransformPoint(arm.tip.position);
            tips.Add(tip);
            stretch = Mathf.Max(stretch, (tip - IdealTip(arm, angles)).magnitude);
            tipError = Mathf.Max(tipError, (tip - IdealTip(arm, arm.targets)).magnitude);
            gap = Mathf.Max(gap, AnchorGap(arm));
            Vector3 min = tips.Aggregate(Vector3.Min), max = tips.Aggregate(Vector3.Max);
            jitter = (max - min).magnitude;
        }

        public override string ToString() =>
            $"error ≤ {error:F3}°, tip p-p {jitter * 1000:F2} mm, chain stretch ≤ {stretch * 1000:F2} mm, anchor gap ≤ {gap * 1000:F2} mm, tip off target ≤ {tipError * 1000:F1} mm";
    }

    /// <summary>
    /// The same arm and load as jointed rigidbodies at default and raised solver iterations and as
    /// an articulation: hold straight out, swing the shoulder up 40°, hold there. Logs the angle
    /// error, tip jitter, chain stretch, settling and cost per step.
    /// </summary>
    [UnityTest]
    public IEnumerator ServoArmJointsVersusArticulation()
    {
        var lines = new List<string>();
        foreach (int links in new[] { 1, 2 })
            foreach (float load in new[] { 100f, 250f })
                foreach (var (label, articulated, iterations) in new[]
                         {
                             ("hinges, 6/1 iterations", false, 0),
                             ("hinges, 24/8 iterations", false, 24),
                             ("articulation, 6/1 iterations", true, 0),
                         })
                {
                    Rig rig = BuildWorld();
                    Arm arm = BuildBaseArm(rig, articulated, iterations, links, load);
                    System.Action<float> servo = _ => Servo(arm);
                    System.Action<float> gravity = articulated ? ArticulationGravity(arm) : null;
                    rig.loop.BeforePhysicsStep += servo;
                    if (gravity != null)
                        rig.loop.BeforePhysicsStep += gravity;
                    yield return null;

                    Vector3 basePosition = arm.root.position, groundPosition = rig.ground.position;
                    Run(rig, 100);
                    var flat = new Hold();
                    rig.loop.ResetTimings();
                    for (int s = 0; s < 150; s++)
                    {
                        rig.loop.Step(true);
                        flat.Sample(arm);
                    }
                    SimulationLoop.StepTimes times = rig.loop.Timings;

                    // Swing the shoulder up 40°.
                    arm.targets[0] = 40f;
                    float overshoot = 0f, settled = 0f, fastest = 0f, last = JointAngle(arm, 0);
                    for (int s = 1; s <= 250; s++)
                    {
                        rig.loop.Step(true);
                        float a = JointAngle(arm, 0);
                        fastest = Mathf.Max(fastest, Mathf.Abs(a - last) / Step);
                        last = a;
                        overshoot = Mathf.Max(overshoot, a - 40f);
                        bool within = true;
                        float[] angles = Angles(arm);
                        for (int i = 0; i < angles.Length; i++)
                            within &= Mathf.Abs(angles[i] - arm.targets[i]) <= 0.5f;
                        if (!within)
                            settled = s * Step;
                    }
                    var raised = new Hold();
                    for (int s = 0; s < 100; s++)
                    {
                        rig.loop.Step(true);
                        raised.Sample(arm);
                    }
                    float baseMoved = (arm.root.position - basePosition).magnitude;
                    float groundMoved = (rig.ground.position - groundPosition).magnitude;

                    string line = $"{links} link(s), {load:F0} kg, {label}:\n" +
                                  $"    straight out: {flat}\n" +
                                  $"    40° up: {raised}\n" +
                                  $"    swing: settled within 0.5° after {settled:F2} s, overshoot {overshoot:F2}°, fastest {fastest:F1}°/s; base moved {baseMoved * 1000:F1} mm, ground {groundMoved * 1000:F1} mm, body-fixed frame {SceneFrame.Current.IsBodyFixed}\n" +
                                  $"    PhysX {times.PerStep(times.physics):F1} µs/step, before-step {times.PerStep(times.before):F1} µs/step";
                    lines.Add(line);
                    rig.loop.BeforePhysicsStep -= servo;
                    if (gravity != null)
                        rig.loop.BeforePhysicsStep -= gravity;
                    DestroyAll();
                    yield return null;

                    Assert.IsFalse(float.IsNaN(flat.error) || float.IsNaN(raised.error), $"{line}\nthe arm blew up");
                }
        Debug.Log("Servo arm, joints against articulation (20 ms steps, 1.62 m/s²):\n" + string.Join("\n", lines));
    }

    /// <summary>A rover with the 2.5 m arm and 150 kg at its tip: jointed (own body, servo) or merged into the chassis.</summary>
    (SuspensionVehicle vehicle, Arm arm) MakeArmRover(Rig rig, bool jointed, bool assembly = true)
    {
        SuspensionVehicle vehicle = MakeVehicle(rig);
        var arm = new Arm { torque = 1500f, root = vehicle.transform, shoulder = new Vector3(0, 0.3f, 1.9f) };
        arm.links = new[] { Link("Link 0", vehicle.transform, arm.shoulder, 2.5f, 30f, 150f) };
        arm.lengths = new[] { 2.5f };
        Transform tip = Make("Tip").transform;
        tip.SetParent(arm.links[0], false);
        tip.localPosition = new Vector3(0, 0, 2.5f);
        arm.tip = tip;
        arm.targets = new float[1];
        if (jointed)
        {
            MakeBodies(arm, false, 0);
            if (assembly)
                vehicle.RefreshJoints();
        }
        else
            PartMass.Recompute(vehicle.Body);
        float total = jointed ? vehicle.Body.mass + arm.bodies[1].mass : vehicle.Body.mass;
        vehicle.Tune(MoonGravity, Sag, 0.9f, total / 4f);
        vehicle.driveForce = 0.25f * total * MoonGravity / 4f;
        if (jointed)
            rig.loop.BeforePhysicsStep += _ => Servo(arm);
        return (vehicle, arm);
    }

    /// <summary>
    /// The tyres hold the chassis against the forces already on it; the arm's weight reaches the
    /// chassis through the joint, inside PhysX. Braked on a 10° slope, sleep off, does the jointed
    /// rover creep where the same rover with the arm merged into its body holds?
    /// </summary>
    [UnityTest]
    public IEnumerator JointedArmRoverHoldsOnASlope()
    {
        var lines = new List<string>();
        foreach (int mode in new[] { 0, 1, 2 })
            foreach (float yaw in new[] { 0f, 90f })
            {
                bool jointed = mode > 0;
                Rig rig = BuildWorld(10f);
                (SuspensionVehicle vehicle, Arm arm) = MakeArmRover(rig, jointed, mode == 2);
                vehicle.transform.rotation = GroundRotation(rig) * Quaternion.AngleAxis(yaw, Vector3.up);
                vehicle.Body.rotation = vehicle.transform.rotation;
                vehicle.canSleep = false;
                vehicle.brake = 1f;
                yield return null;
                Run(rig, 150);
                Vector3 start = vehicle.Body.worldCenterOfMass - rig.ground.position;
                Run(rig, 500);
                float creep = (vehicle.Body.worldCenterOfMass - rig.ground.position - start).magnitude;
                lines.Add($"{(mode == 0 ? "merged arm" : mode == 1 ? "jointed arm, tyres hold the chassis" : "jointed arm, tyres hold the assembly")}, {(yaw == 0f ? "facing uphill" : "across the slope")}: crept {creep * 1000:F2} mm in 10 s, " +
                          $"speed {vehicle.Body.linearVelocity.magnitude * 1000:F3} mm/s");
                DestroyAll();
                yield return null;
            }
        Debug.Log("Braked rover with a 150 kg load on its arm, 10° slope:\n  " + string.Join("\n  ", lines));
    }

    /// <summary>
    /// The jointed arm on a rover (one 2.5 m, 30 kg link with 150 kg at the tip): stands, drives to
    /// 3 m/s, brakes hard, parks, and moves to a physics island and back while rolling. Logs how
    /// well the arm holds, whether the parked rover and arm sleep, and how the transfer keeps
    /// the arm's pose and velocity relative to the chassis.
    /// </summary>
    [UnityTest]
    public IEnumerator JointedArmOnARover()
    {
        Rig rig = BuildWorld();
        (SuspensionVehicle vehicle, Arm arm) = MakeArmRover(rig, true);
        Rigidbody chassis = vehicle.Body;
        Rigidbody link = arm.bodies[1];
        Assert.AreEqual(800f, chassis.mass, 0.01f, "the chassis counts the arm's parts");
        Assert.AreEqual(180f, link.mass, 0.01f);
        yield return null;

        var lines = new List<string>();
        Run(rig, 150);
        var stand = new Hold();
        for (int s = 0; s < 100; s++)
        {
            rig.loop.Step(true);
            stand.Sample(arm);
        }
        lines.Add($"standing: {stand}");

        // Drive to 3 m/s and brake hard.
        var drive = new Hold();
        vehicle.throttle = 1f;
        for (int s = 0; s < 1500 && chassis.linearVelocity.magnitude < 3f; s++)
        {
            rig.loop.Step(true);
            drive.Sample(arm);
        }
        vehicle.throttle = 0f;
        float speed = chassis.linearVelocity.magnitude;
        vehicle.brake = 1f;
        var brake = new Hold();
        float roll = 0f;
        for (int s = 0; s < 200; s++)
        {
            rig.loop.Step(true);
            brake.Sample(arm);
            roll = Mathf.Max(roll, Roll(chassis, Vector3.up));
        }
        lines.Add($"accelerating to {speed:F2} m/s: {drive}");
        lines.Add($"hard brake: {brake}, most roll {roll:F1}°");

        // Parked: does everything sleep?
        int chassisAsleep = 0, linkAsleep = 0, firstAsleep = -1;
        for (int s = 0; s < 400; s++)
        {
            rig.loop.Step(true);
            if (chassis.IsSleeping())
                chassisAsleep++;
            if (link.IsSleeping())
                linkAsleep++;
            if (firstAsleep < 0 && chassis.IsSleeping() && link.IsSleeping())
                firstAsleep = s;
        }
        lines.Add($"parked 400 steps: chassis asleep {chassisAsleep}, arm asleep {linkAsleep}, both asleep from step {firstAsleep}; " +
                  $"chassis v {chassis.linearVelocity.magnitude * 1000:F2} mm/s, arm v {link.linearVelocity.magnitude * 1000:F2} mm/s");

        // Roll slowly onto an island with the same ground, and back.
        vehicle.brake = 0f;
        vehicle.throttle = 0.5f;
        Run(rig, 100);
        PhysicsIsland island = PhysicsIsland.Create("Arm Island", rig.moon, new Vector3D(0, MoonRadius, 0));
        try
        {
            GameObject slab = Object.Instantiate(rig.ground.gameObject);
            created.Add(slab);
            island.Add(slab);
            slab.GetComponent<SurfaceAnchor>().Place();
            Physics.SyncTransforms();

            (Vector3 p, Quaternion r, Vector3 v, Vector3 w) Relative()
            {
                Transform c = chassis.transform;
                return (c.InverseTransformPoint(link.position), Quaternion.Inverse(c.rotation) * link.rotation,
                        c.InverseTransformDirection(link.linearVelocity - chassis.GetPointVelocity(link.worldCenterOfMass)),
                        c.InverseTransformDirection(link.angularVelocity - chassis.angularVelocity));
            }

            string Compare(string what, (Vector3 p, Quaternion r, Vector3 v, Vector3 w) a, (Vector3 p, Quaternion r, Vector3 v, Vector3 w) b) =>
                $"{what}: arm moved {(a.p - b.p).magnitude * 1000:F3} mm, turned {Quaternion.Angle(a.r, b.r):F4}°, " +
                $"relative velocity changed {(a.v - b.v).magnitude * 1000:F3} mm/s, spin {(a.w - b.w).magnitude:F5} rad/s";

            var before = Relative();
            IslandDirector.Transfer(vehicle.gameObject, island.Scene);
            lines.Add(Compare("into the island", before, Relative()));
            var there = new Hold();
            for (int s = 0; s < 100; s++)
            {
                rig.loop.Step(true);
                there.Sample(arm);
            }
            lines.Add($"rolling in the island: {there}");
            before = Relative();
            IslandDirector.Transfer(vehicle.gameObject, UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            lines.Add(Compare("back to the main scene", before, Relative()));
            var back = new Hold();
            for (int s = 0; s < 100; s++)
            {
                rig.loop.Step(true);
                back.Sample(arm);
            }
            lines.Add($"rolling after the return: {back}");
        }
        finally
        {
            island.Close();
        }

        Debug.Log("Jointed arm on a rover (800 kg chassis, 2.5 m arm, 150 kg at the tip):\n  " + string.Join("\n  ", lines));
        Assert.Less(roll, 30f, "the rover tipped over");
    }
}
