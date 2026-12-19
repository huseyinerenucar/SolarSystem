using System.Collections;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Stage 1.6 in the real scene: a rival company's fleet on the Moon. Spawns rovers at a site
/// (latitude and longitude on the body), each driving a circle with <see cref="RouteDriver"/>,
/// and hands them to an <see cref="IslandDirector"/>: far from the camera they run in a physics
/// island on streamed collision tiles, near it in the main scene. Rovers are procedural boxes
/// (the test vehicle: 800 kg, four driven wheels) until there is a rover model.
///
/// Ground, streamers and the director come from the body's <see cref="MoonSurface"/>; a scene
/// without one gets one on this object, with <see cref="shape"/>.
///
/// Rovers are saved entities of kind <see cref="RoverKind"/> (ids "rival-1", "rival-2", …):
/// a load builds them again with this fleet's factory and the fleet takes them over
/// (<see cref="GameSave.Loaded"/>), registering them with the director where the save put
/// them. A fleet that finds rovers already loaded when its surface is ready does not spawn.
/// </summary>
public class RivalFleet : MonoBehaviour, IWorldPart
{
    public string bodyName = "Moon";
    public MoonShape shape;
    [Min(0)] public int rovers = 4;
    [Tooltip("Site on the body, degrees.")]
    public float latitude = 0.7f, longitude = 23.5f;
    [Tooltip("Distance between the rovers' circle centres, metres.")]
    public float spacing = 150f;
    public float circleRadius = 50f;
    public float cruiseSpeed = 4f;
    public float roverSag = 0.12f;
    [Tooltip("SolarSystem/Vehicle material; none leaves the primitives' default.")]
    public Material material;
    [Tooltip("Steepest ground a rover's circle may cross, degrees; the spawner looks for such ground near the site.")]
    public float maxSlope = 6f;
    [Tooltip("How far from the site the spawner looks for gentle ground, metres.")]
    public float searchRadius = 4000f;

    CelestialBody body;
    MoonSurface surface;
    MoonHeightField field;
    IslandDirector director;
    readonly List<SuspensionVehicle> fleet = new();

    public const string RoverKind = "rival-rover";
    const float RoverRadius = 3f;

    public IReadOnlyList<SuspensionVehicle> Fleet => fleet;
    /// <summary>True once the fleet has spawned or taken over its rovers: it can be saved and loaded.</summary>
    public bool Ready { get; private set; }
    /// <summary>Nothing waits for the rivals: they build as soon as the ground is ready.</summary>
    public WorldStage Stage => WorldStage.Rivals;

    void Awake()
    {
        SaveRegistry.Register(RoverKind, BuildForLoad);
        WorldBootstrap.Join(this);
    }

    void OnDestroy()
    {
        SaveRegistry.Unregister(RoverKind);
        WorldBootstrap.Leave(this);
    }
    public IslandDirector Director => director;

    IEnumerator Start()
    {
        surface = MoonSurface.Of(bodyName);
        if (surface == null)
        {
            if (shape == null)
            {
                Debug.LogWarning("RivalFleet: no MoonSurface and no MoonShape set; no rivals spawned.", this);
                yield break;
            }
            surface = gameObject.AddComponent<MoonSurface>();
            surface.bodyName = bodyName;
            surface.shape = shape;
        }
        while (surface != null && !surface.Ready)
            yield return null;
        if (surface == null)
            yield break;
        body = surface.Body;
        field = surface.HeightField;
        director = surface.Director;
        if (AdoptRovers() == 0)
            Spawn();
        Ready = true;
    }

    /// <summary>The saved rovers of this fleet now in the game, by id.</summary>
    static List<SaveId> Saved()
    {
        var list = new List<SaveId>();
        foreach (SaveId e in SaveId.All)
            if (e != null && e.kind == RoverKind)
                list.Add(e);
        list.Sort((a, b) => string.CompareOrdinal(a.id, b.id));
        return list;
    }

    /// <summary>
    /// Take over the rovers a load built: they are where the save put them (scene and pose),
    /// so the director tracks them without moving them. Returns how many.
    /// </summary>
    int AdoptRovers()
    {
        // The rovers a load replaced are disabled now and destroyed at the end of the frame.
        foreach (SuspensionVehicle old in fleet)
            if (old != null && old.Body != null)
                director.Unregister(old.Body);
        fleet.Clear();
        foreach (SaveId e in Saved())
        {
            if (!e.TryGetComponent(out SuspensionVehicle rover))
                continue;
            e.gameObject.name = "Rival " + e.id.Substring(e.id.LastIndexOf('-') + 1);
            fleet.Add(rover);
            if (e.TryGetComponent(out RouteDriver driver))
                driver.body = body;
            director.Register(rover.Body, RoverRadius, place: false);
        }
        return fleet.Count;
    }

    /// <summary>Take over the rovers after a load (<see cref="WorldBootstrap"/>, once <see cref="Ready"/>).</summary>
    public void Adopt() => AdoptRovers();

    /// <summary>A bare rover for a load to place and fill in; the save sets its id, pose and state.</summary>
    GameObject BuildForLoad()
    {
        if (body == null)
        {
            MoonSurface s = MoonSurface.Of(bodyName);
            body = s != null ? s.Body : null;
        }
        if (body == null)
            throw new System.InvalidOperationException($"RivalFleet: no body '{bodyName}' to build a rover for.");
        return BuildRover(0).gameObject;
    }

    /// <summary>A unit direction on the body (body axes) from latitude and longitude in degrees.</summary>
    static double3 Direction(double latitudeDeg, double longitudeDeg)
    {
        double lat = math.radians(latitudeDeg), lon = math.radians(longitudeDeg);
        return new double3(math.cos(lat) * math.sin(lon), math.sin(lat), math.cos(lat) * math.cos(lon));
    }

    double3 Ground(double3 direction)
    {
        double3 dir = math.normalize(direction);
        return dir * (body.radius * (1.0 + field.Offset((float3)dir)));
    }

    void Spawn()
    {
        double3 up = Direction(latitude, longitude);
        double3 east = math.normalize(math.cross(new double3(0, 1, 0), up));
        if (!math.all(math.isfinite(east)))
            east = new double3(1, 0, 0);
        double3 north = math.cross(up, east);
        double3 site = Ground(up);
        // All rovers start in one island at the site: the director splits or rejoins them as they go.
        PhysicsIsland island = director.CreateIsland(new Vector3D(site.x, site.y, site.z), "Rival Fleet");
        int columns = Mathf.CeilToInt(Mathf.Sqrt(rovers));
        var centres = new List<double3>();
        for (int i = 0; i < rovers; i++)
        {
            double3 offset = east * ((i % columns - (columns - 1) * 0.5) * spacing) + north * ((i / columns) * spacing);
            double3 centre = GentleCentre(math.normalize(site + offset), east, north, centres);
            centres.Add(centre);
            // The driver measures in 3D: its route lies on the ground, not on the body's sphere.
            List<Vector3D> route = RouteDriver.Circle(new Vector3D(centre.x, centre.y, centre.z), body.radius, circleRadius, 48);
            for (int k = 0; k < route.Count; k++)
            {
                double3 g = Ground(new double3(route[k].x, route[k].y, route[k].z));
                route[k] = new Vector3D(g.x, g.y, g.z);
            }
            SuspensionVehicle rover = BuildRover(i);
            PlaceRover(rover, island, route);
            SaveId id = rover.GetComponent<SaveId>();
            id.id = $"rival-{i + 1}";
            id.Register();
            fleet.Add(rover);
            director.Register(rover.Body, RoverRadius);
            rover.GetComponent<RouteDriver>().SetRoute(route, true);
        }
        Debug.Log($"RivalFleet: {rovers} rovers at {latitude:F2}°, {longitude:F2}° on {bodyName}.", this);
    }

    /// <summary>
    /// The nearest circle centre to <paramref name="wanted"/> (a unit direction) whose circle
    /// stays on ground no steeper than <see cref="maxSlope"/> and keeps <see cref="spacing"/>
    /// from the circles already placed; the gentlest one found if none is.
    /// </summary>
    double3 GentleCentre(double3 wanted, double3 east, double3 north, List<double3> taken)
    {
        double3 best = wanted;
        double bestSlope = double.MaxValue;
        double step = Mathf.Max(50f, circleRadius);
        for (double ring = 0; ring <= searchRadius; ring += step)
        {
            int count = ring == 0 ? 1 : Mathf.CeilToInt((float)(2 * math.PI * ring / step));
            for (int k = 0; k < count; k++)
            {
                double a = 2 * math.PI * k / count;
                double3 centre = math.normalize(wanted * body.radius + (east * math.cos(a) + north * math.sin(a)) * ring);
                bool clear = true;
                foreach (double3 other in taken)
                    clear &= math.distance(other, centre) * body.radius >= spacing;
                if (!clear)
                    continue;
                // A circle steeper than the best one so far cannot replace it: stop measuring it there.
                double slope = SteepestOnCircle(centre, math.max(bestSlope, maxSlope));
                if (slope <= maxSlope)
                    return centre;
                if (slope < bestSlope)
                {
                    bestSlope = slope;
                    best = centre;
                }
            }
        }
        Debug.LogWarning($"RivalFleet: no ground under {maxSlope}° within {searchRadius} m; the gentlest circle found is {bestSlope:F1}°.", this);
        return best;
    }

    /// <summary>The steepest ground slope along a circle of <see cref="circleRadius"/> around a direction, degrees; stops early once over <paramref name="limit"/>.</summary>
    double SteepestOnCircle(double3 centre, double limit)
    {
        double steepest = Slope(centre);
        if (steepest > limit)
            return steepest;
        List<Vector3D> points = RouteDriver.Circle(new Vector3D(centre.x, centre.y, centre.z), body.radius, circleRadius, 24);
        foreach (Vector3D p in points)
        {
            steepest = math.max(steepest, Slope(math.normalize(new double3(p.x, p.y, p.z))));
            if (steepest > limit)
                break;
        }
        return steepest;
    }

    /// <summary>Ground slope at a unit direction, degrees, from heights 2 m apart.</summary>
    double Slope(double3 dir)
    {
        double3 t1 = math.normalize(math.cross(dir, math.abs(dir.y) < 0.9 ? new double3(0, 1, 0) : new double3(1, 0, 0)));
        double3 t2 = math.cross(dir, t1);
        const double d = 2.0;
        double h0 = math.length(Ground(dir));
        double h1 = math.length(Ground(dir * body.radius + t1 * d));
        double h2 = math.length(Ground(dir * body.radius + t2 * d));
        return math.degrees(math.atan(math.sqrt((h1 - h0) * (h1 - h0) + (h2 - h0) * (h2 - h0)) / d));
    }

    /// <summary>Put a new rover in <paramref name="island"/> at the start of its route, facing along it.</summary>
    void PlaceRover(SuspensionVehicle rover, PhysicsIsland island, List<Vector3D> route)
    {
        double3 start = new(route[0].x, route[0].y, route[0].z);
        double3 next = new(route[1].x, route[1].y, route[1].z);
        double3 dir = math.normalize(start);
        double3 ground = Ground(dir);
        double3 aheadPoint = Ground(next);
        // An island's scene axes are the body's axes, with its anchor at the origin.
        Vector3D anchor = island.Frame.anchor;
        Vector3 position = (new Vector3D(ground.x, ground.y, ground.z) + new Vector3D(dir.x, dir.y, dir.z) * 0.85 - anchor).ToVector3();
        Vector3 up = new((float)dir.x, (float)dir.y, (float)dir.z);
        Vector3 ahead = new((float)(aheadPoint.x - ground.x), (float)(aheadPoint.y - ground.y), (float)(aheadPoint.z - ground.z));
        Vector3 forward = Vector3.ProjectOnPlane(ahead, up).normalized;

        island.Add(rover.gameObject);
        rover.transform.SetPositionAndRotation(position, Quaternion.LookRotation(forward, up));
        Physics.SyncTransforms();
    }

    /// <summary>A rover at the scene origin, with its driver (no route yet) and a save id of <see cref="RoverKind"/>.</summary>
    SuspensionVehicle BuildRover(int index)
    {
        var root = new GameObject($"Rival {index + 1}");
        var id = root.AddComponent<SaveId>();
        id.kind = RoverKind;
        Part("Chassis", root.transform, Vector3.zero, new Vector3(2f, 0.3f, 3.6f), 500f);
        Part("Load", root.transform, new Vector3(0, 0.45f, 0), new Vector3(1.6f, 0.6f, 1.6f), 300f);
        var rb = root.AddComponent<Rigidbody>();
        PartMass.Recompute(rb);
        rb.maxAngularVelocity = 50f;
        root.AddComponent<GravityBody>();
        var vehicle = root.AddComponent<SuspensionVehicle>();
        var wheels = new SuspensionVehicle.Wheel[4];
        Vector3[] corners = { new(-1.2f, 0, 1.3f), new(1.2f, 0, 1.3f), new(-1.2f, 0, -1.3f), new(1.2f, 0, -1.3f) };
        for (int i = 0; i < 4; i++)
            wheels[i] = new SuspensionVehicle.Wheel { mount = corners[i], steer = i < 2, drive = true };
        vehicle.wheels = wheels;
        vehicle.wheelRadius = 0.4f;
        vehicle.restLength = 0.4f;
        vehicle.driveForce = 150f;
        // A flexible wire-mesh wheel like the LRV's: 7 kPa on the ground, about 2 % compaction resistance.
        vehicle.tyrePressure = 7000f;
        vehicle.Tune(body.SurfaceGravity, roverSag, 0.9f);
        var driver = root.AddComponent<RouteDriver>();
        driver.body = body;
        driver.cruiseSpeed = cruiseSpeed;
        // Drawn between physics steps, with the baked props where the library has them.
        Dress(root.transform, corners);
        root.AddComponent<InterpolatedBody>();
        root.AddComponent<WheelVisuals>().Build(material);
        return vehicle;
    }

    /// <summary>
    /// Draw the chassis as a beam frame with deck panels and the load as a lashed crate, with
    /// wheel arms, a camera and an antenna (Tools/Blender/props.py). The two boxes keep their
    /// colliders and mass; without the prop library they stay drawn.
    /// </summary>
    static void Dress(Transform root, Vector3[] corners)
    {
        if (!PropLibrary.Has("Beam") || !PropLibrary.Has("Crate"))
            return;
        Quaternion across = Quaternion.Euler(0, 90, 0);
        foreach (float x in new[] { -0.875f, 0.875f })
            PropLibrary.PlaceSliced(root, "Beam", new Vector3(x, 0, 0), Quaternion.identity, new Vector3(0.25f, 0.3f, 3.6f));
        foreach (float z in new[] { -1.675f, 0f, 1.675f })
            PropLibrary.PlaceSliced(root, "Beam", new Vector3(0, 0, z), across, new Vector3(0.25f, 0.3f, 1.5f));
        foreach (float z in new[] { -0.8375f, 0.8375f })
            PropLibrary.PlaceSliced(root, "Deck", new Vector3(0, 0, z), Quaternion.identity, new Vector3(1.5f, 0.25f, 1.425f));
        PropLibrary.PlaceSliced(root, "Crate", new Vector3(0, 0.45f, 0), Quaternion.identity, new Vector3(1.6f, 0.6f, 1.6f));
        // The wheel part's arm reaches 0.45 m out to the wheel's mount.
        foreach (Vector3 c in corners)
            PropLibrary.Place(root, "WheelArm", new Vector3(c.x - Mathf.Sign(c.x) * 0.45f, 0, c.z),
                c.x < 0 ? Quaternion.Euler(0, 180, 0) : Quaternion.identity, Vector3.one);
        PropLibrary.Place(root, "Camera", new Vector3(0, 0.15f, 1.675f), Quaternion.identity, Vector3.one);
        PropLibrary.Place(root, "Receiver", new Vector3(0.875f, 0.15f, -1.675f), Quaternion.identity, Vector3.one);
        PropLibrary.Unrender(root.Find("Chassis").gameObject);
        PropLibrary.Unrender(root.Find("Load").gameObject);
    }

    void Part(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        if (material != null)
            go.GetComponent<Renderer>().sharedMaterial = material;
        go.AddComponent<PartMass>().mass = mass;
    }
}
