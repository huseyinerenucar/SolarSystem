using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Drives a <see cref="SuspensionVehicle"/> along a route without a player: pure pursuit for
/// the steering and a PI speed controller with a gravity feed-forward for throttle and brake.
/// The vehicle stays fully physical; the driver only sets its controls, as a player would.
/// Stage 1.6 in docs/yol-haritasi.md (the rival prototype).
///
/// The route is a polyline of points fixed on <see cref="body"/> (metres from its centre, body
/// axes, double), so it does not move with origin shifts or between physics islands. Every
/// <see cref="controlInterval"/> steps, after the physics step, the driver finds its place on
/// the route from the rear axle, aims at the point <see cref="Lookahead"/> metres further on,
/// and sets the controls held until the next update.
///
/// Speed is the least of the cruise speed, the turn limit √(a_lat / κ) and the stopping limit
/// √(2 a_brake d) before the end of an open route; at 1/6 g the friction circle is small
/// (μ g ≈ 1 m/s²), so both accelerations stay well under it. At the end the driver parks with
/// the parking brake, which lets the vehicle sleep.
///
/// Saved (<see cref="ISaveable"/>): the route, the cruise speed, where the driver is on the
/// route and its controller state. <see cref="body"/> is set by whoever builds the vehicle.
/// </summary>
[RequireComponent(typeof(SuspensionVehicle))]
public class RouteDriver : MonoBehaviour, ISaveable
{
    public CelestialBody body;
    [Tooltip("Route points, metres from the body's centre in its axes.")]
    public List<Vector3D> route = new();
    [Tooltip("Start again from the first point after the last.")]
    public bool loop;

    [Header("Speed")]
    public float cruiseSpeed = 5f;
    [Tooltip("Lateral acceleration the driver allows in turns, m/s².")]
    public float lateralAcceleration = 0.4f;
    [Tooltip("Deceleration the driver plans to stop with, m/s².")]
    public float plannedBraking = 0.4f;
    [Tooltip("Proportional and integral gains of the speed controller, 1/s and 1/s².")]
    public float speedGain = 0.6f, speedIntegralGain = 0.15f;

    [Header("Steering")]
    public float maxSteerAngle = 30f;
    [Tooltip("Fastest change of the steering angle, degrees per second.")]
    public float steerRate = 60f;
    [Tooltip("Look-ahead = clamp(base + gain × speed, min, max), metres.")]
    public float lookaheadBase = 4f, lookaheadGain = 1.5f, lookaheadMin = 5f, lookaheadMax = 20f;

    [Tooltip("Physics steps between control updates.")]
    [Min(1)] public int controlInterval = 5;
    [Tooltip("Distance from the end of an open route, metres, where the driver parks.")]
    public float arriveDistance = 1.5f;

    SuspensionVehicle vehicle;
    GravityBody gravity;
    SimulationLoop loop_;
    Vector3 rearAxle;
    float wheelbase;
    int segment;
    int countdown;
    float integral;

    /// <summary>True once an open route has been driven to its end and the vehicle parked.</summary>
    public bool Arrived { get; private set; }
    /// <summary>Distance driven along the route, metres (lap after lap on a loop).</summary>
    public double Progress { get; private set; }
    /// <summary>Distance from the rear axle to the route at the last update, metres.</summary>
    public float CrossTrackError { get; private set; }
    public float TargetSpeed { get; private set; }
    public float Lookahead { get; private set; }

    double lapStart;

    void Awake()
    {
        vehicle = GetComponent<SuspensionVehicle>();
        gravity = GetComponent<GravityBody>();
    }

    void OnEnable() => Subscribe();

    void Start()
    {
        Subscribe();
        Measure();
    }

    void OnDisable()
    {
        if (loop_ != null)
            loop_.AfterPhysicsStep -= Drive;
        loop_ = null;
    }

    void Subscribe()
    {
        if (loop_ != null || SimulationLoop.Instance == null)
            return;
        loop_ = SimulationLoop.Instance;
        loop_.AfterPhysicsStep += Drive;
    }

    /// <summary>Rear axle and wheelbase from the wheel mounts: steered wheels in front.</summary>
    void Measure()
    {
        float front = 0, rear = 0;
        int nf = 0, nr = 0;
        Vector3 rearSum = Vector3.zero;
        foreach (SuspensionVehicle.Wheel w in vehicle.wheels)
        {
            if (w.steer) { front += w.mount.z; nf++; }
            else { rear += w.mount.z; rearSum += w.mount; nr++; }
        }
        rearAxle = nr > 0 ? rearSum / nr : Vector3.zero;
        wheelbase = nf > 0 && nr > 0 ? Mathf.Max(0.5f, front / nf - rear / nr) : 2.5f;
    }

    /// <summary>Start a new route from its first point.</summary>
    public void SetRoute(IEnumerable<Vector3D> points, bool closed)
    {
        route.Clear();
        route.AddRange(points);
        loop = closed;
        segment = 0;
        integral = 0;
        Arrived = false;
        Progress = 0;
        lapStart = 0;
        vehicle.parkingBrake = false;
    }

    Vector3D ToBody(Vector3 scenePoint)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(gameObject.scene);
        Vector3D p = new(scenePoint);
        if (frame.IsBodyFixed && frame.body == body)
            return p + frame.anchor;
        return body.worldRotation.inverse * (frame.SceneToWorld(p) - body.worldPosition);
    }

    Vector3 ToScene(Vector3D bodyPoint)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(gameObject.scene);
        if (frame.IsBodyFixed && frame.body == body)
            return (bodyPoint - frame.anchor).ToVector3();
        return frame.WorldToScene(body.worldPosition + body.worldRotation * bodyPoint).ToVector3();
    }

    int Count => route.Count;
    Vector3D Point(int i) => route[loop ? (i % Count + Count) % Count : Math.Clamp(i, 0, Count - 1)];
    int Segments => loop ? Count : Count - 1;

    void Drive(float dt)
    {
        if (body == null || Count < 2 || Arrived || vehicle.Body.isKinematic)
            return;
        if (--countdown > 0)
            return;
        countdown = controlInterval;
        float interval = controlInterval * dt;

        Rigidbody rb = vehicle.Body;
        Vector3D rear = ToBody(transform.TransformPoint(rearAxle));

        // Advance along the route while the rear axle is past the end of the current segment.
        double along = 0;
        for (int guard = 0; guard < Count; guard++)
        {
            Vector3D a = Point(segment), b = Point(segment + 1);
            Vector3D ab = b - a;
            double length = ab.magnitude;
            along = length > 1e-9 ? Vector3D.Dot(rear - a, ab) / length : 0;
            if (along < length || (!loop && segment >= Segments - 1))
                break;
            segment++;
            if (loop && segment >= Count)
            {
                segment -= Count;
                lapStart += RouteLength();
            }
        }
        Vector3D s0 = Point(segment), s1 = Point(segment + 1);
        double segLength = (s1 - s0).magnitude;
        double t = segLength > 1e-9 ? Math.Clamp(along / segLength, 0, 1) : 0;
        Vector3D nearest = s0 + (s1 - s0) * t;
        // Sideways only: the route lies on the sphere, the ground has hills.
        Vector3D off = rear - nearest;
        Vector3D radial = nearest.normalized;
        CrossTrackError = (float)(off - radial * Vector3D.Dot(off, radial)).magnitude;
        Progress = lapStart + DistanceTo(segment) + t * segLength;

        float speed = Vector3.Dot(rb.linearVelocity, transform.forward);
        Lookahead = Mathf.Clamp(lookaheadBase + lookaheadGain * Mathf.Abs(speed), lookaheadMin, lookaheadMax);

        // The look-ahead point: walk on along the route.
        double remaining = Lookahead;
        Vector3D from = nearest;
        int k = segment;
        Vector3D target = from;
        double toEnd = 0;
        for (int guard = 0; guard <= Count; guard++)
        {
            Vector3D next = Point(k + 1);
            double d = (next - from).magnitude;
            if (d >= remaining)
            {
                target = from + (next - from) * (remaining / d);
                remaining = 0;
                break;
            }
            remaining -= d;
            from = next;
            target = next;
            k++;
            if (!loop && k >= Segments)
                break;
        }
        if (!loop)
            toEnd = (Point(segment + 1) - nearest).magnitude + RemainingAfter(segment + 1);

        // Pure pursuit from the rear axle, in the vehicle's plane.
        Vector3 local = transform.InverseTransformPoint(ToScene(target)) - rearAxle;
        float ld2 = Mathf.Max(local.x * local.x + local.z * local.z, 1f);
        float curvature = 2f * local.x / ld2;
        float steer = Mathf.Atan(curvature * wheelbase) * Mathf.Rad2Deg;
        if (local.z < 0)
            steer = Mathf.Sign(local.x) * maxSteerAngle; // target behind: turn hard
        steer = Mathf.Clamp(steer, -maxSteerAngle, maxSteerAngle);
        vehicle.steerAngle = Mathf.MoveTowards(vehicle.steerAngle, steer, steerRate * interval);

        float target_ = cruiseSpeed;
        target_ = Mathf.Min(target_, Mathf.Sqrt(lateralAcceleration / Mathf.Max(Mathf.Abs(curvature), 1e-4f)));
        if (local.z < 0)
            target_ = Mathf.Min(target_, 1f);
        if (!loop)
        {
            target_ = Mathf.Min(target_, Mathf.Sqrt(2f * plannedBraking * Mathf.Max(0f, (float)toEnd - arriveDistance * 0.5f)));
            if (toEnd < arriveDistance && Mathf.Abs(speed) < 0.3f)
            {
                Park();
                return;
            }
        }
        TargetSpeed = target_;

        // Speed: PI on the forward speed plus what holds against gravity along the heading.
        float error = target_ - speed;
        float feedForward = gravity != null ? -Vector3.Dot(gravity.Acceleration, transform.forward) : 0f;
        float command = speedGain * error + speedIntegralGain * integral + feedForward;
        float mass = rb.mass;
        int driven = 0, all = vehicle.wheels.Length;
        foreach (SuspensionVehicle.Wheel w in vehicle.wheels)
            if (w.drive)
                driven++;
        float maxDrive = vehicle.driveForce * driven / mass;
        float maxBrake = vehicle.brakeForce * all / mass;
        bool saturated = command > maxDrive || command < -maxBrake;
        if (!saturated)
            integral = Mathf.Clamp(integral + error * interval, -5f, 5f);

        vehicle.parkingBrake = false;
        if (command > 0.02f)
        {
            vehicle.throttle = Mathf.Clamp01(command / Mathf.Max(maxDrive, 1e-3f));
            vehicle.brake = 0f;
        }
        else if (command < -0.02f)
        {
            vehicle.throttle = 0f;
            vehicle.brake = Mathf.Clamp01(-command / Mathf.Max(maxBrake, 1e-3f));
        }
        else
        {
            vehicle.throttle = 0f;
            vehicle.brake = 0f;
        }
    }

    double RemainingAfter(int index)
    {
        double sum = 0;
        for (int i = index; i < Count - 1; i++)
            sum += (route[i + 1] - route[i]).magnitude;
        return sum;
    }

    double DistanceTo(int index)
    {
        double sum = 0;
        for (int i = 0; i < index; i++)
            sum += (Point(i + 1) - Point(i)).magnitude;
        return sum;
    }

    double RouteLength()
    {
        double sum = 0;
        for (int i = 0; i < Segments; i++)
            sum += (Point(i + 1) - Point(i)).magnitude;
        return sum;
    }

    void Park()
    {
        vehicle.throttle = 0f;
        vehicle.brake = 1f;
        vehicle.parkingBrake = true;
        vehicle.steerAngle = 0f;
        integral = 0f;
        Arrived = true;
    }

    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        w.Write(cruiseSpeed);
        w.Write(loop);
        w.Write(route.Count);
        foreach (Vector3D p in route)
            w.Write(p);
        w.Write(segment);
        w.Write(countdown);
        w.Write(integral);
        w.Write(Arrived);
        w.Write(Progress);
        w.Write(lapStart);
    }

    public void ReadState(SaveReader r)
    {
        cruiseSpeed = r.ReadFloat();
        loop = r.ReadBool();
        int count = r.ReadInt();
        if (count < 0 || count > 1 << 20)
            throw new System.IO.InvalidDataException($"Bad route length {count}.");
        route.Clear();
        for (int i = 0; i < count; i++)
            route.Add(r.ReadVector3D());
        segment = r.ReadInt();
        countdown = r.ReadInt();
        integral = r.ReadFloat();
        Arrived = r.ReadBool();
        Progress = r.ReadDouble();
        lapStart = r.ReadDouble();
    }

    /// <summary>
    /// A closed route: <paramref name="points"/> points on a circle of <paramref name="radius"/>
    /// metres around the surface point in direction <paramref name="centre"/>, at
    /// <paramref name="bodyRadius"/> from the body's centre, driven clockwise seen from above.
    /// The driver measures in 3D, so on ground far from that radius move each point onto the
    /// ground (as <see cref="RivalFleet"/> does).
    /// </summary>
    public static List<Vector3D> Circle(Vector3D centre, double bodyRadius, double radius, int points)
    {
        Vector3D up = centre.normalized;
        Vector3D helper = Math.Abs(up.y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0);
        Vector3D e1 = Vector3D.Cross(up, helper).normalized;
        Vector3D e2 = Vector3D.Cross(up, e1);
        var result = new List<Vector3D>(points);
        double angle = radius / bodyRadius;
        for (int i = 0; i < points; i++)
        {
            double a = 2 * Math.PI * i / points;
            Vector3D dir = (up * Math.Cos(angle) + (e1 * Math.Cos(a) + e2 * Math.Sin(a)) * Math.Sin(angle)).normalized;
            result.Add(dir * bodyRadius);
        }
        return result;
    }
}
