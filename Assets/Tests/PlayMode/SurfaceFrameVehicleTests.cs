using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Stage 1.1 acceptance: a loaded vehicle drives on a Moon-sized sphere in the Moon-fixed
/// frame, under gravity toward the Moon's centre, across several origin shifts, and no wheel
/// leaves the ground.
/// </summary>
public class SurfaceFrameVehicleTests
{
    const float MoonRadius = 36000f;
    const float MoonGravity = 1.62f;
    const float WheelRadius = 0.4f;

    readonly List<GameObject> created = new();
    float fixedDeltaTime;

    /// <summary>Records whether its wheel touched the ground in the last physics step.</summary>
    class ContactProbe : MonoBehaviour
    {
        public Collider ground;
        public bool touched;
        void OnCollisionStay(Collision c) { if (c.collider == ground) touched = true; }
        void OnCollisionEnter(Collision c) { if (c.collider == ground) touched = true; }
    }

    [SetUp]
    public void SetUp() => fixedDeltaTime = Time.fixedDeltaTime;

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in created)
            if (go != null)
                Object.Destroy(go);
        created.Clear();
        GravityBody.Sources = null;
        Time.fixedDeltaTime = fixedDeltaTime;
    }

    GameObject Make(string name, PrimitiveType? primitive = null)
    {
        GameObject go = primitive.HasValue ? GameObject.CreatePrimitive(primitive.Value) : new GameObject(name);
        go.name = name;
        created.Add(go);
        return go;
    }

    CelestialBody MakeMoon()
    {
        GameObject go = Make("Test Moon");
        go.SetActive(false);
        go.transform.position = new Vector3(0, -MoonRadius, 0);
        go.AddComponent<Rigidbody>();
        CelestialBody moon = go.AddComponent<CelestialBody>();
        moon.bodyName = "Test Moon";
        moon.radius = MoonRadius;
        moon.skipGeneration = true;
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(moon, MoonGravity);
        go.SetActive(true);
        return moon;
    }

    Rigidbody MakeBox(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = Make(name, PrimitiveType.Cube);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        var rb = go.AddComponent<Rigidbody>();
        rb.mass = mass;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        go.AddComponent<GravityBody>();
        return rb;
    }

    /// <summary>Connect a joint at its body's centre, with anchors set from the current poses.</summary>
    static void Attach(Joint joint, Rigidbody to)
    {
        joint.autoConfigureConnectedAnchor = false;
        joint.anchor = Vector3.zero;
        joint.connectedBody = to;
        joint.connectedAnchor = to.transform.InverseTransformPoint(joint.transform.position);
    }

    [UnityTest]
    public IEnumerator LoadedVehicleKeepsWheelsOnGroundAcrossOriginShifts()
    {
        Time.fixedDeltaTime = 0.02f;
        CelestialBody moon = MakeMoon();
        // Local ground chunk pinned to the surface in double precision. The 36 km sphere
        // collider alone rounds contacts to about 4 mm and the wheels chatter on it.
        GameObject chunk = Make("Ground Chunk", PrimitiveType.Cube);
        chunk.transform.localScale = new Vector3(400f, 1f, 400f);
        var anchor = chunk.AddComponent<SurfaceAnchor>();
        anchor.body = moon;
        anchor.bodyPosition = new Vector3D(0, MoonRadius - 0.5, 0);
        anchor.Place();
        Collider ground = chunk.GetComponent<Collider>();
        GravityBody.Sources = new[] { moon };

        // Chassis, a 300 kg load on a fixed joint, four wheels on motor-driven hinges.
        Transform vehicle = Make("Test Vehicle").transform;
        vehicle.position = new Vector3(0, WheelRadius + 0.05f, 0);
        Rigidbody chassis = MakeBox("Chassis", vehicle, new Vector3(0, 0.45f, 0), new Vector3(2f, 0.3f, 3.6f), 500f);
        Rigidbody load = MakeBox("Load", vehicle, new Vector3(0, 0.9f, 0f), new Vector3(1.6f, 0.6f, 1.6f), 300f);
        Attach(load.gameObject.AddComponent<FixedJoint>(), chassis);

        var probes = new List<ContactProbe>();
        foreach (var (x, z) in new[] { (-1.2f, 1.3f), (1.2f, 1.3f), (-1.2f, -1.3f), (1.2f, -1.3f) })
        {
            GameObject wheel = Make("Wheel", PrimitiveType.Sphere);
            wheel.transform.SetParent(vehicle, false);
            wheel.transform.localPosition = new Vector3(x, 0, z);
            wheel.transform.localScale = Vector3.one * (2 * WheelRadius);
            var rb = wheel.AddComponent<Rigidbody>();
            rb.mass = 25f;
            rb.maxAngularVelocity = 50f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            wheel.AddComponent<GravityBody>();

            var hinge = wheel.AddComponent<HingeJoint>();
            hinge.axis = Vector3.right;
            Attach(hinge, chassis);
            hinge.useMotor = true;
            // Torque under the traction limit (friction 0.6 x 380 N x 0.4 m): more lifts the
            // front wheels in lunar gravity, which is real physics, not a frame error.
            hinge.motor = new JointMotor { targetVelocity = 500f, force = 60f, freeSpin = false };

            var probe = wheel.AddComponent<ContactProbe>();
            probe.ground = ground;
            probes.Add(probe);
        }

        var controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        controller.Reference = chassis.transform;
        controller.SurfaceBody = moon;
        controller.ShiftThreshold = 5f;

        // Settle on the wheels, then drive.
        for (int i = 0; i < 100; i++)
            yield return new WaitForFixedUpdate();
        Assert.IsTrue(SceneFrame.Current.IsBodyFixed, "scene did not switch to the Moon-fixed frame");
        foreach (var probe in probes)
            Assert.IsTrue(probe.touched, $"{probe.name} not on the ground after settling");

        int startShifts = controller.TotalShifts;
        Vector3D startWorld = SceneFrame.Current.SceneToWorld(new Vector3D(chassis.position));
        float maxSpeedJump = 0f, maxShiftJump = 0f;
        int shiftsSeen = controller.TotalShifts;
        float lastSpeed = chassis.linearVelocity.magnitude;
        int steps = 0, lostContacts = 0;
        float maxGap = 0f;
        var lost = new List<string>();

        while (steps < 1000)
        {
            foreach (var probe in probes)
                probe.touched = false;
            yield return new WaitForFixedUpdate();
            steps++;

            foreach (var probe in probes)
            {
                float gap = (probe.transform.position - moon.transform.position).magnitude - MoonRadius - WheelRadius;
                maxGap = Mathf.Max(maxGap, gap);
                if (!probe.touched)
                {
                    lostContacts++;
                    if (lost.Count < 10)
                        lost.Add($"{probe.name} at step {steps}, shifts {controller.TotalShifts - startShifts}");
                }
            }
            float speed = chassis.linearVelocity.magnitude;
            float jump = Mathf.Abs(speed - lastSpeed);
            if (controller.TotalShifts != shiftsSeen)
                maxShiftJump = Mathf.Max(maxShiftJump, jump);
            else
                maxSpeedJump = Mathf.Max(maxSpeedJump, jump);
            shiftsSeen = controller.TotalShifts;
            lastSpeed = speed;
        }

        double travelled = (SceneFrame.Current.SceneToWorld(new Vector3D(chassis.position)) - startWorld).magnitude;
        Debug.Log($"Drove {travelled:F1} m in {steps} steps, {controller.TotalShifts - startShifts} shifts, speed {lastSpeed:F2} m/s, largest speed change per step {maxSpeedJump:F3} m/s ({maxShiftJump:F3} at shifts), chassis gravity {chassis.GetComponent<GravityBody>().Acceleration.magnitude:F3}");

        Assert.AreEqual(0, lostContacts, $"wheels left the ground (largest gap {maxGap * 1000:F1} mm): " + string.Join("; ", lost));
        Assert.Greater(controller.TotalShifts - startShifts, 2, "the vehicle crossed too few shift boundaries");
        // A shift is a pure translation: the speed changes no more than on an ordinary step.
        Assert.LessOrEqual(maxShiftJump, maxSpeedJump + 1e-3f, "speed jumped at a shift");
        Assert.AreEqual(MoonGravity, chassis.GetComponent<GravityBody>().Acceleration.magnitude, 0.01f);
    }
}
