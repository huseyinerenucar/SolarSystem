using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Stage 1.7 acceptance: a craft with an off-centre payload lifts off a pad on a spinning,
/// moving Moon, flies into a circular orbit, coasts three hours on the double-precision rails
/// in fast-forward, then brakes and lands on another pad. On the way the scene goes from the
/// Moon-fixed frame to the Moon-centred orbit frame and back, with origin shifts throughout.
/// Every step's change of world velocity is checked against gravity plus thrust, so a frame
/// switch, shift or rails hand-off that moves or kicks the craft shows up as a residual.
/// </summary>
public class OrbitTransferTests
{
    const double MoonRadius = 36196;
    const float MoonGravity = 1.62f;
    // Fast enough that the frame's turning matters (about 72 m/s at the surface, centrifugal
    // 9 % of gravity); the real Moon turns about 100 times slower.
    const double MoonSpin = 0.002;
    const float Step = 0.02f;
    const double OrbitAltitude = 6000;
    const double CoastSeconds = 3 * 3600;
    const double MaxThrust = 8;

    readonly List<GameObject> created = new();

    class ContactProbe : MonoBehaviour
    {
        public bool touched;
        void OnCollisionStay(Collision c) => touched = true;
        void OnCollisionEnter(Collision c) => touched = true;
    }

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in created)
            if (go != null)
                Object.Destroy(go);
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

    SurfaceAnchor MakePad(string name, CelestialBody moon, Vector3D up, float size)
    {
        const float thickness = 20f;
        GameObject pad = Make(name, PrimitiveType.Cube);
        pad.transform.localScale = new Vector3(size, thickness, size);
        Object.Destroy(pad.GetComponent<MeshRenderer>());
        var anchor = pad.AddComponent<SurfaceAnchor>();
        anchor.body = moon;
        anchor.bodyPosition = up * (MoonRadius - thickness / 2);
        anchor.bodyRotation = QuaternionD.FromToRotation(Vector3D.up, up).ToQuaternion();
        anchor.Place();
        return anchor;
    }

    static void AddPart(Transform parent, string name, Vector3 position, Vector3 size, float mass, PrimitiveType shape, List<GameObject> created)
    {
        GameObject go = GameObject.CreatePrimitive(shape);
        go.name = name;
        created.Add(go);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        go.AddComponent<PartMass>().mass = mass;
    }

    [UnityTest]
    public IEnumerator CraftCarriesPayloadFromSurfaceToOrbitAndBack()
    {
        SceneFrame.Reset();

        // A Moon that spins about z (so the pad on +y is on its equator) and drifts.
        GameObject moonObject = Make("Test Moon");
        moonObject.SetActive(false);
        moonObject.transform.position = new Vector3(0, -(float)MoonRadius, 0);
        moonObject.AddComponent<Rigidbody>();
        CelestialBody moon = moonObject.AddComponent<CelestialBody>();
        moon.bodyName = "Test Moon";
        moon.radius = (float)MoonRadius;
        moon.skipGeneration = true;
        moon.initialVelocityVector = new Vector3D(300, 0, 120);
        moon.initialRotationVector = new Vector3D(0, 0, MoonSpin * Mathf.Rad2Deg);
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(moon, MoonGravity);
        moonObject.SetActive(true);
        GravityBody.Sources = new[] { moon };
        double gm = StaticVariables.gravitationalConstant * moon.mass;

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        NBodySimulation nBody = loopObject.AddComponent<NBodySimulation>();
        SimulationLoop loop = loopObject.AddComponent<SimulationLoop>();
        var controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        controller.SurfaceBody = moon;
        loop.NBody = nBody;
        loop.FloatingOrigin = controller;
        loopObject.SetActive(true);
        loop.PhysicsStep = Step;
        loop.Clock.Pause();

        // Start in the Moon-fixed frame with the origin on the pad, so the craft is built at
        // rest on the turning ground.
        controller.SwitchFrame(ReferenceFrame.BodyFixed(moon, new Vector3D(0, MoonRadius, 0)));
        MakePad("Launch Pad", moon, Vector3D.up, 60f);

        // Craft: one rigidbody, hull, four feet and an off-centre payload as child colliders.
        GameObject craftObject = Make("Craft");
        craftObject.transform.position = new Vector3(0, 0.02f, 0);
        var rb = craftObject.AddComponent<Rigidbody>();
        rb.interpolation = RigidbodyInterpolation.None;
        rb.maxAngularVelocity = 5f;
        craftObject.AddComponent<GravityBody>();
        var probe = craftObject.AddComponent<ContactProbe>();
        AddPart(craftObject.transform, "Hull", new Vector3(0, 1.4f, 0), new Vector3(2.4f, 2f, 2.4f), 1500f, PrimitiveType.Cube, created);
        Transform payload = null;
        AddPart(craftObject.transform, "Payload", new Vector3(0.5f, 2.8f, 0.3f), new Vector3(1f, 0.8f, 1f), 800f, PrimitiveType.Cube, created);
        payload = craftObject.transform.Find("Payload");
        foreach (var (x, z) in new[] { (-1.3f, -1.3f), (1.3f, -1.3f), (-1.3f, 1.3f), (1.3f, 1.3f) })
            AddPart(craftObject.transform, "Foot", new Vector3(x, 0.2f, z), Vector3.one * 0.4f, 25f, PrimitiveType.Sphere, created);
        PartMass.Recompute(rb);
        Vector3 payloadSeat = payload.localPosition;
        Assert.AreEqual(2400f, rb.mass, 0.01f, "the payload is not in the craft's mass");
        Assert.Greater(rb.centerOfMass.x, 0.1f, "the payload should put the centre of mass off the axis");

        var rails = craftObject.AddComponent<OrbitRails>();
        rails.body = moon;
        controller.Reference = craftObject.transform;
        controller.ShiftThreshold = 1000f;

        // ---- Flight state, guidance and checks ------------------------------------------

        string phase = "settle";
        Vector3D thrustWorld = Vector3D.zero;
        bool eventThisStep = false;
        SceneFrame.Changed += OnFrameChanged;
        void OnFrameChanged(ReferenceFrame a, ReferenceFrame b) => eventThisStep = true;
        rails.Changed += (r, on) => eventThisStep = true;

        Vector3D padCentre = Vector3D.up, padUp = Vector3D.up;
        bool contactLastStep = false;
        SurfaceAnchor landingPad = null;

        (Vector3D x, Vector3D v) State()
        {
            if (rails.OnRails)
                return (rails.WorldPosition, rails.WorldVelocity);
            ReferenceFrame f = SceneFrame.Current;
            var c = new Vector3D(rb.worldCenterOfMass);
            return (f.SceneToWorld(c), f.SceneToWorldVelocity(c, new Vector3D(rb.linearVelocity)));
        }

        Vector3D Gravity(Vector3D relative) => relative * (-gm / System.Math.Pow(relative.magnitude, 3));

        void Steer(Vector3D up)
        {
            // Attitude hold: craft up along the local vertical, turning with the Moon.
            ReferenceFrame f = SceneFrame.Current;
            Vector3D craftUp = f.SceneToWorldDirection(new Vector3D(rb.transform.up));
            Vector3D omega = f.SceneToWorldDirection(new Vector3D(rb.angularVelocity)) + f.angularVelocity;
            Vector3D accel = Vector3D.Cross(craftUp, up) * 1.0 + (moon.worldAngularVelocity - omega) * 2.0;
            rb.AddTorque(f.WorldToSceneDirection(accel).ToVector3(), ForceMode.Acceleration);
        }

        void Thrust(Vector3D wanted)
        {
            if (wanted.magnitude > MaxThrust)
                wanted = wanted * (MaxThrust / wanted.magnitude);
            thrustWorld = wanted;
            rb.AddForce(SceneFrame.Current.WorldToSceneDirection(wanted).ToVector3(), ForceMode.Acceleration);
            rails.NotifyThrust();
        }

        void Guide(float dt)
        {
            thrustWorld = Vector3D.zero;
            if (rails.OnRails || rb.isKinematic)
                return;
            var (x, v) = State();
            Vector3D r = x - moon.worldPosition;
            Vector3D up = r.normalized;
            Vector3D vRel = v - moon.worldVelocity;
            Vector3D omega = moon.worldAngularVelocity;
            double altitude = r.magnitude - MoonRadius;
            switch (phase)
            {
                case "ascent":
                {
                    Steer(up);
                    Vector3D east = Vector3D.Cross(omega, r).normalized;
                    double climb = System.Math.Clamp((OrbitAltitude - altitude) / 25, 0, 40);
                    Vector3D target = up * climb + east * System.Math.Sqrt(gm / r.magnitude);
                    if (altitude > OrbitAltitude - 100 && (target - vRel).magnitude < 0.2)
                    {
                        phase = "coast";
                        return;
                    }
                    // The target turns with the craft: its rate of change is the centripetal
                    // acceleration of the circular speed, which gravity supplies.
                    double circular = System.Math.Sqrt(gm / r.magnitude);
                    Vector3D turn = up * (-circular * circular / r.magnitude);
                    Thrust((target - vRel) / 5 + turn - Gravity(r));
                    break;
                }
                case "descent":
                {
                    Steer(up);
                    Vector3D surfaceVelocity = vRel - Vector3D.Cross(omega, r);
                    Vector3D padWorld = moon.worldPosition + moon.worldRotation * padCentre;
                    Vector3D normal = moon.worldRotation * padUp;
                    double height = Vector3D.Dot(x - padWorld, normal) - 0.2;
                    if (contactLastStep)
                    {
                        phase = "landed";
                        return;
                    }
                    Vector3D target = normal * -System.Math.Clamp(height * 0.05, 0.8, 30);
                    Vector3D wanted = (target - surfaceVelocity) / 4 + Vector3D.Cross(omega, vRel) - Gravity(r);
                    Thrust(wanted);
                    break;
                }
            }
        }

        // Per-step world velocity residual: change of velocity minus gravity and thrust.
        bool sampling = false, measuring = true;
        Vector3D lastX = Vector3D.zero, lastV = Vector3D.zero;
        double worstOrdinary = 0, worstEvent = 0, worstPosition = 0;
        int events = 0;
        string worstEventWhere = "", worstPositionWhere = "";

        void Sample(float dt)
        {
            var (x, v) = State();
            if (sampling && measuring && (phase == "ascent" || phase == "coast" || phase == "descent") && !probe.touched)
            {
                // PhysX applies this step's thrust and the gravity at the step's start position.
                Vector3D expected = (Gravity(lastX - MoonCentreAtSample) + thrustWorld) * dt;
                double residual = ((v - lastV) - expected).magnitude;
                double positionResidual = ((x - lastX) - v * dt).magnitude;
                if (positionResidual > worstPosition)
                {
                    worstPosition = positionResidual;
                    worstPositionWhere = $"{phase}, event {eventThisStep}, rails {rails.OnRails}, step {loop.Clock.Time / Step:F0}";
                }
                if (eventThisStep)
                {
                    events++;
                    if (residual > worstEvent)
                    {
                        worstEvent = residual;
                        worstEventWhere = $"{phase}, {(SceneFrame.Current.IsBodyFixed ? "fixed" : SceneFrame.Current.IsBodyCentred ? "centred" : "inertial")}, rails {rails.OnRails}";
                    }
                }
                else
                    worstOrdinary = System.Math.Max(worstOrdinary, residual);
            }
            lastX = x;
            lastV = v;
            MoonCentreAtSample = moon.worldPosition;
            sampling = true;
            eventThisStep = false;
            contactLastStep = probe.touched;
            probe.touched = false;
        }

        loop.BeforePhysicsStep += Guide;
        loop.AfterPhysicsStep += Sample;
        try
        {
            // Settle on the pad.
            for (int i = 0; i < 100; i++)
                loop.Step(true);
            Assert.IsTrue(SceneFrame.Current.IsBodyFixed, "not in the Moon-fixed frame on the pad");
            Assert.IsFalse(rails.OnRails, "the craft went onto the rails on the pad");

            // Ascent to a circular orbit at 6 km.
            phase = "ascent";
            int steps = 0;
            while (phase == "ascent" && steps < 40000)
            {
                loop.Step(true);
                steps++;
            }
            Assert.AreEqual("coast", phase, $"no orbit insertion after {steps} steps");
            Assert.IsTrue(SceneFrame.Current.IsBodyCentred, "the orbit is not flown in the Moon-centred frame");
            Debug.Log($"Orbit insertion after {steps * Step:F0} s, {controller.TotalSwitches} switches, {controller.TotalShifts} shifts");

            // Coast until the rails take the craft.
            steps = 0;
            while (!rails.OnRails && steps < 500)
            {
                loop.Step(true);
                steps++;
            }
            Assert.IsTrue(rails.OnRails, "the coasting craft did not go onto the rails");

            // Save on the rails, coast, load and coast again: the same orbit, bit for bit.
            SaveId craftId = craftObject.AddComponent<SaveId>();
            craftId.id = "craft";
            craftId.Register();
            var savedAt = new System.DateTime(2026, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);
            measuring = false;
            byte[] railSave = GameSave.Capture(loop, savedUtc: savedAt);
            long railSaveSteps = rails.RailSteps;
            for (int i = 0; i < 100; i++)
                loop.Step(true);
            Vector3D coastR = rails.WorldPosition - moon.worldPosition, coastV = rails.WorldVelocity - moon.worldVelocity;
            long coastSteps = rails.RailSteps - railSaveSteps;
            GameSave.Restore(loop, railSave);
            long loadSteps = rails.RailSteps; // a diagnostic counter, not saved
            Assert.IsTrue(rails.OnRails, "the load took the craft off the rails");
            Assert.IsTrue(rb.isKinematic, "a craft loaded on the rails must stay kinematic");
            CollectionAssert.AreEqual(railSave, GameSave.Capture(loop, savedUtc: savedAt), "the loaded game saves differently");
            for (int i = 0; i < 100; i++)
                loop.Step(true);
            Assert.AreEqual(coastSteps, rails.RailSteps - loadSteps, "the loaded craft did not stay on the rails");
            Vector3D againR = rails.WorldPosition - moon.worldPosition, againV = rails.WorldVelocity - moon.worldVelocity;
            Assert.AreEqual(0.0, (againR - coastR).magnitude, 1e-9, "the loaded orbit drifted");
            Assert.AreEqual(0.0, (againV - coastV).magnitude, 1e-12, "the loaded orbit's velocity drifted");
            measuring = true;

            Vector3D railR0 = rails.WorldPosition - moon.worldPosition, railV0 = rails.WorldVelocity - moon.worldVelocity;
            long railStart = rails.RailSteps;

            // Three hours of fast-forward, stopped by the scheduled deorbit burn.
            double deorbitTime = loop.Clock.Time + CoastSeconds;
            // An event fires on the first step boundary at or after its time.
            loop.Clock.Schedule("Deorbit burn", deorbitTime - Step / 2.0);
            loop.Clock.FastForwardRate = 100000;
            loop.Clock.SetMode(ClockMode.FastForward);
            // Full steps are thousands of orbit steps apart in fast-forward: no per-step check.
            measuring = false;
            long fullBefore = loop.Timings.steps;
            float realStart = Time.realtimeSinceStartup;
            int frames = 0;
            while (loop.Clock.Mode == ClockMode.FastForward && frames < 100000)
            {
                loop.Advance(0.05);
                if (++frames % 20 == 0)
                    yield return null;
            }
            float realSeconds = Time.realtimeSinceStartup - realStart;
            Assert.AreNotEqual(ClockMode.FastForward, loop.Clock.Mode, "fast-forward did not stop");
            Assert.AreEqual(deorbitTime, loop.Clock.Time, 1e-6, "fast-forward did not stop on the burn's step");
            Assert.IsTrue(rails.OnRails);
            // The samples' last step is somewhere in the fast-forward: start again from here.
            sampling = false;
            measuring = true;
            loop.Step(true);
            long railSteps = rails.RailSteps - railStart;
            long fullSteps = loop.Timings.steps - fullBefore;
            Debug.Log($"Coasted {railSteps * Step / 3600:F2} h on the rails in {realSeconds:F2} s real time, {frames} frames, {fullSteps} full steps");

            // Independent reference: the same two-body orbit by RK4 at a quarter step.
            Vector3D rr = railR0, rv = railV0;
            double h = loop.Clock.Step / 4;
            for (long i = 0; i < railSteps * 4; i++)
            {
                Vector3D k1v = Gravity(rr), k1r = rv;
                Vector3D k2v = Gravity(rr + k1r * (h / 2)), k2r = rv + k1v * (h / 2);
                Vector3D k3v = Gravity(rr + k2r * (h / 2)), k3r = rv + k2v * (h / 2);
                Vector3D k4v = Gravity(rr + k3r * h), k4r = rv + k3v * h;
                rr += (k1r + 2 * k2r + 2 * k3r + k4r) * (h / 6);
                rv += (k1v + 2 * k2v + 2 * k3v + k4v) * (h / 6);
            }
            double railPositionError = ((rails.WorldPosition - moon.worldPosition) - rr).magnitude;
            double railVelocityError = ((rails.WorldVelocity - moon.worldVelocity) - rv).magnitude;
            Debug.Log($"Rails vs RK4 after {railSteps} steps: {railPositionError * 1000:F2} mm, {railVelocityError * 1000:F4} mm/s");

            // Deorbit: a landing pad under the craft, off the rails, brake and land.
            Vector3D below = (moon.worldRotation.inverse * (rails.WorldPosition - moon.worldPosition)).normalized;
            padUp = below;
            padCentre = below * MoonRadius;
            landingPad = MakePad("Landing Pad", moon, below, 30000f);
            rails.Release();
            phase = "descent";
            steps = 0;
            while (phase == "descent" && steps < 40000)
            {
                loop.Step(true);
                steps++;
            }
            Assert.AreEqual("landed", phase, $"no touchdown after {steps} steps");
            Debug.Log($"Touchdown after {steps * Step:F0} s of descent");

            // Engines off: it must rest on the pad, upright, turning with the Moon.
            for (int i = 0; i < 300; i++)
                loop.Step(true);
            var (fx, fv) = State();
            Vector3D surfaceSpeed = fv - moon.worldVelocity - Vector3D.Cross(moon.worldAngularVelocity, fx - moon.worldPosition);
            Vector3D craftUp = SceneFrame.Current.SceneToWorldDirection(new Vector3D(rb.transform.up));
            double upright = Vector3D.Dot(craftUp, (fx - moon.worldPosition).normalized);

            Debug.Log($"Velocity residual per step: ordinary {worstOrdinary * 1000:F4} mm/s, at {events} frame events {worstEvent * 1000:F4} mm/s ({worstEventWhere}); " +
                      $"position residual {worstPosition * 1000:F3} mm ({worstPositionWhere}); {controller.TotalSwitches} switches, {controller.TotalShifts} shifts; " +
                      $"rails {rails.Engagements} on, {rails.Releases} off; landed at {surfaceSpeed.magnitude * 1000:F1} mm/s, upright {upright:F5}");

            Assert.Less(railPositionError, 0.1, "rails drifted from the reference orbit");
            Assert.Less(railVelocityError, 1e-3, "rails velocity drifted from the reference orbit");
            Assert.GreaterOrEqual(controller.TotalSwitches, 3, "expected the switches fixed, centred, fixed");
            Assert.Greater(controller.TotalShifts, 10, "too few origin shifts");
            Assert.AreEqual(1, rails.Engagements);
            Assert.AreEqual(1, rails.Releases);
            Assert.Less(worstEvent, 1e-3, "a frame switch, shift or rails hand-off kicked the craft");
            Assert.Less(worstOrdinary, 1e-3, "a step's velocity change does not match gravity and thrust");
            Assert.Less(worstPosition, 1e-3, "a step moved the craft by more than its velocity");
            Assert.IsTrue(SceneFrame.Current.IsBodyFixed, "not back in the Moon-fixed frame after landing");
            Assert.Less(surfaceSpeed.magnitude, 0.05, "the craft does not rest on the pad");
            Assert.Greater(upright, 0.99, "the craft is not upright");
            Assert.AreEqual(payloadSeat, payload.localPosition, "the payload moved in its seat");
            Assert.AreEqual(craftObject.transform, payload.parent);
        }
        finally
        {
            loop.BeforePhysicsStep -= Guide;
            loop.AfterPhysicsStep -= Sample;
            SceneFrame.Changed -= OnFrameChanged;
        }
    }

    Vector3D MoonCentreAtSample;
}
