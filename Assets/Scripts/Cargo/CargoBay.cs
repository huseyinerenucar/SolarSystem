using System;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Secures one piece of solid cargo to a vehicle (stage 3.6). Carried cargo is a child box of the
/// vehicle's rigidbody, weighed with its parts, so it loads the suspension and the tyres.
/// Loading and unloading happen at rest, between physics steps.
///
/// It does not shift until it breaks loose (stage 4.3): after every step the bay measures the
/// specific force on the cargo, adds shock damage (<see cref="CargoDamage"/>) and checks the
/// deck's friction and the lashings of the place it stands on (<see cref="CargoRestraint"/>).
/// Cargo they cannot hold leaves the vehicle as <see cref="LooseCargo"/>.
///
/// Where cargo stands is <see cref="CargoPlacement"/>'s rule: long cargo (stage 4.4) rests on
/// several cargo spaces, and its supports are found again from where it stands, after a load too.
///
/// The bay saves what it carries and builds it again on a load; the vehicle's mass properties
/// come from the save. It goes on the root after <see cref="VehicleAssembly"/>, whose parts must
/// be there first.
/// </summary>
[RequireComponent(typeof(VehicleAssembly), typeof(DriveStation))]
public class CargoBay : MonoBehaviour, ISaveable
{
    public MoonSurface surface;
    [Tooltip("Distance from the vehicle's origin to cargo it can load, metres.")]
    public float reach = 5f;

    /// <summary>Where a crate is put down, in the vehicle's axes; the first free place is taken.</summary>
    static readonly Vector3[] spots = { new(2.5f, 0, 0), new(-2.5f, 0, 0), new(0, 0, -3.5f), new(0, 0, 3.5f) };

    Rigidbody body;
    GravityBody gravity;
    SimulationLoop loop;
    Vector3 before;
    bool sampled;
    CargoPlacement placement;
    bool placed;

    /// <summary>The cargo aboard, or null.</summary>
    public Cargo Cargo { get; private set; }

    /// <summary>The nearest cargo on the ground within reach, standing or lying loose, or null.</summary>
    public Cargo Nearest()
    {
        Vector3D here = BodyAxes.FromScene(surface.Body, gameObject.scene, transform.position);
        Cargo nearest = null;
        double best = reach;
        foreach (Cargo c in Cargo.All)
        {
            Vector3D at;
            if (c.Standing != null && c.Standing.Anchor.body == surface.Body)
                at = c.Standing.Anchor.bodyPosition;
            else if (c.Loose != null)
                at = c.Loose.BodyPosition(out _);
            else
                continue;
            double distance = (at - here).magnitude;
            if (distance > best)
                continue;
            best = distance;
            nearest = c;
        }
        return nearest;
    }

    /// <summary>Unload what is aboard, or load the nearest cargo. Returns what happened, for the player.</summary>
    public string Toggle()
    {
        if (Cargo != null)
        {
            string unloaded = Cargo.Data.displayName;
            return Unload() ?? $"{unloaded} unloaded";
        }
        Cargo near = Nearest();
        return near == null ? "No cargo within reach" : Load(near) ?? $"{Cargo.Data.displayName} {Describe()}";
    }

    /// <summary>Take standing cargo aboard. Returns why it was refused, or null when done.</summary>
    public string Load(Cargo standing)
    {
        string refused = CheckStill();
        if (refused != null)
            return refused;
        if (Cargo != null)
            return "The vehicle already carries cargo";
        if (standing == null || (standing.Standing == null && standing.Loose == null))
            return "No cargo there";
        if (standing.Loose != null)
        {
            standing.Loose.BodyPosition(out double speed);
            if (speed > 0.2)
                return "The cargo is still moving";
        }
        Cargo.Item item = standing.Data;
        string full = Place(item, out Vector3 position);
        if (full != null)
            return full;
        standing.Remove();
        Secure(item, position);
        return null;
    }

    /// <summary>
    /// Load cargo that is not standing anywhere yet, such as a crate packed at a depot. Returns
    /// why it was refused (nothing changes then), or null when it is aboard.
    /// </summary>
    public string Take(in Cargo.Item item)
    {
        string refused = CheckStill();
        if (refused != null)
            return refused;
        if (Cargo != null)
            return "The vehicle already carries cargo";
        string full = Place(item, out Vector3 position);
        if (full != null)
            return full;
        Secure(item, position);
        return null;
    }

    /// <summary>Where the item would stand aboard, or why it cannot (long cargo says why).</summary>
    string Place(in Cargo.Item item, out Vector3 position)
    {
        bool found = GetComponent<VehicleAssembly>().TryPlaceCargo(item.Shape, out CargoPlacement at, out string why);
        position = at.centre;
        if (found)
            return null;
        return item.overhang > 0f ? $"No room for the cargo on this vehicle: {why}" : "No room for the cargo on this vehicle";
    }

    /// <summary>Whether cargo of this size would fit aboard now, the bay being empty.</summary>
    public bool Fits(Vector3 size) => GetComponent<VehicleAssembly>().TryPlaceCargo(size, out _);

    void Secure(in Cargo.Item item, Vector3 position)
    {
        Attach(item, position);
        var assembly = GetComponent<VehicleAssembly>();
        assembly.Redraw();
        assembly.Reweigh();
    }

    /// <summary>Put the cargo down beside the vehicle. Returns why it was refused, or null when done.</summary>
    public string Unload()
    {
        string refused = CheckStill();
        if (refused != null)
            return refused;
        if (Cargo == null)
            return "No cargo aboard";
        Cargo.Item item = Cargo.Data;
        if (!TryFindSpot(item, out double3 direction, out double3 forward))
            return "No free ground beside the vehicle";
        Remove();
        StandingCargo.Place(surface, item, direction, forward);
        return null;
    }

    /// <summary>Take the cargo off the vehicle and out of the game: it was delivered.</summary>
    public void Remove()
    {
        if (Cargo == null)
            return;
        CheckBetweenSteps();
        Cargo.Remove();
        Cargo = null;
        var assembly = GetComponent<VehicleAssembly>();
        assembly.Redraw();
        assembly.Reweigh();
    }

    /// <summary>Lashing capacity of the place the cargo stands on (all its supports), N; 0 with nothing aboard.</summary>
    public float TieDown => Cargo == null ? 0f : Placement.tieDown;

    /// <summary>Where the cargo aboard stands and what it rests on; found from the design and its place, not saved.</summary>
    public CargoPlacement Placement
    {
        get
        {
            if (Cargo == null)
                return default;
            if (!placed)
            {
                placement = GetComponent<VehicleAssembly>().CargoAt(Cargo.Data.Shape, Cargo.transform.localPosition);
                placed = true;
            }
            return placement;
        }
    }

    /// <summary>How the cargo aboard is held, for the player: "secured, holds to 4.1 m/s² sideways".</summary>
    public string Describe()
    {
        if (Cargo == null)
            return "";
        float g = gravity != null ? gravity.Acceleration.magnitude : 0f;
        if (g < 0.01f)
            g = 1.62f;
        float limit = CargoRestraint.SidewaysLimit(Placement.Restraint(Cargo.Data), g);
        string held = TieDown > 0f ? "secured" : "aboard, not lashed";
        return $"{held}, holds to {limit.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} m/s² sideways";
    }

    /// <summary>What the last check of the restraint found; <see cref="CargoRestraint.Outcome.Held"/> with nothing aboard.</summary>
    public CargoRestraint.Result Restraint { get; private set; }

    /// <summary>Cargo that broke loose from this vehicle since the last call, or null (for the player's notice).</summary>
    public event Action<LooseCargo, CargoRestraint.Outcome> BrokeLoose;

    void Awake()
    {
        body = GetComponent<Rigidbody>();
        gravity = GetComponent<GravityBody>();
    }

    void OnEnable() => Subscribe();

    void Start() => Subscribe();

    void OnDisable()
    {
        if (loop != null)
        {
            loop.BeforePhysicsStep -= Before;
            loop.AfterPhysicsStep -= After;
        }
        loop = null;
    }

    void Subscribe()
    {
        if (loop != null || SimulationLoop.Instance == null)
            return;
        loop = SimulationLoop.Instance;
        loop.BeforePhysicsStep += Before;
        loop.AfterPhysicsStep += After;
    }

    Vector3 CargoCentre => Cargo.transform.TransformPoint(Cargo.Data.centreOfMass);

    void Before(float dt)
    {
        sampled = Cargo != null && !body.isKinematic && !body.IsSleeping();
        if (sampled)
            before = body.GetPointVelocity(CargoCentre);
    }

    /// <summary>
    /// After each step: the specific force on the cargo (its acceleration over the step minus
    /// gravity) adds shock damage, and the restraint is checked against it. Frame switches and
    /// origin shifts happen before <see cref="SimulationLoop.BeforePhysicsStep"/>, so the two
    /// velocities are in the same axes.
    /// </summary>
    void After(float dt)
    {
        if (!sampled || Cargo == null || body.isKinematic)
            return;
        sampled = false;
        Vector3 after = body.GetPointVelocity(CargoCentre);
        Vector3 g = gravity != null ? gravity.Acceleration : Vector3.zero;
        Vector3 force = (after - before) / dt - g;

        Cargo.Item item = Cargo.Data;
        bool whole = item.damage < 1f;
        Cargo.SetDamage(CargoDamage.Add(item.damage, force.magnitude, item.fragility, item.breakDeltaV, dt));
        if (whole && Cargo.Data.damage >= 1f)
            loop.Clock.Schedule($"{item.displayName} destroyed", loop.Clock.Time + loop.Clock.Step);

        Quaternion deck = Cargo.transform.rotation;
        Restraint = CargoRestraint.Check(Placement.Restraint(item), Quaternion.Inverse(deck) * force);
        if (Restraint.outcome != CargoRestraint.Outcome.Held)
            Release(deck * Restraint.excess, after, dt);
    }

    /// <summary>
    /// The cargo breaks loose: it leaves as a body of its own with the velocity it had, less
    /// what the deck could not give it over this step, and the vehicle keeps the rest of the
    /// momentum. Fast-forward stops on the notice.
    /// </summary>
    void Release(Vector3 excess, Vector3 velocity, float dt)
    {
        Cargo.Item item = Cargo.Data;
        CargoRestraint.Outcome outcome = Restraint.outcome;
        Vector3 position = Cargo.transform.position;
        Quaternion rotation = Cargo.transform.rotation;
        Vector3 lag = excess * (dt / item.mass);
        // About its own centre the box turns with the vehicle; its origin moves with that centre.
        Vector3 spin = body.angularVelocity;
        Cargo.Remove();
        Cargo = null;
        Restraint = default;
        var assembly = GetComponent<VehicleAssembly>();
        assembly.Redraw();
        assembly.ReweighInMotion();
        body.linearVelocity += lag * (item.mass / body.mass);

        LooseCargo loose = LooseCargo.Release(surface, gameObject.scene, item, position, rotation, velocity - lag, spin, body);
        string how = outcome switch
        {
            CargoRestraint.Outcome.Slides => "slid off",
            CargoRestraint.Outcome.Tips => "tipped over",
            _ => "lifted off",
        };
        loop.Clock.Schedule($"{item.displayName} broke loose: {how}", loop.Clock.Time + loop.Clock.Step);
        BrokeLoose?.Invoke(loose, outcome);
    }

    string CheckStill()
    {
        CheckBetweenSteps();
        string busy = GetComponent<VehicleAssembly>().Busy;
        if (busy != null)
            return busy;
        return GetComponent<DriveStation>().AtRest && !GetComponent<Rigidbody>().isKinematic ? null : "Stop the vehicle to handle cargo";
    }

    static void CheckBetweenSteps()
    {
        if (SimulationLoop.Instance != null && SimulationLoop.Instance.Stepping)
            throw new InvalidOperationException("Handle cargo between physics steps, not from a step callback.");
    }

    void Attach(in Cargo.Item item, Vector3 position)
    {
        var root = new GameObject(item.displayName);
        root.transform.SetParent(transform, false);
        root.transform.localPosition = position;
        Cargo = root.AddComponent<Cargo>();
        Cargo.Build(item);
        var weight = root.AddComponent<PartMass>();
        weight.mass = item.mass;
        weight.centreOffset = item.centreOfMass;
        placed = false;
        sampled = false;
    }

    /// <summary>
    /// Ground beside, behind or in front of the vehicle with nothing else on it. Long cargo lies
    /// along the vehicle (<paramref name="forward"/>, body axes) clear of its extent, with the
    /// ground under both of its ends.
    /// </summary>
    bool TryFindSpot(in Cargo.Item item, out double3 direction, out double3 forward)
    {
        Vector3 size = item.size;
        bool spans = item.overhang > 0f;
        PhysicsScene physics = PhysicsIsland.PhysicsOf(gameObject.scene);
        Quaternion toScene = BodyAxes.ToSceneRotation(surface.Body, gameObject.scene);
        Vector3 ahead = Quaternion.Inverse(toScene) * transform.forward;
        forward = new double3(ahead.x, ahead.y, ahead.z);
        var hits = new Collider[16];
        foreach (Vector3 offset in spans ? LongSpots(size) : spots)
        {
            Vector3D at = BodyAxes.FromScene(surface.Body, gameObject.scene, transform.TransformPoint(offset));
            direction = math.normalize(new double3(at.x, at.y, at.z));
            (Vector3D centre, Quaternion rotation) = spans ? StandingCargo.Pose(surface, size, direction, forward)
                : StandingCargo.Pose(surface, size, direction);
            if (spans && !StandingCargo.EndsRest(surface, size, centre, rotation))
                continue;
            int count = physics.OverlapBox(BodyAxes.ToScene(surface.Body, gameObject.scene, centre), 0.5f * size, hits, toScene * rotation,
                Physics.AllLayers, QueryTriggerInteraction.Ignore);
            bool free = true;
            // The terrain's tiles are the only mesh colliders, and the cargo is meant to touch them.
            for (int i = 0; i < count; i++)
                free &= hits[i] is MeshCollider;
            if (free)
                return true;
        }
        direction = default;
        return false;
    }

    /// <summary>Beside the vehicle on either side, then behind and in front, clear of its extent by half a metre.</summary>
    Vector3[] LongSpots(Vector3 size)
    {
        Bounds extent = GetComponent<VehicleAssembly>().Extent;
        const float margin = 0.5f;
        float side = 0.5f * size.x + margin;
        return new[]
        {
            new Vector3(extent.max.x + side, 0, extent.center.z),
            new Vector3(extent.min.x - side, 0, extent.center.z),
            new Vector3(extent.center.x, 0, extent.min.z - 0.5f * size.z - margin),
            new Vector3(extent.center.x, 0, extent.max.z + 0.5f * size.z + margin),
        };
    }

    /// <summary>Version 2: the cargo's stage 4.3 data; 3: its overhang and look (<see cref="Cargo.Write"/>, the version is its layout).</summary>
    public int StateVersion => 3;

    public void WriteState(SaveWriter w)
    {
        w.Write(Cargo != null);
        if (Cargo == null)
            return;
        Cargo.Write(w, Cargo.Data);
        w.Write(Cargo.transform.localPosition);
    }

    public void ReadState(SaveReader r)
    {
        if (!r.ReadBool())
            return;
        Cargo.Item item = Cargo.Read(r, r.StateVersion);
        Attach(item, r.ReadVector3());
        GetComponent<VehicleAssembly>().Redraw();
    }
}
