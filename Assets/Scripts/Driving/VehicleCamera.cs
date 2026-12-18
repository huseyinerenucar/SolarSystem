using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Places the player's camera rig on the vehicle being driven, after <see cref="InterpolatedBody"/>
/// has drawn it: an outside camera that orbits a manned vehicle above the ground, or an unmanned
/// vehicle's own camera. The rig stays the floating origin's reference, so the scene follows
/// the vehicle. While attached its rigidbody is kinematic and its colliders are off; the
/// <see cref="FreeCamera"/> is suspended and takes the view over again on <see cref="Detach"/>.
/// </summary>
[RequireComponent(typeof(FreeCamera), typeof(Rigidbody))]
[DefaultExecutionOrder(110)]
public class VehicleCamera : MonoBehaviour
{
    public float mouseSensitivity = 0.15f;
    public float minDistance = 4f, maxDistance = 40f;
    [Tooltip("How fast the outside camera swings behind the vehicle, 1/s.")]
    public float followRate = 2f;
    [Tooltip("Least height of the outside camera above the ground, metres.")]
    public float groundClearance = 0.5f;
    [Tooltip("Radius swept by the outside camera to keep its near plane clear, metres.")]
    [Min(0.01f)] public float collisionRadius = 0.3f;

    /// <summary>View angles: outside, about the vehicle's heading; on board, about its axes. Degrees.</summary>
    [HideInInspector] public float yaw, pitch;
    /// <summary>Distance of the outside camera, metres.</summary>
    [HideInInspector] public float distance = 9f;

    const float OutsidePitch = 18f;
    const double PivotHeight = 1.2;
    const float BoomReturnTime = 0.5f;

    FreeCamera free;
    Rigidbody rb;
    Camera view;
    DriveStation station;
    InterpolatedBody drawn;
    CelestialBody body;
    readonly List<Collider> switchedOff = new();
    readonly RaycastHit[] boomHits = new RaycastHit[128];
    double boomLength;
    // Heading the outside camera looks along, body axes.
    Vector3 heading;

    /// <summary>The vehicle the view is on, or null.</summary>
    public DriveStation Station => station;
    /// <summary>True from <see cref="Attach"/> to <see cref="Detach"/>, even if the vehicle has been destroyed since.</summary>
    public bool Attached { get; private set; }
    /// <summary>Orbit outside whatever the vehicle's controls, as the garage does: set before <see cref="Attach"/>.</summary>
    public bool Showroom { get; set; }

    bool Outside => Showroom || station.mode == DriveMode.Seat;

    void Awake()
    {
        free = GetComponent<FreeCamera>();
        rb = GetComponent<Rigidbody>();
        view = GetComponentInChildren<Camera>();
    }

    /// <summary>
    /// Follow a vehicle. With <paramref name="bring"/> the main scene is brought to it (a
    /// vehicle far away is in an island) and the view starts behind it; without, the scene
    /// and the angles are as a load left them.
    /// </summary>
    public void Attach(DriveStation target, bool bring = true)
    {
        station = target;
        Attached = true;
        drawn = target.GetComponent<InterpolatedBody>();
        body = target.surface != null ? target.surface.Body : null;
        free.Suspended = true;
        // Kinematic: a frame switch would otherwise leave the rig with the frames' relative velocity.
        rb.isKinematic = true;
        // Not detectCollisions: scene queries (the wheels' sweeps) would still hit the colliders.
        foreach (Collider c in GetComponentsInChildren<Collider>())
            if (c.enabled)
            {
                c.enabled = false;
                switchedOff.Add(c);
            }
        heading = Vector3.zero;
        boomLength = distance;
        if (bring)
        {
            yaw = 0f;
            pitch = Outside ? OutsidePitch : 0f;
            BringScene();
        }
        Follow(1f);
    }

    /// <summary>Give the view back to the free camera, where it is now.</summary>
    public void Detach()
    {
        Vector3 forward = view.transform.forward;
        Vector3 up = body != null ? Up() : transform.up;
        Release();
        Vector3 level = Vector3.ProjectOnPlane(forward, up);
        if (level.sqrMagnitude < 1e-6f)
            level = Vector3.ProjectOnPlane(view.transform.up, up);
        free.LookFrom(level.normalized, up, -Mathf.Asin(Mathf.Clamp(Vector3.Dot(forward, up), -1f, 1f)) * Mathf.Rad2Deg);
    }

    /// <summary>Stop following and free the rig without turning the view (a load has just set it).</summary>
    public void Release()
    {
        Attached = false;
        station = null;
        drawn = null;
        rb.isKinematic = false;
        rb.position = transform.position;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        foreach (Collider c in switchedOff)
            if (c != null)
                c.enabled = true;
        switchedOff.Clear();
        free.Suspended = false;
    }

    /// <summary>Turn the view by a pointer movement and zoom the outside camera by scroll notches.</summary>
    public void Look(Vector2 delta, float zoom)
    {
        if (station == null)
            return;
        yaw += delta.x * mouseSensitivity;
        pitch -= delta.y * mouseSensitivity;
        if (Outside)
        {
            yaw = Mathf.Repeat(yaw + 180f, 360f) - 180f;
            pitch = Mathf.Clamp(pitch, -20f, 85f);
            distance = Mathf.Clamp(distance * Mathf.Pow(0.9f, zoom), minDistance, maxDistance);
        }
        else
        {
            yaw = Mathf.Clamp(yaw, -120f, 120f);
            pitch = Mathf.Clamp(pitch, -45f, 60f);
        }
    }

    /// <summary>
    /// Move the main scene's origin and frame to the vehicle and let the director bring the
    /// vehicle into it. Only between steps: the frame and the scene are at the same time then.
    /// </summary>
    void BringScene()
    {
        FloatingOriginController origin = SimulationLoop.Instance != null ? SimulationLoop.Instance.FloatingOrigin : null;
        if (body == null || origin == null)
            return;
        Vector3D at = BodyAxes.FromScene(body, station.gameObject.scene, station.transform.position);
        // Far from the origin a float scene position is metres off: place again in each new frame.
        MoveRig(at);
        origin.UpdateFrame();
        MoveRig(at);
        origin.ForceOriginShift();
        MoveRig(at);
        if (station.surface.Director != null)
            station.surface.Director.Check();
    }

    void MoveRig(Vector3D bodyPoint)
    {
        transform.position = BodyAxes.ToScene(body, gameObject.scene, bodyPoint);
        rb.position = transform.position;
        Physics.SyncTransforms();
    }

    void LateUpdate()
    {
        if (station != null)
            Follow(1f - Mathf.Exp(-followRate * Time.unscaledDeltaTime));
    }

    Vector3 Up()
    {
        Vector3D p = BodyAxes.FromScene(body, gameObject.scene, transform.position);
        return (BodyAxes.ToSceneRotation(body, gameObject.scene) * (p / p.magnitude).ToVector3()).normalized;
    }

    void Follow(float turn)
    {
        if (station.gameObject.scene != gameObject.scene)
        {
            BringScene();
            if (station.gameObject.scene != gameObject.scene)
                return;
        }
        // Just attached, the body may not have been drawn in this scene yet.
        bool useDrawn = drawn != null && turn < 1f;
        Vector3 position = useDrawn ? drawn.DrawnPosition : station.transform.position;
        Quaternion rotation = useDrawn ? drawn.DrawnRotation : station.transform.rotation;
        if (Outside && body != null)
            OrbitAbove(position, rotation * Vector3.forward, turn);
        else
            transform.SetPositionAndRotation(position + rotation * station.cameraMount, rotation * Quaternion.Euler(pitch, yaw, 0f));
        view.transform.localRotation = Quaternion.identity;
    }

    /// <summary>The outside camera, worked out in body axes where the ground and the vertical are fixed.</summary>
    void OrbitAbove(Vector3 position, Vector3 forward, float turn)
    {
        Quaternion toScene = BodyAxes.ToSceneRotation(body, gameObject.scene);
        Vector3D at = BodyAxes.FromScene(body, gameObject.scene, position);
        Vector3D vertical = at / at.magnitude;
        Vector3 up = vertical.ToVector3();
        Vector3 ahead = Vector3.ProjectOnPlane(Quaternion.Inverse(toScene) * forward, up);
        if (heading == Vector3.zero)
            heading = ahead;
        // A vehicle on its nose has no heading: keep the last one.
        if (ahead.sqrMagnitude > 0.01f)
            heading = Vector3.Slerp(heading.normalized, ahead.normalized, turn);
        heading = Vector3.ProjectOnPlane(heading, up).normalized;
        if (heading == Vector3.zero)
            heading = Vector3.ProjectOnPlane(Vector3.right, up).normalized;

        Quaternion look = Quaternion.LookRotation(heading, up) * Quaternion.Euler(pitch, yaw, 0f);
        Vector3D pivot = at + vertical * PivotHeight;
        Vector3D back = new(look * Vector3.back);
        double limit = Boom(pivot, back);
        if (!Showroom)
        {
            Vector3 start = BodyAxes.ToScene(body, station.gameObject.scene, pivot);
            limit = ObstacleLimit(start, toScene * back.ToVector3(), limit);
            // Retract immediately, but ease back out even while the simulation is paused.
            if (limit > boomLength)
                limit -= (limit - boomLength) * Mathf.Exp(-Time.unscaledDeltaTime / BoomReturnTime);
        }
        boomLength = limit;
        Vector3D eye = pivot + back * boomLength;
        transform.SetPositionAndRotation(BodyAxes.ToScene(body, gameObject.scene, eye), toScene * look);
    }

    double ObstacleLimit(Vector3 start, Vector3 direction, double limit)
    {
        PhysicsScene physics = PhysicsIsland.PhysicsOf(station.gameObject.scene);
        int count = physics.SphereCast(start, collisionRadius, direction, boomHits, (float)limit,
            ~0, QueryTriggerInteraction.Ignore);
        Rigidbody vehicle = station.Vehicle.Body;
        // Multi-hit sweeps are unordered and can include several parts of our own vehicle. A
        // collider the sweep starts inside (distance 0: cargo falling through the chassis, a
        // structure the vehicle is parked against) is skipped; it would pull the camera into the pivot.
        for (int i = 0; i < count; i++)
            if (boomHits[i].distance > 0f && boomHits[i].distance < limit && boomHits[i].rigidbody != vehicle)
                limit = boomHits[i].distance;
        return limit;
    }

    /// <summary>How far back the camera can go before the ground comes closer than <see cref="groundClearance"/>.</summary>
    double Boom(Vector3D pivot, Vector3D back)
    {
        const int samples = 12;
        double reached = 0, above = Clear(pivot);
        for (int i = 1; i <= samples; i++)
        {
            double s = distance * i / samples;
            double next = Clear(pivot + back * s);
            if (next < 0)
                // Where the clearance runs out between the two samples, so the boom does not jump.
                return above > 0 ? reached + (s - reached) * above / (above - next) : reached;
            reached = s;
            above = next;
        }
        return reached;
    }

    double Clear(Vector3D p) => station.surface.Altitude(new double3(p.x, p.y, p.z)) - groundClearance;
}
