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
    public bool skipGeneration = false;

    [Header("Initial Conditions")]
    public Vector3D initialVelocityVector = Vector3D.zero;
    public Vector3D initialRotationVector = new(0, 10, 0);

    [Tooltip("When set, the body keeps the same face toward this body (tidal lock) and initialRotationVector is ignored.")]
    public CelestialBody tidalLockTarget;
    private Vector3 lastLockDirection;
    private bool hasLockDirection;

    [System.NonSerialized] public Vector3D worldPosition;
    [System.NonSerialized] public Vector3D worldVelocity;
    [System.NonSerialized] public Vector3D worldAcceleration;

    private double _mass;
    public double mass => _mass;

    private Rigidbody rb;
    private Transform cachedTransform;

    private static Vector3D s_worldOrigin = Vector3D.zero;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        cachedTransform = transform;

        rb.isKinematic = true;
        rb.useGravity = false;

        worldPosition = new Vector3D(cachedTransform.position);
        worldVelocity = new Vector3D(initialVelocityVector);
        worldAcceleration = Vector3D.zero;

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

    /// <summary>
    /// Update Unity transform from double precision world position.
    /// Converts to float relative to current world origin.
    /// </summary>
    public void UpdateRenderPosition()
    {
        Vector3D relativePosition = worldPosition - s_worldOrigin;
        rb.MovePosition(relativePosition.ToVector3());
    }

    /// <summary>
    /// Move the body to its render position at once, without waiting for the next physics step.
    /// Used after the floating origin moves, so the body and the camera move in the same frame.
    /// </summary>
    public void SnapRenderPosition()
    {
        Vector3 position = (worldPosition - s_worldOrigin).ToVector3();
        rb.position = position;
        transform.position = position;
    }

    /// <summary>
    /// Apply rotation based on initial rotation vector. With immediate, the rotation is set
    /// at once instead of at the next physics step, so many steps can run in one frame.
    /// </summary>
    public void UpdateRotation(float deltaTime, bool immediate = false)
    {
        if (tidalLockTarget != null)
        {
            // Turn by exactly the angle the target moved around this body, so the same face keeps pointing at it.
            Vector3 direction = (tidalLockTarget.worldPosition - worldPosition).ToVector3().normalized;
            if (hasLockDirection)
                Rotate(Quaternion.FromToRotation(lastLockDirection, direction) * rb.rotation, immediate);
            lastLockDirection = direction;
            hasLockDirection = true;
            return;
        }

        Quaternion delta = Quaternion.Euler(deltaTime * initialRotationVector);
        Rotate(rb.rotation * delta, immediate);
    }

    void Rotate(Quaternion rotation, bool immediate)
    {
        if (!immediate)
        {
            rb.MoveRotation(rotation);
            return;
        }
        rb.rotation = rotation;
        transform.rotation = rotation;
    }

    /// <summary>
    /// Set the world origin for all celestial bodies.
    /// Used by floating origin system.
    /// </summary>
    public static void SetWorldOrigin(Vector3D newOrigin)
    {
        s_worldOrigin = newOrigin;
    }

    /// <summary>
    /// Get the current world origin.
    /// </summary>
    public static Vector3D GetWorldOrigin()
    {
        return s_worldOrigin;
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

    public Vector3 Position => cachedTransform.position;
    public Vector3 velocityVector => worldVelocity.ToVector3();
    public Vector3 accelerationVector => worldAcceleration.ToVector3();
    public Rigidbody Rigidbody => rb;
}