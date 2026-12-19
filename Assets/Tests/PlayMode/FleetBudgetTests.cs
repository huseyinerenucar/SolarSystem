using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

/// <summary>
/// Stage 1.6: the fleet budget. A rival vehicle driven by <see cref="RouteDriver"/> on streamed
/// terrain; fleets of N such vehicles clustered in the main scene and scattered over the Moon
/// in physics islands, with the cost of a physics step split by part; a parked fleet asleep;
/// and why distant vehicles need islands (float precision 30 km from the origin).
/// Numbers are from the editor; a player build is faster. Results: docs/yol-haritasi.md.
/// </summary>
public partial class FleetBudgetTests
{
    const float MoonRadius = 36195.83f;
    const float MoonGravity = 1.62f;
    /// <summary>A fixed save date, so two captures of the same game compare byte for byte.</summary>
    static readonly DateTime SavedAt = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    const float Step = 0.02f;
    const float Sag = 0.12f;
    const float CircleRadius = 50f;
    const float Spacing = 120f;
    const float Cruise = 4f;

    readonly List<GameObject> created = new();
    float fixedDeltaTime;
    MoonHeightField field;

    class Rig
    {
        public CelestialBody moon;
        public TerrainChunkStreamer streamer;
        public FloatingOriginController controller;
        public SimulationLoop loop;
    }

    /// <summary>A place vehicles stand in: the main scene or an island, with its own streamer.</summary>
    class World
    {
        public TerrainChunkStreamer streamer;
        public PhysicsIsland island;
    }

    [SetUp]
    public void SetUp() => fixedDeltaTime = Time.fixedDeltaTime;

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        yield return DestroyAll();
        Time.fixedDeltaTime = fixedDeltaTime;
    }

    IEnumerator DestroyAll()
    {
        // Close the islands first: a destroyed island leaves the list and would keep its scene.
        foreach (PhysicsIsland island in new List<PhysicsIsland>(PhysicsIsland.All))
            island.Close();
        foreach (GameObject go in created)
            if (go != null)
                Object.DestroyImmediate(go);
        created.Clear();
        yield return null;
        field?.Dispose();
        field = null;
        GravityBody.Sources = null;
        SceneFrame.Reset();
    }

    GameObject Make(string name, PrimitiveType? primitive = null)
    {
        GameObject go = primitive.HasValue ? GameObject.CreatePrimitive(primitive.Value) : new GameObject(name);
        go.name = name;
        created.Add(go);
        return go;
    }

    /// <summary>Gentle ground: 1.4 m bumps about 90 m across, as in the terrain tests.</summary>
    static MoonHeightField GentleField() => new(
        new[] { new CraterData { centre = math.normalize(new float3(1, 1, 0.03f)), radius = 0.004f, floor = -0.3f, smoothness = 0.8f } },
        0.42f, 1.23f,
        new float[] { 0, 0, 0, 4, 0.5f, 2, 400, 0.004f, 0 },
        null, null);

    static readonly double3 Up = new(0, 1, 0);

    /// <summary>A Moon-sized body with the surface under +Y at the scene origin, a streamer, a paused loop.</summary>
    Rig Build()
    {
        var rig = new Rig();
        SceneFrame.Reset();
        field = GentleField();
        double surface = MoonRadius * (1.0 + field.Offset((float3)Up));

        GameObject moonObject = Make("Test Moon");
        moonObject.SetActive(false);
        moonObject.transform.position = new Vector3(0, -(float)surface, 0);
        moonObject.AddComponent<Rigidbody>();
        rig.moon = moonObject.AddComponent<CelestialBody>();
        rig.moon.bodyName = "Test Moon";
        rig.moon.radius = MoonRadius;
        rig.moon.skipGeneration = true;
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(rig.moon, MoonGravity);
        moonObject.SetActive(true);
        GravityBody.Sources = new[] { rig.moon };

        rig.streamer = MakeStreamer(rig.moon, "Terrain");

        rig.controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        rig.controller.SurfaceBody = rig.moon;
        rig.controller.ShiftThreshold = 1e7f;
        // Vehicles on the ground run in a scene that turns with the body (stage 2.2): the main
        // scene is Moon-fixed, its origin on the surface above the centre, as the islands are.
        rig.controller.SwitchFrame(ReferenceFrame.BodyFixed(rig.moon, new Vector3D(0, surface, 0)));

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        rig.loop = loopObject.AddComponent<SimulationLoop>();
        rig.loop.FloatingOrigin = rig.controller;
        loopObject.SetActive(true);
        rig.loop.PhysicsStep = Step;
        rig.loop.Clock.Pause();
        return rig;
    }

    TerrainChunkStreamer MakeStreamer(CelestialBody moon, string name)
    {
        GameObject go = Make(name);
        go.SetActive(false);
        var streamer = go.AddComponent<TerrainChunkStreamer>();
        streamer.body = moon;
        streamer.maxActivationsPerFrame = 16;
        go.SetActive(true);
        streamer.HeightField = field;
        return streamer;
    }

    /// <summary>An island anchored on the surface in direction <paramref name="dir"/>, with a streamer.</summary>
    World MakeIsland(Rig rig, double3 dir, string name)
    {
        double3 anchor = math.normalize(dir) * (MoonRadius * (1.0 + field.Offset((float3)math.normalize(dir))));
        PhysicsIsland island = PhysicsIsland.Create(name, rig.moon, new Vector3D(anchor.x, anchor.y, anchor.z));
        created.Add(island.gameObject);
        TerrainChunkStreamer streamer = MakeStreamer(rig.moon, $"{name} Terrain");
        island.Add(streamer.gameObject);
        return new World { streamer = streamer, island = island };
    }

    static double3 D3(Vector3D v) => new(v.x, v.y, v.z);
    static Vector3D V3D(double3 v) => new(v.x, v.y, v.z);

    /// <summary>
    /// A vehicle as in the stability tests (800 kg on four wheels) standing on the ground at
    /// <paramref name="at"/> (body axes), facing <paramref name="toward"/>, in the world's scene.
    /// </summary>
    SuspensionVehicle MakeVehicle(World world, double3 at, double3 toward, string name)
    {
        TerrainChunkStreamer s = world.streamer;
        double3 dir = math.normalize(at);
        double3 ground = dir * (MoonRadius * (1.0 + field.Offset((float3)dir)));
        Vector3 position = s.BodyToScene(ground + dir * 0.85).ToVector3();
        Vector3 up = (s.BodyToScene(ground + dir).ToVector3() - s.BodyToScene(ground).ToVector3()).normalized;
        Vector3 ahead = s.BodyToScene(toward).ToVector3() - position;
        Vector3 forward = Vector3.ProjectOnPlane(ahead, up).normalized;

        GameObject root = Make(name);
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
        vehicle.driveForce = 150f;
        vehicle.tyrePressure = 7000f; // the rival fleet's flexible wheels
        vehicle.Tune(MoonGravity, Sag, 0.9f);
        // Distant vehicles are not drawn: an island is rendered by the main camera like any scene.
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
            r.enabled = false;
        if (world.island != null)
        {
            world.island.Add(root);
            world.island.Reference ??= root.transform;
        }
        s.Track(rb, 3f);
        return vehicle;
    }

    void Part(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = Make(name, PrimitiveType.Cube);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        go.AddComponent<PartMass>().mass = mass;
    }

    static RouteDriver Drive(SuspensionVehicle vehicle, CelestialBody moon, List<Vector3D> route, bool loop)
    {
        var driver = vehicle.gameObject.AddComponent<RouteDriver>();
        driver.body = moon;
        driver.cruiseSpeed = Cruise;
        driver.SetRoute(route, loop);
        return driver;
    }

    /// <summary>Surface direction <paramref name="east"/>, <paramref name="north"/> metres from +Y.</summary>
    static double3 Around(double3 centre, double east, double north)
    {
        double3 up = math.normalize(centre);
        double3 e1 = math.normalize(math.cross(up, math.abs(up.y) < 0.9 ? new double3(0, 1, 0) : new double3(0, 0, 1)));
        double3 e2 = math.cross(e1, up);
        return math.normalize(up * MoonRadius + e1 * east + e2 * north);
    }

    /// <summary>A vehicle circling <paramref name="centre"/> (a surface direction) at 50 m.</summary>
    SuspensionVehicle Circler(Rig rig, World world, double3 centre, string name)
    {
        List<Vector3D> route = RouteDriver.Circle(V3D(centre), MoonRadius, CircleRadius, 48);
        SuspensionVehicle v = MakeVehicle(world, D3(route[0]), D3(route[1]), name);
        Drive(v, rig.moon, route, true);
        return v;
    }

    /// <summary>Request the tiles under a disc around a body point and wait for their colliders.</summary>
    static IEnumerator Load(TerrainChunkStreamer s, IEnumerable<double3> points, float reach)
    {
        var keys = new List<TileKey>();
        var all = new HashSet<TileKey>();
        foreach (double3 p in points)
        {
            keys.Clear();
            s.TilesAround(s.BodyToScene(p).ToVector3(), reach, keys);
            all.UnionWith(keys);
        }
        foreach (TileKey key in all)
            s.Require(key);
        for (int frame = 0; frame < 3000; frame++)
        {
            bool ready = true;
            foreach (TileKey key in all)
                ready &= s.Tiles.TryGetValue(key, out TerrainTile t) && t.state == TerrainTile.State.Ready;
            if (ready)
            {
                Physics.SyncTransforms();
                yield break;
            }
            yield return null;
        }
        Assert.Fail("tiles did not finish loading");
    }

    /// <summary>Run <paramref name="steps"/> physics steps, 50 a frame so the streamers keep up.</summary>
    static IEnumerator Run(Rig rig, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            rig.loop.Step(true);
            if (i % 50 == 49)
                yield return null;
        }
    }

    static int Tiles(IEnumerable<World> worlds)
    {
        int n = 0;
        foreach (World w in worlds)
            n += w.streamer.Tiles.Count;
        return n;
    }

    static bool OnGround(SuspensionVehicle v)
    {
        int grounded = 0;
        foreach (SuspensionVehicle.Wheel w in v.wheels)
            if (w.Grounded)
                grounded++;
        return grounded >= 3 && Vector3.Angle(v.transform.up, v.GetComponent<GravityBody>().Acceleration * -1f) < 30f;
    }

    struct Sample
    {
        public string layout;
        public int vehicles, tiles;
        public SimulationLoop.StepTimes times;
        public double gcBytesPerStep;
        public long nativeBytes;

        public double PerStep => times.PerStep(times.Total);
        /// <summary>Fastest time speed in a 12 ms fast-forward budget at 60 frames a second.</summary>
        public double MaxSpeed => PerStep > 0 ? 12000.0 / PerStep * Step * 60.0 : 0;

        public override string ToString() =>
            $"{layout,-9} N={vehicles,2}: {PerStep,7:F1} µs/step ({times}), {MaxSpeed,6:F0}× max, " +
            $"{tiles} tiles, {nativeBytes / 1048576.0:F1} MiB native, {gcBytesPerStep:F0} B GC/step";
    }

    /// <summary>Warm up, then time <paramref name="steps"/> steps.</summary>
    static IEnumerator Measure(Rig rig, int steps, Action<SimulationLoop.StepTimes, double> done)
    {
        yield return Run(rig, 100);
        rig.loop.ResetTimings();
        long gc = 0;
        for (int i = 0; i < steps; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            rig.loop.Step(true);
            gc += GC.GetAllocatedBytesForCurrentThread() - before;
            if (i % 50 == 49)
                yield return null;
        }
        done(rig.loop.Timings, (double)gc / steps);
    }

    static readonly int[] FleetSizes = { 0, 1, 4, 16, 32 };

    [UnityTest]
    public IEnumerator DriverFollowsARouteAndParks()
    {
        Rig rig = Build();
        yield return null;
        var main = new World { streamer = rig.streamer };
        // An S: 60 m north, a 30 m jog east, 60 m north again.
        var route = new List<Vector3D>();
        for (int i = 0; i <= 12; i++)
            route.Add(V3D(Around(Up, 0, i * 5.0) * MoonRadius));
        for (int i = 1; i <= 6; i++)
            route.Add(V3D(Around(Up, i * 5.0, 60 + i * 5.0) * MoonRadius));
        for (int i = 1; i <= 12; i++)
            route.Add(V3D(Around(Up, 30, 90 + i * 5.0) * MoonRadius));
        yield return Load(rig.streamer, new[] { D3(route[0]), D3(route[12]), D3(route[^1]) }, 80f);

        SuspensionVehicle v = MakeVehicle(main, D3(route[0]), D3(route[1]), "Rival");
        rig.controller.Reference = v.transform;
        yield return Run(rig, 100);
        RouteDriver driver = Drive(v, rig.moon, route, false);

        float worst = 0, fastest = 0;
        int steps = 0;
        for (; steps < 6000 && !(driver.Arrived && v.Body.IsSleeping()); steps++)
        {
            rig.loop.Step(true);
            if (driver.Progress > 5)
                worst = Mathf.Max(worst, driver.CrossTrackError);
            fastest = Mathf.Max(fastest, v.Body.linearVelocity.magnitude);
            Assert.IsTrue(steps < 50 || OnGround(v), $"left the ground at step {steps}");
            if (steps % 50 == 49)
                yield return null;
        }
        double3 end = D3(route[^1]);
        double3 rear = rig.streamer.SceneToBody(v.transform.TransformPoint(0, 0, -1.3f));
        double3 radial = math.normalize(end);
        double3 off = rear - end;
        double miss = math.length(off - radial * math.dot(off, radial));
        Debug.Log($"Route driver: {driver.Progress:F1} m in {steps * Step:F1} s, top speed {fastest:F2} m/s, " +
                  $"worst cross-track {worst:F2} m, stopped {miss:F2} m from the end, asleep {v.Body.IsSleeping()}");
        Assert.IsTrue(driver.Arrived, "did not reach the end of the route");
        Assert.IsTrue(v.Body.IsSleeping(), "the parked rival did not go to sleep");
        // Cuts the corners: 1.41 m on hard ground (μ 0.6), 1.53 m on regolith, where the
        // compaction resistance takes more throttle and the drive more of the friction circle.
        Assert.Less(worst, 1.6f, "strayed from the route");
        Assert.Less(miss, 2.5, "parked away from the end");
        Assert.Less(fastest, Cruise + 0.5f, "drove faster than the cruise speed");
    }

    [UnityTest]
    public IEnumerator ClusteredFleetBudget()
    {
        var samples = new List<Sample>();
        foreach (int n in FleetSizes)
        {
            Rig rig = Build();
            yield return null;
            var main = new World { streamer = rig.streamer };
            int side = Mathf.CeilToInt(Mathf.Sqrt(Mathf.Max(n, 1)));
            var centres = new List<double3>();
            for (int i = 0; i < n; i++)
                centres.Add(Around(Up, (i % side - (side - 1) * 0.5) * Spacing, (i / side - (side - 1) * 0.5) * Spacing));
            long native0 = Profiler.GetTotalAllocatedMemoryLong();
            yield return Load(rig.streamer, centres.ConvertAll(c => c * MoonRadius), CircleRadius + 30f);
            var fleet = new List<SuspensionVehicle>();
            for (int i = 0; i < n; i++)
                fleet.Add(Circler(rig, main, centres[i], $"Rival {i}"));
            Sample sample = new() { layout = "clustered", vehicles = n };
            yield return Measure(rig, 500, (t, gc) => { sample.times = t; sample.gcBytesPerStep = gc; });
            sample.tiles = rig.streamer.Tiles.Count;
            sample.nativeBytes = Profiler.GetTotalAllocatedMemoryLong() - native0;
            samples.Add(sample);
            foreach (SuspensionVehicle v in fleet)
                Assert.IsTrue(OnGround(v), $"{v.name} left the ground");
            yield return DestroyAll();
        }
        Report("Clustered fleet (main scene)", samples);
    }

    [UnityTest]
    public IEnumerator ScatteredFleetBudget()
    {
        var samples = new List<Sample>();
        foreach (int n in FleetSizes)
        {
            if (n == 0)
                continue;
            Rig rig = Build();
            yield return null;
            long native0 = Profiler.GetTotalAllocatedMemoryLong();
            var worlds = new List<World>();
            var fleet = new List<SuspensionVehicle>();
            for (int i = 0; i < n; i++)
            {
                // Spread over the near hemisphere (golden spiral), 3–45° from +Y: 2–28 km apart.
                double t = (i + 0.5) / n, phi = i * 2.399963;
                double polar = math.radians(3 + 42 * t);
                double3 centre = new(math.sin(polar) * math.cos(phi), math.cos(polar), math.sin(polar) * math.sin(phi));
                World world = MakeIsland(rig, centre, $"Island {i}");
                worlds.Add(world);
                yield return Load(world.streamer, new[] { centre * MoonRadius }, CircleRadius + 30f);
                fleet.Add(Circler(rig, world, centre, $"Rival {i}"));
            }
            Sample sample = new() { layout = "scattered", vehicles = n };
            yield return Measure(rig, 500, (t, gc) => { sample.times = t; sample.gcBytesPerStep = gc; });
            sample.tiles = Tiles(worlds);
            sample.nativeBytes = Profiler.GetTotalAllocatedMemoryLong() - native0;
            samples.Add(sample);
            foreach (SuspensionVehicle v in fleet)
                Assert.IsTrue(OnGround(v), $"{v.name} left the ground");
            yield return DestroyAll();
        }
        Report("Scattered fleet (one island each)", samples);
    }

    [UnityTest]
    public IEnumerator ParkedFleetSleepsAndOneWakes()
    {
        const int n = 32;
        Rig rig = Build();
        yield return null;
        var main = new World { streamer = rig.streamer };
        var centres = new List<double3>();
        for (int i = 0; i < n; i++)
            centres.Add(Around(Up, (i % 6 - 2.5) * 12.0, (i / 6 - 2.5) * 12.0));
        yield return Load(rig.streamer, centres.ConvertAll(c => c * MoonRadius), 60f);
        var fleet = new List<SuspensionVehicle>();
        for (int i = 0; i < n; i++)
        {
            SuspensionVehicle v = MakeVehicle(main, centres[i] * MoonRadius, Around(centres[i], -10, 0) * MoonRadius, $"Parked {i}");
            v.parkingBrake = true;
            fleet.Add(v);
        }
        Sample awake = new() { layout = "settling", vehicles = n };
        rig.loop.ResetTimings();
        yield return Run(rig, 40);
        awake.times = rig.loop.Timings;

        int stepsToSleep = 0;
        for (; stepsToSleep < 1000 && GravityBody.AwakeCount > 0; stepsToSleep++)
            rig.loop.Step(true);
        Assert.AreEqual(0, GravityBody.AwakeCount, "parked vehicles stayed awake");
        Sample asleep = new() { layout = "asleep", vehicles = n };
        yield return Measure(rig, 500, (t, gc) => { asleep.times = t; asleep.gcBytesPerStep = gc; });
        Assert.AreEqual(0, GravityBody.AwakeCount, "a parked vehicle woke by itself");

        // One leaves, straight ahead out of the west column: only it wakes, the rest stay asleep and in place.
        SuspensionVehicle leaving = fleet[0];
        var route = new List<Vector3D> { V3D(centres[0] * MoonRadius), V3D(Around(centres[0], -40, 0) * MoonRadius) };
        Vector3 other = fleet[^1].transform.position;
        RouteDriver driver = Drive(leaving, rig.moon, route, false);
        yield return Run(rig, 200);
        Assert.IsFalse(leaving.Body.IsSleeping(), "the leaving vehicle did not wake");
        Assert.Greater(driver.Progress, 2.0, "the leaving vehicle did not move");
        Assert.AreEqual(1, GravityBody.AwakeCount, "waking one vehicle woke others");
        Assert.Less(Vector3.Distance(other, fleet[^1].transform.position), 1e-3f, "a sleeping vehicle moved");
        Report($"Parked fleet: asleep after {stepsToSleep} more steps", new List<Sample> { awake, asleep });
    }

    /// <summary>
    /// A parked vehicle 30 km from the scene origin in the main scene against the same vehicle
    /// in its own island: float rounding there (about 2 mm) shows as jitter and lost contact.
    /// </summary>
    [UnityTest]
    public IEnumerator FarVehicleNeedsAnIsland()
    {
        Rig rig = Build();
        yield return null;
        var main = new World { streamer = rig.streamer };
        double3 far = Around(Up, 30000, 0);
        World island = MakeIsland(rig, Around(Up, 30000, 200), "Far");
        double3 islandSpot = Around(Up, 30000, 200);
        yield return Load(rig.streamer, new[] { far * MoonRadius }, 40f);
        yield return Load(island.streamer, new[] { islandSpot * MoonRadius }, 40f);

        var results = new StringBuilder();
        var stats = new List<(float jitter, int lost)>();
        foreach ((World world, double3 at) in new[] { (main, far), (island, islandSpot) })
        {
            SuspensionVehicle v = MakeVehicle(world, at * MoonRadius, Around(at, 0, 10) * MoonRadius, "Far Rival");
            v.canSleep = false;
            v.parkingBrake = true;
            yield return Run(rig, 300);
            double3 start = world.streamer.SceneToBody(v.Body.worldCenterOfMass);
            float jitter = 0;
            int lost = 0;
            for (int i = 0; i < 500; i++)
            {
                rig.loop.Step(true);
                jitter = Mathf.Max(jitter, (float)math.distance(world.streamer.SceneToBody(v.Body.worldCenterOfMass), start));
                foreach (SuspensionVehicle.Wheel w in v.wheels)
                    if (!w.Grounded)
                        lost++;
            }
            results.Append($"\n  {(world.island != null ? "island" : "main scene"),-10}: scene position " +
                           $"{v.transform.position.magnitude / 1000:F1} km, drift {jitter * 1000:F2} mm over 10 s, {lost} wheel-steps off the ground");
            stats.Add((jitter, lost));
        }
        Debug.Log("Parked 30 km from the origin:" + results);
        Assert.AreEqual(0, stats[1].lost, "the island vehicle lost contact");
        Assert.Less(stats[1].jitter, 0.002f, "the island vehicle crept");
    }

    /// <summary>Run <paramref name="steps"/> steps as the loop would: a step waits while a gate holds it.</summary>
    static IEnumerator RunGated(Rig rig, int steps, Action<int> afterStep = null)
    {
        int frames = 0;
        for (int i = 0; i < steps;)
        {
            if (!SimulationLoop.GatesOpen())
            {
                Assert.Less(++frames, 20000, "a step gate never opened");
                yield return null;
                continue;
            }
            rig.loop.Step(true);
            afterStep?.Invoke(i);
            if (++i % 50 == 0)
                yield return null;
        }
    }

    IslandDirector MakeDirector(Rig rig, Transform focus, float split, float join, float group)
    {
        GameObject go = Make("Island Director");
        go.SetActive(false);
        var director = go.AddComponent<IslandDirector>();
        director.body = rig.moon;
        director.focus = focus;
        director.mainStreamer = rig.streamer;
        director.splitDistance = split;
        director.joinDistance = join;
        director.groupDistance = group;
        director.checkInterval = 5;
        go.SetActive(true);
        return director;
    }

    /// <summary>A body-axes position of a vehicle, from whichever scene it is in.</summary>
    static double3 BodyPoint(IslandDirector director, Rigidbody rb) =>
        director.StreamerOf(rb.gameObject.scene).SceneToBody(rb.worldCenterOfMass);

    /// <summary>
    /// A rival drives out past the split distance and back: it leaves the main scene for an
    /// island and rejoins, keeping its pose, speed and ground contact through both moves.
    /// </summary>
    [UnityTest]
    public IEnumerator VehicleMovesBetweenMainSceneAndIsland()
    {
        Rig rig = Build();
        yield return null;
        Transform focus = Make("Focus").transform; // the camera, at the scene origin
        IslandDirector director = MakeDirector(rig, focus, 120f, 80f, 40f);
        var main = new World { streamer = rig.streamer };
        // 180 m north, a half circle of 30 m radius to the east, back south 60 m east of the start.
        var route = new List<Vector3D>();
        for (int i = 0; i <= 36; i++)
            route.Add(V3D(Around(Up, 0, i * 5.0) * MoonRadius));
        for (int i = 1; i < 18; i++)
        {
            double a = Math.PI * (1 - i / 18.0);
            route.Add(V3D(Around(Up, 30 + 30 * Math.Cos(a), 180 + 30 * Math.Sin(a)) * MoonRadius));
        }
        for (int i = 0; i <= 32; i++)
            route.Add(V3D(Around(Up, 60, 180 - i * 5.0) * MoonRadius));
        yield return Load(rig.streamer, new[] { D3(route[0]) }, 40f);

        SuspensionVehicle v = MakeVehicle(main, D3(route[0]), D3(route[1]), "Rival");
        director.Register(v.Body, 3f);
        yield return RunGated(rig, 100);
        RouteDriver driver = Drive(v, rig.moon, route, false);

        double3 last = BodyPoint(director, v.Body);
        double worstStep = 0;
        float worstTrack = 0;
        int off = 0, steps = 0;
        bool sawIsland = false;
        while (steps < 12000 && !driver.Arrived)
        {
            yield return RunGated(rig, 1, _ =>
            {
                double3 now = BodyPoint(director, v.Body);
                worstStep = math.max(worstStep, math.distance(now, last));
                last = now;
                if (driver.Progress > 5)
                    worstTrack = Mathf.Max(worstTrack, driver.CrossTrackError);
                if (!OnGround(v))
                    off++;
                sawIsland |= PhysicsIsland.IsIsland(v.gameObject.scene);
            });
            steps++;
        }
        Debug.Log($"Island moves: {director.Splits} out, {director.Joins} back, {steps} steps, largest step " +
                  $"{worstStep * 1000:F0} mm, worst cross-track {worstTrack:F2} m, {off} steps off the ground, " +
                  $"{director.Islands.Count} islands open");
        Assert.IsTrue(driver.Arrived, "did not finish the route");
        Assert.IsTrue(sawIsland, "never moved to an island");
        Assert.GreaterOrEqual(director.Splits, 1);
        Assert.GreaterOrEqual(director.Joins, 1);
        Assert.IsFalse(PhysicsIsland.IsIsland(v.gameObject.scene), "did not rejoin the main scene");
        Assert.AreEqual(0, director.Islands.Count, "an empty island stayed open");
        Assert.Less(worstStep, 0.15, "the vehicle jumped in a move");
        Assert.Less(worstTrack, 2f, "strayed from the route");
        Assert.AreEqual(0, off, "lost the ground");
    }

    /// <summary>
    /// Two rivals 3 km away in separate islands: one drives into the other, parked. The islands
    /// merge before they meet, and the parked one is pushed (it wakes) without the two passing
    /// through each other.
    /// </summary>
    [UnityTest]
    public IEnumerator IslandsMergeAndVehiclesCollide()
    {
        Rig rig = Build();
        yield return null;
        Transform focus = Make("Focus").transform;
        IslandDirector director = MakeDirector(rig, focus, 2500f, 1500f, 40f);
        var main = new World { streamer = rig.streamer };
        double3 parkedAt = Around(Up, 3000, 0) * MoonRadius;
        double3 startAt = Around(Up, 3000, -60) * MoonRadius;
        double3 beyond = Around(Up, 3000, 30) * MoonRadius;

        SuspensionVehicle parked = MakeVehicle(main, parkedAt, beyond, "Parked");
        parked.parkingBrake = true;
        SuspensionVehicle runner = MakeVehicle(main, startAt, parkedAt, "Runner");
        director.Register(parked.Body, 3f);
        director.Register(runner.Body, 3f);
        Assert.AreEqual(2, director.Islands.Count, "the two should start in islands of their own");
        yield return RunGated(rig, 300);
        Assert.IsTrue(parked.Body.IsSleeping(), "the parked rival did not settle");
        double3 rest = BodyPoint(director, parked.Body);

        RouteDriver driver = Drive(runner, rig.moon, new List<Vector3D> { V3D(startAt), V3D(beyond) }, false);
        driver.cruiseSpeed = 3f;
        double closest = double.MaxValue;
        bool together = false;
        for (int step = 0; step < 2500; step++)
        {
            yield return RunGated(rig, 1);
            double d = math.distance(BodyPoint(director, runner.Body), BodyPoint(director, parked.Body));
            closest = math.min(closest, d);
            if (d < 15)
                together |= runner.gameObject.scene == parked.gameObject.scene;
            if (d < 15)
                Assert.AreEqual(runner.gameObject.scene, parked.gameObject.scene, "they met in different islands");
        }
        double pushed = math.distance(BodyPoint(director, parked.Body), rest);
        Debug.Log($"Island merge: {director.Merges} merges, closest centres {closest:F2} m, parked rival pushed {pushed:F2} m, " +
                  $"{director.Islands.Count} islands open");
        Assert.IsTrue(together, "never came close");
        Assert.GreaterOrEqual(director.Merges, 1, "the islands did not merge");
        Assert.AreEqual(1, director.Islands.Count);
        Assert.Greater(pushed, 0.3, "the collision did not push the parked rival");
        Assert.Greater(closest, 1.5, "the vehicles passed through each other");
    }

    /// <summary>A save taken with a rival in an island loads it back into an island at the same pose, bit for bit.</summary>
    [UnityTest]
    public IEnumerator SaveRestoresIslands()
    {
        Rig rig = Build();
        yield return null;
        Transform focus = Make("Focus").transform;
        IslandDirector director = MakeDirector(rig, focus, 2500f, 1500f, 40f);
        var main = new World { streamer = rig.streamer };
        double3 at = Around(Up, 3000, 0) * MoonRadius;
        SuspensionVehicle v = MakeVehicle(main, at, Around(Up, 3000, 30) * MoonRadius, "Rival");
        SaveId id = v.gameObject.AddComponent<SaveId>();
        id.id = "rival";
        id.Register();
        director.Register(v.Body, 3f);
        RouteDriver driver = Drive(v, rig.moon, new List<Vector3D> { V3D(at), V3D(Around(Up, 3000, 200) * MoonRadius) }, false);
        yield return RunGated(rig, 300);
        Assert.IsTrue(PhysicsIsland.IsIsland(v.gameObject.scene));

        byte[] save = GameSave.Capture(rig.loop, savedUtc: SavedAt);
        string islandName = v.gameObject.scene.name;
        Vector3 pose = v.transform.position;
        yield return RunGated(rig, 200);
        director.CloseAll();
        Assert.IsFalse(PhysicsIsland.IsIsland(v.gameObject.scene));
        for (int i = 0; i < 200 && UnityEngine.SceneManagement.SceneManager.GetSceneByName(islandName).IsValid(); i++)
            yield return null; // the closed island's scene unloads

        GameSave.Restore(rig.loop, save);
        Assert.IsTrue(PhysicsIsland.IsIsland(v.gameObject.scene), "the rival did not go back to an island");
        Assert.AreEqual(islandName, v.gameObject.scene.name);
        Assert.AreEqual(pose, v.transform.position);
        CollectionAssert.AreEqual(save, GameSave.Capture(rig.loop, savedUtc: SavedAt), "the loaded game saves differently");
        yield return RunGated(rig, 100);
        Assert.IsTrue(OnGround(v), "the loaded rival lost the ground");
    }

    /// <summary>
    /// Fast-forward at 50× with a rival on a 400 m drive: the streamer leads it by up to 5 km,
    /// the gate holds steps while tiles bake, and the rival keeps the ground.
    /// </summary>
    [UnityTest]
    public IEnumerator FastForwardLeadsTheTerrain()
    {
        Rig rig = Build();
        yield return null;
        var main = new World { streamer = rig.streamer };
        var route = new List<Vector3D>();
        for (int i = 0; i <= 80; i++)
            route.Add(V3D(Around(Up, 0, i * 5.0) * MoonRadius));
        yield return Load(rig.streamer, new[] { D3(route[0]) }, 40f);
        SuspensionVehicle v = MakeVehicle(main, D3(route[0]), D3(route[1]), "Rival");
        rig.controller.Reference = v.transform;
        yield return Run(rig, 100);
        RouteDriver driver = Drive(v, rig.moon, route, false);
        rig.streamer.ResetStatistics();

        rig.loop.SetSpeed(50f);
        int frames = 0, held = 0, off = 0, mostTiles = 0;
        long steps = 0;
        var watch = Stopwatch.StartNew();
        for (; frames < 6000 && !driver.Arrived; frames++)
        {
            steps += rig.loop.Advance(1.0 / 60.0);
            if (rig.loop.HeldLastFrame)
                held++;
            if (driver.Progress > 2 && !OnGround(v))
                off++;
            mostTiles = Math.Max(mostTiles, rig.streamer.Tiles.Count);
            yield return null;
        }
        rig.loop.Clock.Pause();
        double simulated = steps * (double)Step;
        Debug.Log($"Fast-forward 50×: {driver.Progress:F0} m in {simulated:F0} s simulated over {frames} frames " +
                  $"({watch.Elapsed.TotalSeconds:F1} s real), {steps} steps, {held} frames held by the gate, " +
                  $"{rig.streamer.HeldSteps} gate checks failed, most tiles {mostTiles}, streamer worst frame " +
                  $"{rig.streamer.MaxMillisecondsPerFrame:F1} ms, {off} frames off the ground");
        Assert.IsTrue(driver.Arrived, "did not finish the drive");
        Assert.AreEqual(0, off, "lost the ground in fast-forward");
    }

    static void Report(string title, List<Sample> samples)
    {
        var text = new StringBuilder(title).Append(" (editor):");
        foreach (Sample s in samples)
            text.Append("\n  ").Append(s);
        Debug.Log(text.ToString());
    }
}
