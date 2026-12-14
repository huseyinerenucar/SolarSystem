using System;
using UnityEngine;

/// <summary>
/// A wheeled vehicle on one rigidbody: each wheel is a sphere swept down from its mount
/// (spring and damper along the chassis up axis) and a tyre solved as velocity constraints
/// inside a friction circle. Stage 1.4 in docs/yol-haritasi.md compares it with Unity's
/// WheelCollider and chooses it.
///
/// The wheels have no rigidbodies or joints, so the vehicle stays one body whatever its
/// size, and the mass ratio between a wheel and a heavy load never reaches the solver.
///
/// Each step, after <see cref="GravityBody"/> has added gravity, the suspension forces go in;
/// then the tyre impulses are solved against the body's velocity predicted from every force
/// already added. A wheel holds still (lateral, and longitudinal while braking) when the
/// impulse it needs fits inside <see cref="staticFriction"/> × load; otherwise it slides at
/// <see cref="kineticFriction"/>. Gravity is part of the prediction, so a braked vehicle on a
/// slope within its friction does not creep.
///
/// Runs from <see cref="SimulationLoop.BeforePhysicsStep"/>; it needs a SimulationLoop.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class SuspensionVehicle : MonoBehaviour, ISaveable
{
    [Serializable]
    public class Wheel
    {
        [Tooltip("Top of the suspension in the vehicle's axes; the wheel centre hangs restLength below it.")]
        public Vector3 mount;
        public bool steer;
        public bool drive;
        [Tooltip("Optional: drawn at the wheel centre.")]
        public Transform visual;

        public bool Grounded { get; internal set; }
        /// <summary>Suspension compression, metres (0 at full extension).</summary>
        public float Compression { get; internal set; }
        /// <summary>Normal load on the tyre, newtons.</summary>
        public float Load { get; internal set; }
        /// <summary>True if the tyre slid in the last step (needed more than static friction).</summary>
        public bool Sliding { get; internal set; }
        public Vector3 ContactPoint { get; internal set; }
        public Vector3 ContactNormal { get; internal set; }
        public Collider Ground { get; internal set; }

        internal Vector3 forward, side, arm;
        internal float invMassForward, invMassSide;
        internal float jForward, jSide, jForwardLo, jForwardHi, limit;
        internal float lastCompression, compressionRate;
    }

    public Wheel[] wheels = Array.Empty<Wheel>();

    [Header("Suspension")]
    public float wheelRadius = 0.4f;
    [Tooltip("Travel from the mount to the wheel centre at full extension, metres.")]
    public float restLength = 0.4f;
    [Tooltip("Spring rate per wheel, N/m. Tune() sets it from a target sag.")]
    public float springRate = 3000f;
    [Tooltip("Damper rate per wheel, N·s/m.")]
    public float damperRate = 1500f;
    [Tooltip("Compression, as a fraction of restLength, where the bump stop starts.")]
    [Range(0.5f, 1f)] public float bumpStopStart = 0.85f;
    public LayerMask groundMask = ~0;

    [Header("Tyres")]
    public float staticFriction = 0.6f;
    public float kineticFriction = 0.5f;
    [Tooltip("Rolling resistance as a fraction of the load.")]
    public float rollingResistance = 0.02f;
    [Tooltip("Force of each driven wheel at full throttle, newtons.")]
    public float driveForce = 400f;
    [Tooltip("Largest braking force of each wheel, newtons.")]
    public float brakeForce = 5000f;
    [Range(1, 16)] public int solverIterations = 6;

    [Header("Controls")]
    [Range(-1f, 1f)] public float throttle;
    [Range(0f, 1f)] public float brake;
    [Tooltip("Steering angle of the steered wheels, degrees.")]
    public float steerAngle;
    public bool parkingBrake;

    [Header("Sleep")]
    [Tooltip("Put the body to sleep once it has stood parked and still for sleepSteps steps.")]
    public bool canSleep = true;
    [Tooltip("Largest speed, m/s, and angular speed, rad/s, that count as standing still.")]
    public float sleepSpeed = 0.02f;
    [Tooltip("Largest suspension speed that counts as settled, m/s.")]
    public float sleepSuspensionSpeed = 0.005f;
    public int sleepSteps = 50;

    Rigidbody rb;
    GravityBody gravity;
    SimulationLoop loop;
    PhysicsScene physicsScene;
    readonly RaycastHit[] hits = new RaycastHit[16];
    bool[] clamped = Array.Empty<bool>();
    int stillSteps;

    /// <summary>Steps the vehicle has stood parked and still; it sleeps at <see cref="sleepSteps"/>.</summary>
    public int StillSteps => stillSteps;

    /// <summary>Parked: the brakes hold and nothing drives.</summary>
    public bool Parked => (parkingBrake || brake >= 0.5f) && Mathf.Abs(throttle) < 1e-3f;

    public Rigidbody Body => rb != null ? rb : rb = GetComponent<Rigidbody>();

    /// <summary>
    /// Set the spring for <paramref name="sag"/> metres of compression under the vehicle's
    /// weight at <paramref name="gravity"/> m/s², shared evenly, and the damper at
    /// <paramref name="dampingRatio"/> of critical for the mass each wheel carries.
    /// </summary>
    public void Tune(float gravity, float sag, float dampingRatio) =>
        Tune(gravity, sag, dampingRatio, Body.mass / Mathf.Max(1, wheels.Length));

    /// <summary>As <see cref="Tune(float,float,float)"/>, for a given mass on each wheel.</summary>
    public void Tune(float gravity, float sag, float dampingRatio, float corner)
    {
        springRate = corner * gravity / sag;
        damperRate = dampingRatio * 2f * Mathf.Sqrt(springRate * corner);
    }

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        gravity = GetComponent<GravityBody>();
    }

    void OnEnable() => Subscribe();

    void Start() => Subscribe();

    void OnDisable()
    {
        if (loop != null)
        {
            loop.BeforePhysicsStep -= Step;
            loop.AfterPhysicsStep -= Settle;
        }
        loop = null;
    }

    void Subscribe()
    {
        if (loop != null || SimulationLoop.Instance == null)
            return;
        loop = SimulationLoop.Instance;
        loop.BeforePhysicsStep += Step;
        loop.AfterPhysicsStep += Settle;
    }

    void Step(float dt)
    {
        if (rb.isKinematic || wheels.Length == 0)
            return;
        if (rb.IsSleeping())
        {
            // Asleep: no suspension or gravity, so nothing moves and PhysX skips the body.
            // Controls that drive off wake it; gravity missed this step's pass, so it goes in now.
            if (Parked)
                return;
            rb.WakeUp();
            if (gravity != null)
                gravity.Apply();
            stillSteps = 0;
        }
        else if (stillSteps >= sleepSteps)
            stillSteps = 0; // woken by a contact or a script: count again from here
        physicsScene = PhysicsIsland.PhysicsOf(gameObject.scene);
        if (clamped.Length != wheels.Length)
            clamped = new bool[wheels.Length];
        Vector3 up = transform.up;
        bool any = false;
        for (int i = 0; i < wheels.Length; i++)
            any |= Suspend(wheels[i], up, dt);
        if (any)
            SolveTyres(up, dt);
        for (int i = 0; i < wheels.Length; i++)
        {
            Wheel w = wheels[i];
            if (w.visual != null)
                w.visual.position = transform.TransformPoint(w.mount) - up * (restLength - w.Compression);
        }
    }

    /// <summary>Sweep the wheel down, add its spring and damper force. True if it touches.</summary>
    bool Suspend(Wheel w, Vector3 up, float dt)
    {
        Vector3 origin = transform.TransformPoint(w.mount);
        int count = physicsScene.SphereCast(origin, wheelRadius, -up, hits, restLength, groundMask, QueryTriggerInteraction.Ignore);
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int h = 0; h < count; h++)
        {
            if (hits[h].collider.attachedRigidbody == rb)
                continue;
            if (hits[h].distance < bestDistance)
            {
                bestDistance = hits[h].distance;
                best = h;
            }
        }

        if (best < 0)
        {
            w.Grounded = false;
            w.Compression = 0f;
            w.Load = 0f;
            w.Sliding = false;
            w.Ground = null;
            w.lastCompression = 0f;
            w.compressionRate = 0f;
            return false;
        }

        RaycastHit hit = hits[best];
        bool overlapped = hit.distance <= 0f && hit.point == Vector3.zero;
        float compression = restLength - hit.distance;
        Vector3 normal = overlapped ? up : hit.normal;
        Vector3 point = overlapped ? origin - up * wheelRadius : hit.point;

        // Compression rate from the change in compression; on the first contact, from the
        // mount's speed toward the ground.
        float rate = w.Grounded
            ? (compression - w.lastCompression) / dt
            : -Vector3.Dot(rb.GetPointVelocity(origin), up);
        // An explicit damper stronger than the body's effective mass over one step overshoots
        // and the oscillation grows: a light segment carrying a heavy load through joints, or
        // the pitch of a long body with its mass near the middle. All the wheels act on the
        // same mode, so each gets its share of that limit.
        float effectiveMass = 1f / InverseMass(point - rb.worldCenterOfMass, up, rb.mass,
            rb.rotation * rb.inertiaTensorRotation, Inverse(rb.inertiaTensor));
        float damper = Mathf.Min(damperRate, effectiveMass / (dt * wheels.Length));
        float force = springRate * compression + damper * rate;
        float stop = bumpStopStart * restLength;
        if (compression > stop)
            force += 10f * springRate * (compression - stop);
        force = Mathf.Max(0f, force);

        rb.AddForceAtPosition(up * force, point, ForceMode.Force);

        w.Grounded = true;
        w.Compression = compression;
        w.lastCompression = compression;
        w.compressionRate = rate;
        w.Load = force * Mathf.Max(0f, Vector3.Dot(up, normal));
        w.ContactPoint = point;
        w.ContactNormal = normal;
        w.Ground = hit.collider;
        return true;
    }

    /// <summary>
    /// Tyre forces as sequential impulses on the body's predicted velocity: lateral slip and
    /// braked rolling go to zero within each wheel's friction circle.
    /// </summary>
    void SolveTyres(Vector3 up, float dt)
    {
        float mass = rb.mass;
        Vector3 com = rb.worldCenterOfMass;
        Quaternion inertiaRotation = rb.rotation * rb.inertiaTensorRotation;
        Vector3 inverseInertia = Inverse(rb.inertiaTensor);

        // Everything already added this step (gravity, frame forces, suspension) is in the
        // prediction, so the tyres hold against it.
        Vector3 v = rb.linearVelocity + rb.GetAccumulatedForce(dt) / mass * dt;
        Vector3 omega = rb.angularVelocity + ApplyInverseInertia(rb.GetAccumulatedTorque(dt), inertiaRotation, inverseInertia) * dt;

        Quaternion steer = Quaternion.AngleAxis(steerAngle, up);
        float braking = parkingBrake ? 1f : Mathf.Clamp01(brake);

        foreach (Wheel w in wheels)
        {
            if (!w.Grounded)
                continue;
            Vector3 n = w.ContactNormal;
            Vector3 heading = w.steer ? steer * transform.forward : transform.forward;
            Vector3 f = Vector3.ProjectOnPlane(heading, n);
            if (f.sqrMagnitude < 1e-6f)
                f = Vector3.ProjectOnPlane(transform.up, n);
            f.Normalize();
            w.forward = f;
            w.side = Vector3.Cross(n, f);
            w.arm = w.ContactPoint - com;
            w.invMassForward = InverseMass(w.arm, w.forward, mass, inertiaRotation, inverseInertia);
            w.invMassSide = InverseMass(w.arm, w.side, mass, inertiaRotation, inverseInertia);

            float load = w.Load * dt;
            float resist = braking > 0f ? Mathf.Max(braking * brakeForce * dt, rollingResistance * load) : rollingResistance * load;
            float push = w.drive && braking <= 0f ? throttle * driveForce * dt : 0f;
            w.jForwardLo = push - resist;
            w.jForwardHi = push + resist;
            w.limit = (w.Sliding ? kineticFriction : staticFriction) * load;
            w.jForward = 0f;
            w.jSide = 0f;
        }

        for (int iteration = 0; iteration < solverIterations; iteration++)
        {
            for (int i = 0; i < wheels.Length; i++)
            {
                Wheel w = wheels[i];
                if (!w.Grounded)
                    continue;
                Vector3 velocity = v + Vector3.Cross(omega, w.arm);
                float forward = w.jForward - Vector3.Dot(velocity, w.forward) / w.invMassForward;
                float side = w.jSide - Vector3.Dot(velocity, w.side) / w.invMassSide;
                forward = Mathf.Clamp(forward, w.jForwardLo, w.jForwardHi);

                bool slide = false;
                float magnitude = Mathf.Sqrt(forward * forward + side * side);
                if (magnitude > w.limit)
                {
                    float scale = w.limit / magnitude;
                    forward *= scale;
                    side *= scale;
                    slide = true;
                }
                if (iteration == solverIterations - 1)
                    clamped[i] = slide;

                Vector3 impulse = w.forward * (forward - w.jForward) + w.side * (side - w.jSide);
                w.jForward = forward;
                w.jSide = side;
                v += impulse / mass;
                omega += ApplyInverseInertia(Vector3.Cross(w.arm, impulse), inertiaRotation, inverseInertia);
            }
        }

        for (int i = 0; i < wheels.Length; i++)
        {
            Wheel w = wheels[i];
            if (!w.Grounded)
                continue;
            // A wheel on the static limit starts sliding; a sliding wheel sticks again once
            // the impulse it needs fits inside kinetic friction.
            w.Sliding = clamped[i];
            Vector3 impulse = w.forward * w.jForward + w.side * w.jSide;
            rb.AddForceAtPosition(impulse / dt, w.ContactPoint, ForceMode.Force);
        }
    }

    /// <summary>
    /// After the step: count the steps the vehicle has stood parked and still, every wheel on
    /// the ground and settled, and put it to sleep after <see cref="sleepSteps"/>. A body at rest
    /// gets gravity and suspension forces every step, so PhysX never puts it to sleep itself.
    /// </summary>
    void Settle(float dt)
    {
        if (!canSleep || rb.isKinematic || rb.IsSleeping())
            return;
        bool still = Parked
                     && rb.linearVelocity.sqrMagnitude < sleepSpeed * sleepSpeed
                     && rb.angularVelocity.sqrMagnitude < sleepSpeed * sleepSpeed;
        for (int i = 0; still && i < wheels.Length; i++)
        {
            Wheel w = wheels[i];
            still = w.Grounded && !w.Sliding && Mathf.Abs(w.compressionRate) < sleepSuspensionSpeed;
        }
        stillSteps = still ? stillSteps + 1 : 0;
        if (stillSteps >= sleepSteps)
            rb.Sleep();
    }

    /// <summary>
    /// Controls and the wheel state carried from one step to the next: contact, the last
    /// compression (the damper's rate) and sliding (static or kinetic friction). The rest of
    /// a wheel's state is recomputed every step.
    /// </summary>
    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        w.Write(throttle);
        w.Write(brake);
        w.Write(steerAngle);
        w.Write(parkingBrake);
        w.Write(stillSteps);
        w.Write(wheels.Length);
        foreach (Wheel wheel in wheels)
        {
            w.Write(wheel.Grounded);
            w.Write(wheel.Compression);
            w.Write(wheel.lastCompression);
            w.Write(wheel.compressionRate);
            w.Write(wheel.Load);
            w.Write(wheel.Sliding);
        }
    }

    public void ReadState(SaveReader r)
    {
        throttle = r.ReadFloat();
        brake = r.ReadFloat();
        steerAngle = r.ReadFloat();
        parkingBrake = r.ReadBool();
        stillSteps = r.ReadInt();
        int count = r.ReadInt();
        if (count != wheels.Length)
            throw new InvalidOperationException($"{name}: saved with {count} wheels, built with {wheels.Length}");
        foreach (Wheel wheel in wheels)
        {
            wheel.Grounded = r.ReadBool();
            wheel.Compression = r.ReadFloat();
            wheel.lastCompression = r.ReadFloat();
            wheel.compressionRate = r.ReadFloat();
            wheel.Load = r.ReadFloat();
            wheel.Sliding = r.ReadBool();
        }
    }

    static Vector3 Inverse(Vector3 inertia) =>
        new(inertia.x > 0 ? 1f / inertia.x : 0f, inertia.y > 0 ? 1f / inertia.y : 0f, inertia.z > 0 ? 1f / inertia.z : 0f);

    static Vector3 ApplyInverseInertia(Vector3 torque, Quaternion rotation, Vector3 inverseInertia)
    {
        Vector3 local = Quaternion.Inverse(rotation) * torque;
        return rotation * Vector3.Scale(local, inverseInertia);
    }

    /// <summary>Inverse effective mass of the body at arm <paramref name="r"/> along <paramref name="d"/>.</summary>
    static float InverseMass(Vector3 r, Vector3 d, float mass, Quaternion rotation, Vector3 inverseInertia)
    {
        Vector3 angular = ApplyInverseInertia(Vector3.Cross(r, d), rotation, inverseInertia);
        return 1f / mass + Vector3.Dot(Vector3.Cross(angular, r), d);
    }
}
