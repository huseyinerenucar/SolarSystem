using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Recovery of a stranded vehicle (before stage 4.4): a friendly company brings it back to the
/// base, as the help of §4 of the design document. It is called from outside the vehicle, so it
/// also works after a lost radio link, a rollover or the driver's death.
///
/// The price is game time: the vehicle is locked where it stands (<see cref="VehicleAssembly.Busy"/>)
/// until a clock event an hour later. Then, between physics steps, it is put upright on free,
/// gentle ground at the base; its wear, cargo damage and dead driver stay as they are. The
/// company's cargo aboard, or loose or standing within <see cref="CargoReach"/> of the vehicle,
/// goes back where it came from: a contract's crate (while the contract is open) to its
/// pickup point, a crate of parts to the supplier's depot, its parts still the player's. Recovery
/// must not carry cargo where the player wants it: a parts crate standing in the workshop would
/// unpack itself.
///
/// A saved entity of kind <see cref="Kind"/>, made and adopted by <see cref="PlayerFleet"/>; it
/// holds the calls under way. The company knows where every vehicle is for now (until stage 8.6).
/// </summary>
public class VehicleRecovery : MonoBehaviour, ISaveable
{
    public const string Kind = "vehicle-recovery", Id = "player-recovery";
    /// <summary>Game seconds from the call until the vehicle stands at the base.</summary>
    public const double Duration = 3600;
    /// <summary>Metres around the vehicle in which the company's cargo is brought back too.</summary>
    public const double CargoReach = 30;
    /// <summary>Highest altitude above the ground, metres, at which a vehicle counts as on the surface.</summary>
    const double SurfaceAltitude = 50;
    const double FirstRing = 8, LastRing = 60, RingStep = 4, Margin = 1;

    public struct Request
    {
        /// <summary>The vehicle's <see cref="SaveId"/>.</summary>
        public string vehicle;
        public double end;
    }

    readonly List<Request> calls = new();
    /// <summary>Waiting vehicles by id: when each looks for free ground again (real time).</summary>
    readonly Dictionary<string, float> retryAt = new();
    PlayerFleet fleet;
    MoonSurface surface;

    public static VehicleRecovery Instance { get; private set; }

    /// <summary>The calls under way, in the order they were made.</summary>
    public IReadOnlyList<Request> Calls => calls;

    void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    public static GameObject Build()
    {
        var go = new GameObject("Vehicle Recovery");
        go.AddComponent<SaveId>().kind = Kind;
        go.AddComponent<VehicleRecovery>();
        return go;
    }

    /// <summary>
    /// Take the calls over for this fleet (after the rovers): lock their vehicles again and give
    /// each call its clock event, unless the event has fired already (a save made between it
    /// and the frame that moves the vehicle). A call whose vehicle is gone is dropped.
    /// </summary>
    public void Adopt(PlayerFleet owner, MoonSurface moon)
    {
        fleet = owner;
        surface = moon;
        Instance = this;
        retryAt.Clear();
        GameClock clock = SimulationLoop.Instance != null ? SimulationLoop.Instance.Clock : null;
        for (int i = calls.Count - 1; i >= 0; i--)
        {
            VehicleAssembly vehicle = VehicleOf(calls[i]);
            if (vehicle == null)
            {
                Debug.LogWarning($"VehicleRecovery: the recovery of '{calls[i].vehicle}' is dropped: the vehicle is not in the game.", this);
                calls.RemoveAt(i);
                continue;
            }
            vehicle.Busy = BusyText(calls[i]);
            if (clock != null && Event(calls[i]) == null && !clock.IsDue(calls[i].end))
                clock.Schedule(EventName(calls[i], vehicle), calls[i].end);
        }
    }

    /// <summary>The recovery under way for this vehicle, if any.</summary>
    public bool Recovering(Component vehicle) =>
        vehicle.TryGetComponent(out SaveId id) && calls.Exists(c => c.vehicle == id.id);

    /// <summary>Why recovery cannot be called for this vehicle now, or null if it can.</summary>
    public string Check(VehicleAssembly vehicle)
    {
        SimulationLoop loop = SimulationLoop.Instance;
        if (fleet == null || loop == null)
            return "Recovery is still starting";
        if (loop.Stepping)
            return "Recovery is called between physics steps";
        if (vehicle == null || !vehicle.TryGetComponent(out SaveId id) || string.IsNullOrEmpty(id.id) || !vehicle.TryGetComponent(out DriveStation station))
            return "Only the company's own vehicles are recovered";
        if (Recovering(vehicle))
            return "Recovery is already on its way";
        if (vehicle.Busy != null)
            return vehicle.Busy;
        Rigidbody body = vehicle.GetComponent<Rigidbody>();
        Vector3D at = BodyAxes.FromScene(surface.Body, vehicle.gameObject.scene, vehicle.transform.position);
        // A craft on orbit rails is kinematic and looks still too.
        if (body.isKinematic || surface.Altitude(new double3(at.x, at.y, at.z)) > SurfaceAltitude)
            return "Recovery only reaches vehicles on the ground";
        bool still = body.IsSleeping() || (body.linearVelocity.magnitude < 0.05f && body.angularVelocity.magnitude < 0.05f);
        if (!still)
            return "Stop the vehicle first";
        return null;
    }

    /// <summary>
    /// Call recovery for a vehicle standing still on the ground, between physics steps. Whoever
    /// operates it leaves the controls. Returns why it was refused (nothing changes then), or
    /// null once the call is made.
    /// </summary>
    public string Call(VehicleAssembly vehicle)
    {
        string refused = Check(vehicle);
        if (refused != null)
            return refused;
        var call = new Request { vehicle = vehicle.GetComponent<SaveId>().id, end = SimulationLoop.Instance.Clock.Time + Duration };
        calls.Add(call);
        DriveStation station = vehicle.GetComponent<DriveStation>();
        if (station.Operated)
            station.Release();
        station.ParkingBrake = true;
        vehicle.Busy = BusyText(call);
        SimulationLoop.Instance.Clock.Schedule(EventName(call, vehicle), call.end);
        return null;
    }

    static string BusyText(Request call) => $"Recovery under way until {NBodySimulation.FormatTime(call.end)}";

    static string EventName(Request call, Component vehicle) => $"{vehicle.name} recovered ({call.vehicle})";

    static ClockEvent Event(Request call)
    {
        if (SimulationLoop.Instance == null)
            return null;
        string suffix = $" recovered ({call.vehicle})";
        foreach (ClockEvent e in SimulationLoop.Instance.Clock.Scheduled)
            if (e.Name.EndsWith(suffix, System.StringComparison.Ordinal))
                return e;
        return null;
    }

    static VehicleAssembly VehicleOf(Request call)
    {
        SaveId entity = SaveId.Find(call.vehicle);
        return entity != null ? entity.GetComponent<VehicleAssembly>() : null;
    }

    // Vehicles and cargo move between steps, so not from the clock event's callback.
    void LateUpdate() => Finish();

    /// <summary>
    /// Calls whose hour is over bring their vehicles to the base. A vehicle waits, and nothing
    /// changes, while there is no free ground for it or its crate's pickup point is taken.
    /// </summary>
    public void Finish()
    {
        SimulationLoop loop = SimulationLoop.Instance;
        if (fleet == null || loop == null || loop.Stepping || calls.Count == 0)
            return;
        foreach (Request call in calls.ToArray())
        {
            if (!loop.Clock.IsDue(call.end))
                continue;
            // Searching the rings is not free: a waiting vehicle looks again every few seconds.
            bool waited = retryAt.TryGetValue(call.vehicle, out float retry);
            if (waited && Time.unscaledTime < retry)
                continue;
            VehicleAssembly vehicle = VehicleOf(call);
            if (vehicle == null)
            {
                calls.Remove(call);
                retryAt.Remove(call.vehicle);
                continue;
            }
            float radius = PlayerFleet.TrackRadius(vehicle);
            List<Cargo> going = Returning(vehicle, out List<(Cargo cargo, double3 pickup)> crates);
            string blocked = Plan(vehicle, radius, going, crates, out double3 spot);
            if (blocked != null)
            {
                retryAt[call.vehicle] = Time.unscaledTime + 2f;
                if (!waited)
                {
                    Debug.Log($"VehicleRecovery: {vehicle.name} waits, {blocked}.", this);
                    PartTrade.Notify($"{vehicle.name}: recovery waits, {blocked}");
                }
                continue;
            }
            retryAt.Remove(call.vehicle);
            calls.Remove(call);
            var placing = crates.ConvertAll(c => (item: c.cargo.Data, c.pickup));
            CargoBay bay = vehicle.GetComponent<CargoBay>();
            foreach (Cargo cargo in going)
                SendBack(cargo, bay);
            vehicle.Busy = null;
            Bring(vehicle, spot, radius);
            // After the vehicle has left: it may have stood on a pickup point.
            foreach (var (item, pickup) in placing)
                StandingCargo.Place(surface, item, pickup);
            PartTrade.Notify($"{vehicle.name}: recovered to the base");
        }
    }

    /// <summary>Put the vehicle upright on the ground at <paramref name="spot"/>, at rest, its wheels settling anew.</summary>
    void Bring(VehicleAssembly vehicle, double3 spot, float radius)
    {
        Rigidbody body = vehicle.GetComponent<Rigidbody>();
        // Drop places only vehicles the director does not manage yet.
        surface.Director.Unregister(body);
        surface.Drop(vehicle.gameObject, math.degrees(math.asin(spot.y)), math.degrees(math.atan2(spot.x, spot.z)), 0,
            PlayerFleet.DropClearance, radius);
        vehicle.GetComponent<SuspensionVehicle>().Resettle();
    }

    /// <summary>
    /// The company's cargo aboard the vehicle or on the ground around it that has a home to go
    /// back to: the crates of open contracts (in <paramref name="crates"/> with their pickup
    /// points too), and crates of parts. Other cargo stays where it is.
    /// </summary>
    List<Cargo> Returning(VehicleAssembly vehicle, out List<(Cargo cargo, double3 pickup)> crates)
    {
        crates = new List<(Cargo, double3)>();
        var going = new List<Cargo>();
        Vector3D at = BodyAxes.FromScene(surface.Body, vehicle.gameObject.scene, vehicle.transform.position);
        CargoBay bay = vehicle.GetComponent<CargoBay>();
        ContractBoard board = ContractBoard.Instance != null && ContractBoard.Instance.Ready ? ContractBoard.Instance : null;
        PartTrade trade = PartTrade.Instance;
        foreach (Cargo cargo in Cargo.All)
        {
            bool aboard = bay != null && bay.Cargo == cargo;
            if (!aboard && (!TryPlaceOf(cargo, out Vector3D place) || (place - at).magnitude > CargoReach))
                continue;
            string id = cargo.Data.id;
            DeliveryContract contract = board != null ? board.OpenForCargo(id) : null;
            if (contract != null)
            {
                crates.Add((cargo, contract.PickupDirection));
                going.Add(cargo);
            }
            else if (trade != null && trade.IsPartsCrate(id))
                going.Add(cargo);
        }
        return going;
    }

    /// <summary>Where cargo on the ground is, in body axes; false for cargo aboard a vehicle.</summary>
    bool TryPlaceOf(Cargo cargo, out Vector3D place)
    {
        place = default;
        if (cargo.Loose != null)
            place = cargo.Loose.BodyPosition(out _);
        else if (cargo.Standing != null && cargo.Standing.Anchor.body == surface.Body)
            place = cargo.Standing.Anchor.bodyPosition;
        else
            return false;
        return true;
    }

    /// <summary>Take one piece of cargo out of the game; a crate of parts leaves its parts at the depot.</summary>
    void SendBack(Cargo cargo, CargoBay bay)
    {
        string id = cargo.Data.id;
        if (PartTrade.Instance != null && PartTrade.Instance.IsPartsCrate(id))
            PartTrade.Instance.ReturnCrate(id);
        if (bay != null && bay.Cargo == cargo)
            bay.Remove();
        else
        {
            if (cargo.Loose != null)
                cargo.Loose.Leave();
            cargo.Remove();
        }
    }

    /// <summary>
    /// Where the vehicle goes: the first spot, ring by ring around the base, where it stands
    /// clear of the mast, the other vehicles and the cargo staying or coming back, on gentle
    /// ground. Returns why it cannot go yet, or null.
    /// </summary>
    string Plan(VehicleAssembly vehicle, float radius, List<Cargo> going, List<(Cargo cargo, double3 pickup)> crates, out double3 spot)
    {
        spot = default;
        // Each obstacle with the room a vehicle keeps around it and the room it fills (its reach).
        var taken = new List<(Vector3D at, double radius, double fills)>();
        Vector3D mast = Point(surface.Ground(fleet.Site));
        taken.Add((mast, 2, 2));
        foreach (DriveStation other in DriveStation.All)
            if (other.gameObject != vehicle.gameObject && other.TryGetComponent(out VehicleAssembly assembly))
                taken.Add((BodyAxes.FromScene(surface.Body, other.gameObject.scene, other.transform.position), PlayerFleet.TrackRadius(assembly), assembly.Reach));
        foreach (Cargo cargo in Cargo.All)
            if (!going.Contains(cargo) && TryPlaceOf(cargo, out Vector3D place))
            {
                double half = 0.5 * cargo.Data.size.magnitude;
                taken.Add((place, half, half));
            }
        foreach (var (crate, direction) in crates)
        {
            // The base was laid out with the crate between the two rovers, closer than the room
            // a moving vehicle keeps: a crate only needs its own place free.
            Vector3D pickup = Point(surface.Ground(direction));
            double size = 0.5 * crate.Data.size.magnitude;
            if (taken.Exists(t => (t.at - pickup).magnitude < t.fills + size))
                return "the crate's pickup point is taken";
            taken.Add((pickup, size, size));
        }
        for (double ring = FirstRing; ring <= LastRing; ring += RingStep)
        {
            int count = (int)math.ceil(2 * math.PI * ring / RingStep);
            for (int k = 0; k < count; k++)
            {
                double a = 2 * math.PI * k / count;
                double3 dir = SurfaceSite.Offset(surface, fleet.Site, ring * math.cos(a), ring * math.sin(a));
                Vector3D ground = Point(surface.Ground(dir));
                if (taken.Exists(t => (t.at - ground).magnitude < t.radius + radius + Margin))
                    continue;
                if (SurfaceSite.Steepest(surface, dir, radius, fleet.maxSlope) > fleet.maxSlope)
                    continue;
                spot = dir;
                return null;
            }
        }
        return "no free ground at the base";
    }

    static Vector3D Point(double3 v) => new(v.x, v.y, v.z);

    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        w.Write(calls.Count);
        foreach (Request call in calls)
        {
            w.Write(call.vehicle);
            w.Write(call.end);
        }
    }

    public void ReadState(SaveReader r)
    {
        int count = r.ReadInt();
        if (count < 0 || count > 1 << 10)
            throw new InvalidDataException($"Vehicle recovery: {count} calls.");
        var read = new List<Request>(count);
        for (int i = 0; i < count; i++)
        {
            var call = new Request { vehicle = r.ReadString(), end = r.ReadDouble() };
            if (string.IsNullOrEmpty(call.vehicle) || double.IsNaN(call.end) || double.IsInfinity(call.end) || read.Exists(c => c.vehicle == call.vehicle))
                throw new InvalidDataException($"Vehicle recovery: bad call {i}.");
            read.Add(call);
        }
        calls.Clear();
        calls.AddRange(read);
    }
}
