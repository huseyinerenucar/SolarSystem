using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// A vehicle put together from parts (stage 3.5): builds a <see cref="VehicleDesign"/> as child
/// colliders of one rigidbody, weighs it from the part definitions and sets up the running gear,
/// the controls and the drawing from what is on it. <see cref="Refit"/> changes the parts of a
/// standing vehicle.
///
/// The components with state stay on the root whatever the parts are, so a save finds them. This
/// one is added before the others: its block is read first, and the wheels are there when
/// <see cref="SuspensionVehicle"/> reads their state.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class VehicleAssembly : MonoBehaviour, ISaveable
{
    const float DampingRatio = 0.9f;

    PartCatalogue catalogue;
    Transform partsRoot;
    Transform driver;
    float gravity;
    PartDefinition wheelPart;
    SuspensionVehicle.Wheel[] wheelByPart;

    public VehicleDesign Design { get; private set; }

    /// <summary>
    /// Why the vehicle may not be driven, loaded or refitted now, such as work under way on it in
    /// the workshop; null when it may. Not saved: whoever holds the vehicle sets it again on a load.
    /// </summary>
    public string Busy { get; set; }

    /// <summary>Distance from the body's origin to the farthest point of any part, wheels at full travel included, m.</summary>
    public float Reach
    {
        get
        {
            float reach = 0;
            foreach (PlacedPart p in Design.parts)
            {
                PartDefinition d = catalogue.Get(p.part);
                foreach (PartShape s in d.Shapes)
                    reach = Mathf.Max(reach, Far(p.ToVehicle(s.Bounds)));
                if (d.role == PartRole.Wheel)
                    reach = Mathf.Max(reach, Far(p.ToVehicle(d.wheel.Travel)));
            }
            return reach;

            static float Far(Bounds b) => (Vector3.Max(-b.min, b.max)).magnitude;
        }
    }

    /// <summary>The save this vehicle came from held its design; false for a new vehicle and for saves from before stage 3.5.</summary>
    public bool DesignLoaded { get; private set; }

    /// <summary>
    /// Build the first design on a root that has its components. <paramref name="seated"/>
    /// (optional) is the figure that sits in the seat; its origin goes to the seat's.
    /// </summary>
    public void Initialise(PartCatalogue parts, VehicleDesign design, float surfaceGravity, Transform seated = null)
    {
        List<string> errors = design.Validate(parts);
        if (errors.Count > 0)
            throw new ArgumentException($"{name}: invalid design '{design.id}': {string.Join(" ", errors)}");
        catalogue = parts;
        gravity = surfaceGravity;
        driver = seated;
        Build(design);
        Weigh();
    }

    /// <summary>
    /// Why the vehicle cannot take this design now; empty if it can. The vehicle must stand
    /// still with nobody at the controls, and an occupied seat stays where it is. Where this is
    /// allowed (a company base) and what the parts cost is up to the caller (stage 4).
    /// <paramref name="driverLeaves"/>: the caller takes the controls away first (an
    /// assembly job), so only standing still counts.
    /// </summary>
    public List<string> CheckRefit(VehicleDesign next, bool driverLeaves = false)
    {
        List<string> errors = next.Validate(catalogue);
        if (Busy != null)
            errors.Add(Busy);
        if (TryGetComponent(out DriveStation station) && ((station.Operated && !driverLeaves) || !station.AtRest))
            errors.Add("The vehicle must be parked, with nobody at the controls.");
        if (GetComponent<Rigidbody>().isKinematic)
            errors.Add("The vehicle must stand on the ground.");
        if (TryGetComponent(out CargoBay bay) && bay.Cargo != null)
            errors.Add("There is cargo aboard.");
        if (driver != null)
        {
            int now = Design.IndexOf(PartRole.Seat, catalogue), then = next.IndexOf(PartRole.Seat, catalogue);
            if (then < 0 || !next.parts[then].Equals(Design.parts[now]))
                errors.Add("Somebody sits in the seat.");
        }
        return errors;
    }

    /// <summary>
    /// Change the parts to those of <paramref name="next"/>, all at once, between physics steps.
    /// Wheels the change adds take their wear from <paramref name="fit"/> by part id (a used part
    /// from the stock, <see cref="RefitBill.Fitting"/>), new when it is null.
    /// Returns why it was refused (nothing changes then); empty when done.
    /// </summary>
    public List<string> Refit(VehicleDesign next, Func<string, float> fit = null)
    {
        if (SimulationLoop.Instance != null && SimulationLoop.Instance.Stepping)
            throw new InvalidOperationException("Refit between physics steps, not from a step callback.");
        List<string> errors = CheckRefit(next);
        if (errors.Count > 0)
            return errors;
        float[] wear = CarryWear(next, out _, fit);
        Build(next, wear);
        Reweigh();
        if (TryGetComponent(out DriveStation station))
            station.CheckLink();
        return errors;
    }

    /// <summary>Wear in design order, zero for parts other than wheels.</summary>
    public float[] WheelWearByPart()
    {
        var wear = new float[wheelByPart.Length];
        for (int i = 0; i < wear.Length; i++)
            wear[i] = WearOf(i);
        return wear;
    }

    public float WearOf(int partIndex) => wheelByPart[partIndex]?.Wear ?? 0f;

    internal float[] CarryWear(VehicleDesign next, out List<(string part, float wear)> removed, Func<string, float> fit = null) =>
        WheelWear.Carry(Design, WheelWearByPart(), next, id => catalogue.Find(id)?.role == PartRole.Wheel, out removed, fit);

    /// <summary>Design indices of the wheels that qualify for replacement in the workshop.</summary>
    internal List<int> WornWheels()
    {
        var worn = new List<int>();
        for (int i = 0; i < wheelByPart.Length; i++)
            if (WearOf(i) >= WheelWear.ScrapAt)
                worn.Add(i);
        return worn;
    }

    /// <summary>
    /// Replace only the wheels reserved for this job, with parts whose wear <paramref name="fit"/>
    /// gives by part id (new when it is null). The running gear has the same mass and geometry.
    /// </summary>
    internal List<string> RenewWheels(IReadOnlyList<int> parts, Func<string, float> fit = null)
    {
        List<string> errors = CheckRefit(Design);
        if (errors.Count > 0)
            return errors;
        foreach (int index in parts)
            wheelByPart[index].Wear = fit?.Invoke(Design.parts[index].part) ?? 0f;
        return errors;
    }

    /// <summary>Weigh the vehicle again and let it settle on its springs, after its parts or its load changed.</summary>
    public void Reweigh()
    {
        Weigh();
        GetComponent<SuspensionVehicle>().Resettle();
    }

    /// <summary>
    /// Weigh the vehicle again while it moves, after cargo broke loose from it: the new centre of
    /// mass takes the velocity of that point of the body, the spin stays, and the wheels keep what
    /// they carry from step to step (unlike <see cref="Reweigh"/>, which settles a vehicle at rest).
    /// </summary>
    public void ReweighInMotion()
    {
        var rb = GetComponent<Rigidbody>();
        Vector3 omega = rb.angularVelocity, velocity = rb.linearVelocity, centre = rb.worldCenterOfMass;
        // PhysX keeps the velocity of the centre of mass, wherever that moves.
        Weigh();
        rb.linearVelocity = velocity + Vector3.Cross(omega, rb.worldCenterOfMass - centre);
        rb.angularVelocity = omega;
    }

    void Weigh()
    {
        PartMass.Recompute(GetComponent<Rigidbody>());
        TuneSprings();
    }

    /// <summary>Springs for the body's mass; a save does not hold them, so a load sets them again.</summary>
    void TuneSprings()
    {
        WheelSpec wheel = catalogue.Get(Design.parts[Design.IndexOf(PartRole.Wheel, catalogue)].part).wheel;
        GetComponent<SuspensionVehicle>().Tune(gravity, wheel.sag, DampingRatio);
    }

    /// <summary>Replace every part. Does not touch the body's mass properties: a load has already set them.</summary>
    void Build(VehicleDesign design, float[] wear = null)
    {
        if (partsRoot != null)
        {
            // Destroy waits until the end of the frame; the old parts must not collide, weigh or draw until then.
            partsRoot.gameObject.SetActive(false);
            partsRoot.SetParent(null, false);
            Destroy(partsRoot.gameObject);
        }
        Design = new VehicleDesign(design.id, design.displayName, design.parts);
        partsRoot = new GameObject("Parts").transform;
        partsRoot.SetParent(transform, false);

        var wheels = new List<SuspensionVehicle.Wheel>();
        wheelByPart = new SuspensionVehicle.Wheel[Design.parts.Count];
        wheelPart = null;
        bool seat = false, eye = false, receiver = false;
        TryGetComponent(out DriveStation station);
        bool manned = station != null && station.mode == DriveMode.Seat;
        for (int i = 0; i < Design.parts.Count; i++)
        {
            PlacedPart p = Design.parts[i];
            PartDefinition d = catalogue.Get(p.part);
            BuildPart(d, p);
            switch (d.role)
            {
                case PartRole.Wheel:
                    wheelPart = d;
                    wheelByPart[i] = new SuspensionVehicle.Wheel
                    {
                        mount = p.ToVehicle(d.wheel.mount), steer = d.wheel.steer, drive = d.wheel.driveForce > 0,
                        Wear = wear?[i] ?? 0f,
                    };
                    wheels.Add(wheelByPart[i]);
                    break;
                case PartRole.Seat:
                    seat = true;
                    if (manned)
                        station.cameraMount = p.ToVehicle(d.functionPoint);
                    if (driver != null)
                        driver.SetLocalPositionAndRotation(p.Position, p.Rotation);
                    break;
                case PartRole.Camera:
                    eye = true;
                    if (station != null && !manned)
                        station.cameraMount = p.ToVehicle(d.functionPoint);
                    break;
                case PartRole.Receiver:
                    receiver = true;
                    if (station != null)
                        station.antennaMount = p.ToVehicle(d.functionPoint);
                    break;
            }
        }

        var vehicle = GetComponent<SuspensionVehicle>();
        WheelSpec spec = wheelPart.wheel;
        vehicle.wheels = wheels.ToArray();
        vehicle.wheelRadius = spec.radius;
        vehicle.wheelWidth = spec.width;
        vehicle.restLength = spec.restLength;
        vehicle.tyrePressure = spec.tyrePressure;
        vehicle.wheelInertia = spec.inertia;
        vehicle.driveForce = spec.driveForce;
        vehicle.topSpeed = spec.topSpeed;
        vehicle.brakeForce = spec.brakeForce;

        if (station != null)
            station.Equipped = manned ? seat : eye && receiver;

        Redraw();
    }

    /// <summary>Draw the vehicle's renderers anew, after some were added or taken off.</summary>
    public void Redraw()
    {
        if (!TryGetComponent(out InterpolatedBody drawn))
            return;
        drawn.Rebuild();
        if (TryGetComponent(out WheelVisuals visuals))
            visuals.Build(wheelPart.surface);
        // As the director does for the vehicles it moves: the main camera does not draw islands.
        bool hidden = PhysicsIsland.IsIsland(gameObject.scene);
        foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            r.forceRenderingOff = hidden;
    }

    /// <summary>
    /// Where solid cargo of this size can be secured: its centre in the vehicle's axes, standing on
    /// a part with a cargo space that is large enough and not taken up by other parts.
    /// </summary>
    public bool TryPlaceCargo(Vector3 size, out Vector3 centre) => TryPlaceCargo(size, out centre, out _);

    /// <summary>
    /// As <see cref="TryPlaceCargo(Vector3, out Vector3)"/>, with the lashing capacity of the place
    /// (<see cref="PartDefinition.cargoTieDown"/>, N). The best tied-down place that fits is
    /// taken; among equal ones, the first in the design.
    /// </summary>
    public bool TryPlaceCargo(Vector3 size, out Vector3 centre, out float tieDown)
    {
        centre = default;
        tieDown = -1f;
        foreach (PlacedPart p in Design.parts)
        {
            PartDefinition d = catalogue.Get(p.part);
            if (d.cargoSpace.size == Vector3.zero || d.cargoTieDown <= tieDown)
                continue;
            Bounds space = p.ToVehicle(d.cargoSpace);
            var at = new Vector3(space.center.x, space.min.y + 0.5f * size.y, space.center.z);
            if (Vector3.Min(space.size, size) == size && IsFree(new Bounds(at, size), p))
            {
                centre = at;
                tieDown = d.cargoTieDown;
            }
        }
        if (tieDown >= 0f)
            return true;
        tieDown = 0f;
        return false;
    }

    /// <summary>Lashing capacity of the cargo space that holds a point (vehicle axes), N; 0 if none does.</summary>
    public float TieDownAt(Vector3 point)
    {
        foreach (PlacedPart p in Design.parts)
        {
            PartDefinition d = catalogue.Get(p.part);
            if (d.cargoSpace.size != Vector3.zero && p.ToVehicle(d.cargoSpace).Contains(point))
                return d.cargoTieDown;
        }
        return 0f;
    }

    bool IsFree(Bounds box, PlacedPart under)
    {
        foreach (PlacedPart p in Design.parts)
        {
            if (p.Equals(under))
                continue;
            PartDefinition d = catalogue.Get(p.part);
            if (d.clearance.size != Vector3.zero && Overlaps(p.ToVehicle(d.clearance)))
                return false;
            foreach (PartShape s in d.Shapes)
                if (s.collider && Overlaps(p.ToVehicle(s.Bounds)))
                    return false;
        }
        return true;

        bool Overlaps(Bounds other)
        {
            Vector3 depth = Vector3.Min(box.max, other.max) - Vector3.Max(box.min, other.min);
            return Mathf.Min(depth.x, depth.y, depth.z) > 1e-3f;
        }
    }

    void BuildPart(PartDefinition d, PlacedPart p)
    {
        // Unscaled: the definition's mass properties are in this transform's axes.
        var part = new GameObject(d.displayName);
        part.transform.SetParent(partsRoot, false);
        part.transform.SetLocalPositionAndRotation(p.Position, p.Rotation);
        part.AddComponent<PartMass>().definition = d;
        foreach (PartShape s in d.Shapes)
        {
            GameObject go = GameObject.CreatePrimitive(s.kind switch
            {
                PartShapeKind.Cylinder => PrimitiveType.Cylinder,
                PartShapeKind.Sphere => PrimitiveType.Sphere,
                _ => PrimitiveType.Cube,
            });
            go.name = "Shape";
            go.transform.SetParent(part.transform, false);
            go.transform.SetLocalPositionAndRotation(s.position, Quaternion.Euler(s.rotation));
            // Unity's cylinder is 2 m tall at scale 1.
            go.transform.localScale = s.kind == PartShapeKind.Cylinder ? new Vector3(s.size.x, 0.5f * s.size.y, s.size.z) : s.size;
            if (s.material != null)
                go.GetComponent<Renderer>().sharedMaterial = s.material;
            if (s.collider && s.kind == PartShapeKind.Box)
                continue;
            DestroyImmediate(go.GetComponent<Collider>());
            if (s.collider)
                go.AddComponent<BoxCollider>().size = s.kind == PartShapeKind.Cylinder ? new Vector3(1, 2, 1) : Vector3.one;
        }
    }

    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        w.Write(Design.id);
        w.Write(Design.displayName);
        w.Write(Design.parts.Count);
        foreach (PlacedPart p in Design.parts)
        {
            w.Write(p.part);
            Write(w, p.cell);
            Write(w, p.turns);
        }
    }

    public void ReadState(SaveReader r)
    {
        VehicleDesign saved = ReadDesign(r);
        if (!saved.SameParts(Design))
            Build(saved);
        TuneSprings();
        DesignLoaded = true;
    }

    /// <summary>
    /// Throws if a saved design cannot be built here. Runs before a load destroys anything
    /// (<see cref="SaveRegistry.TryGetCheck"/>).
    /// </summary>
    public static void CheckState(SaveReader r)
    {
        if (r.StateVersion > 1)
            throw new InvalidDataException($"Vehicle design version {r.StateVersion} is newer than this build reads.");
        VehicleDesign saved = ReadDesign(r);
        List<string> errors = saved.Validate(PartCatalogue.Main);
        if (errors.Count > 0)
            throw new InvalidDataException($"Saved vehicle '{saved.displayName}' cannot be built: {string.Join(" ", errors)}");
    }

    static VehicleDesign ReadDesign(SaveReader r)
    {
        var design = new VehicleDesign { id = r.ReadString(), displayName = r.ReadString() };
        int count = r.ReadInt();
        if (count < 0 || count > 1 << 16)
            throw new InvalidDataException($"Bad part count {count}.");
        for (int i = 0; i < count; i++)
            design.parts.Add(new PlacedPart(r.ReadString(), ReadCell(r), ReadCell(r)));
        return design;
    }

    static void Write(SaveWriter w, Vector3Int v)
    {
        w.Write(v.x);
        w.Write(v.y);
        w.Write(v.z);
    }

    static Vector3Int ReadCell(SaveReader r) => new(r.ReadInt(), r.ReadInt(), r.ReadInt());
}
