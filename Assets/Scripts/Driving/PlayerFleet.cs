using System.Collections;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The player's first base (stage 3.3): an antenna mast with an oxygen supply on gentle ground, a
/// manned rover with its suited driver and an unmanned one beside it. The rovers are the starter
/// vehicles of the <see cref="PartCatalogue"/> (stage 3.5), built by <see cref="VehicleAssembly"/>.
///
/// The rovers are saved entities (kinds <see cref="SeatKind"/> and <see cref="RemoteKind"/>): a
/// load builds them again with this object's factories and it registers them with the
/// director. A save without them (from before stage 3.3) gets new ones. The mast is not saved:
/// its place follows from the site and the ground, so it is the same in every game.
/// </summary>
public class PlayerFleet : MonoBehaviour, IWorldPart
{
    public string bodyName = "Moon";
    [Tooltip("Site on the body, degrees; the base goes to the nearest gentle ground. At the start of a game it is morning at −160°: the Sun is 20° up and stays up for about 45 hours.")]
    public float latitude = 1.5f, longitude = -160f;
    [Tooltip("Radius of the gentle ground the base needs, metres.")]
    public float siteRadius = 25f;
    [Tooltip("Steepest ground on the site, degrees.")]
    public float maxSlope = 5f;
    public float searchRadius = 4000f;
    public float mastHeight = 15f;
    public float antennaRange = 10000f;
    [Tooltip("In a new game (no saved rovers), start the free camera at the base, behind the manned rover.")]
    public bool startCameraAtBase = true;
    [Tooltip("SolarSystem/Vehicle materials; none leaves the primitives' default.")]
    public Material structureMaterial, wheelMaterial;

    public const string SeatKind = "player-rover-seat", RemoteKind = "player-rover-remote";
    public const string SeatId = "player-rover-1", RemoteId = "player-rover-2";
    public const string SeatStarter = "starter-manned", RemoteStarter = "starter-unmanned";
    const float RoverRadius = 3f;

    /// <summary>How far around a rover the terrain must be ready: its parts' reach with a margin, at least the starters'.</summary>
    public static float TrackRadius(VehicleAssembly vehicle) => Mathf.Max(RoverRadius, vehicle.Reach + 1f);
    /// <summary>Height of a starter rover's root above the ground when it is dropped, metres.</summary>
    public const float DropClearance = 0.85f;

    MoonSurface surface;
    double3 site;
    readonly List<Rigidbody> registered = new();

    /// <summary>True once the base stands: the game can be saved and loaded.</summary>
    public bool Ready { get; private set; }
    public WorldStage Stage => WorldStage.Fleet;
    public CommsAntenna Mast { get; private set; }
    /// <summary>The base's centre, a unit direction in body axes; valid once <see cref="Ready"/>.</summary>
    public double3 Site => site;
    /// <summary>The recovery calls under way, once <see cref="Ready"/>.</summary>
    public VehicleRecovery Recovery { get; private set; }

    void Awake()
    {
        SaveRegistry.Register(SeatKind, () => BuildForLoad(DriveMode.Seat));
        SaveRegistry.Register(RemoteKind, () => BuildForLoad(DriveMode.Remote));
        SaveRegistry.Register(VehicleRecovery.Kind, VehicleRecovery.Build);
        WorldBootstrap.Join(this);
    }

    void OnDestroy()
    {
        SaveRegistry.Unregister(SeatKind);
        SaveRegistry.Unregister(RemoteKind);
        SaveRegistry.Unregister(VehicleRecovery.Kind);
        WorldBootstrap.Leave(this);
    }

    IEnumerator Start()
    {
        surface = MoonSurface.Of(bodyName);
        if (surface == null)
        {
            Debug.LogWarning($"PlayerFleet: no MoonSurface for '{bodyName}'; no base built.", this);
            yield break;
        }
        while (surface != null && !surface.Ready)
            yield return null;
        if (surface == null)
            yield break;
        site = GentleSite(MoonSurface.Direction(latitude, longitude));
        Mast = BuildMast(site);
        bool newGame = AdoptRovers();
        Ready = true;
        if (newGame && startCameraAtBase)
            ShowBase();
    }

    /// <summary>
    /// Put the free camera where the outside view of the manned rover would be: the vehicle
    /// camera brings the main scene to the base (frame, origin, director) and then hands the
    /// view to the free camera. Called between physics steps, from a coroutine.
    /// </summary>
    void ShowBase()
    {
        SaveId rover = SaveId.Find(SeatId);
        VehicleCamera view = FindAnyObjectByType<VehicleCamera>();
        if (rover == null || view == null || view.Attached || !rover.TryGetComponent(out DriveStation station))
            return;
        view.Attach(station);
        view.Detach();
    }

    /// <summary>Take over the loaded rovers and recovery calls after a load (<see cref="WorldBootstrap"/>).</summary>
    public void Adopt() => AdoptRovers();

    /// <summary>
    /// Take over the loaded rovers where they are, and drop the ones that are missing at the base.
    /// Returns true when the manned rover was dropped, that is, in a new game.
    /// </summary>
    bool AdoptRovers()
    {
        foreach (Rigidbody old in registered)
            if (old != null)
                surface.Director.Unregister(old);
        registered.Clear();
        bool dropped = AdoptOrDrop(SeatId, DriveMode.Seat, 8);
        AdoptOrDrop(RemoteId, DriveMode.Remote, 15);
        // Saves from before recovery have none: no calls under way.
        SaveId recovery = SaveId.Find(VehicleRecovery.Id);
        if (recovery == null)
        {
            recovery = VehicleRecovery.Build().GetComponent<SaveId>();
            recovery.id = VehicleRecovery.Id;
            recovery.Register();
        }
        Recovery = recovery.GetComponent<VehicleRecovery>();
        Recovery.Adopt(this, surface);
        return dropped;
    }

    /// <summary>Adopt the saved rover <paramref name="id"/>, or drop a new one at the base and return true.</summary>
    bool AdoptOrDrop(string id, DriveMode mode, double metresEast)
    {
        SaveId saved = SaveId.Find(id);
        if (saved != null && saved.TryGetComponent(out Rigidbody body))
        {
            surface.Director.Register(body, saved.TryGetComponent(out VehicleAssembly built) ? TrackRadius(built) : RoverRadius, place: false);
            registered.Add(body);
            // Saves from before stage 3.5 hold a heavier box rover and no design: it is a starter
            // vehicle now, with its own mass and springs.
            if (saved.TryGetComponent(out VehicleAssembly assembly) && !assembly.DesignLoaded)
                assembly.Reweigh();
            return false;
        }
        GameObject rover = BuildRover(mode, surface);
        double3 dir = SurfaceSite.Offset(surface, site, metresEast, 0);
        Rigidbody rb = surface.Drop(rover, math.degrees(math.asin(dir.y)), math.degrees(math.atan2(dir.x, dir.z)), 0, DropClearance, RoverRadius);
        rover.GetComponent<InterpolatedBody>().Snap();
        SaveId entity = rover.GetComponent<SaveId>();
        entity.id = id;
        entity.Register();
        registered.Add(rb);
        return true;
    }

    /// <summary>A bare rover for a load to place and fill in; the save sets its id, pose and state.</summary>
    GameObject BuildForLoad(DriveMode mode)
    {
        MoonSurface s = surface != null ? surface : MoonSurface.Of(bodyName);
        if (s == null || s.Body == null)
            throw new System.InvalidOperationException($"PlayerFleet: no body '{bodyName}' to build a rover for.");
        return BuildRover(mode, s);
    }

    /// <summary>The nearest direction to <paramref name="wanted"/> with a gentle site around it; the gentlest found if none is.</summary>
    double3 GentleSite(double3 wanted)
    {
        double3 best = wanted;
        double bestSlope = double.MaxValue;
        double step = math.max(10f, siteRadius);
        for (double ring = 0; ring <= searchRadius; ring += step)
        {
            int count = ring == 0 ? 1 : (int)math.ceil(2 * math.PI * ring / step);
            for (int k = 0; k < count; k++)
            {
                double a = 2 * math.PI * k / count;
                double3 centre = SurfaceSite.Offset(surface, wanted, ring * math.cos(a), ring * math.sin(a));
                double slope = SurfaceSite.Steepest(surface, centre, siteRadius, math.min(bestSlope, maxSlope));
                if (slope <= maxSlope)
                    return centre;
                if (slope < bestSlope)
                {
                    bestSlope = slope;
                    best = centre;
                }
            }
        }
        Debug.LogWarning($"PlayerFleet: no site under {maxSlope}° within {searchRadius} m; the gentlest is {bestSlope:F1}°.", this);
        return best;
    }

    CommsAntenna BuildMast(double3 dir)
    {
        double3 ground = surface.Ground(dir);
        var root = new GameObject("Base Mast");
        var anchor = root.AddComponent<SurfaceAnchor>();
        anchor.body = surface.Body;
        anchor.bodyPosition = new Vector3D(ground.x, ground.y, ground.z);
        anchor.bodyRotation = Quaternion.FromToRotation(Vector3.up, new Vector3((float)dir.x, (float)dir.y, (float)dir.z));
        GameObject footing = Piece("Footing", PrimitiveType.Cube, root.transform, new Vector3(0, 0, 0), new Vector3(1.6f, 0.6f, 1.6f));
        // The baked lattice mast was modelled 15 m tall; its pole collider wraps the lattice.
        bool prop = PropLibrary.Place(root.transform, "BaseMast", Vector3.zero, Quaternion.identity,
            new Vector3(1f, mastHeight / 15f, 1f)) != null;
        float pole = prop ? 0.7f : 0.25f;
        // A cylinder is 2 m tall at scale 1.
        GameObject mast = Piece("Pole", PrimitiveType.Cylinder, root.transform, new Vector3(0, 0.5f * mastHeight, 0), new Vector3(pole, 0.5f * mastHeight, pole));
        GameObject top = Piece("Antenna", PrimitiveType.Sphere, root.transform, new Vector3(0, mastHeight, 0), Vector3.one);
        if (prop)
            foreach (GameObject go in new[] { footing, mast, top })
                PropLibrary.Unrender(go);
        var antenna = root.AddComponent<CommsAntenna>();
        antenna.height = mastHeight;
        antenna.range = antennaRange;
        root.AddComponent<LifeSupportPoint>();
        anchor.Place();
        return antenna;
    }

    GameObject Piece(string name, PrimitiveType type, Transform parent, Vector3 position, Vector3 size)
    {
        GameObject go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        if (structureMaterial != null)
            go.GetComponent<Renderer>().sharedMaterial = structureMaterial;
        return go;
    }

    void DriverPart(string name, Transform parent, Vector3 position, Vector3 size, float mass) =>
        Piece(name, PrimitiveType.Cube, parent, position, size).AddComponent<PartMass>().mass = mass;

    /// <summary>
    /// A seated figure in a suit: about 80 kg of driver and 95 kg of suit and backpack, as on
    /// Apollo 15–17. The backpack hangs behind the backrest. The origin is the seat part's.
    /// </summary>
    Transform BuildDriver(Transform vehicle)
    {
        Transform root = new GameObject("Driver").transform;
        root.SetParent(vehicle, false);
        DriverPart("Torso", root, new Vector3(0, 0.67f, -0.03f), new Vector3(0.46f, 0.6f, 0.3f), 70f);
        DriverPart("Thighs", root, new Vector3(0, 0.4f, 0.32f), new Vector3(0.42f, 0.2f, 0.45f), 30f);
        DriverPart("Shins", root, new Vector3(0, 0.23f, 0.62f), new Vector3(0.4f, 0.46f, 0.18f), 20f);
        DriverPart("Backpack", root, new Vector3(0, 0.85f, -0.44f), new Vector3(0.5f, 0.66f, 0.26f), 55f);
        Piece("Arm L", PrimitiveType.Cube, root, new Vector3(-0.3f, 0.7f, 0.16f), new Vector3(0.14f, 0.14f, 0.55f));
        Piece("Arm R", PrimitiveType.Cube, root, new Vector3(0.3f, 0.7f, 0.16f), new Vector3(0.14f, 0.14f, 0.55f));
        Piece("Helmet", PrimitiveType.Sphere, root, new Vector3(0, 1.13f, -0.03f), Vector3.one * 0.34f);
        GameObject visor = Piece("Visor", PrimitiveType.Sphere, root, new Vector3(0, 1.13f, 0.03f), Vector3.one * 0.28f);
        if (wheelMaterial != null)
            visor.GetComponent<Renderer>().sharedMaterial = wheelMaterial;
        // The baked suited figure draws the driver; the boxes keep their colliders and mass.
        if (PropLibrary.Place(root, "Driver") != null)
            for (int i = root.childCount - 1; i >= 0; i--)
                if (root.GetChild(i).name != "Driver")
                    PropLibrary.Unrender(root.GetChild(i).gameObject);
        return root;
    }

    /// <summary>
    /// A starter vehicle at the scene origin, built from its parts in the catalogue, with its
    /// drive station, its driver if it has a seat, and drawn between steps. Its
    /// <see cref="SaveId"/> has a kind but no id yet.
    /// </summary>
    GameObject BuildRover(DriveMode mode, MoonSurface surface)
    {
        bool seat = mode == DriveMode.Seat;
        var root = new GameObject(seat ? "Rover 1" : "Rover 2");
        root.AddComponent<SaveId>().kind = seat ? SeatKind : RemoteKind;
        var rb = root.AddComponent<Rigidbody>();
        rb.maxAngularVelocity = 50f;
        // Before the other components with state: a load reads its parts first.
        var assembly = root.AddComponent<VehicleAssembly>();
        root.AddComponent<GravityBody>();
        root.AddComponent<SuspensionVehicle>().parkingBrake = true;

        var station = root.AddComponent<DriveStation>();
        station.mode = mode;
        station.displayName = root.name;
        station.surface = surface;

        Transform driver = null;
        if (seat)
        {
            driver = BuildDriver(root.transform);
            root.AddComponent<SuitedDriver>();
        }
        // After the assembly: a load builds the cargo on the parts it has put together.
        root.AddComponent<CargoBay>().surface = surface;
        root.AddComponent<InterpolatedBody>();
        root.AddComponent<WheelVisuals>();

        PartCatalogue catalogue = PartCatalogue.Main;
        assembly.Initialise(catalogue, catalogue.Starter(seat ? SeatStarter : RemoteStarter), surface.Body.SurfaceGravity, driver);
        return root;
    }
}
