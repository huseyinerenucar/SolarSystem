using System.Collections;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The player's first base (stage 3.3): an antenna mast on gentle ground, a manned rover and an
/// unmanned one beside it. Procedural boxes until the vehicle editor and the starter vehicle
/// (stage 3.5) replace them.
///
/// The rovers are saved entities (kinds <see cref="SeatKind"/> and <see cref="RemoteKind"/>): a
/// load builds them again with this object's factories and it registers them with the
/// director. A save without them (from before stage 3.3) gets new ones. The mast is not saved:
/// its place follows from the site and the ground, so it is the same in every game.
/// </summary>
public class PlayerFleet : MonoBehaviour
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
    public float roverSag = 0.12f;
    [Tooltip("SolarSystem/Vehicle materials; none leaves the primitives' default.")]
    public Material structureMaterial, wheelMaterial;

    public const string SeatKind = "player-rover-seat", RemoteKind = "player-rover-remote";
    public const string SeatId = "player-rover-1", RemoteId = "player-rover-2";
    const float RoverRadius = 3f;
    const float DropClearance = 0.85f;

    MoonSurface surface;
    double3 site;
    readonly List<Rigidbody> registered = new();

    /// <summary>True once the base stands: the game can be saved and loaded.</summary>
    public bool Ready { get; private set; }
    public CommsAntenna Mast { get; private set; }

    void Awake()
    {
        SaveRegistry.Register(SeatKind, () => BuildForLoad(DriveMode.Seat));
        SaveRegistry.Register(RemoteKind, () => BuildForLoad(DriveMode.Remote));
        GameSave.Loaded += OnLoaded;
    }

    void OnDestroy()
    {
        SaveRegistry.Unregister(SeatKind);
        SaveRegistry.Unregister(RemoteKind);
        GameSave.Loaded -= OnLoaded;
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
        Adopt();
        Ready = true;
    }

    void OnLoaded(SimulationLoop _)
    {
        // Before the surface is ready, Start adopts them.
        if (Ready)
            Adopt();
    }

    /// <summary>Take over the loaded rovers where they are, and drop the ones that are missing at the base.</summary>
    void Adopt()
    {
        foreach (Rigidbody old in registered)
            if (old != null)
                surface.Director.Unregister(old);
        registered.Clear();
        AdoptOrDrop(SeatId, DriveMode.Seat, 8);
        AdoptOrDrop(RemoteId, DriveMode.Remote, 15);
    }

    void AdoptOrDrop(string id, DriveMode mode, double metresEast)
    {
        SaveId saved = SaveId.Find(id);
        if (saved != null && saved.TryGetComponent(out Rigidbody body))
        {
            surface.Director.Register(body, RoverRadius, place: false);
            registered.Add(body);
            return;
        }
        GameObject rover = BuildRover(mode, surface);
        double3 dir = Offset(site, metresEast, 0);
        Rigidbody rb = surface.Drop(rover, math.degrees(math.asin(dir.y)), math.degrees(math.atan2(dir.x, dir.z)), 0, DropClearance, RoverRadius);
        rover.GetComponent<InterpolatedBody>().Snap();
        SaveId entity = rover.GetComponent<SaveId>();
        entity.id = id;
        entity.Register();
        registered.Add(rb);
    }

    /// <summary>A bare rover for a load to place and fill in; the save sets its id, pose and state.</summary>
    GameObject BuildForLoad(DriveMode mode)
    {
        MoonSurface s = surface != null ? surface : MoonSurface.Of(bodyName);
        if (s == null || s.Body == null)
            throw new System.InvalidOperationException($"PlayerFleet: no body '{bodyName}' to build a rover for.");
        return BuildRover(mode, s);
    }

    /// <summary>The unit direction <paramref name="east"/> and <paramref name="north"/> metres from another.</summary>
    double3 Offset(double3 dir, double east, double north)
    {
        double3 e = math.normalize(math.cross(math.abs(dir.y) < 0.99 ? new double3(0, 1, 0) : new double3(0, 0, 1), dir));
        double3 n = math.cross(dir, e);
        return math.normalize(dir * surface.Body.radius + e * east + n * north);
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
                double3 centre = Offset(wanted, ring * math.cos(a), ring * math.sin(a));
                double slope = Steepest(centre, math.min(bestSlope, maxSlope));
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

    /// <summary>The steepest slope at the centre and on two circles around it, degrees; stops early once over <paramref name="limit"/>.</summary>
    double Steepest(double3 centre, double limit)
    {
        double steepest = Slope(centre);
        for (int c = 1; c <= 2; c++)
            for (int k = 0; k < 12 && steepest <= limit; k++)
            {
                double a = 2 * math.PI * k / 12, r = 0.5 * c * siteRadius;
                steepest = math.max(steepest, Slope(Offset(centre, r * math.cos(a), r * math.sin(a))));
            }
        return steepest;
    }

    /// <summary>Ground slope at a direction, degrees, from heights 2 m apart.</summary>
    double Slope(double3 dir)
    {
        const double d = 2;
        double h = math.length(surface.Ground(dir));
        double east = math.length(surface.Ground(Offset(dir, d, 0))) - h;
        double north = math.length(surface.Ground(Offset(dir, 0, d))) - h;
        return math.degrees(math.atan(math.sqrt(east * east + north * north) / d));
    }

    CommsAntenna BuildMast(double3 dir)
    {
        double3 ground = surface.Ground(dir);
        var root = new GameObject("Base Mast");
        var anchor = root.AddComponent<SurfaceAnchor>();
        anchor.body = surface.Body;
        anchor.bodyPosition = new Vector3D(ground.x, ground.y, ground.z);
        anchor.bodyRotation = Quaternion.FromToRotation(Vector3.up, new Vector3((float)dir.x, (float)dir.y, (float)dir.z));
        Piece("Footing", PrimitiveType.Cube, root.transform, new Vector3(0, 0, 0), new Vector3(1.6f, 0.6f, 1.6f));
        // A cylinder is 2 m tall at scale 1.
        Piece("Pole", PrimitiveType.Cylinder, root.transform, new Vector3(0, 0.5f * mastHeight, 0), new Vector3(0.25f, 0.5f * mastHeight, 0.25f));
        Piece("Antenna", PrimitiveType.Sphere, root.transform, new Vector3(0, mastHeight, 0), Vector3.one);
        var antenna = root.AddComponent<CommsAntenna>();
        antenna.height = mastHeight;
        antenna.range = antennaRange;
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

    void Part(string name, Transform parent, Vector3 position, Vector3 size, float mass) =>
        Piece(name, PrimitiveType.Cube, parent, position, size).AddComponent<PartMass>().mass = mass;

    /// <summary>
    /// A rover at the scene origin, 800 kg on four driven wheels (the rival rovers' running gear),
    /// with its drive station and drawn between steps. Its <see cref="SaveId"/> has a kind but no id yet.
    /// </summary>
    GameObject BuildRover(DriveMode mode, MoonSurface surface)
    {
        bool seat = mode == DriveMode.Seat;
        var root = new GameObject(seat ? "Rover 1" : "Rover 2");
        root.AddComponent<SaveId>().kind = seat ? SeatKind : RemoteKind;
        Part("Chassis", root.transform, Vector3.zero, new Vector3(2f, 0.3f, 3.6f), 500f);
        Part("Battery", root.transform, new Vector3(0, 0.35f, -1f), new Vector3(1.6f, 0.4f, 1.2f), 250f);
        if (seat)
        {
            Part("Seat", root.transform, new Vector3(0, 0.3f, 0.2f), new Vector3(0.6f, 0.3f, 0.6f), 30f);
            Part("Backrest", root.transform, new Vector3(0, 0.8f, -0.05f), new Vector3(0.6f, 0.7f, 0.1f), 20f);
        }
        else
        {
            Part("Camera Mast", root.transform, new Vector3(0, 0.8f, 1.2f), new Vector3(0.1f, 1.3f, 0.1f), 20f);
            Part("Camera", root.transform, new Vector3(0, 1.5f, 1.2f), new Vector3(0.3f, 0.2f, 0.25f), 20f);
            Part("Receiver", root.transform, new Vector3(0.6f, 1.1f, -1f), new Vector3(0.05f, 1.1f, 0.05f), 10f);
        }
        var rb = root.AddComponent<Rigidbody>();
        PartMass.Recompute(rb);
        rb.maxAngularVelocity = 50f;
        root.AddComponent<GravityBody>();
        var vehicle = root.AddComponent<SuspensionVehicle>();
        Vector3[] corners = { new(-1.2f, 0, 1.3f), new(1.2f, 0, 1.3f), new(-1.2f, 0, -1.3f), new(1.2f, 0, -1.3f) };
        var wheels = new SuspensionVehicle.Wheel[4];
        for (int i = 0; i < 4; i++)
            wheels[i] = new SuspensionVehicle.Wheel { mount = corners[i], steer = i < 2, drive = true };
        vehicle.wheels = wheels;
        vehicle.wheelRadius = 0.4f;
        vehicle.restLength = 0.4f;
        vehicle.driveForce = 150f;
        // A flexible wire-mesh wheel like the LRV's.
        vehicle.tyrePressure = 7000f;
        vehicle.parkingBrake = true;
        vehicle.Tune(surface.Body.SurfaceGravity, roverSag, 0.9f);

        var station = root.AddComponent<DriveStation>();
        station.mode = mode;
        station.displayName = root.name;
        station.surface = surface;
        // In front of the camera's housing, at the top of the receiver's rod.
        station.cameraMount = new Vector3(0, 1.5f, 1.4f);
        station.antennaMount = new Vector3(0.6f, 1.65f, -1f);

        // Last: it copies the renderers that are there.
        root.AddComponent<InterpolatedBody>();
        root.AddComponent<WheelVisuals>().Build(wheelMaterial);
        return root;
    }
}
