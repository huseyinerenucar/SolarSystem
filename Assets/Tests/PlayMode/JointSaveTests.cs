using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Jointed bodies in a save, and articulations under the floating origin: a motor-driven
/// hinge pendulum and a two-link articulated arm with a position drive, saved mid-swing,
/// carry on after a load as the run that was never saved; an origin shift and a frame
/// switch move an articulation exactly as they move a plain rigidbody beside it.
/// </summary>
public class JointSaveTests
{
    const string PendulumKind = "test-pendulum";
    const string ArmKind = "test-arm";
    const float Step = 0.02f;

    readonly List<GameObject> created = new();
    Vector3 gravity;

    [SetUp]
    public void SetUp()
    {
        gravity = Physics.gravity;
        Physics.gravity = new Vector3(0, -1.62f, 0); // no GravityBody here: plain PhysX gravity
        SceneFrame.Reset();
    }

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in created)
            if (go != null)
                Object.DestroyImmediate(go);
        created.Clear();
        SaveRegistry.Unregister(PendulumKind);
        SaveRegistry.Unregister(ArmKind);
        Physics.gravity = gravity;
        SceneFrame.Reset();
    }

    GameObject Make(string name, PrimitiveType? primitive = null)
    {
        GameObject go = primitive.HasValue ? GameObject.CreatePrimitive(primitive.Value) : new GameObject(name);
        go.name = name;
        created.Add(go);
        return go;
    }

    SimulationLoop MakeLoop()
    {
        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        var loop = loopObject.AddComponent<SimulationLoop>();
        loopObject.SetActive(true);
        loop.PhysicsStep = Step;
        loop.Clock.Pause();
        return loop;
    }

    static void Register(GameObject root, string kind, string id)
    {
        var saveId = root.AddComponent<SaveId>();
        saveId.kind = kind;
        saveId.id = id;
        saveId.Register();
    }

    /// <summary>A kinematic post with a box hanging from a motor-driven hinge, and a second box hinged below it.</summary>
    GameObject BuildPendulum()
    {
        GameObject root = Make("Pendulum");
        root.transform.position = new Vector3(-3, 3, 0);
        var post = root.AddComponent<Rigidbody>();
        post.isKinematic = true;

        GameObject upper = Make("Upper", PrimitiveType.Cube);
        upper.transform.SetParent(root.transform, false);
        upper.transform.localPosition = new Vector3(0.8f, 0, 0);
        upper.transform.localScale = new Vector3(1.2f, 0.2f, 0.2f);
        var upperBody = upper.AddComponent<Rigidbody>();
        upperBody.mass = 2f;
        var hinge = upper.AddComponent<HingeJoint>();
        hinge.connectedBody = post;
        hinge.anchor = new Vector3(-0.66f, 0, 0);
        hinge.axis = Vector3.forward;
        hinge.useMotor = true;
        hinge.motor = new JointMotor { targetVelocity = 40f, force = 3f };

        GameObject lower = Make("Lower", PrimitiveType.Cube);
        lower.transform.SetParent(root.transform, false);
        lower.transform.localPosition = new Vector3(2f, 0, 0);
        lower.transform.localScale = new Vector3(1f, 0.2f, 0.2f);
        var lowerBody = lower.AddComponent<Rigidbody>();
        var joint = lower.AddComponent<ConfigurableJoint>();
        joint.connectedBody = upperBody;
        joint.anchor = new Vector3(-0.5f, 0, 0);
        joint.xMotion = joint.yMotion = joint.zMotion = ConfigurableJointMotion.Locked;
        joint.angularXMotion = joint.angularYMotion = ConfigurableJointMotion.Locked;
        joint.angularZMotion = ConfigurableJointMotion.Free;
        joint.angularXDrive = joint.angularYZDrive = new JointDrive { positionSpring = 5f, positionDamper = 0.2f, maximumForce = 100f };
        joint.targetRotation = Quaternion.Euler(0, 0, 30);

        Register(root, PendulumKind, "pendulum");
        return root;
    }

    /// <summary>A free-floating articulated arm: base, revolute shoulder with a position drive, revolute elbow.</summary>
    GameObject BuildArm()
    {
        GameObject root = Make("Arm", PrimitiveType.Cube);
        root.transform.position = new Vector3(3, 3, 0);
        root.transform.localScale = Vector3.one * 0.5f;
        var a = root.AddComponent<ArticulationBody>();
        a.mass = 5f;

        ArticulationBody Link(string name, Transform parent, Vector3 local, float target)
        {
            GameObject link = Make(name, PrimitiveType.Cube);
            link.transform.SetParent(parent, false);
            link.transform.localPosition = local;
            link.transform.localScale = new Vector3(1.6f, 0.3f, 0.3f);
            var body = link.AddComponent<ArticulationBody>();
            body.jointType = ArticulationJointType.RevoluteJoint;
            body.anchorPosition = new Vector3(-0.5f, 0, 0);
            body.anchorRotation = Quaternion.Euler(0, 90, 0); // revolve about z
            body.mass = 1f;
            body.xDrive = new ArticulationDrive { stiffness = 20f, damping = 1f, forceLimit = 100f, target = target, driveType = ArticulationDriveType.Target };
            return body;
        }

        ArticulationBody shoulder = Link("Shoulder", root.transform, new Vector3(1.6f, 0, 0), 60f);
        Link("Elbow", shoulder.transform, new Vector3(1f, 0, 0), -45f);
        Register(root, ArmKind, "arm");
        return root;
    }

    static void Run(SimulationLoop loop, int steps)
    {
        for (int i = 0; i < steps; i++)
            loop.Step(true);
    }

    struct Pose
    {
        public Vector3 lower, elbow;
        public Quaternion upper;
        public float shoulderAngle;

        public override string ToString() => $"lower {lower:F4}, upper {upper.eulerAngles:F2}, elbow {elbow:F4}, shoulder {shoulderAngle:F4} rad";
    }

    static Pose Measure()
    {
        Transform pendulum = SaveId.Find("pendulum").transform, arm = SaveId.Find("arm").transform;
        var positions = new List<float>();
        arm.GetComponent<ArticulationBody>().GetJointPositions(positions);
        return new Pose
        {
            lower = pendulum.Find("Lower").GetComponent<Rigidbody>().position,
            upper = pendulum.Find("Upper").GetComponent<Rigidbody>().rotation,
            elbow = arm.Find("Shoulder/Elbow").position,
            shoulderAngle = positions[positions.Count - 2],
        };
    }

    [UnityTest]
    public IEnumerator JointedBodiesContinueAfterLoad()
    {
        SimulationLoop loop = MakeLoop();
        SaveRegistry.Register(PendulumKind, BuildPendulum);
        SaveRegistry.Register(ArmKind, BuildArm);
        SaveRegistry.Build(ArmKind);
        SaveRegistry.Build(PendulumKind);
        yield return null;
        Run(loop, 60); // mid-swing, the arm falling and its drives pulling

        // Gameplay changes drives; the save must keep them.
        SaveId.Find("pendulum").transform.Find("Upper").GetComponent<HingeJoint>().motor = new JointMotor { targetVelocity = -25f, force = 4f };
        var targets = new List<float>();
        ArticulationBody armRoot = SaveId.Find("arm").GetComponent<ArticulationBody>();
        armRoot.GetDriveTargets(targets);
        targets[targets.Count - 2] = 20f * Mathf.Deg2Rad;
        armRoot.SetDriveTargets(targets);
        Run(loop, 5);

        byte[] save = GameSave.Capture(loop);
        const int steps = 200;
        Run(loop, steps);
        Pose straight = Measure();

        GameSave.Restore(loop, save);
        yield return null;
        Run(loop, steps);
        Pose first = Measure();

        GameSave.Restore(loop, save);
        yield return null;
        Run(loop, steps);
        Pose second = Measure();

        float pendulumDrift = Vector3.Distance(straight.lower, first.lower);
        float armDrift = Vector3.Distance(straight.elbow, first.elbow);
        Debug.Log($"Jointed bodies, {steps} steps after the save:\n  never saved: {straight}\n  loaded:      {first}\n  loaded again: {second}\n" +
                  $"  pendulum {pendulumDrift * 1000:F4} mm, arm {armDrift * 1000:F4} mm from the unsaved run");

        Assert.Less(pendulumDrift, 1e-3f, "the loaded pendulum ended elsewhere");
        Assert.Less(Quaternion.Angle(straight.upper, first.upper), 0.1f, "the hinge ended turned");
        Assert.Less(armDrift, 1e-3f, "the loaded arm ended elsewhere");
        Assert.AreEqual(straight.shoulderAngle, first.shoulderAngle, 1e-3f, "the shoulder drive target was lost");
        Assert.AreEqual(first.lower, second.lower, "two loads differ");
        Assert.AreEqual(first.elbow, second.elbow, "two loads differ");
    }

    [UnityTest]
    public IEnumerator OriginShiftAndFrameSwitchMoveArticulations()
    {
        const float radius = 36000f;
        GameObject moonObject = Make("Test Moon");
        moonObject.SetActive(false);
        moonObject.transform.position = new Vector3(0, -radius, 0);
        moonObject.AddComponent<Rigidbody>();
        var moon = moonObject.AddComponent<CelestialBody>();
        moon.bodyName = "Test Moon";
        moon.radius = radius;
        moon.skipGeneration = true;
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(moon, 1.62f);
        moonObject.SetActive(true);

        var controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        controller.SurfaceBody = moon;
        Physics.gravity = Vector3.zero;

        // An articulated arm and a plain rigidbody twin at its root, both moving.
        GameObject arm = BuildArm();
        GameObject twin = Make("Twin");
        twin.transform.SetPositionAndRotation(arm.transform.position, arm.transform.rotation);
        var twinBody = twin.AddComponent<Rigidbody>();
        yield return new WaitForFixedUpdate();
        var root = arm.GetComponent<ArticulationBody>();
        root.linearVelocity = twinBody.linearVelocity = new Vector3(1f, 0, 2f);
        root.angularVelocity = twinBody.angularVelocity = Vector3.zero;
        Transform elbow = arm.transform.Find("Shoulder/Elbow");
        Vector3 elbowOffset = elbow.position - arm.transform.position;
        var before = new List<float>();
        root.GetJointPositions(before);

        // The arm's drives may already have moved it a little: compare against where it was.
        Vector3 gap = arm.transform.position - twinBody.position;
        Vector3 velocityGap = root.linearVelocity - twinBody.linearVelocity;

        controller.ShiftOrigin(new Vector3(500f, 0, -300f));
        Assert.Less(Vector3.Distance(arm.transform.position - twinBody.position, gap), 1e-3f, "the shift moved the arm and the rigidbody differently");
        Assert.Less(Vector3.Distance(elbow.position - arm.transform.position, elbowOffset), 1e-3f, "the shift bent the arm");

        controller.SwitchFrame(ReferenceFrame.BodyFixed(moon, Vector3D.zero));
        Debug.Log($"After shift and switch: arm {arm.transform.position:F4} v {root.linearVelocity:F4}, twin {twinBody.position:F4} v {twinBody.linearVelocity:F4}");
        Assert.Less(Vector3.Distance(arm.transform.position - twinBody.position, gap), 1e-2f, "the frame switch moved the arm and the rigidbody differently");
        Assert.Less(Vector3.Distance(root.linearVelocity - twinBody.linearVelocity, velocityGap), 1e-3f, "the frame switch changed the arm's velocity differently");

        var after = new List<float>();
        root.GetJointPositions(after);
        CollectionAssert.AreEqual(before, after, "the joint coordinates changed");

        // And the physics step agrees: the root stays where TeleportRoot put it.
        Physics.Simulate(Step);
        Physics.Simulate(Step);
        Assert.Less(Vector3.Distance(arm.transform.position - twinBody.position, gap), 0.05f, "PhysX put the arm back");
    }
}
