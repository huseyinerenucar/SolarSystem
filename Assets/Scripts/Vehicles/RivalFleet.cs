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
/// The main scene also gets a streamer, so a rover that comes near drives on the same
/// triangle-exact ground; the Moon's own collider mesh is still there under it.
/// </summary>
public class RivalFleet : MonoBehaviour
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
    [Tooltip("Steepest ground a rover's circle may cross, degrees; the spawner looks for such ground near the site.")]
    public float maxSlope = 6f;
    [Tooltip("How far from the site the spawner looks for gentle ground, metres.")]
    public float searchRadius = 4000f;

    CelestialBody body;
    MoonHeightField field;
    IslandDirector director;
    readonly List<SuspensionVehicle> fleet = new();

    public IReadOnlyList<SuspensionVehicle> Fleet => fleet;
    public IslandDirector Director => director;

    IEnumerator Start()
    {
        // The body and the loop exist after the spawner and loader have run.
        while ((body = FindBody()) == null || SimulationLoop.Instance == null)
            yield return null;
        if (shape == null)
        {
            Debug.LogWarning("RivalFleet: no MoonShape set; no rivals spawned.", this);
            yield break;
        }
        field = shape.CreateHeightField();
        director = BuildDirector();
        Spawn();
    }

    void OnDestroy()
    {
        if (director != null)
            director.CloseAll();
        // Streamers finish their jobs on disable; the field goes after them.
        if (director != null && director.mainStreamer != null)
            director.mainStreamer.gameObject.SetActive(false);
        field?.Dispose();
        field = null;
    }

    CelestialBody FindBody()
    {
        foreach (CelestialBody b in FindObjectsByType<CelestialBody>(FindObjectsSortMode.None))
            if (b.bodyName == bodyName)
                return b;
        return null;
    }

    IslandDirector BuildDirector()
    {
        var streamerObject = new GameObject("Rival Fleet Terrain");
        streamerObject.SetActive(false);
        var streamer = streamerObject.AddComponent<TerrainChunkStreamer>();
        streamer.body = body;
        streamer.maxActivationsPerFrame = 8;
        streamerObject.SetActive(true);
        streamer.HeightField = field;

        var directorObject = new GameObject("Rival Fleet Islands");
        directorObject.SetActive(false);
        var d = directorObject.AddComponent<IslandDirector>();
        d.body = body;
        d.mainStreamer = streamer;
        d.HeightField = field;
        directorObject.SetActive(true);
        return d;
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
            SuspensionVehicle rover = BuildRover(island, route, i);
            fleet.Add(rover);
            director.Register(rover.Body, 3f);
            var driver = rover.gameObject.AddComponent<RouteDriver>();
            driver.body = body;
            driver.cruiseSpeed = cruiseSpeed;
            driver.SetRoute(route, true);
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
                double slope = SteepestOnCircle(centre);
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

    /// <summary>The steepest ground slope along a circle of <see cref="circleRadius"/> around a direction, degrees.</summary>
    double SteepestOnCircle(double3 centre)
    {
        List<Vector3D> points = RouteDriver.Circle(new Vector3D(centre.x, centre.y, centre.z), body.radius, circleRadius, 24);
        double steepest = Slope(centre);
        foreach (Vector3D p in points)
            steepest = math.max(steepest, Slope(math.normalize(new double3(p.x, p.y, p.z))));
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

    SuspensionVehicle BuildRover(PhysicsIsland island, List<Vector3D> route, int index)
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

        var root = new GameObject($"Rival {index + 1}");
        island.Add(root);
        root.transform.SetPositionAndRotation(position, Quaternion.LookRotation(forward, up));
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
        vehicle.staticFriction = 0.6f;
        vehicle.kineticFriction = 0.5f;
        vehicle.driveForce = 150f;
        vehicle.Tune(body.SurfaceGravity, roverSag, 0.9f);
        return vehicle;
    }

    static void Part(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        go.AddComponent<PartMass>().mass = mass;
    }
}
