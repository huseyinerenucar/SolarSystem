using UnityEngine;

/// <summary>
/// Puts a coasting craft "on rails": while it has neither thrust nor contact, its centre of
/// mass is propagated in double precision through the N-body gravity (Velocity Verlet, the
/// same step as the orbits) instead of by PhysX in float. The rigidbody is kinematic with
/// collisions off and is placed from the double state; it takes no PhysX steps, so with no
/// other gravity body awake, fast-forward runs orbit-only steps and hours of coast cost
/// almost nothing.
///
/// The craft engages after <see cref="quietSteps"/> steps without thrust or contact above
/// <see cref="engageAltitude"/>, and leaves the rails when asked (<see cref="Release"/>, e.g.
/// for a burn) or when it sinks below <see cref="releaseAltitude"/>. A clock monitor stops
/// fast-forward at that altitude, because leaving needs a full step. Both hand-offs happen
/// after a PhysX step, when the body, the frame and the orbits are all at the same time;
/// position, attitude and velocities go through the world frame, including the frame's
/// spin, so momentum is carried over up to float rounding.
///
/// One rigidbody per craft: rigid modules (the payload) are child colliders weighed with
/// <see cref="PartMass"/>. The attitude turns at a constant world angular velocity on the
/// rails (torque-free, exact only for a symmetric or still craft). See docs/yol-haritasi.md,
/// stage 1.7.
/// </summary>
[RequireComponent(typeof(Rigidbody), typeof(GravityBody))]
public class OrbitRails : MonoBehaviour, ISaveable
{
    [Tooltip("The body the altitudes are measured from (the Moon).")]
    public CelestialBody body;
    [Tooltip("Engage on its own after this many quiet steps (no thrust, no contact).")]
    public bool autoEngage = true;
    [Min(1)] public int quietSteps = 50;
    [Tooltip("Engage only above this altitude over the body's radius, metres.")]
    public float engageAltitude = 3000f;
    [Tooltip("Leave the rails below this altitude, metres.")]
    public float releaseAltitude = 2500f;

    Rigidbody rb;
    GravityBody gravity;
    SimulationLoop loop;
    string monitorName;

    bool onRails, releaseRequested, touched, thrust;
    int quiet;
    Vector3D position, velocity, acceleration, angularVelocity;
    QuaternionD rotation = QuaternionD.identity;

    /// <summary>Is the craft propagated in double precision now?</summary>
    public bool OnRails => onRails;
    /// <summary>On the rails: world centre of mass and its velocity.</summary>
    public Vector3D WorldPosition => position;
    public Vector3D WorldVelocity => velocity;
    /// <summary>Steps propagated on the rails since start (full and orbit-only).</summary>
    public long RailSteps { get; private set; }
    /// <summary>Times the craft went onto and came off the rails.</summary>
    public int Engagements { get; private set; }
    public int Releases { get; private set; }

    /// <summary>Raised after the craft went onto (true) or off (false) the rails.</summary>
    public event System.Action<OrbitRails, bool> Changed;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        gravity = GetComponent<GravityBody>();
    }

    void OnEnable() => Bind(SimulationLoop.Instance);

    void Start() => Bind(SimulationLoop.Instance);

    void OnDisable() => Bind(null);

    /// <summary>Follow <paramref name="next"/>'s steps (null: none).</summary>
    void Bind(SimulationLoop next)
    {
        if (next == loop)
            return;
        if (loop != null)
        {
            loop.OrbitStepped -= OnOrbitStep;
            loop.AfterPhysicsStep -= OnAfterPhysicsStep;
            loop.Clock.RemoveMonitor(monitorName);
        }
        loop = next;
        if (loop != null)
        {
            loop.OrbitStepped += OnOrbitStep;
            loop.AfterPhysicsStep += OnAfterPhysicsStep;
            monitorName = $"{name} leaves orbit rails";
            loop.Clock.AddMonitor(monitorName, () => onRails && Altitude(position) < releaseAltitude);
        }
    }

    /// <summary>The craft fires its engines this step: it stays off the rails (and is not put on them).</summary>
    public void NotifyThrust()
    {
        thrust = true;
        quiet = 0;
    }

    /// <summary>Leave the rails after the next full step, e.g. before a burn.</summary>
    public void Release() => releaseRequested = true;

    void OnCollisionEnter(Collision c) => touched = true;

    void OnCollisionStay(Collision c) => touched = true;

    double Altitude(Vector3D worldPoint)
    {
        CelestialBody b = body;
        return b == null ? double.PositiveInfinity : (worldPoint - b.worldPosition).magnitude - b.radius;
    }

    void OnAfterPhysicsStep(float dt)
    {
        if (onRails)
        {
            if (releaseRequested || Altitude(position) < releaseAltitude)
                Leave();
            return;
        }
        releaseRequested = false;
        if (touched || thrust || rb.isKinematic)
            quiet = 0;
        else
            quiet++;
        touched = thrust = false;
        if (autoEngage && quiet >= quietSteps)
        {
            ReferenceFrame f = PhysicsIsland.FrameOf(gameObject.scene);
            if (Altitude(f.SceneToWorld(new Vector3D(rb.worldCenterOfMass))) > engageAltitude)
                Engage();
        }
    }

    /// <summary>Go onto the rails now, from the body's current state. Call between steps.</summary>
    public void Engage()
    {
        if (onRails)
            return;
        ReferenceFrame f = PhysicsIsland.FrameOf(gameObject.scene);
        var com = new Vector3D(rb.worldCenterOfMass);
        position = f.SceneToWorld(com);
        velocity = f.SceneToWorldVelocity(com, new Vector3D(rb.linearVelocity));
        rotation = f.SceneToWorldRotation(new QuaternionD(rb.rotation));
        angularVelocity = f.SceneToWorldDirection(new Vector3D(rb.angularVelocity)) + f.angularVelocity;
        acceleration = SceneFrame.GravityAt(position, GravityBody.Sources);

        rb.isKinematic = true;
        rb.detectCollisions = false;
        gravity.enabled = false;
        onRails = true;
        releaseRequested = false;
        Engagements++;
        Changed?.Invoke(this, true);
    }

    void OnOrbitStep(double dt, bool full)
    {
        if (!onRails)
            return;
        // Velocity Verlet with the bodies' new positions: the same scheme as the orbits.
        velocity += acceleration * (dt * 0.5);
        position += velocity * dt;
        acceleration = SceneFrame.GravityAt(position, GravityBody.Sources);
        velocity += acceleration * (dt * 0.5);
        double angle = angularVelocity.magnitude * dt;
        if (angle > 0)
            rotation = QuaternionD.Normalized(QuaternionD.AngleAxis(angle, angularVelocity.normalized) * rotation);
        RailSteps++;
        // Orbit-only steps are not drawn: the pose is placed on full steps only.
        if (full)
            Place();
    }

    /// <summary>Put the kinematic body at the rails' pose in its scene's frame.</summary>
    void Place()
    {
        ReferenceFrame f = PhysicsIsland.FrameOf(gameObject.scene);
        QuaternionD r = f.WorldToSceneRotation(rotation);
        Vector3D com = f.WorldToScene(position);
        Vector3 pivot = (com - r * new Vector3D(rb.centerOfMass)).ToVector3();
        Quaternion q = r.ToQuaternion();
        transform.SetPositionAndRotation(pivot, q);
        rb.position = pivot;
        rb.rotation = q;
    }

    /// <summary>Back to PhysX with the rails' state, after a full step.</summary>
    void Leave()
    {
        Place();
        rb.isKinematic = false;
        rb.detectCollisions = true;
        gravity.enabled = true;
        Physics.SyncTransforms();
        ReferenceFrame f = PhysicsIsland.FrameOf(gameObject.scene);
        rb.linearVelocity = f.WorldToSceneVelocity(position, velocity).ToVector3();
        rb.angularVelocity = f.WorldToSceneDirection(angularVelocity - f.angularVelocity).ToVector3();
        onRails = false;
        releaseRequested = false;
        quiet = 0;
        Releases++;
        Changed?.Invoke(this, false);
    }

    public int StateVersion => 1;


    public void WriteState(SaveWriter w)
    {
        w.Write(onRails);
        w.Write(quiet);
        w.Write(position);
        w.Write(velocity);
        w.Write(acceleration);
        w.Write(rotation);
        w.Write(angularVelocity);
    }

    public void ReadState(SaveReader r)
    {
        onRails = r.ReadBool();
        quiet = r.ReadInt();
        position = r.ReadVector3D();
        velocity = r.ReadVector3D();
        acceleration = r.ReadVector3D();
        rotation = r.ReadQuaternionD();
        angularVelocity = r.ReadVector3D();
        releaseRequested = touched = thrust = false;
        if (rb == null)
            Awake();
        rb.detectCollisions = !onRails;
        gravity.enabled = !onRails;
        if (onRails)
            rb.isKinematic = true;
    }
}
