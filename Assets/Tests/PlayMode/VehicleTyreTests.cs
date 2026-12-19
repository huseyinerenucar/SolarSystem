using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 3.2 acceptance on the stage 1.4 rig: spinning wheels, regolith (compaction
/// resistance, traction limit, wheelspin), parking on regolith slopes without the sleep rule,
/// convergence in step and wheel inertia, and tipping on a side slope.
/// </summary>
public partial class VehicleStabilityTests
{
    SuspensionVehicle MakeRegolithVehicle(Rig rig, float yaw = 0f, Vector3 loadOffset = default)
    {
        SuspensionVehicle vehicle = MakeVehicle(rig, loadOffset, yaw);
        vehicle.defaultSoil = Soil.LunarRegolith;
        vehicle.RefreshSoil();
        return vehicle;
    }

    static float Resistance(SuspensionVehicle v)
    {
        float sum = 0f;
        foreach (var w in v.wheels)
            if (w.Grounded)
                sum += v.defaultSoil.RollingResistance(w.Load, v.wheelWidth, 2f * v.wheelRadius, v.tyrePressure);
        return sum;
    }

    static float MeanSlip(SuspensionVehicle v)
    {
        float sum = 0f;
        foreach (var w in v.wheels)
            sum += w.SlipRatio(v.wheelRadius);
        return sum / v.wheels.Length;
    }

    static float Forward(Rigidbody rb) => Vector3.Dot(rb.linearVelocity, rb.transform.forward);

    [UnityTest]
    public IEnumerator CoastsDownByCompactionResistance()
    {
        Rig rig = BuildWorld();
        SuspensionVehicle vehicle = MakeRegolithVehicle(rig);
        yield return null;
        Run(rig, 100);
        DriveTo(rig, vehicle, 3f);

        Rigidbody rb = vehicle.Body;
        float v0 = Forward(rb), resistance = 0f, maxSlip = 0f;
        const int steps = 100;
        for (int i = 0; i < steps; i++)
        {
            rig.loop.Step(true);
            resistance += Resistance(vehicle) / steps;
            maxSlip = Mathf.Max(maxSlip, Mathf.Abs(MeanSlip(vehicle)));
            foreach (var w in vehicle.wheels)
                Assert.IsFalse(w.Sliding, "a coasting tyre slid");
        }
        float deceleration = (v0 - Forward(rb)) / (steps * Step);
        // The wheels' spin slows with the body: their inertia adds 4 I / r² to the mass.
        float expected = resistance / (rb.mass + 4f * vehicle.wheelInertia / (vehicle.wheelRadius * vehicle.wheelRadius));
        Debug.Log($"Coast on regolith from {v0:F2} m/s: deceleration {deceleration:F4} m/s² (compaction {expected:F4}, " +
                  $"{resistance / (rb.mass * MoonGravity):P1} of the weight), sinkage {vehicle.wheels[0].Sinkage * 1000:F1} mm, max slip {maxSlip:F4}");

        Assert.AreEqual(expected, deceleration, expected * 0.1f, "coast-down is not the compaction resistance");
        Assert.Less(maxSlip, 0.01f, "coasting wheels do not roll with the ground");
    }

    [UnityTest]
    public IEnumerator WheelspinLimitsTractionOnRegolith()
    {
        // Under the traction limit the wheels roll; far over it they spin and the vehicle
        // accelerates at what the sheared soil gives, whatever the motors' torque.
        foreach (var (drive, spins) in new[] { (100f, false), (1000f, true) })
        {
            Rig rig = BuildWorld();
            SuspensionVehicle vehicle = MakeRegolithVehicle(rig);
            vehicle.driveForce = drive;
            yield return null;
            Run(rig, 100);

            Rigidbody rb = vehicle.Body;
            vehicle.throttle = 1f;
            Run(rig, 50);
            float v1 = Forward(rb), limit = 0f, resistance = 0f;
            const int steps = 50;
            for (int i = 0; i < steps; i++)
            {
                rig.loop.Step(true);
                foreach (var w in vehicle.wheels)
                    limit += w.TractionLimit / steps;
                resistance += Resistance(vehicle) / steps;
            }
            float acceleration = (Forward(rb) - v1) / (steps * Step);
            float slip = MeanSlip(vehicle);
            bool sliding = vehicle.wheels[0].Sliding;
            Debug.Log($"Drive {drive} N a wheel on regolith: acceleration {acceleration:F3} m/s², slip {slip:F3}, sliding {sliding}, " +
                      $"traction limit {limit:F0} N, compaction {resistance:F0} N, speed {Forward(rb):F2} m/s");

            if (spins)
            {
                Assert.IsTrue(sliding, "an overdriven tyre did not slide");
                Assert.Greater(slip, 0.2f, "an overdriven wheel did not spin");
                Assert.Less(acceleration, (limit - resistance) / rb.mass * 1.05f, "more traction than the soil gives");
                Assert.Greater(acceleration, (limit - resistance) / rb.mass * 0.8f, "much less traction than the soil gives");
            }
            else
            {
                Assert.IsFalse(sliding, "a tyre under its traction limit slid");
                Assert.Less(Mathf.Abs(slip), 0.02f, "a wheel under its traction limit slipped");
                float inertia = 4f * vehicle.wheelInertia / (vehicle.wheelRadius * vehicle.wheelRadius);
                // Drive at this speed: the motors' torque falls linearly to topSpeed.
                float speed = 0.5f * (v1 + Forward(rb));
                float push = 4f * drive * (1f - speed / vehicle.topSpeed);
                Assert.AreEqual((push - resistance) / (rb.mass + inertia), acceleration, 0.03f, "rolling acceleration");
            }
            DestroyAll();
        }
    }

    [UnityTest]
    public IEnumerator BrakeLocksTheWheels()
    {
        Rig rig = BuildWorld();
        SuspensionVehicle vehicle = MakeVehicle(rig);
        yield return null;
        Run(rig, 100);
        DriveTo(rig, vehicle, 6f);
        foreach (var w in vehicle.wheels)
            Assert.AreEqual(6f / vehicle.wheelRadius, w.Spin, 0.3f, "wheels do not roll at the vehicle's speed");

        vehicle.brake = 1f;
        Run(rig, 20);
        foreach (var w in vehicle.wheels)
        {
            Assert.AreEqual(0f, w.Spin, "a braked wheel turns");
            Assert.IsTrue(w.Sliding, "a locked tyre does not slide");
            Assert.AreEqual(-1f, w.SlipRatio(vehicle.wheelRadius), 1e-4f);
        }

        // Release the brake while still moving: the wheels spin up to the ground speed again.
        vehicle.brake = 0f;
        Run(rig, 25);
        Rigidbody rb = vehicle.Body;
        Debug.Log($"Brake released at {Forward(rb):F2} m/s: spin {vehicle.wheels[0].Spin:F2} rad/s, slip {MeanSlip(vehicle):F4}");
        Assert.Greater(Forward(rb), 1f);
        Assert.Less(Mathf.Abs(MeanSlip(vehicle)), 0.01f, "the wheels did not roll again");
    }

    [UnityTest]
    public IEnumerator ParkedOnRegolithHoldsWithoutSleeping()
    {
        // Shear holds to tan 35° = 0.70; facing uphill, the ruts' compaction resistance adds
        // 0.12 (0.82, 39°). Side-on it does not, and the downhill shift of the load leaves the
        // uphill tyres near their limit: a tyre that slips drops to the residual 30°, so side-on
        // the margin is taken below 30°. 37° side-on and 42° (0.90) facing uphill slide.
        foreach (var (slope, yaw, holds) in new[] { (25f, 0f, true), (25f, 90f, true), (33f, 0f, true), (28f, 90f, true), (37f, 90f, false), (42f, 0f, false) })
        {
            Rig rig = BuildWorld(slope);
            SuspensionVehicle vehicle = MakeRegolithVehicle(rig, yaw);
            vehicle.parkingBrake = true;
            vehicle.sleepSteps = int.MaxValue; // measure creep, not the sleep rule
            yield return null;
            Run(rig, 150);

            Rigidbody rb = vehicle.Body;
            Vector3D start = World(rb);
            for (int i = 0; i < 3000; i++)
            {
                rig.loop.Step(true);
                if (!holds && (World(rb) - start).magnitude > 5)
                    break;
            }
            float moved = (float)(World(rb) - start).magnitude;
            Debug.Log($"Parked on regolith {slope}° (yaw {yaw}°), awake: moved {moved * 1000:F2} mm, asleep {rb.IsSleeping()}, " +
                      $"sinkage {vehicle.wheels[0].Sinkage * 1000:F1} mm");
            Assert.IsFalse(rb.IsSleeping());
            if (holds)
                Assert.Less(moved, 0.01f, $"the vehicle crept on {slope}° at yaw {yaw}°");
            else
                Assert.Greater(moved, 1f, $"the vehicle held on {slope}°, steeper than the soil's friction angle");
            DestroyAll();
        }
    }

    [UnityTest]
    public IEnumerator CompactionHoldsAnUnbrakedRoverOnAGentleSlope()
    {
        // Compaction resistance is 11.7 % of the load: tan 4° = 0.07 holds, tan 12° = 0.21 rolls.
        foreach (var (slope, holds) in new[] { (4f, true), (12f, false) })
        {
            Rig rig = BuildWorld(slope);
            SuspensionVehicle vehicle = MakeRegolithVehicle(rig, 180f); // facing downhill
            vehicle.sleepSteps = int.MaxValue;
            yield return null;
            Run(rig, 150);

            Rigidbody rb = vehicle.Body;
            Vector3D start = World(rb);
            float maxSlip = 0f;
            for (int i = 0; i < 1000; i++)
            {
                rig.loop.Step(true);
                if (Forward(rb) > 0.3f)
                    maxSlip = Mathf.Max(maxSlip, Mathf.Abs(MeanSlip(vehicle)));
            }
            float moved = (float)(World(rb) - start).magnitude;
            Debug.Log($"Unbraked on regolith {slope}°: moved {moved * 1000:F1} mm in 20 s, speed {Forward(rb):F2} m/s, max slip {maxSlip:F4}");
            if (holds)
                Assert.Less(moved, 0.01f, $"compaction resistance did not hold the rover on {slope}°");
            else
            {
                Assert.Greater(moved, 1f, $"the rover did not roll down {slope}°");
                Assert.Less(maxSlip, 0.01f, "the rover slid instead of rolling");
            }
            DestroyAll();
        }
    }

    [UnityTest]
    public IEnumerator ConvergesInStepAndWheelInertia()
    {
        // Speed after 3 s from rest on regolith, rolling (100 N a wheel) and spinning (1000 N),
        // at 20 ms and 10 ms steps and wheel inertia from 0.1 to 2 kg·m².
        foreach (float drive in new[] { 100f, 1000f })
        {
            float reference = 0f, referenceMass = 0f;
            foreach (var (step, inertia) in new[] { (0.02f, 0.5f), (0.01f, 0.5f), (0.02f, 0.1f), (0.02f, 2f) })
            {
                Rig rig = BuildWorld();
                rig.loop.PhysicsStep = step;
                SuspensionVehicle vehicle = MakeRegolithVehicle(rig);
                vehicle.driveForce = drive;
                vehicle.wheelInertia = inertia;
                yield return null;
                Run(rig, Mathf.RoundToInt(2f / step));
                vehicle.throttle = 1f;
                Run(rig, Mathf.RoundToInt(3f / step));
                Rigidbody rb = vehicle.Body;
                float speed = Forward(rb);
                float mass = rb.mass + 4f * inertia / (vehicle.wheelRadius * vehicle.wheelRadius);
                if (reference == 0f)
                {
                    reference = speed;
                    referenceMass = mass;
                }
                // Rolling, the wheels' inertia adds to the mass; spinning, the soil sets the pace.
                float expected = drive < 500f ? reference * referenceMass / mass : reference;
                Debug.Log($"Drive {drive} N, step {step * 1000:F0} ms, wheel inertia {inertia} kg·m²: {speed:F3} m/s after 3 s " +
                          $"(expected {expected:F3}), slip {MeanSlip(vehicle):F3}");
                Assert.AreEqual(expected, speed, expected * 0.05f, $"step {step} s, inertia {inertia}");
                DestroyAll();
            }
        }
    }

    [UnityTest]
    public IEnumerator TipsOverPastItsStaticTipAngle()
    {
        // A tall rover (the 300 kg load 1.5 m higher) on stiff springs and grippy ground, so it
        // tips before it slides. Measure the centre of mass height on the flat, then park it
        // side-on below and above atan(half track / height).
        Vector3 high = new(0, 1.5f, 0);
        Rig flat = BuildWorld();
        SuspensionVehicle measure = MakeVehicle(flat, high);
        measure.Tune(MoonGravity, 0.03f, 0.9f);
        yield return null;
        Run(flat, 200);
        Vector3 contact = Vector3.zero;
        foreach (var w in measure.wheels)
            contact += w.ContactPoint / measure.wheels.Length;
        float height = Vector3.Dot(measure.Body.worldCenterOfMass - contact, Vector3.up);
        float tip = Mathf.Atan2(1.2f, height) * Mathf.Rad2Deg;
        DestroyAll();

        foreach (var (slope, tips) in new[] { (tip - 5f, false), (tip + 3f, true) })
        {
            Rig rig = BuildWorld(slope);
            SuspensionVehicle vehicle = MakeVehicle(rig, high, 90f);
            vehicle.Tune(MoonGravity, 0.03f, 0.9f);
            vehicle.defaultSoil = Soil.Hard(2f, 1.8f);
            vehicle.parkingBrake = true;
            vehicle.sleepSteps = int.MaxValue;
            yield return null;
            Vector3 groundUp = GroundRotation(rig) * Vector3.up;
            float maxRoll = 0f;
            for (int i = 0; i < 500; i++)
            {
                rig.loop.Step(true);
                maxRoll = Mathf.Max(maxRoll, Roll(vehicle.Body, groundUp));
            }
            float uphill = Mathf.Min(vehicle.wheels[0].Load + vehicle.wheels[2].Load, vehicle.wheels[1].Load + vehicle.wheels[3].Load);
            Debug.Log($"Tall rover side-on at {slope:F1}° (static tip {tip:F1}°, centre of mass {height:F2} m up): " +
                      $"max roll {maxRoll:F1}° from the ground, uphill wheels carry {uphill:F0} N");
            if (tips)
                Assert.Greater(maxRoll, 60f, $"the rover did not tip on {slope:F1}°, past its tip angle {tip:F1}°");
            else
                Assert.Less(maxRoll, 15f, $"the rover tipped on {slope:F1}°, under its tip angle {tip:F1}°");
            DestroyAll();
        }
    }
}
