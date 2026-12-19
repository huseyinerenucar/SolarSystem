using System;
using System.Collections.Generic;
using Unity.Mathematics;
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
/// already added. Each wheel spins on its own (<see cref="Wheel.Spin"/>, inertia
/// <see cref="wheelInertia"/>): drive torque turns it, the brake and the soil's compaction
/// resistance hold it back, and the contact is solved together with the wheel, so it rolls,
/// locks or spins. A tyre holds (lateral, and along its heading against the wheel) while the
/// impulse it needs fits inside the ground's traction limit (<see cref="Soil"/>: regolith by
/// Mohr–Coulomb, hard ground by friction); otherwise it slides at the sliding limit. Gravity
/// is part of the prediction, so a braked vehicle on a slope within its traction does not creep.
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
        /// <summary>Wheel spin, rad/s; positive rolls the vehicle forward.</summary>
        public float Spin { get; internal set; }
        /// <summary>Fraction of the wheel's life spent on loose ground, from 0 to 1.</summary>
        public float Wear { get; internal set; }
        /// <summary>Ground speed of the contact along the tyre's heading in the last step, m/s.</summary>
        public float GroundSpeed { get; internal set; }
        /// <summary>Soil sinkage under the tyre in the last step, m (0 on hard ground).</summary>
        public float Sinkage { get; internal set; }
        /// <summary>Most the ground could push on the tyre in the last step, N.</summary>
        public float TractionLimit { get; internal set; }
        /// <summary>Longitudinal tyre force on the vehicle in the last step, N.</summary>
        public float Traction { get; internal set; }

        /// <summary>
        /// Longitudinal slip (ωr − v) / max(|ωr|, |v|): 0 rolling, positive spinning, −1 locked
        /// while moving. 0 below 0.05 m/s.
        /// </summary>
        public float SlipRatio(float radius)
        {
            float rim = Spin * radius;
            float scale = Mathf.Max(Mathf.Abs(rim), Mathf.Abs(GroundSpeed));
            return scale < 0.05f ? 0f : (rim - GroundSpeed) / scale;
        }

        internal Vector3 forward, side, arm;
        internal float invMassForward, invMassSide;
        internal float jForward, jSide, jBrake, jRoll, brakeLimit, rollLimit, limit;
        internal Vector3 turnForward, turnSide;
        internal float lastCompression, compressionRate;
        internal float angle;
        internal Collider soilCollider;
        internal Soil soil;
    }

    public Wheel[] wheels = Array.Empty<Wheel>();

    public void SetWear(int wheel, float wear) => wheels[wheel].Wear = Mathf.Clamp01(wear);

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
    [Tooltip("Tyre width, metres: sets the contact patch and the sinkage in loose soil.")]
    public float wheelWidth = 0.23f;
    [Tooltip("Ground pressure of a flexible tyre, pascals; 0 for a rigid wheel. A softer tyre sinks less in loose soil.")]
    public float tyrePressure;
    [Tooltip("Spin inertia of each wheel about its axle, kg·m².")]
    public float wheelInertia = 0.5f;
    [Tooltip("Ground without a GroundSurface: lunar regolith unless set.")]
    public Soil defaultSoil = Soil.LunarRegolith;
    [Tooltip("Drive torque of each driven wheel at full throttle, as a force at the rim, newtons.")]
    public float driveForce = 400f;
    [Tooltip("Rim speed where the motors' torque has fallen to zero (linear torque–speed curve), m/s.")]
    public float topSpeed = 10f;
    [Tooltip("Largest brake torque of each wheel, as a force at the rim, newtons.")]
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
    readonly List<Joint> joints = new();
    readonly List<Rigidbody> jointed = new();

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

    /// <summary>
    /// Forget what the wheels carry from step to step and wake the body: after the running gear
    /// or the load changed, the next steps find the ground and settle again.
    /// </summary>
    public void Resettle()
    {
        foreach (Wheel w in wheels)
        {
            w.Grounded = w.Sliding = false;
            w.Compression = w.lastCompression = w.compressionRate = w.Load = w.Spin = 0f;
            w.Ground = w.soilCollider = null;
        }
        stillSteps = 0;
        RefreshJoints();
        if (!Body.isKinematic)
            Body.WakeUp();
    }

    /// <summary>
    /// Find the bodies jointed to the vehicle's body under its root (a moving arm, link by link);
    /// call after adding or removing one. The tyres hold the whole assembly.
    /// </summary>
    public void RefreshJoints()
    {
        GetComponentsInChildren(true, joints);
        jointed.Clear();
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (Joint j in joints)
            {
                Rigidbody a = j.GetComponent<Rigidbody>(), b = j.connectedBody;
                if (b == null || !b.transform.IsChildOf(transform))
                    continue;
                bool hasA = a == Body || jointed.Contains(a), hasB = b == Body || jointed.Contains(b);
                if (hasA == hasB)
                    continue;
                jointed.Add(hasA ? b : a);
                grew = true;
            }
        }
    }

    /// <summary>
    /// The vehicle's body and the bodies jointed to it as one rigid body: mass, centre of mass,
    /// inverse world inertia, and its velocities this step will reach under the forces already
    /// on it. PhysX solves the joints after the tyres, so tyres that held the chassis alone
    /// would hold it against everything but its arm: the arm's weight, passed on through the
    /// joint, pitches the predicted chassis, and the tyres push the vehicle along to cancel the
    /// contact speed that pitch would cause (31 mm/s for a 150 kg load 4 m ahead, stage 1.9).
    /// </summary>
    void Assembly(float dt, out float mass, out Vector3 com, out float3x3 inverseInertia, out Vector3 v, out Vector3 omega)
    {
        mass = rb.mass;
        Vector3 weighted = rb.worldCenterOfMass * rb.mass;
        foreach (Rigidbody b in jointed)
            if (b != null && !b.isKinematic)
            {
                mass += b.mass;
                weighted += b.worldCenterOfMass * b.mass;
            }
        com = weighted / mass;
        float3x3 inertia = float3x3.zero;
        float3 momentum = float3.zero, angularMomentum = float3.zero, force = float3.zero, torque = float3.zero;
        for (int i = -1; i < jointed.Count; i++)
        {
            Rigidbody b = i < 0 ? rb : jointed[i];
            if (b == null || b.isKinematic)
                continue;
            float3x3 r = new(b.rotation * b.inertiaTensorRotation);
            float3x3 own = math.mul(math.mul(r, float3x3.Scale(b.inertiaTensor)), math.transpose(r));
            float3 d = b.worldCenterOfMass - com, vb = b.linearVelocity, f = b.GetAccumulatedForce(dt);
            inertia += own + b.mass * (math.dot(d, d) * float3x3.identity - OuterProduct(d, d));
            momentum += b.mass * vb;
            angularMomentum += math.mul(own, (float3)b.angularVelocity) + b.mass * math.cross(d, vb);
            force += f;
            torque += (float3)b.GetAccumulatedTorque(dt) + math.cross(d, f);
        }
        inverseInertia = math.inverse(inertia);
        v = (momentum + force * dt) / mass;
        omega = math.mul(inverseInertia, angularMomentum + torque * dt);
    }

    static float3x3 OuterProduct(float3 a, float3 b) => new(a * b.x, a * b.y, a * b.z);

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        gravity = GetComponent<GravityBody>();
        RefreshJoints();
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

    /// <summary>
    /// Raised at the start of every step of a vehicle that is simulated, asleep or not, before
    /// the controls are read: whoever drives it sets them here, so a command acts in its own step.
    /// </summary>
    public event Action<float> Controlling;

    void Step(float dt)
    {
        if (rb.isKinematic || wheels.Length == 0)
            return;
        Controlling?.Invoke(dt);
        if (rb.IsSleeping())
        {
            // Asleep: no suspension or gravity, so nothing moves and PhysX skips the body.
            // Controls that drive off, or a jointed body that woke, wake it and everything
            // jointed to it; gravity missed this step's pass, so it goes in now.
            if (Parked && !JointedAwake())
                return;
            rb.WakeUp();
            if (gravity != null)
                gravity.Apply();
            foreach (Rigidbody b in jointed)
                if (b != null && !b.isKinematic && b.IsSleeping())
                {
                    b.WakeUp();
                    if (b.TryGetComponent(out GravityBody g))
                        g.Apply();
                }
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
        {
            any |= Suspend(wheels[i], up, dt);
            Drive(wheels[i], dt);
        }
        if (any)
            SolveTyres(up, dt);
        for (int i = 0; i < wheels.Length; i++)
            if (!wheels[i].Grounded)
                SpinFree(wheels[i], dt);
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
            w.Sinkage = 0f;
            w.TractionLimit = 0f;
            w.Traction = 0f;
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
        bool assembly = jointed.Count > 0;
        float3x3 assemblyInverseInertia = default;
        // Spin per unit torque: of the body alone, or of the assembly it is jointed to.
        Vector3 Turn(Vector3 torque) => assembly ? (Vector3)math.mul(assemblyInverseInertia, torque) : ApplyInverseInertia(torque, inertiaRotation, inverseInertia);

        // Everything already added this step (gravity, frame forces, suspension) is in the
        // prediction, so the tyres hold against it.
        Vector3 linear = rb.linearVelocity, angular = rb.angularVelocity;
        Vector3 v, omega;
        if (assembly)
            Assembly(dt, out mass, out com, out assemblyInverseInertia, out v, out omega);
        else
        {
            v = linear + rb.GetAccumulatedForce(dt) / mass * dt;
            omega = angular + ApplyInverseInertia(rb.GetAccumulatedTorque(dt), inertiaRotation, inverseInertia) * dt;
        }

        Quaternion steer = Quaternion.AngleAxis(steerAngle, up);
        float r = wheelRadius, diameter = 2f * wheelRadius;
        // Locked wheels have no spin: the contact holds against the body alone.
        float invWheel = parkingBrake ? 0f : r * r / wheelInertia;
        float brakeLimit = parkingBrake ? float.PositiveInfinity : BrakeTorque() * dt;
        Vector3 bodyForward = transform.forward, bodyUp = transform.up;

        foreach (Wheel w in wheels)
        {
            if (!w.Grounded)
                continue;
            Vector3 n = w.ContactNormal;
            Vector3 heading = w.steer ? steer * bodyForward : bodyForward;
            Vector3 f = Vector3.ProjectOnPlane(heading, n);
            if (f.sqrMagnitude < 1e-6f)
                f = Vector3.ProjectOnPlane(bodyUp, n);
            f.Normalize();
            w.forward = f;
            w.side = Vector3.Cross(n, f);
            w.arm = w.ContactPoint - com;
            // Spin of the body per unit impulse along each direction, and the inverse effective mass.
            w.turnForward = Turn(Vector3.Cross(w.arm, w.forward));
            w.turnSide = Turn(Vector3.Cross(w.arm, w.side));
            w.invMassForward = 1f / mass + Vector3.Dot(Vector3.Cross(w.turnForward, w.arm), w.forward);
            w.invMassSide = 1f / mass + Vector3.Dot(Vector3.Cross(w.turnSide, w.arm), w.side);
            w.GroundSpeed = Vector3.Dot(linear + Vector3.Cross(angular, w.arm), f);

            SoilOf(w).Contact(w.Load, wheelWidth, diameter, w.Sliding, tyrePressure,
                out float sinkage, out float traction, out float resistance);
            w.Sinkage = sinkage;
            w.TractionLimit = traction * WheelWear.Grip(w.Wear);
            w.limit = w.TractionLimit * dt;
            // The brake acts on the wheel's spin, up to this angular impulse; the soil's
            // compaction resistance on the body, against its motion along the heading.
            w.brakeLimit = brakeLimit;
            w.rollLimit = resistance * dt;
            if (parkingBrake)
                w.Spin = 0f;
            w.jForward = 0f;
            w.jSide = 0f;
            w.jBrake = 0f;
            w.jRoll = 0f;
        }

        for (int iteration = 0; iteration < solverIterations; iteration++)
        {
            for (int i = 0; i < wheels.Length; i++)
            {
                Wheel w = wheels[i];
                if (!w.Grounded)
                    continue;
                Vector3 velocity = v + Vector3.Cross(omega, w.arm);
                float u = Vector3.Dot(velocity, w.forward);

                // Compaction resistance: the soil ahead of the sunken tyre pushes back on the
                // body, whether the tyre rolls or slides (drawbar pull = thrust − R_c), and up
                // to R_c it holds a body that would start to move.
                float roll = Mathf.Clamp(w.jRoll - u / w.invMassForward, -w.rollLimit, w.rollLimit);
                if (roll != w.jRoll)
                {
                    float push = roll - w.jRoll;
                    w.jRoll = roll;
                    v += w.forward * (push / mass);
                    omega += w.turnForward * push;
                    velocity = v + Vector3.Cross(omega, w.arm);
                    u = Vector3.Dot(velocity, w.forward);
                }
                float spinBefore = w.Spin;

                // Wheel and contact solved together. First as if the brake holds the wheel
                // still: the contact stops the body alone, and the brake takes the reaction.
                float dForward = -u / w.invMassForward;
                float brakeHold = w.jBrake + dForward * r - spinBefore * wheelInertia;
                float dBrake;
                bool held = parkingBrake || Mathf.Abs(brakeHold) <= w.brakeLimit;
                if (held)
                    dBrake = brakeHold - w.jBrake;
                else
                {
                    // The brake slips at its limit; the contact then turns the wheel and moves the body.
                    dBrake = Mathf.Clamp(brakeHold, -w.brakeLimit, w.brakeLimit) - w.jBrake;
                    dForward = (r * spinBefore + r * dBrake / wheelInertia - u) / (w.invMassForward + invWheel);
                }

                float forward = w.jForward + dForward;
                float side = w.jSide - Vector3.Dot(velocity, w.side) / w.invMassSide;
                bool slide = false;
                float magnitude = Mathf.Sqrt(forward * forward + side * side);
                if (magnitude > w.limit)
                {
                    float scale = w.limit / magnitude;
                    forward *= scale;
                    side *= scale;
                    slide = true;
                    // The tyre slides: the contact force is fixed, so the brake acts on the
                    // wheel alone (toward still, within its limit).
                    dForward = forward - w.jForward;
                    float spinAfterContact = parkingBrake ? 0f : spinBefore - dForward * r / wheelInertia;
                    float stop = w.jBrake - spinAfterContact * wheelInertia;
                    held = parkingBrake || Mathf.Abs(stop) <= w.brakeLimit;
                    dBrake = parkingBrake ? 0f : Mathf.Clamp(stop, -w.brakeLimit, w.brakeLimit) - w.jBrake;
                }
                if (iteration == solverIterations - 1)
                    clamped[i] = slide;

                // A wheel the brake (or the soil's resistance) holds is still, exactly.
                w.Spin = held ? 0f : spinBefore + (dBrake - dForward * r) / wheelInertia;
                w.jBrake += dBrake;

                float pushForward = forward - w.jForward, pushSide = side - w.jSide;
                w.jForward = forward;
                w.jSide = side;
                v += (w.forward * pushForward + w.side * pushSide) / mass;
                omega += w.turnForward * pushForward + w.turnSide * pushSide;
            }
        }

        for (int i = 0; i < wheels.Length; i++)
        {
            Wheel w = wheels[i];
            if (!w.Grounded)
                continue;
            // A wheel on the static limit starts sliding; a sliding wheel sticks again once
            // the impulse it needs fits inside the sliding limit.
            w.Sliding = clamped[i];
            w.Traction = w.jForward / dt;
            Vector3 impulse = w.forward * (w.jForward + w.jRoll) + w.side * w.jSide;
            rb.AddForceAtPosition(impulse / dt, w.ContactPoint, ForceMode.Force);
            if (w.soil.kind == Soil.Kind.Loose)
            {
                // Slip as the solver left it: zero while the tyre holds and rolls, the speed the
                // tread scrubs through the soil once it slides or spins. The impulses hold dt.
                Vector3 contact = v + Vector3.Cross(omega, w.arm);
                float slipForward = w.Spin * r - Vector3.Dot(contact, w.forward), slipSide = Vector3.Dot(contact, w.side);
                float work = Mathf.Abs(w.jForward * slipForward) + Mathf.Abs(w.jSide * slipSide);
                w.Wear = WheelWear.Add(w.Wear, Mathf.Abs(w.GroundSpeed) * dt, work);
            }
        }
    }

    float Braking => parkingBrake ? 1f : Mathf.Clamp01(brake);

    float BrakeTorque() => Braking * brakeForce * wheelRadius;

    /// <summary>
    /// Spin a wheel off the ground: drive torque, then brake and bearing drag toward still.
    /// On the ground the tyre solver does this together with the contact.
    /// </summary>
    void SpinFree(Wheel w, float dt)
    {
        if (parkingBrake)
        {
            w.Spin = 0f;
            return;
        }
        float stop = BrakeTorque() * dt / wheelInertia;
        w.Spin = Mathf.Abs(w.Spin) <= stop ? 0f : w.Spin - Mathf.Sign(w.Spin) * stop;
    }

    /// <summary>
    /// Drive torque goes into the wheel's spin before the contact is solved. The torque falls
    /// linearly to zero at <see cref="topSpeed"/> rim speed (a DC motor's curve).
    /// </summary>
    void Drive(Wheel w, float dt)
    {
        if (!w.drive || Braking > 0f || throttle == 0f)
            return;
        float direction = Mathf.Sign(throttle);
        float top = topSpeed > 0f ? topSpeed / wheelRadius : float.PositiveInfinity;
        float spin = w.Spin * direction;
        if (spin >= top)
            return;
        // Torque at the spin the contact left last step; a light wheel may overshoot the curve
        // within one step, but never past top speed.
        float a = Mathf.Abs(throttle) * driveForce * wheelRadius * dt / wheelInertia;
        spin = Mathf.Min(top, spin + a * (1f - spin / top));
        w.Spin = spin * direction;
    }

    Soil SoilOf(Wheel w)
    {
        if (w.Ground != w.soilCollider)
        {
            w.soilCollider = w.Ground;
            GroundSurface surface = w.Ground != null ? w.Ground.GetComponentInParent<GroundSurface>() : null;
            w.soil = surface != null ? surface.soil : defaultSoil;
        }
        return w.soil;
    }

    /// <summary>Forget cached ground soils, e.g. after changing <see cref="defaultSoil"/> or a GroundSurface.</summary>
    public void RefreshSoil()
    {
        foreach (Wheel w in wheels)
            w.soilCollider = null;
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
        // The bodies jointed to it sleep with it: one left awake would wake it again.
        foreach (Rigidbody b in jointed)
            still &= b == null || b.isKinematic
                     || (b.linearVelocity.sqrMagnitude < sleepSpeed * sleepSpeed && b.angularVelocity.sqrMagnitude < sleepSpeed * sleepSpeed);
        stillSteps = still ? stillSteps + 1 : 0;
        if (stillSteps >= sleepSteps)
        {
            rb.Sleep();
            foreach (Rigidbody b in jointed)
                if (b != null && !b.isKinematic)
                    b.Sleep();
        }
    }

    /// <summary>True if a body jointed to the vehicle's body is awake (a contact or a joint drive woke it).</summary>
    bool JointedAwake()
    {
        foreach (Rigidbody b in jointed)
            if (b != null && !b.isKinematic && !b.IsSleeping())
                return true;
        return false;
    }

    /// <summary>
    /// Controls and the wheel state carried from one step to the next: contact, the last
    /// compression (the damper's rate), sliding (static or sliding limit) and, from version 2,
    /// the wheel's spin. Version 3 adds wear. The rest is recomputed every step.
    /// </summary>
    public int StateVersion => 3;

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
            w.Write(wheel.Spin);
            w.Write(wheel.Wear);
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
            // Version 1 had no wheel spin: start rolling with the ground (the solver matches it).
            wheel.Spin = r.StateVersion >= 2 ? r.ReadFloat() : 0f;
            wheel.Wear = r.StateVersion >= 3 ? Mathf.Clamp01(r.ReadFloat()) : 0f;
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
