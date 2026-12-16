using UnityEngine;

/// <summary>
/// The person in a manned vehicle's seat, in a pressure suit (stage 3.4). They sit there whether
/// the player operates the vehicle or not, and breathe on every step of the clock
/// (<see cref="SimulationLoop.OrbitStepped"/>), also while the vehicle sleeps, is in an island or
/// time runs fast. Standing at a base's <see cref="LifeSupportPoint"/> they breathe its oxygen
/// and their tanks fill, so waiting at the base costs nothing.
///
/// Each worse <see cref="SuitState"/> is an event on the clock, which stops fast-forward. It is
/// scheduled for the step it happens in rather than watched by a clock monitor: the warning
/// given is part of the suit's saved state, so a load does not give it again. A dead driver
/// leaves the controls for good; what a death costs the company is stage 6.3.
/// </summary>
[RequireComponent(typeof(DriveStation))]
public class SuitedDriver : MonoBehaviour, ISaveable
{
    [Tooltip("Metabolic rate while driving, W. Apollo 16's crew averaged 532 Btu/h riding the rover (NTRS 19730008098, table 7).")]
    public float drivingWatts = 156f;
    [Tooltip("Metabolic rate while the vehicle stands, W: 500 kJ/h, nominal activity in BVAD Rev2 table 3-23 (NTRS 20210024855).")]
    public float restingWatts = 139f;

    DriveStation station;
    SimulationLoop loop;

    public SuitOxygen Oxygen { get; } = new();
    public bool Alive => Oxygen.State != SuitState.Dead;

    /// <summary>Breathing a base's oxygen at the last step.</summary>
    public bool OnBaseSupply { get; private set; }

    /// <summary>Seconds left in the supply being breathed, as if driving: the estimate does not jump at each stop.</summary>
    public double TimeLeft => Oxygen.TimeLeft(drivingWatts);

    void Awake() => station = GetComponent<DriveStation>();
    void OnEnable() => Bind(SimulationLoop.Instance);
    void Start() => Bind(SimulationLoop.Instance);
    void OnDisable() => Bind(null);

    void Bind(SimulationLoop next)
    {
        if (next == loop)
            return;
        if (loop != null)
            loop.OrbitStepped -= OnStep;
        loop = next;
        if (loop != null)
            loop.OrbitStepped += OnStep;
    }

    void OnStep(double dt, bool full)
    {
        if (!Alive)
            return;
        bool standing = station.AtRest;
        LifeSupportPoint supply = standing ? Supply() : null;
        OnBaseSupply = supply != null;
        if (OnBaseSupply)
        {
            Oxygen.Refill(dt, supply.fillTime);
            return;
        }
        SuitState before = Oxygen.State;
        Oxygen.Breathe(standing ? restingWatts : drivingWatts, dt);
        SuitState now = Oxygen.State;
        if (now <= before)
            return;
        if (now == SuitState.Dead)
            station.Release();
        // The clock tests its events at the end of this step.
        loop.Clock.Schedule($"{station.displayName}: {Message(now)}", loop.Clock.Time);
    }

    LifeSupportPoint Supply()
    {
        CelestialBody body = station.surface != null ? station.surface.Body : null;
        return body != null
            ? LifeSupportPoint.At(body, BodyAxes.FromScene(body, gameObject.scene, transform.position))
            : null;
    }

    static string Message(SuitState state) => state switch
    {
        SuitState.Low => "oxygen low",
        SuitState.Reserve => "main oxygen tank empty, 30 min of reserve",
        _ => "driver dead, out of oxygen",
    };

    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        Oxygen.Write(w);
        w.Write(OnBaseSupply);
    }

    public void ReadState(SaveReader r)
    {
        Oxygen.Read(r);
        OnBaseSupply = r.ReadBool();
    }
}
