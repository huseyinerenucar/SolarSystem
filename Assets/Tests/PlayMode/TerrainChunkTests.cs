using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 1.3 acceptance: terrain tiles streamed from the CPU height field around a vehicle.
/// The CPU surface query hits the same triangles as the colliders; a vehicle drives across a
/// cube-face edge (where two tiles of different faces meet) both ways, with origin shifts and
/// with tiles arriving late, without leaving the ground; the streamer's main-thread work
/// stays small.
/// </summary>
public class TerrainChunkTests
{
    const float MoonRadius = 36195.83f;
    const float MoonGravity = 1.62f;
    const float WheelRadius = 0.4f;
    const float Step = 0.02f;

    readonly List<GameObject> created = new();
    float fixedDeltaTime;
    MoonHeightField field;

    class ContactProbe : MonoBehaviour
    {
        public bool touched;
        void OnCollisionStay(Collision c) { if (TerrainChunkStreamer.IsTerrain(c.collider)) touched = true; }
        void OnCollisionEnter(Collision c) { if (TerrainChunkStreamer.IsTerrain(c.collider)) touched = true; }
    }

    class Rig
    {
        public CelestialBody moon;
        public TerrainChunkStreamer streamer;
        public FloatingOriginController controller;
        public SimulationLoop loop;
        public Rigidbody chassis;
        public readonly List<ContactProbe> probes = new();
        public readonly List<HingeJoint> hinges = new();
    }

    [SetUp]
    public void SetUp() => fixedDeltaTime = Time.fixedDeltaTime;

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in created)
            if (go != null)
                Object.DestroyImmediate(go);
        created.Clear();
        field?.Dispose();
        field = null;
        GravityBody.Sources = null;
        SceneFrame.Reset();
        Time.fixedDeltaTime = fixedDeltaTime;
    }

    GameObject Make(string name, PrimitiveType? primitive = null)
    {
        GameObject go = primitive.HasValue ? GameObject.CreatePrimitive(primitive.Value) : new GameObject(name);
        go.name = name;
        created.Add(go);
        return go;
    }

    /// <summary>
    /// Gentle ground: 1.4 m bumps about 90 m across and one small crater near the edge (the
    /// full Moon is too steep in places for these tests); with <paramref name="bumps"/> false,
    /// the bare sphere.
    /// </summary>
    static MoonHeightField GentleField(bool bumps) => new(
        new[] { new CraterData { centre = math.normalize(new float3(1, 1, 0.03f)), radius = 0.004f, floor = -0.3f, smoothness = 0.8f } },
        0.42f, 1.23f,
        new float[] { 0, 0, 0, 4, 0.5f, 2, 400, bumps ? 0.004f : 0f, 0 },
        null, null);

    /// <summary>The edge between the +X and +Y faces, turned to point up in the world.</summary>
    static readonly double3 SeamDirection = math.normalize(new double3(1, 1, 0));

    /// <summary>
    /// A Moon-sized body turned so the +X/+Y face edge is straight up from the world origin,
    /// with the surface there at the origin; a streamer with the gentle field; frame
    /// controller and simulation loop (paused).
    /// </summary>
    Rig Build(bool bumps)
    {
        var rig = new Rig();
        SceneFrame.Reset();
        field = GentleField(bumps);
        double surface = MoonRadius * (1.0 + field.Offset((float3)SeamDirection));

        GameObject moonObject = Make("Test Moon");
        moonObject.SetActive(false);
        moonObject.transform.SetPositionAndRotation(new Vector3(0, -(float)surface, 0), Quaternion.Euler(0, 0, 45));
        moonObject.AddComponent<Rigidbody>();
        rig.moon = moonObject.AddComponent<CelestialBody>();
        rig.moon.bodyName = "Test Moon";
        rig.moon.radius = MoonRadius;
        rig.moon.skipGeneration = true;
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(rig.moon, MoonGravity);
        moonObject.SetActive(true);
        GravityBody.Sources = new[] { rig.moon };

        GameObject streamerObject = Make("Terrain");
        streamerObject.SetActive(false);
        rig.streamer = streamerObject.AddComponent<TerrainChunkStreamer>();
        rig.streamer.body = rig.moon;
        streamerObject.SetActive(true);
        rig.streamer.HeightField = field;

        rig.controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        rig.controller.SurfaceBody = rig.moon;
        rig.controller.ShiftThreshold = 20f;

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        rig.loop = loopObject.AddComponent<SimulationLoop>();
        rig.loop.FloatingOrigin = rig.controller;
        loopObject.SetActive(true);
        rig.loop.PhysicsStep = Step;
        rig.loop.Clock.Pause();
        return rig;
    }

    /// <summary>Start the tiles under a disc around a scene point and wait for their colliders.</summary>
    static IEnumerator Load(Rig rig, Vector3 scenePoint, float reach)
    {
        var keys = new List<TileKey>();
        rig.streamer.TilesAround(scenePoint, reach, keys);
        foreach (TileKey key in keys)
            rig.streamer.Require(key);
        for (int frame = 0; frame < 600; frame++)
        {
            bool ready = true;
            foreach (TileKey key in keys)
                ready &= rig.streamer.Tiles[key].state == TerrainTile.State.Ready;
            if (ready)
            {
                // Colliders added this frame join the physics scene on the next step.
                Physics.SyncTransforms();
                yield break;
            }
            yield return null;
        }
        Assert.Fail("tiles did not finish loading");
    }

    /// <summary>The loaded ground below a scene point, in the scene.</summary>
    static Vector3 Ground(Rig rig, Vector3 scenePoint)
    {
        double3 dir = math.normalize(rig.streamer.SceneToBody(scenePoint));
        Assert.IsTrue(rig.streamer.TrySurfacePoint(dir, out double3 point), $"no ground under {scenePoint}");
        return rig.streamer.BodyToScene(point).ToVector3();
    }

    [UnityTest]
    public IEnumerator SurfaceQueriesHitTheColliders()
    {
        Rig rig = Build(true);
        yield return null;
        yield return Load(rig, Vector3.zero, 150f);
        Assert.Greater(rig.streamer.Tiles.Count, 3, "the seam needs tiles of both faces");

        // Tiles of different faces meet without a gap: every edge vertex of a +X tile on the
        // seam has a +Y tile vertex at the same place, to float rounding around the pivots.
        int seamVertices = 0;
        double widest = 0;
        int q = rig.streamer.quadsPerTile, side = q + 1;
        foreach (TerrainTile a in rig.streamer.Tiles.Values)
        {
            if (a.key.face != 0 || a.key.j != rig.streamer.tilesPerFace - 1)
                continue;
            foreach (TerrainTile b in rig.streamer.Tiles.Values)
            {
                if (b.key.face != 2)
                    continue;
                for (int y = 0; y < side; y++)
                {
                    double3 p = a.Vertex(q * side + y);
                    double nearest = double.MaxValue;
                    for (int k = 0; k < b.vertices.Length; k++)
                        nearest = System.Math.Min(nearest, math.distance(p, b.Vertex(k)));
                    if (nearest < 0.5)
                    {
                        seamVertices++;
                        widest = System.Math.Max(widest, nearest);
                    }
                }
            }
        }
        Debug.Log($"Face seam: {seamVertices} shared vertices, widest gap {widest * 1000:F4} mm");
        Assert.GreaterOrEqual(seamVertices, 2 * side - 1, "too few seam vertices compared");
        Assert.Less(widest, 1e-4, "tiles of two faces do not meet");

        // Straight down from 50 m: the CPU query and PhysX hit the same ground.
        var random = new Unity.Mathematics.Random(7);
        double worst = 0;
        int rays = 0;
        for (int i = 0; i < 300; i++)
        {
            float2 offset = random.NextFloat2(-120f, 120f);
            Vector3 top = new(offset.x, 50f, offset.y);
            double3 dir = math.normalize(rig.streamer.SceneToBody(top));
            if (!rig.streamer.TrySurfacePoint(dir, out double3 point))
                continue;
            Vector3D cpu = rig.streamer.BodyToScene(point);
            // From 60 m above the sphere straight down through the CPU point.
            Vector3 from = rig.streamer.BodyToScene(dir * (MoonRadius + 60.0)).ToVector3();
            Vector3 down = (cpu.ToVector3() - from).normalized;
            Assert.IsTrue(Physics.Raycast(from, down, out RaycastHit hit, 200f), $"PhysX missed the ground at {top}");
            worst = System.Math.Max(worst, (new Vector3D(hit.point) - cpu).magnitude);
            rays++;
        }
        // Oblique rays, as line of sight checks cast them.
        double worstSight = 0;
        for (int i = 0; i < 50; i++)
        {
            float2 a = random.NextFloat2(-100f, 100f), b = random.NextFloat2(-100f, 100f);
            Vector3 from = new(a.x, 20f, a.y), to = new(b.x, -20f, b.y);
            Vector3 d = (to - from).normalized;
            double3 o = rig.streamer.SceneToBody(from);
            double3 dir = rig.streamer.SceneToBody(from + d) - o;
            bool cpuHit = rig.streamer.Raycast(o, dir, 100, out double distance, out _);
            bool physxHit = Physics.Raycast(from, d, out RaycastHit hit, 100f);
            Assert.AreEqual(physxHit, cpuHit, "line of sight disagrees with PhysX");
            if (cpuHit)
                worstSight = System.Math.Max(worstSight, System.Math.Abs(distance - hit.distance));
        }
        Debug.Log($"Surface query vs PhysX: {rays} vertical rays, worst {worst * 1000:F3} mm; " +
                  $"oblique rays worst {worstSight * 1000:F3} mm");
        Assert.AreEqual(300, rays, "the CPU query missed loaded ground");
        Assert.Less(worst, 1e-3, "CPU surface point and collider differ");
        Assert.Less(worstSight, 1e-3, "CPU line of sight and collider differ");
    }

    Rigidbody MakeBox(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = Make(name, PrimitiveType.Cube);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        var rb = go.AddComponent<Rigidbody>();
        rb.mass = mass;
        go.AddComponent<GravityBody>();
        return rb;
    }

    static void Attach(Joint joint, Rigidbody to)
    {
        joint.autoConfigureConnectedAnchor = false;
        joint.anchor = Vector3.zero;
        joint.connectedBody = to;
        joint.connectedAnchor = to.transform.InverseTransformPoint(joint.transform.position);
    }

    /// <summary>The stage 1.1 vehicle, facing +X (across the seam), on the ground at a scene point.</summary>
    void BuildVehicle(Rig rig, Vector3 at)
    {
        Vector3 ground = Ground(rig, at);
        Transform vehicle = Make("Test Vehicle").transform;
        vehicle.SetPositionAndRotation(ground + Vector3.up * (WheelRadius + 0.05f), Quaternion.Euler(0, 90, 0));
        rig.chassis = MakeBox("Chassis", vehicle, new Vector3(0, 0.45f, 0), new Vector3(2f, 0.3f, 3.6f), 500f);
        Rigidbody load = MakeBox("Load", vehicle, new Vector3(0, 0.9f, 0f), new Vector3(1.6f, 0.6f, 1.6f), 300f);
        Attach(load.gameObject.AddComponent<FixedJoint>(), rig.chassis);
        foreach (var (x, z) in new[] { (-1.2f, 1.3f), (1.2f, 1.3f), (-1.2f, -1.3f), (1.2f, -1.3f) })
        {
            GameObject wheel = Make("Wheel", PrimitiveType.Sphere);
            wheel.transform.SetParent(vehicle, false);
            wheel.transform.localPosition = new Vector3(x, 0, z);
            wheel.transform.localScale = Vector3.one * (2 * WheelRadius);
            var rb = wheel.AddComponent<Rigidbody>();
            rb.mass = 25f;
            rb.maxAngularVelocity = 50f;
            wheel.AddComponent<GravityBody>();
            var hinge = wheel.AddComponent<HingeJoint>();
            hinge.axis = Vector3.right;
            Attach(hinge, rig.chassis);
            hinge.useMotor = true;
            hinge.motor = new JointMotor { targetVelocity = 0f, force = 200f, freeSpin = false };
            rig.hinges.Add(hinge);
            rig.probes.Add(wheel.AddComponent<ContactProbe>());
        }
        rig.controller.Reference = rig.chassis.transform;
        rig.streamer.Track(rig.chassis, 3f);
    }

    static void Drive(Rig rig, float degreesPerSecond)
    {
        foreach (HingeJoint hinge in rig.hinges)
        {
            JointMotor motor = hinge.motor;
            motor.targetVelocity = degreesPerSecond;
            hinge.motor = motor;
        }
    }

    int CurrentFace(Rig rig) =>
        TerrainTileGrid.FaceOf(math.normalize(rig.streamer.SceneToBody(rig.chassis.position)));

    [UnityTest]
    public IEnumerator VehicleCrossesAFaceEdgeWithTilesStreamedLate()
    {
        Rig rig = Build(false);
        yield return null;
        // Only the start's tiles: the far face's tiles are left to the streamer, and they
        // reach their colliders three frames late, so the gate must hold the steps.
        // 50 m to the side of the tile column edge at z = 0: wheels that roll along a tile
        // boundary get the same push as at the face edge, and the vehicle drifts about a metre.
        var start = new Vector3(30f, 0, 50f);
        yield return Load(rig, start, 5f);
        rig.streamer.margin = 5f;
        rig.streamer.leadTime = 0f;
        rig.streamer.leadRealSeconds = 0f;
        rig.streamer.BakeDelayFrames = 3;
        BuildVehicle(rig, start);
        Assert.AreEqual(0, CurrentFace(rig), "the vehicle does not start on the +X face");
        for (int i = 0; i < 100; i++)
            rig.loop.Step(true);
        Assert.IsTrue(SceneFrame.Current.IsBodyFixed, "scene did not switch to the Moon-fixed frame");
        // Which motor sign drives towards the seam (scene −X)?
        Drive(rig, 290f);
        for (int i = 0; i < 25; i++)
            rig.loop.Step(true);
        float toSeam = rig.chassis.linearVelocity.x < 0 ? 290f : -290f;

        int lostContacts = 0, steps = 0, airborne = 0, twoOff = 0, firstLost = -1, lastLost = -1;
        var radials = new List<float>();
        var crossings = new List<int>();
        int lastFace = CurrentFace(rig);
        var perWheel = new int[4];
        rig.loop.BeforePhysicsStep += _ => { foreach (var p in rig.probes) p.touched = false; };
        rig.loop.AfterPhysicsStep += _ =>
        {
            steps++;
            int lost = 0;
            for (int w = 0; w < 4; w++)
                if (!rig.probes[w].touched)
                {
                    lost++;
                    perWheel[w]++;
                }
            if (lost > 0)
            {
                if (firstLost < 0) firstLost = steps;
                lastLost = steps;
            }
            if (lost == 4) airborne++;
            if (lost >= 2) twoOff++;
            lostContacts += lost;
            Vector3 up = (rig.chassis.position - rig.moon.transform.position).normalized;
            radials.Add(Mathf.Abs(Vector3.Dot(rig.chassis.linearVelocity, up)));
            int face = CurrentFace(rig);
            if (face != lastFace)
                crossings.Add(steps);
            lastFace = face;
        };
        rig.streamer.ResetStatistics();
        int startShifts = rig.controller.TotalShifts;
        GameClock clock = rig.loop.Clock;
        clock.FastForwardRate = 200;

        // Across the seam (+X face to +Y face), then back.
        var faces = new List<int> { CurrentFace(rig) };
        foreach (float speed in new[] { toSeam, -toSeam })
        {
            Drive(rig, speed);
            clock.Schedule("Leg", clock.Time + 32);
            clock.SetMode(ClockMode.FastForward);
            for (int frame = 0; clock.Mode == ClockMode.FastForward && frame < 5000; frame++)
                yield return null;
            Assert.AreEqual(ClockMode.Paused, clock.Mode, "the leg did not finish");
            faces.Add(CurrentFace(rig));
        }

        float maxRadialSeam = 0, maxRadialElsewhere = 0;
        for (int i = 0; i < radials.Count; i++)
        {
            bool near = crossings.Exists(c => System.Math.Abs(c - (i + 1)) < 100);
            if (near) maxRadialSeam = Mathf.Max(maxRadialSeam, radials[i]);
            else maxRadialElsewhere = Mathf.Max(maxRadialElsewhere, radials[i]);
        }
        Debug.Log($"Seam drive contacts: per wheel {string.Join(",", perWheel)}, airborne {airborne}, two or more off {twoOff}, " +
                  $"first {firstLost}, last {lastLost}; radial speed near seam {maxRadialSeam * 100:F2} cm/s, elsewhere {maxRadialElsewhere * 100:F2} cm/s");
        Debug.Log($"Seam drive: faces {string.Join(" → ", faces)}, {steps} steps, {lostContacts} lost wheel contacts, " +
                  $"{rig.streamer.HeldSteps} held steps, {rig.streamer.TilesBuilt} tiles built, " +
                  $"{rig.controller.TotalShifts - startShifts} origin shifts, " +
                  $"streamer main thread at most {rig.streamer.MaxMillisecondsPerFrame:F2} ms/frame");
        Assert.AreEqual(new List<int> { 0, 2, 0 }, faces, "the vehicle did not cross the face edge both ways");
        // The vehicle has no suspension, so on bumpy ground one wheel is always off: the bare
        // sphere shows what tiles and their edges add. Separate colliders meet at the face
        // edge, and a wheel rolling onto the next one gets a small push up (PhysX contacts
        // with a mesh's boundary edge): front wheels skip one step there, ~2.5 cm/s.
        Assert.AreEqual(0, airborne, "the vehicle left the ground");
        Assert.LessOrEqual(lostContacts, 8, "wheels left the ground");
        Assert.Less(maxRadialSeam, 0.05f, "the vehicle jumped at the face edge");
        Assert.Less(maxRadialElsewhere, 0.02f, "the vehicle bounced on the tiles");
        Assert.Greater(rig.streamer.HeldSteps, 0, "the gate never held a step: tiles were not late");
        Assert.Greater(rig.controller.TotalShifts - startShifts, 2, "too few origin shifts");
        Assert.Less(rig.streamer.MaxMillisecondsPerFrame, 4.0, "streaming took too long on the main thread");
    }
}
