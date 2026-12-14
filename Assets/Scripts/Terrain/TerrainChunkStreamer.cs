using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Fills a tile's vertices from the height function: grid direction, height, position in
/// double, then relative to the tile pivot in float. Runs on worker threads.
/// </summary>
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
struct TileVerticesJob : IJobParallelFor
{
    [ReadOnly] public HeightFunction height;
    [ReadOnly] public NativeArray<double> tanU;
    [ReadOnly] public NativeArray<double> tanV;
    public double3 normal, axisU, axisV, pivot;
    public double radius;
    public int side;
    [WriteOnly] public NativeArray<float3> vertices;

    public void Execute(int index)
    {
        int x = index % side, y = index / side;
        double tu = tanU[x], tv = tanV[y];
        // The same operations, in the same order, as TerrainTileGrid.Direction.
        double3 p = new(normal.x + tu * axisU.x + tv * axisV.x,
                        normal.y + tu * axisU.y + tv * axisV.y,
                        normal.z + tu * axisU.z + tv * axisV.z);
        double len = math.sqrt(p.x * p.x + p.y * p.y + p.z * p.z);
        double3 dir = new(p.x / len, p.y / len, p.z / len);
        double offset = height.Offset((float3)dir);
        double3 position = dir * (radius * (1.0 + offset));
        vertices[index] = (float3)(position - pivot);
    }
}

/// <summary>Cooks a tile's collision mesh off the main thread (Physics.BakeMesh is thread-safe).</summary>
struct BakeTileJob : IJob
{
    public EntityId mesh;
    public MeshColliderCookingOptions options;

    public void Execute() => Physics.BakeMesh(mesh, false, options);
}

/// <summary>A terrain tile: its vertices, mesh, collider and the jobs that build them.</summary>
public class TerrainTile
{
    public enum State { Heights, Baking, Ready }

    public readonly TileKey key;
    public readonly double3 pivot;
    public State state;
    public Mesh mesh;
    public GameObject gameObject;
    public MeshCollider collider;
    /// <summary>Vertices relative to <see cref="pivot"/>, in the body's axes; what the collider holds.</summary>
    public NativeArray<float3> vertices;
    /// <summary>Distance from the pivot that bounds every vertex, metres.</summary>
    public double boundRadius;
    internal JobHandle job;
    internal NativeArray<double> tanU, tanV;
    internal int holdFrames;
    internal double lastWanted;

    public TerrainTile(TileKey key, double3 pivot)
    {
        this.key = key;
        this.pivot = pivot;
    }

    public double3 Vertex(int index) => pivot + (double3)vertices[index];
}

/// <summary>
/// Streams terrain tiles from the CPU height field (<see cref="MoonHeightField"/>) around
/// moving vehicles: grid and heights in a Burst job, the collision mesh cooked in another job,
/// then a <see cref="MeshCollider"/> on a <see cref="SurfaceAnchor"/> at the tile pivot. The
/// main thread only copies vertices into a mesh and adds the collider. Tiles are requested
/// ahead of each vehicle along its velocity, kept while it can reach them, and dropped later.
///
/// It is also a step gate for <see cref="SimulationLoop"/>: a physics step waits until every
/// tile a tracked vehicle can touch in that step has its collider, so fast-forward never runs
/// a vehicle off the loaded ground; it resumes on a later frame.
///
/// Surface queries (<see cref="TrySurfacePoint"/>, <see cref="Raycast"/>) intersect the same
/// triangles the colliders hold. See docs/yol-haritasi.md, stage 1.3.
/// </summary>
[DefaultExecutionOrder(-110)]
public class TerrainChunkStreamer : MonoBehaviour, SimulationLoop.IStepGate
{
    public CelestialBody body;
    [Tooltip("Shape asset whose height function is used; tests may set HeightField instead.")]
    public MoonShape shape;
    [Tooltip("Tiles along a cube face edge. 256 gives tiles of about 222 m on the Moon.")]
    public int tilesPerFace = 256;
    [Tooltip("Quads along a tile edge. 64 gives about 3.5 m vertex spacing on the Moon.")]
    public int quadsPerTile = 64;
    [Tooltip("Optional material to draw tiles with; none for collision only.")]
    public Material material;
    [Tooltip("Ground kept loaded around each vehicle, metres.")]
    public float margin = 150f;
    [Tooltip("Simulated seconds of travel loaded ahead of each vehicle.")]
    public float leadTime = 20f;
    [Tooltip("In fast-forward: real seconds of travel loaded ahead, enough to bake the tiles before the vehicle arrives.")]
    public float leadRealSeconds = 1f;
    [Tooltip("Real seconds an unneeded tile stays before it is dropped.")]
    public float keepSeconds = 10f;
    [Tooltip("Height jobs in flight at most.")]
    public int maxJobs = 8;
    [Tooltip("Tiles taken out of jobs and given colliders per frame at most.")]
    public int maxActivationsPerFrame = 2;

    /// <summary>Test hook: frames a cooked tile waits before its collider is added.</summary>
    public int BakeDelayFrames { get; set; }

    const MeshColliderCookingOptions Cooking = MeshColliderCookingOptions.CookForFasterSimulation |
        MeshColliderCookingOptions.EnableMeshCleaning | MeshColliderCookingOptions.WeldColocatedVertices |
        MeshColliderCookingOptions.UseFastMidphase;

    class Vehicle
    {
        public Rigidbody body;
        public float radius;
        // The gate's last check: every tile within checkedReach of checkedAt (body axes) was
        // ready. Until the vehicle's own reach leaves that disc, the gate need not look again.
        public bool verified;
        public double3 checkedAt;
        public double checkedReach;
        // Height above the ground under it (minus its radius) at clearAt, body axes; a vehicle
        // cannot come closer to the ground than that minus the distance it moved since.
        public bool hasClearance;
        public double3 clearAt;
        public double clearance;
    }

    [Tooltip("Extra radius the step gate checks, metres, so it need not check again every step.")]
    public float gateSlack = 10f;

    readonly Dictionary<TileKey, TerrainTile> tiles = new();
    readonly List<Vehicle> vehicles = new();
    readonly List<TileKey> scratchKeys = new();
    readonly HashSet<TileKey> wanted = new();
    readonly int[][] triangles = new int[6][];
    readonly Stopwatch watch = new();
    MoonHeightField field;
    bool ownsField;
    TerrainTileGrid grid;
    int jobsInFlight;

    public TerrainTileGrid Grid => grid;
    public double Radius => body != null ? body.radius : 0;
    public IReadOnlyDictionary<TileKey, TerrainTile> Tiles => tiles;

    /// <summary>Height source. Setting it drops every tile built from another version.</summary>
    public MoonHeightField HeightField
    {
        get => field;
        set
        {
            if (field == value)
                return;
            Clear();
            if (ownsField)
                field?.Dispose();
            field = value;
            ownsField = false;
        }
    }

    /// <summary>Main-thread time the streamer took last frame, and the most in any frame, ms.</summary>
    public double MillisecondsLastFrame { get; private set; }
    public double MaxMillisecondsPerFrame { get; private set; }
    /// <summary>Steps the gate has held since the streamer started.</summary>
    public int HeldSteps { get; private set; }
    public int TilesBuilt { get; private set; }

    public void ResetStatistics()
    {
        MaxMillisecondsPerFrame = 0;
        HeldSteps = 0;
    }

    /// <summary>Stream ground for a vehicle; radius bounds everything of it that can touch the ground.</summary>
    public void Track(Rigidbody vehicle, float radius)
    {
        vehicles.Add(new Vehicle { body = vehicle, radius = radius });
    }

    public void Untrack(Rigidbody vehicle) => vehicles.RemoveAll(v => v.body == vehicle);

    void Unverify()
    {
        foreach (Vehicle v in vehicles)
            v.verified = false;
    }

    public static bool IsTerrain(Collider collider) =>
        collider != null && collider.GetComponent<TerrainChunk>() != null;

    void OnEnable()
    {
        lastPump = Time.realtimeSinceStartupAsDouble;
        grid = new TerrainTileGrid(tilesPerFace, quadsPerTile);
        if (field == null && shape != null)
        {
            field = shape.CreateHeightField();
            ownsField = true;
        }
        SimulationLoop.AddGate(this);
    }

    void OnDisable()
    {
        SimulationLoop.RemoveGate(this);
        Clear();
        if (ownsField)
        {
            field?.Dispose();
            field = null;
            ownsField = false;
        }
    }

    /// <summary>Finish every job and drop every tile.</summary>
    public void Clear()
    {
        foreach (TerrainTile tile in tiles.Values)
            Release(tile);
        tiles.Clear();
        jobsInFlight = 0;
        Unverify();
    }

    void Release(TerrainTile tile)
    {
        tile.job.Complete();
        if (tile.tanU.IsCreated) tile.tanU.Dispose();
        if (tile.tanV.IsCreated) tile.tanV.Dispose();
        if (tile.vertices.IsCreated) tile.vertices.Dispose();
        DestroyObject(tile.gameObject);
        DestroyObject(tile.mesh);
    }

    static void DestroyObject(UnityEngine.Object o)
    {
        if (o == null)
            return;
        if (Application.isPlaying)
            Destroy(o);
        else
            DestroyImmediate(o);
    }

    void Update()
    {
        watch.Restart();
        Pump(Time.realtimeSinceStartupAsDouble);
        MillisecondsLastFrame = watch.Elapsed.TotalMilliseconds;
        MaxMillisecondsPerFrame = Math.Max(MaxMillisecondsPerFrame, MillisecondsLastFrame);
    }

    // Time of the last Pump: a tile someone asks for counts as wanted from then on.
    double lastPump;

    /// <summary>
    /// One frame of streaming: take finished jobs forward, request the tiles each vehicle
    /// needs, drop tiles nobody needed for a while. Called from Update.
    /// </summary>
    public void Pump(double now)
    {
        lastPump = now;
        if (field == null || body == null)
            return;
        Advance();
        Request(now);
        Evict(now);
    }

    void Advance()
    {
        int activations = 0;
        foreach (TerrainTile tile in tiles.Values)
        {
            if (activations >= maxActivationsPerFrame)
                break;
            if (!tile.job.IsCompleted)
                continue;
            if (tile.state == TerrainTile.State.Heights)
            {
                tile.job.Complete();
                jobsInFlight--;
                tile.tanU.Dispose();
                tile.tanV.Dispose();
                BuildMesh(tile);
                tile.job = new BakeTileJob { mesh = tile.mesh.GetEntityId(), options = Cooking }.Schedule();
                tile.state = TerrainTile.State.Baking;
                tile.holdFrames = BakeDelayFrames;
                activations++;
            }
            else if (tile.state == TerrainTile.State.Baking)
            {
                if (tile.holdFrames-- > 0)
                    continue;
                tile.job.Complete();
                Activate(tile);
                activations++;
            }
        }
    }

    void BuildMesh(TerrainTile tile)
    {
        var mesh = new Mesh { name = $"Terrain Tile {tile.key}" };
        mesh.SetVertices(tile.vertices);
        int face = tile.key.face;
        triangles[face] ??= grid.Triangles(face);
        mesh.SetTriangles(triangles[face], 0, true);
        if (material != null)
            mesh.RecalculateNormals();
        double r2 = 0;
        foreach (float3 v in tile.vertices)
            r2 = Math.Max(r2, math.lengthsq((double3)v));
        tile.boundRadius = Math.Sqrt(r2);
        tile.mesh = mesh;
    }

    void Activate(TerrainTile tile)
    {
        var go = new GameObject($"Terrain Tile {tile.key}");
        go.layer = gameObject.layer;
        go.transform.SetParent(transform, false);
        go.AddComponent<TerrainChunk>().tile = tile;
        var anchor = go.AddComponent<SurfaceAnchor>();
        anchor.body = body;
        anchor.bodyPosition = TerrainTileGrid.ToVector3D(tile.pivot);
        anchor.Place();
        var collider = go.AddComponent<MeshCollider>();
        collider.cookingOptions = Cooking;
        collider.sharedMesh = tile.mesh;
        if (material != null)
        {
            go.AddComponent<MeshFilter>().sharedMesh = tile.mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
        }
        tile.gameObject = go;
        tile.collider = collider;
        tile.state = TerrainTile.State.Ready;
        TilesBuilt++;
    }

    /// <summary>Start building a tile now, if it is not already loaded or under way.</summary>
    public TerrainTile Require(TileKey key)
    {
        if (tiles.TryGetValue(key, out TerrainTile tile))
        {
            tile.lastWanted = Math.Max(tile.lastWanted, lastPump);
            return tile;
        }
        double radius = Radius;
        tile = new TerrainTile(key, grid.Pivot(key, radius));
        tile.tanU = new NativeArray<double>(grid.VerticesPerSide, Allocator.Persistent);
        tile.tanV = new NativeArray<double>(grid.VerticesPerSide, Allocator.Persistent);
        tile.vertices = new NativeArray<float3>(grid.VertexCount, Allocator.Persistent);
        tile.job = ScheduleVertices(field, grid, key, radius, tile.pivot, tile.tanU, tile.tanV, tile.vertices);
        JobHandle.ScheduleBatchedJobs();
        tile.state = TerrainTile.State.Heights;
        tile.lastWanted = lastPump;
        tiles.Add(key, tile);
        jobsInFlight++;
        return tile;
    }

    /// <summary>Schedule the job that fills a tile's vertices; the tangent arrays must live until it ends.</summary>
    public static JobHandle ScheduleVertices(MoonHeightField field, TerrainTileGrid grid, TileKey key, double radius,
        double3 pivot, NativeArray<double> tanU, NativeArray<double> tanV, NativeArray<float3> vertices)
    {
        int side = grid.VerticesPerSide, m = grid.PointsPerFace, q = grid.QuadsPerTile;
        for (int k = 0; k < side; k++)
        {
            tanU[k] = TerrainTileGrid.EdgeExactTan(2 * (key.i * q + k) - m, m);
            tanV[k] = TerrainTileGrid.EdgeExactTan(2 * (key.j * q + k) - m, m);
        }
        return new TileVerticesJob
        {
            height = field.Function,
            tanU = tanU,
            tanV = tanV,
            normal = TerrainTileGrid.FaceNormal(key.face),
            axisU = TerrainTileGrid.FaceAxisU(key.face),
            axisV = TerrainTileGrid.FaceAxisV(key.face),
            pivot = pivot,
            radius = radius,
            side = side,
            vertices = vertices,
        }.Schedule(grid.VertexCount, 64);
    }

    /// <summary>A tile's vertices relative to a pivot, built now on worker threads (tests, tools).</summary>
    public static float3[] BuildVertices(MoonHeightField field, TerrainTileGrid grid, TileKey key, double radius, double3 pivot)
    {
        using var tanU = new NativeArray<double>(grid.VerticesPerSide, Allocator.TempJob);
        using var tanV = new NativeArray<double>(grid.VerticesPerSide, Allocator.TempJob);
        using var vertices = new NativeArray<float3>(grid.VertexCount, Allocator.TempJob);
        ScheduleVertices(field, grid, key, radius, pivot, tanU, tanV, vertices).Complete();
        return vertices.ToArray();
    }

    void Request(double now)
    {
        wanted.Clear();
        double tile = grid.TileSize(Radius);
        // Simulated seconds of travel to load ahead. In fast-forward the lead only has to cover
        // the travel while tiles bake (leadRealSeconds of real time): a lead of leadTime × rate
        // (5 km at 100×) along the momentary heading loaded thousands of tiles around a turning
        // vehicle and slowed every step (stage 2.5).
        float rate = 1f;
        SimulationLoop loop = SimulationLoop.Instance;
        if (loop != null && loop.Clock.Mode == ClockMode.FastForward)
            rate = (float)Math.Max(1, loop.Clock.FastForwardRate);
        float leadSeconds = Mathf.Max(leadTime, leadRealSeconds * rate);
        foreach (Vehicle v in vehicles)
        {
            if (v.body == null)
                continue;
            Vector3 position = v.body.position;
            Vector3 velocity = v.body.linearVelocity;
            // High above the ground (orbit, a descent still far off) a vehicle needs no tiles yet.
            double3 at = SceneToBody(position);
            double descent = Math.Max(0, -math.dot(SceneToBody(position + velocity) - at, math.normalize(at)));
            if (Clearance(v, at) - descent * leadSeconds > 2 * (v.radius + margin) + 10)
                continue;
            float lead = Mathf.Min(velocity.magnitude * leadSeconds, 5000f);
            Vector3 heading = velocity.sqrMagnitude > 1e-6f ? velocity.normalized : Vector3.zero;
            float stride = (float)tile * 0.5f;
            for (float s = 0; ; s += stride)
            {
                AddAround(position + heading * Mathf.Min(s, lead), v.radius + margin);
                if (s >= lead)
                    break;
            }
            // What the gate needs comes first.
            AddAround(position, v.radius + 2f);
        }
        foreach (TileKey key in wanted)
        {
            if (tiles.TryGetValue(key, out TerrainTile t))
                t.lastWanted = now;
            else if (jobsInFlight < maxJobs)
                Require(key).lastWanted = now;
        }
    }

    void AddAround(Vector3 scenePoint, float reach)
    {
        scratchKeys.Clear();
        TilesAround(scenePoint, reach, scratchKeys);
        foreach (TileKey key in scratchKeys)
            wanted.Add(key);
    }

    /// <summary>Tiles under a disc of the given radius around a scene point.</summary>
    public void TilesAround(Vector3 scenePoint, float reach, List<TileKey> result)
    {
        double3 p = SceneToBody(scenePoint);
        double3 up = math.normalize(p);
        double3 helper = Math.Abs(up.y) < 0.9 ? new double3(0, 1, 0) : new double3(1, 0, 0);
        double3 t1 = math.normalize(math.cross(up, helper));
        double3 t2 = math.cross(up, t1);
        double tile = grid.TileSize(Radius);
        int rings = Math.Max(1, (int)Math.Ceiling(reach / (tile * 0.5)));
        double step = reach / rings;
        for (int a = -rings; a <= rings; a++)
            for (int b = -rings; b <= rings; b++)
            {
                double3 q = p + t1 * (a * step) + t2 * (b * step);
                TileKey key = grid.TileOf(math.normalize(q));
                if (!result.Contains(key))
                    result.Add(key);
            }
    }

    void Evict(double now)
    {
        scratchKeys.Clear();
        foreach (var pair in tiles)
            if (pair.Value.state == TerrainTile.State.Ready && now - pair.Value.lastWanted > keepSeconds)
                scratchKeys.Add(pair.Key);
        foreach (TileKey key in scratchKeys)
        {
            Release(tiles[key]);
            tiles.Remove(key);
        }
        if (scratchKeys.Count > 0)
            Unverify();
    }

    /// <summary>
    /// Step gate: every tile within reach of a tracked vehicle has its collider. Missing tiles
    /// are started, so a held step is followed by the work that releases it.
    /// </summary>
    public bool ReadyForStep()
    {
        if (field == null || body == null)
            return true;
        bool ready = true;
        foreach (Vehicle v in vehicles)
        {
            if (v.body == null)
                continue;
            Vector3 position = v.body.position;
            float need = v.radius + v.body.linearVelocity.magnitude * Time.fixedDeltaTime + 1f;
            double3 at = SceneToBody(position);
            if (v.verified && math.distance(at, v.checkedAt) + need <= v.checkedReach)
                continue;
            float reach = need + gateSlack;
            // Clear of the ground by more than twice the reach (slopes up to 45° under it): no
            // tile can be touched this step.
            if (Clearance(v, at) > 2 * reach + 10)
                continue;
            scratchKeys.Clear();
            TilesAround(position, reach, scratchKeys);
            bool vehicleReady = true;
            foreach (TileKey key in scratchKeys)
            {
                TerrainTile tile = tiles.TryGetValue(key, out TerrainTile t) ? t : Require(key);
                if (tile.state != TerrainTile.State.Ready)
                    vehicleReady = false;
            }
            v.verified = vehicleReady;
            v.checkedAt = at;
            v.checkedReach = reach;
            ready &= vehicleReady;
        }
        if (!ready)
            HeldSteps++;
        return ready;
    }

    /// <summary>
    /// A lower bound on the vehicle's height above the ground straight under it, minus its
    /// radius, at <paramref name="at"/> (body axes). The height field is read again only once
    /// the vehicle has moved half its last clearance, so a vehicle high up costs no height
    /// sample per step and one on the ground costs one.
    /// </summary>
    double Clearance(Vehicle v, double3 at)
    {
        double moved = v.hasClearance ? math.distance(at, v.clearAt) : double.MaxValue;
        if (moved < 0.5 * v.clearance)
            return v.clearance - moved;
        double length = math.length(at);
        double ground = Radius * (1.0 + field.Offset((float3)(at / length)));
        v.clearance = length - ground - v.radius;
        v.clearAt = at;
        v.hasClearance = true;
        return v.clearance;
    }

    /// <summary>A scene position in the body's axes, metres from its centre.</summary>
    public double3 SceneToBody(Vector3 scenePoint)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(gameObject.scene);
        Vector3D p = new(scenePoint);
        if (frame.IsBodyFixed && frame.body == body)
            return TerrainTileGrid.ToDouble3(p + frame.anchor);
        Vector3D world = frame.SceneToWorld(p);
        return TerrainTileGrid.ToDouble3(body.worldRotation.inverse * (world - body.worldPosition));
    }

    /// <summary>A body-space point in the scene, as SurfaceAnchor places it.</summary>
    public Vector3D BodyToScene(double3 bodyPoint)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(gameObject.scene);
        Vector3D p = TerrainTileGrid.ToVector3D(bodyPoint);
        if (frame.IsBodyFixed && frame.body == body)
            return p - frame.anchor;
        return frame.WorldToScene(body.worldPosition + body.worldRotation * p);
    }

    static readonly int2[] CellOffsets =
    {
        new(0, 0), new(-1, -1), new(0, -1), new(1, -1), new(-1, 0), new(1, 0), new(-1, 1), new(0, 1), new(1, 1)
    };

    /// <summary>
    /// The loaded ground straight below or above a body-space direction: the point of the
    /// tile triangles (the collider's) on the ray from the body centre. False if that tile
    /// is not loaded.
    /// </summary>
    public bool TrySurfacePoint(double3 direction, out double3 point)
    {
        point = default;
        direction = math.normalize(direction);
        grid.ToGrid(direction, out int face, out double gx, out double gy);
        int q = quadsPerTile;
        int cx = Math.Clamp((int)Math.Floor(gx), 0, grid.PointsPerFace - 1);
        int cy = Math.Clamp((int)Math.Floor(gy), 0, grid.PointsPerFace - 1);
        // The cell the direction falls in, then its neighbours: grid cells are not flat in 3D,
        // so the triangle hit can belong to the next cell near a cell edge.
        for (int n = 0; n < 9; n++)
        {
            int x = cx + CellOffsets[n].x, y = cy + CellOffsets[n].y;
            if (x < 0 || y < 0 || x >= grid.PointsPerFace || y >= grid.PointsPerFace)
                continue;
            var key = new TileKey(face, x / q, y / q);
            if (!tiles.TryGetValue(key, out TerrainTile tile) || tile.state != TerrainTile.State.Ready)
            {
                if (n == 0)
                    return false;
                continue;
            }
            if (RayCell(tile, x % q, y % q, double3.zero, direction, out double t, out _))
            {
                point = direction * t;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// First hit of a body-space ray with the loaded tiles within maxDistance (line of sight).
    /// Brute force over the tiles the ray passes near; fine for occasional queries.
    /// </summary>
    public bool Raycast(double3 origin, double3 direction, double maxDistance, out double distance, out double3 normal)
    {
        direction = math.normalize(direction);
        distance = maxDistance;
        normal = default;
        bool hit = false;
        int q = quadsPerTile;
        foreach (TerrainTile tile in tiles.Values)
        {
            if (tile.state != TerrainTile.State.Ready)
                continue;
            // Skip tiles the ray does not pass within their bounding sphere.
            double3 toPivot = tile.pivot - origin;
            double along = Math.Clamp(math.dot(toPivot, direction), 0, distance);
            if (math.lengthsq(toPivot - direction * along) > tile.boundRadius * tile.boundRadius)
                continue;
            for (int y = 0; y < q; y++)
                for (int x = 0; x < q; x++)
                    if (RayCell(tile, x, y, origin, direction, out double t, out double3 n) && t < distance)
                    {
                        distance = t;
                        normal = n;
                        hit = true;
                    }
        }
        return hit;
    }

    /// <summary>Ray against the two triangles of cell (x, y) of a tile, as the mesh splits it.</summary>
    bool RayCell(TerrainTile tile, int x, int y, double3 origin, double3 direction, out double t, out double3 normal)
    {
        int side = grid.VerticesPerSide;
        int v00 = y * side + x, v10 = v00 + 1, v01 = v00 + side, v11 = v01 + 1;
        double3 p00 = tile.Vertex(v00), p10 = tile.Vertex(v10), p01 = tile.Vertex(v01), p11 = tile.Vertex(v11);
        double best = double.MaxValue;
        normal = default;
        if (RayTriangle(origin, direction, p00, p10, p01, out double t1) && t1 < best)
        {
            best = t1;
            normal = math.normalize(math.cross(p10 - p00, p01 - p00));
        }
        if (RayTriangle(origin, direction, p10, p11, p01, out double t2) && t2 < best)
        {
            best = t2;
            normal = math.normalize(math.cross(p11 - p10, p01 - p10));
        }
        // Outward, whatever the face's handedness.
        if (math.dot(normal, tile.pivot) < 0)
            normal = -normal;
        t = best;
        return best < double.MaxValue;
    }

    // Barycentric slack: vertices are floats up to ~160 m from their tile's pivot (a float
    // step of 15 µm there), so tiles meeting at an edge can be apart by some 10 µm; a ray
    // along the edge must still hit one side. 1e-5 of a 3.5 m cell is 35 µm.
    const double EdgeSlack = 1e-5;

    /// <summary>Möller–Trumbore, both sides, in double.</summary>
    static bool RayTriangle(double3 o, double3 d, double3 a, double3 b, double3 c, out double t)
    {
        t = 0;
        double3 e1 = b - a, e2 = c - a;
        double3 p = math.cross(d, e2);
        double det = math.dot(e1, p);
        if (Math.Abs(det) < 1e-18)
            return false;
        double inv = 1.0 / det;
        double3 s = o - a;
        double u = math.dot(s, p) * inv;
        if (u < -EdgeSlack || u > 1 + EdgeSlack)
            return false;
        double3 qv = math.cross(s, e1);
        double v = math.dot(d, qv) * inv;
        if (v < -EdgeSlack || u + v > 1 + EdgeSlack)
            return false;
        t = math.dot(e2, qv) * inv;
        return t >= 0;
    }

}

/// <summary>Marks a terrain tile's GameObject and links it to its data.</summary>
public class TerrainChunk : MonoBehaviour
{
    public TerrainTile tile;
}
