using System.Collections.Generic;
using UnityEngine;

/// <summary>Where a vehicle's operator is.</summary>
public enum DriveMode
{
    /// <summary>In the vehicle's seat: local controls, no radio needed, seen from outside.</summary>
    Seat,
    /// <summary>At the base: driven over the radio, seen through the vehicle's own camera.</summary>
    Remote,
}

/// <summary>
/// The controls of a vehicle that a person drives: a seat, or a receiver driven from the base.
/// The operator's command (<see cref="Command"/>) is turned into throttle, brake and steering at
/// the start of each of the vehicle's steps (<see cref="SuspensionVehicle.Controlling"/>), so it
/// acts in that step. Driving against the motion brakes first, then reverses; without a command
/// the vehicle slows gently and then holds. Steering turns at a limited rate, and less at
/// speed, so that a full key press does not roll the vehicle over.
///
/// A vehicle nobody operates brakes to a stop and parks. So does a remote one without a link to a
/// base antenna: the starter vehicle's receiver does that. It is a property of this station, not
/// of every design (game design document, section 8).
///
/// The station owns the vehicle's control fields: do not put a <see cref="RouteDriver"/> beside it.
/// </summary>
[RequireComponent(typeof(SuspensionVehicle))]
public class DriveStation : MonoBehaviour, ISaveable
{
    public DriveMode mode;
    public string displayName = "Rover";
    [Tooltip("The ground the vehicle drives on: terrain for its radio link and its outside camera.")]
    public MoonSurface surface;
    [Tooltip("On-board camera, vehicle axes.")]
    public Vector3 cameraMount = new(0, 1.5f, 1.2f);
    [Tooltip("Receiver antenna, vehicle axes.")]
    public Vector3 antennaMount = new(0, 1.7f, 0);

    [Header("Handling")]
    public float maxSteerAngle = 30f;
    [Tooltip("Degrees per second.")]
    public float steerRate = 60f;
    [Tooltip("Sideways acceleration that the steering limit allows at speed, m/s².")]
    public float lateralAcceleration = 0.6f;
    [Tooltip("Braking when driving against the motion, m/s².")]
    public float serviceDeceleration = 0.8f;
    [Tooltip("Braking without a command, m/s².")]
    public float coastDeceleration = 0.4f;
    [Tooltip("Steps between checks of the radio link.")]
    [Min(1)] public int linkInterval = 25;

    const float HoldSpeed = 0.15f;
    const float ReverseSpeed = 0.3f;

    static readonly List<DriveStation> all = new();

    SuspensionVehicle vehicle;
    SuitedDriver driver;
    int linkCountdown;
    float drive, steer;

    /// <summary>Enabled stations.</summary>
    public static IReadOnlyList<DriveStation> All => all;

    public SuspensionVehicle Vehicle => vehicle != null ? vehicle : vehicle = GetComponent<SuspensionVehicle>();

    /// <summary>Somebody is at the controls (which for a remote vehicle may still have no signal).</summary>
    public bool Operated { get; private set; }

    /// <summary>The operator's parking brake.</summary>
    public bool ParkingBrake { get; set; }

    /// <summary>Radio link to the base at the last check; a seat needs none.</summary>
    public LinkState Link { get; private set; } = LinkState.Good;

    /// <summary>The person in the seat, or null: an unmanned vehicle has none.</summary>
    public SuitedDriver Driver => driver != null || TryGetComponent(out driver) ? driver : null;

    /// <summary>
    /// The vehicle has what its mode needs: a seat, or a camera and a receiver.
    /// <see cref="VehicleAssembly"/> sets it from the parts.
    /// </summary>
    public bool Equipped { get; set; } = true;

    /// <summary>False without the controls' parts, or once the person in the seat is dead: nobody can operate the vehicle.</summary>
    public bool CanOperate => Equipped && (Driver == null || Driver.Alive);

    /// <summary>Do the operator's commands reach the vehicle?</summary>
    public bool InControl => Operated && CanOperate && (mode == DriveMode.Seat || Link != LinkState.Lost);

    /// <summary>Speed along the vehicle's heading, m/s; negative in reverse.</summary>
    public float ForwardSpeed => Vector3.Dot(Vehicle.Body.linearVelocity, transform.forward);

    /// <summary>Standing still on its brakes: time may run faster.</summary>
    public bool AtRest => Vehicle.Body.IsSleeping() ||
        (Vehicle.Parked && Vehicle.Body.linearVelocity.magnitude < 0.05f && Vehicle.Body.angularVelocity.magnitude < 0.05f);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => all.Clear();

    void OnEnable()
    {
        all.Add(this);
        Vehicle.Controlling += Control;
    }

    void OnDisable()
    {
        all.Remove(this);
        Vehicle.Controlling -= Control;
    }

    /// <summary>Take the controls. False if the vehicle is remote and out of contact, its controls are missing or its driver is dead.</summary>
    public bool Take()
    {
        if (!CanOperate || (TryGetComponent(out VehicleAssembly assembly) && assembly.Busy != null))
            return false;
        CheckLink();
        if (mode == DriveMode.Remote && Link == LinkState.Lost)
            return false;
        Operated = true;
        ParkingBrake = false;
        Command(0, 0);
        return true;
    }

    /// <summary>Leave the controls: the vehicle brakes to a stop and parks.</summary>
    public void Release()
    {
        Operated = false;
        Command(0, 0);
    }

    /// <summary>The operator's command: drive −1 (reverse) to 1, steer −1 (left) to 1. It holds until the next one.</summary>
    public void Command(float driveCommand, float steerCommand)
    {
        drive = Mathf.Clamp(driveCommand, -1f, 1f);
        steer = Mathf.Clamp(steerCommand, -1f, 1f);
    }

    /// <summary>Test the radio link now.</summary>
    public void CheckLink()
    {
        linkCountdown = linkInterval;
        if (mode == DriveMode.Seat)
        {
            Link = LinkState.Good;
            return;
        }
        Link = surface != null && surface.Body != null
            ? CommsAntenna.Best(surface, BodyAxes.FromScene(surface.Body, gameObject.scene, transform.TransformPoint(antennaMount)))
            : LinkState.Lost;
    }

    void Control(float dt)
    {
        // Both ends of a sleeping vehicle's link stand still, so it cannot change.
        if (Operated && mode == DriveMode.Remote && !vehicle.Body.IsSleeping() && --linkCountdown <= 0)
            CheckLink();

        float speed = ForwardSpeed;
        if (!InControl || ParkingBrake)
        {
            // Full brakes take the speed off; the parking brake then holds (and lets it sleep).
            vehicle.throttle = 0f;
            vehicle.brake = 1f;
            vehicle.parkingBrake = vehicle.Body.linearVelocity.magnitude < ReverseSpeed;
            if (!InControl)
                return;
        }
        else
        {
            vehicle.parkingBrake = false;
            bool against = Mathf.Abs(speed) > ReverseSpeed && speed * drive < 0f;
            if (Mathf.Abs(drive) < 0.01f)
            {
                vehicle.throttle = 0f;
                vehicle.brake = Mathf.Abs(speed) < HoldSpeed ? 1f : BrakeFor(coastDeceleration);
            }
            else
            {
                vehicle.throttle = against ? 0f : drive;
                vehicle.brake = against ? Mathf.Abs(drive) * BrakeFor(serviceDeceleration) : 0f;
            }
        }
        vehicle.steerAngle = Mathf.MoveTowards(vehicle.steerAngle, steer * SteerLimit(speed), steerRate * dt);
    }

    /// <summary>The brake setting that slows the vehicle at <paramref name="deceleration"/> on level ground.</summary>
    float BrakeFor(float deceleration) =>
        Mathf.Clamp01(vehicle.Body.mass * deceleration / Mathf.Max(1f, vehicle.wheels.Length * vehicle.brakeForce));

    /// <summary>Largest steering angle at a speed, degrees: v²/R stays under <see cref="lateralAcceleration"/>.</summary>
    public float SteerLimit(float speed)
    {
        float front = float.MinValue, rear = float.MaxValue;
        foreach (SuspensionVehicle.Wheel w in Vehicle.wheels)
        {
            front = Mathf.Max(front, w.mount.z);
            rear = Mathf.Min(rear, w.mount.z);
        }
        float wheelbase = Mathf.Max(0.1f, front - rear);
        float angle = Mathf.Atan(wheelbase * lateralAcceleration / Mathf.Max(speed * speed, 1e-3f)) * Mathf.Rad2Deg;
        return Mathf.Min(maxSteerAngle, angle);
    }

    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        w.Write(Operated);
        w.Write(ParkingBrake);
        w.Write((int)Link);
        w.Write(linkCountdown);
        w.Write(drive);
        w.Write(steer);
    }

    public void ReadState(SaveReader r)
    {
        Operated = r.ReadBool();
        ParkingBrake = r.ReadBool();
        Link = (LinkState)r.ReadInt();
        linkCountdown = r.ReadInt();
        drive = r.ReadFloat();
        steer = r.ReadFloat();
    }
}
