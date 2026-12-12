using UnityEngine;

/// <summary>
/// Enhanced celestial body with double precision physics.
/// Maintains separate high-precision world position while syncing with Unity Transform for rendering.
/// </summary>
[ExecuteInEditMode]
[RequireComponent(typeof(Rigidbody))]
public class CelestialBody : MonoBehaviour
{
    public enum BodyType { Star, Planet, Moon, Asteroid }
    public BodyType bodyType = BodyType.Planet;

    public string bodyName = "Unnamed";
    public float radius = 1f;
    [SerializeField] private float surfaceGravity = 9.8f;
    /// <summary>Gravity at the surface, m/s².</summary>
    public float SurfaceGravity => surfaceGravity;
    public bool skipGeneration = false;

    [Header("Initial Conditions")]
    public Vector3D initialVelocityVector = Vector3D.zero;
    public Vector3D initialRotationVector = new(0, 10, 0);

    [Tooltip("When set, the body keeps the same face toward this body (tidal lock) and initialRotationVector is ignored.")]
    public CelestialBody tidalLockTarget;
    private Vector3D lastLockDirection;
    private bool hasLockDirection;

    [System.NonSerialized] public Vector3D worldPosition;
    [System.NonSerialized] public Vector3D worldVelocity;
    [System.NonSerialized] public Vector3D worldAcceleration;
    /// <summary>Orientation in world axes, kept apart from the scene rotation, which depends on the scene frame.</summary>
    [System.NonSerialized] public QuaternionD worldRotation = QuaternionD.identity;
    /// <summary>Angular velocity in world axes, radians per simulated second.</summary>
    [System.NonSerialized] public Vector3D worldAngularVelocity;
    /// <summary>
    /// Rate of change of <see cref="worldAngularVelocity"/>, radians per second squared. A
    /// tidally locked body speeds up and slows down with its eccentric orbit.
    /// </summary>
    [System.NonSerialized] public Vector3D worldAngularAcceleration;
    bool hasAngularVelocity;

    private double _mass;
    public double mass => _mass;

    private Rigidbody rb;
    private Transform cachedTransform;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        cachedTransform = transform;

        rb.isKinematic = true;
        rb.useGravity = false;

        worldPosition = new Vector3D(cachedTransform.position);
        worldVelocity = new Vector3D(initialVelocityVector);
        worldAcceleration = Vector3D.zero;
        worldRotation = new QuaternionD(cachedTransform.rotation);
        worldAngularVelocity = Vector3D.zero;
        worldAngularAcceleration = Vector3D.zero;
        hasAngularVelocity = false;

        RecalculateMass();
    }

    void OnValidate()
    {
        rb = GetComponent<Rigidbody>();
        if (rb == null) return;

        RecalculateMass();
        gameObject.name = bodyName;
    }

    /// <summary>
    /// Recalculate mass from radius and surface gravity.
    /// Formula: m = g * r� / G
    /// </summary>
    public void RecalculateMass()
    {
        _mass = surfaceGravity * radius * radius / StaticVariables.gravitationalConstant;

        rb.mass = (float)_mass;
    }

    /// <summary>Scene pose of the body in the current <see cref="SceneFrame"/>.</summary>
    void ScenePose(out Vector3 position, out Quaternion rotation)
    {
        ReferenceFrame frame = SceneFrame.Current;
        if (frame.IsBodyFixed && frame.body == this)
        {
            // Exact, so the frame body (and its colliders) stays still between origin shifts.
            position = (-frame.anchor).ToVector3();
            rotation = Quaternion.identity;
            return;
        }
        position = frame.WorldToScene(worldPosition).ToVector3();
        rotation = frame.WorldToSceneRotation(worldRotation).ToQuaternion();
    }

    /// <summary>
    /// Move the body to its scene pose at the next physics step. The frame body is not moved
    /// kinematically: it is static in its own frame and only teleported when the frame changes.
    /// </summary>
    public void UpdateRenderPosition()
    {
        ScenePose(out Vector3 position, out Quaternion rotation);
        if (SceneFrame.Current.IsBodyFixed && SceneFrame.Current.body == this)
        {
            if (rb.position != position || rb.rotation != rotation)
                SnapRenderPosition();
            return;
        }
        rb.MovePosition(position);
        rb.MoveRotation(rotation);
    }

    /// <summary>
    /// Move the body to its scene pose at once, without waiting for the next physics step.
    /// Used after the scene frame changes, so the body and the camera move in the same frame.
    /// </summary>
    public void SnapRenderPosition()
    {
        ScenePose(out Vector3 position, out Quaternion rotation);
        rb.position = position;
        rb.rotation = rotation;
        transform.SetPositionAndRotation(position, rotation);
    }

    /// <summary>
    /// Advance the world rotation by one step. Spinning bodies turn by initialRotationVector
    /// (degrees per second); tidally locked bodies turn by exactly the angle their target
    /// moved around them, so the same face keeps pointing at it. The scene rotation follows
    /// in <see cref="UpdateRenderPosition"/> or, with immediate, at once.
    /// </summary>
    public void UpdateRotation(float deltaTime, bool immediate = false)
    {
        QuaternionD previous = worldRotation;
        Vector3D previousAngularVelocity = worldAngularVelocity;
        // A locked body turns only from its second step on, once it knows the old direction.
        bool turned = tidalLockTarget == null || hasLockDirection;
        if (tidalLockTarget != null)
        {
            Vector3D direction = (tidalLockTarget.worldPosition - worldPosition).normalized;
            if (hasLockDirection)
                worldRotation = QuaternionD.Normalized(QuaternionD.FromToRotation(lastLockDirection, direction) * worldRotation);
            lastLockDirection = direction;
            hasLockDirection = true;
        }
        else
        {
            worldRotation = QuaternionD.Normalized(worldRotation * new QuaternionD(Quaternion.Euler(deltaTime * initialRotationVector)));
        }
        worldAngularVelocity = QuaternionD.AngularVelocity(previous, worldRotation, deltaTime);
        // The difference needs two real angular velocities; until then it would be a jump from zero.
        worldAngularAcceleration = hasAngularVelocity && turned && deltaTime > 0
            ? (worldAngularVelocity - previousAngularVelocity) / deltaTime
            : Vector3D.zero;
        hasAngularVelocity |= turned;

        if (immediate)
            SnapRenderPosition();
    }

    /// <summary>
    /// Initialize body with specific position and velocity.
    /// Useful for programmatic setup.
    /// </summary>
    public void Initialize(Vector3D position, Vector3D velocity, double bodyMass)
    {
        worldPosition = position;
        worldVelocity = velocity;
        worldAcceleration = Vector3D.zero;
        _mass = bodyMass;

        UpdateRenderPosition();
    }

    /// <summary>
    /// Calculate orbital velocity for circular orbit around a central mass.
    /// Useful for initial setup.
    /// </summary>
    public static Vector3D CalculateOrbitalVelocity(Vector3D position, Vector3D centerPosition, double centerMass)
    {
        Vector3D toCenter = centerPosition - position;
        double distance = toCenter.magnitude;

        if (distance < 0.01) return Vector3D.zero;

        double orbitalSpeed = System.Math.Sqrt(StaticVariables.gravitationalConstant * centerMass / distance);

        Vector3D up = Vector3D.up;
        Vector3D tangent = Vector3D.Cross(toCenter.normalized, up).normalized;

        return tangent * orbitalSpeed;
    }

    /// <summary>The full double state, including the step-to-step bookkeeping of the rotation.</summary>
    public void WriteState(SaveWriter w)
    {
        w.Write(worldPosition);
        w.Write(worldVelocity);
        w.Write(worldAcceleration);
        w.Write(worldRotation);
        w.Write(worldAngularVelocity);
        w.Write(worldAngularAcceleration);
        w.Write(lastLockDirection);
        w.Write(hasLockDirection);
        w.Write(hasAngularVelocity);
        w.Write(_mass);
    }

    /// <summary>Restore <see cref="WriteState"/>; the scene pose follows with <see cref="SnapRenderPosition"/>.</summary>
    public void ReadState(SaveReader r)
    {
        worldPosition = r.ReadVector3D();
        worldVelocity = r.ReadVector3D();
        worldAcceleration = r.ReadVector3D();
        worldRotation = r.ReadQuaternionD();
        worldAngularVelocity = r.ReadVector3D();
        worldAngularAcceleration = r.ReadVector3D();
        lastLockDirection = r.ReadVector3D();
        hasLockDirection = r.ReadBool();
        hasAngularVelocity = r.ReadBool();
        _mass = r.ReadDouble();
    }

    public Vector3 Position => cachedTransform.position;
    public Vector3 velocityVector => worldVelocity.ToVector3();
    public Vector3 accelerationVector => worldAcceleration.ToVector3();
    public Rigidbody Rigidbody => rb;
}