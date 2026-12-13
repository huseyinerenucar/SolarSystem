using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>One vertex of a terrain chunk: position from the chunk pivot (metres, body axes), normal, (detail noise, biome).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct TerrainVertex
{
    public float3 position;
    public float3 normal;
    public float2 shading;
}

/// <summary>
/// A chunk vertex as uploaded: position as built, normal in signed 16-bit fractions, shading in
/// half floats (24 bytes instead of 32).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct PackedTerrainVertex
{
    public float3 position;
    public short nx, ny, nz, nw;
    public half2 shading;
}

[BurstCompile]
struct ChunkPackJob : IJobParallelFor
{
    [ReadOnly] public NativeArray<TerrainVertex> vertices;
    [WriteOnly] public NativeArray<PackedTerrainVertex> packed;

    public void Execute(int index)
    {
        TerrainVertex v = vertices[index];
        int3 n = (int3)math.round(math.clamp(v.normal, -1f, 1f) * 32767f);
        packed[index] = new PackedTerrainVertex
        {
            position = v.position,
            nx = (short)n.x, ny = (short)n.y, nz = (short)n.z,
            shading = new half2(v.shading),
        };
    }
}

/// <summary>
/// Samples a chunk's grid and a one-vertex ring around it: direction, height and position in
/// double, with the same operations in the same order as <see cref="TileVerticesJob"/>, so a
/// level-8 chunk has the collision tile's vertices bit for bit. Shading only inside the ring.
/// </summary>
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
struct ChunkSampleJob : IJobParallelFor
{
    [ReadOnly] public HeightFunction height;
    [ReadOnly] public ShadingFunction shading;
    [ReadOnly] public NativeArray<double> tanU;
    [ReadOnly] public NativeArray<double> tanV;
    public double3 normal, axisU, axisV;
    public double radius;
    public int ext;
    [WriteOnly] public NativeArray<double3> positions;
    [WriteOnly] public NativeArray<float2> shadingData;

    public void Execute(int index)
    {
        int x = index % ext, y = index / ext;
        double tu = tanU[x], tv = tanV[y];
        double3 p = new(normal.x + tu * axisU.x + tv * axisV.x,
                        normal.y + tu * axisU.y + tv * axisV.y,
                        normal.z + tu * axisU.z + tv * axisV.z);
        double len = math.sqrt(p.x * p.x + p.y * p.y + p.z * p.z);
        double3 dir = new(p.x / len, p.y / len, p.z / len);
        double offset = height.Offset((float3)dir);
        positions[index] = dir * (radius * (1.0 + offset));
        bool inner = x > 0 && y > 0 && x < ext - 1 && y < ext - 1;
        shadingData[index] = inner ? shading.Data((float3)dir) : default;
    }
}

/// <summary>
/// A chunk's vertices from the samples: position from the pivot, normal from the grid
/// neighbours. On a cube face edge the two faces' grids do not continue each other, so there
/// the normal comes from a stencil in Moon axes that depends only on the (bit-identical)
/// direction, and both faces get the same normal.
/// </summary>
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
struct ChunkNormalJob : IJobParallelFor
{
    [ReadOnly] public HeightFunction height;
    [ReadOnly] public NativeArray<double3> positions;
    [ReadOnly] public NativeArray<float2> shadingData;
    public double3 pivot;
    public double radius, spacing;
    public int side, ext, gx0, gy0, m;
    [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<TerrainVertex> vertices;

    public void Execute(int index)
    {
        int x = index % side, y = index / side;
        int e = (y + 1) * ext + (x + 1);
        double3 c = positions[e];
        double3 dir = math.normalize(c);
        int gx = gx0 + x, gy = gy0 + y;
        double3 n;
        if (gx == 0 || gy == 0 || gx == m || gy == m)
            n = StencilNormal(dir);
        else
            n = math.normalize(math.cross(positions[e + 1] - positions[e - 1], positions[e + ext] - positions[e - ext]));
        if (math.dot(n, dir) < 0)
            n = -n;
        vertices[index] = new TerrainVertex { position = (float3)(c - pivot), normal = (float3)n, shading = shadingData[e] };
    }

    double3 StencilNormal(double3 dir)
    {
        double3 helper = math.abs(dir.y) < 0.9 ? new double3(0, 1, 0) : new double3(1, 0, 0);
        double3 t1 = math.normalize(math.cross(dir, helper));
        double3 t2 = math.cross(dir, t1);
        double a = spacing / radius;
        double3 du = Surface(dir + t1 * a) - Surface(dir - t1 * a);
        double3 dv = Surface(dir + t2 * a) - Surface(dir - t2 * a);
        return math.normalize(math.cross(du, dv));
    }

    double3 Surface(double3 d)
    {
        d = math.normalize(d);
        return d * (radius * (1.0 + height.Offset((float3)d)));
    }
}

/// <summary>
/// Skirts and bounds. A skirt hangs from every chunk edge, as deep as twice the largest
/// distance between this edge and the same edge at half the resolution (plus a margin), so a
/// neighbour one or a few levels coarser or finer leaves no crack to look through.
/// </summary>
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
struct ChunkSkirtJob : IJob
{
    [ReadOnly] public NativeArray<double3> positions;
    public NativeArray<TerrainVertex> vertices;
    public double3 pivot;
    public double spacing;
    public int side, ext;
    /// <summary>Bounds min, bounds max, (min radius, max radius, skirt depth).</summary>
    [WriteOnly] public NativeArray<double3> result;

    int Edge(int edge, int k) => edge switch
    {
        0 => k,
        1 => k * side + side - 1,
        2 => (side - 1) * side + k,
        _ => k * side,
    };

    double3 Position(int vertex) => positions[(vertex / side + 1) * ext + vertex % side + 1];

    public void Execute()
    {
        double deviation = 0;
        for (int edge = 0; edge < 4; edge++)
            for (int k = 1; k < side - 1; k += 2)
            {
                double3 a = Position(Edge(edge, k - 1)), b = Position(Edge(edge, k + 1)), c = Position(Edge(edge, k));
                deviation = math.max(deviation, math.abs(math.length(c) - math.length((a + b) * 0.5)));
            }
        double depth = 2 * deviation + 0.02 * spacing + 0.5;

        int inner = side * side;
        for (int edge = 0; edge < 4; edge++)
            for (int k = 0; k < side; k++)
            {
                int v = Edge(edge, k);
                double3 p = Position(v);
                TerrainVertex top = vertices[v];
                top.position = (float3)(p - math.normalize(p) * depth - pivot);
                vertices[inner + edge * side + k] = top;
            }

        double3 min = double.MaxValue, max = double.MinValue;
        double rMin = double.MaxValue, rMax = 0;
        for (int i = 0; i < vertices.Length; i++)
        {
            double3 p = vertices[i].position;
            min = math.min(min, p);
            max = math.max(max, p);
            if (i < inner)
            {
                double r = math.length(Position(i));
                rMin = math.min(rMin, r);
                rMax = math.max(rMax, r);
            }
        }
        result[0] = min;
        result[1] = max;
        result[2] = new double3(rMin, rMax, depth);
    }
}

/// <summary>
/// Draws the whole Moon as a quadtree of chunks on the equal-angle cube sphere (stage 2.3).
/// Level L has 2^L × 2^L chunks per face of 64 × 64 quads; level 8 is the collision grid
/// (<see cref="TerrainChunkStreamer"/>), so near the camera the drawn ground is the ground
/// wheels touch, vertex for vertex. Heights come from the CPU height field
/// (<see cref="MoonHeightField"/>), albedo data from the CPU shading field
/// (<see cref="MoonShadingField"/>), both copies of the compute shaders that build the
/// whole-sphere meshes.
///
/// A chunk splits when the camera is within <see cref="splitDistance"/> chunk sizes of it, and
/// is drawn until all four children are built. Chunks behind the horizon are neither drawn
/// nor split. Builds run in Burst jobs (a budget in flight), meshes are uploaded a few per
/// frame, and chunks unused for a while are dropped. Each chunk is drawn with
/// Graphics.RenderMesh at a matrix computed in double from its pivot, the body's pose and the
/// scene frame, like <see cref="SurfaceAnchor"/>; skirts are a second submesh without shadows.
/// </summary>
[DefaultExecutionOrder(1000)]
public class TerrainQuadtree : MonoBehaviour
{
    public const int QuadsPerChunk = 64;
    public const int Side = QuadsPerChunk + 1;
    const int Ext = Side + 2;

    public CelestialBody body;
    public Material material;
    /// <summary>MoonHeightCube.compute; when set, the heights are baked into a cube map for far terrain shadows.</summary>
    public ComputeShader heightCubeCompute;
    [Tooltip("Height cube face size; 2048 is about 28 m per texel on the Moon.")]
    public int heightCubeSize = 2048;
    [Tooltip("Shadow the terrain past the shadow maps by marching through the height cube.")]
    public bool farShadows = true;
    [Tooltip("Deepest level; 8 is the collision grid (about 3.5 m between vertices on the Moon).")]
    [Range(0, 8)] public int maxLevel = 8;
    [Tooltip("A chunk splits when the camera is closer than this many chunk sizes to it.")]
    public float splitDistance = 2.5f;
    [Tooltip("It joins again beyond splitDistance times this.")]
    public float mergeHysteresis = 1.2f;
    [Tooltip("Chunk builds in flight at most.")]
    public int maxJobs = 12;
    [Tooltip("Meshes uploaded per frame at most.")]
    public int maxUploadsPerFrame = 6;
    [Tooltip("Real seconds an unused chunk stays loaded.")]
    public float keepSeconds = 5f;
    [Tooltip("Chunks kept loaded at most (each about 160 kB on the GPU: vertices and indices).")]
    public int maxChunks = 900;
    public int layer;
    public uint renderingLayerMask = 1;

    public sealed class Node
    {
        public enum State { Empty, Building, Ready }

        public readonly int face, level, i, j;
        public readonly Node parent;
        public Node[] children;
        public State state;
        public double3 pivot;
        public double size;
        public double3 centre;
        public double boundRadius;
        public double minRadius, maxRadius, skirtDepth;
        public Bounds localBounds;
        public Mesh mesh;
        public bool split;
        public double lastUsed;
        internal JobHandle job;
        internal NativeArray<double> tanU, tanV;
        internal NativeArray<double3> positions;
        internal NativeArray<float2> shading;
        internal NativeArray<TerrainVertex> vertices;
        internal NativeArray<PackedTerrainVertex> packed;
        internal NativeArray<double3> result;

        public Node(int face, int level, int i, int j, Node parent)
        {
            this.face = face;
            this.level = level;
            this.i = i;
            this.j = j;
            this.parent = parent;
        }

        public override string ToString() => $"L{level} face {face} ({i}, {j})";
    }

    readonly Node[] roots = new Node[6];
    readonly List<Node> loaded = new();
    readonly List<Node> building = new();
    readonly List<Node> requests = new();
    readonly List<Node> scratch = new();
    readonly ushort[][] indices = new ushort[6][];
    readonly Stopwatch watch = new();
    MoonHeightField heightField;
    MoonShadingField shadingField;
    double3 cameraBody;
    double radius;
    double minSurfaceRadius;
    bool fixedFrame;
    ReferenceFrame frame;
    Quaternion sceneRotation;
    int mainIndexCount, skirtIndexCount;

    static readonly int BodyCentreId = Shader.PropertyToID("_BodyCentreWS");
    static readonly int BodyShadowSphereId = Shader.PropertyToID("_BodyShadowSphere");
    static readonly int HeightCubeId = Shader.PropertyToID("_TerrainHeightCube");
    static readonly int HeightParamsId = Shader.PropertyToID("_TerrainHeightParams");
    static readonly int HeightParams2Id = Shader.PropertyToID("_TerrainHeightParams2");
    static readonly int WorldToBodyId = Shader.PropertyToID("_WorldToBody");
    TerrainHeightCube heightCube;
    /// <summary>The baked height cube for far terrain shadows, or null.</summary>
    public TerrainHeightCube HeightCube => heightCube;
    double lowestGround;

    public IReadOnlyList<Node> Roots => roots;
    public int LoadedChunks => loaded.Count;
    public int DrawnChunks { get; private set; }
    public int BuildsInFlight => building.Count;
    public int ChunksBuilt { get; private set; }
    public int DeepestDrawnLevel { get; private set; }
    public double MillisecondsLastFrame { get; private set; }
    public double MaxMillisecondsPerFrame { get; private set; }
    public long ResidentBytes => (long)loaded.Count * (VertexCount * Marshal.SizeOf<PackedTerrainVertex>() + IndexCount * sizeof(ushort));
    static int IndexCount => QuadsPerChunk * QuadsPerChunk * 6 + 4 * QuadsPerChunk * 12;
    public static int VertexCount => Side * Side + 4 * Side;

    /// <summary>Chunks drawn last frame (tests and tools).</summary>
    public readonly List<Node> Drawn = new();

    /// <summary>Set the fields to draw from; builds the six roots now. The quadtree does not own the fields.</summary>
    public void Initialise(MoonHeightField height, MoonShadingField shading)
    {
        heightField = height;
        shadingField = shading;
        radius = body.radius;
        for (int f = 0; f < 6; f++)
        {
            roots[f] = new Node(f, 0, 0, 0, null);
            Schedule(roots[f]);
        }
        foreach (Node root in roots)
            Finish(root);
        minSurfaceRadius = double.MaxValue;
        foreach (Node root in roots)
            minSurfaceRadius = Math.Min(minSurfaceRadius, root.minRadius);
        lowestGround = minSurfaceRadius;
        double maxSurfaceRadius = 0;
        foreach (Node root in roots)
            maxSurfaceRadius = Math.Max(maxSurfaceRadius, root.maxRadius);
        if (heightCubeCompute != null && SystemInfo.supportsComputeShaders)
        {
            heightCube?.Dispose();
            // Roots sample every 900 m: leave 2 % of the radius (~720 m) above and below.
            heightCube = new TerrainHeightCube(heightCubeCompute, heightField.Function, radius,
                (float)(minSurfaceRadius / radius - 1.02), (float)(maxSurfaceRadius / radius - 0.98), heightCubeSize);
        }
        // Roots sample every 900 m: crater floors between their vertices go deeper.
        minSurfaceRadius -= 0.01 * radius;
    }

    public bool Initialised => roots[0] != null && heightField != null;

    void OnDisable()
    {
        Clear();
        Shader.SetGlobalVector(BodyShadowSphereId, Vector4.zero);
        Shader.SetGlobalVector(HeightParamsId, Vector4.zero);
    }

    void OnDestroy()
    {
        heightCube?.Dispose();
        heightCube = null;
    }

    /// <summary>Finish every job and drop every chunk.</summary>
    public void Clear()
    {
        foreach (Node n in building)
            ReleaseJob(n);
        building.Clear();
        foreach (Node n in loaded)
            DestroyMesh(n);
        loaded.Clear();
        requests.Clear();
        Array.Clear(roots, 0, roots.Length);
    }

    void LateUpdate()
    {
        if (!Initialised || body == null || material == null)
            return;
        Camera cam = Camera.main;
        if (cam == null)
            return;
        watch.Restart();
        double now = Time.realtimeSinceStartupAsDouble;
        PrepareFrame();
        cameraBody = SceneToBody(cam.transform.position);
        Vector3 centre = BodyToScene(double3.zero).ToVector3();
        Shader.SetGlobalVector(BodyCentreId, centre);
        Shader.SetGlobalVector(BodyShadowSphereId, new Vector4(centre.x, centre.y, centre.z, (float)lowestGround));
        if (heightCube != null && farShadows)
        {
            Shader.SetGlobalTexture(HeightCubeId, heightCube.Texture);
            Shader.SetGlobalVector(HeightParamsId, new Vector4((float)heightCube.RadiusBase, (float)heightCube.RadiusScale,
                (float)heightCube.Texel, 1));
            Shader.SetGlobalVector(HeightParams2Id, new Vector4((float)heightCube.CellStep, heightCube.MaxLevel));
            Shader.SetGlobalMatrix(WorldToBodyId, Matrix4x4.Rotate(Quaternion.Inverse(sceneRotation)));
        }
        else
            Shader.SetGlobalVector(HeightParamsId, Vector4.zero);

        Collect(now);
        requests.Clear();
        Drawn.Clear();
        foreach (Node root in roots)
            Select(root, now);
        Draw();
        StartBuilds();
        Evict(now);
        MillisecondsLastFrame = watch.Elapsed.TotalMilliseconds;
        MaxMillisecondsPerFrame = Math.Max(MaxMillisecondsPerFrame, MillisecondsLastFrame);
    }

    public void ResetStatistics() => MaxMillisecondsPerFrame = 0;

    // ---- selection --------------------------------------------------------------------

    /// <summary>Is a chunk wholly behind the horizon, seen from the camera over the lowest ground?</summary>
    bool Hidden(Node n)
    {
        double d = math.length(cameraBody);
        double r0 = minSurfaceRadius;
        if (d <= r0)
            return false;
        double horizon = Math.Sqrt(d * d - r0 * r0);
        double top = math.length(n.centre) + n.boundRadius;
        double beyond = Math.Sqrt(Math.Max(0, top * top - r0 * r0));
        return math.distance(cameraBody, n.centre) - n.boundRadius > horizon + beyond;
    }

    double Distance(Node n) => Math.Max(0, math.distance(cameraBody, n.centre) - n.boundRadius);

    void Select(Node n, double now)
    {
        n.lastUsed = now;
        if (Hidden(n))
        {
            n.split = false;
            return;
        }
        double factor = n.split ? splitDistance * mergeHysteresis : splitDistance;
        if (n.level < maxLevel && Distance(n) < factor * n.size)
        {
            n.children ??= CreateChildren(n);
            if (ChildrenReady(n, now, true))
            {
                SelectChildren(n, now);
                return;
            }
        }
        if (n.state == Node.State.Ready)
        {
            n.split = false;
            Drawn.Add(n);
            return;
        }
        // An inner chunk dropped to keep under maxChunks: rebuild it, and draw its children meanwhile.
        if (n.state == Node.State.Empty)
            requests.Add(n);
        if (n.children != null && ChildrenReady(n, now, false))
            SelectChildren(n, now);
        else
            n.split = false;
    }

    /// <summary>
    /// Can every child be drawn: built, or dropped with children that can be drawn instead?
    /// Requests the missing ones if asked.
    /// </summary>
    bool ChildrenReady(Node n, double now, bool request)
    {
        bool ready = true;
        foreach (Node c in n.children)
        {
            c.lastUsed = now;
            if (!Covered(c))
            {
                ready = false;
                if (request && c.state == Node.State.Empty)
                    requests.Add(c);
            }
        }
        return ready;
    }

    static bool Covered(Node n)
    {
        if (n.state == Node.State.Ready)
            return true;
        if (n.children == null)
            return false;
        foreach (Node c in n.children)
            if (!Covered(c))
                return false;
        return true;
    }

    void SelectChildren(Node n, double now)
    {
        n.split = true;
        foreach (Node c in n.children)
            Select(c, now);
    }

    Node[] CreateChildren(Node n)
    {
        var children = new Node[4];
        for (int c = 0; c < 4; c++)
        {
            var child = new Node(n.face, n.level + 1, 2 * n.i + (c & 1), 2 * n.j + (c >> 1), n);
            InitialiseNode(child);
            children[c] = child;
        }
        return children;
    }

    void InitialiseNode(Node n)
    {
        var grid = new TerrainTileGrid(1 << n.level, QuadsPerChunk);
        n.size = grid.TileSize(radius);
        n.pivot = grid.Pivot(new TileKey(n.face, n.i, n.j), radius);
        // Until built: the pivot and a sphere around the chunk and its relief.
        n.centre = n.pivot;
        n.boundRadius = n.size * 0.75 + 0.02 * radius;
    }

    // ---- building -----------------------------------------------------------------------

    void StartBuilds()
    {
        if (building.Count >= maxJobs || requests.Count == 0)
            return;
        // Coarse levels first (they fill gaps), then nearest.
        requests.Sort((a, b) => a.level != b.level ? a.level.CompareTo(b.level) : Distance(a).CompareTo(Distance(b)));
        foreach (Node n in requests)
        {
            if (building.Count >= maxJobs)
                break;
            if (n.state == Node.State.Empty)
                Schedule(n);
        }
        JobHandle.ScheduleBatchedJobs();
    }

    void Schedule(Node n)
    {
        if (n.size == 0)
            InitialiseNode(n);
        var grid = new TerrainTileGrid(1 << n.level, QuadsPerChunk);
        int m = grid.PointsPerFace;
        n.tanU = new NativeArray<double>(Ext, Allocator.Persistent);
        n.tanV = new NativeArray<double>(Ext, Allocator.Persistent);
        for (int k = 0; k < Ext; k++)
        {
            n.tanU[k] = TerrainTileGrid.EdgeExactTan(2 * (n.i * QuadsPerChunk + k - 1) - m, m);
            n.tanV[k] = TerrainTileGrid.EdgeExactTan(2 * (n.j * QuadsPerChunk + k - 1) - m, m);
        }
        n.positions = new NativeArray<double3>(Ext * Ext, Allocator.Persistent);
        n.shading = new NativeArray<float2>(Ext * Ext, Allocator.Persistent);
        n.vertices = new NativeArray<TerrainVertex>(VertexCount, Allocator.Persistent);
        n.packed = new NativeArray<PackedTerrainVertex>(VertexCount, Allocator.Persistent);
        n.result = new NativeArray<double3>(3, Allocator.Persistent);
        double spacing = n.size / QuadsPerChunk;

        JobHandle sample = new ChunkSampleJob
        {
            height = heightField.Function,
            shading = shadingField.Function,
            tanU = n.tanU,
            tanV = n.tanV,
            normal = TerrainTileGrid.FaceNormal(n.face),
            axisU = TerrainTileGrid.FaceAxisU(n.face),
            axisV = TerrainTileGrid.FaceAxisV(n.face),
            radius = radius,
            ext = Ext,
            positions = n.positions,
            shadingData = n.shading,
        }.Schedule(Ext * Ext, 64);
        JobHandle normals = new ChunkNormalJob
        {
            height = heightField.Function,
            positions = n.positions,
            shadingData = n.shading,
            pivot = n.pivot,
            radius = radius,
            spacing = spacing,
            side = Side,
            ext = Ext,
            gx0 = n.i * QuadsPerChunk,
            gy0 = n.j * QuadsPerChunk,
            m = m,
            vertices = n.vertices,
        }.Schedule(Side * Side, 64, sample);
        JobHandle skirts = new ChunkSkirtJob
        {
            positions = n.positions,
            vertices = n.vertices,
            pivot = n.pivot,
            spacing = spacing,
            side = Side,
            ext = Ext,
            result = n.result,
        }.Schedule(normals);
        n.job = new ChunkPackJob { vertices = n.vertices, packed = n.packed }.Schedule(VertexCount, 256, skirts);
        n.state = Node.State.Building;
        building.Add(n);
    }

    /// <summary>Upload finished builds, a few per frame.</summary>
    void Collect(double now)
    {
        int uploads = 0;
        for (int k = 0; k < building.Count && uploads < maxUploadsPerFrame; k++)
        {
            Node n = building[k];
            if (!n.job.IsCompleted)
                continue;
            Finish(n);
            n.lastUsed = now;
            uploads++;
            k--;
        }
    }

    void Finish(Node n)
    {
        n.job.Complete();
        building.Remove(n);
        double3 min = n.result[0], max = n.result[1], extra = n.result[2];
        n.minRadius = extra.x;
        n.maxRadius = extra.y;
        n.skirtDepth = extra.z;
        var centre = (min + max) * 0.5;
        n.localBounds = new Bounds((float3)centre, (float3)(max - min));
        n.centre = n.pivot + centre;
        n.boundRadius = math.length(max - min) * 0.5;

        var mesh = new Mesh { name = $"Terrain Chunk {n}" };
        mesh.SetVertexBufferParams(n.packed.Length,
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm16, 4),
            new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 2));
        const MeshUpdateFlags flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                      MeshUpdateFlags.DontNotifyMeshUsers;
        mesh.SetVertexBufferData(n.packed, 0, 0, n.packed.Length, 0, flags);
        ushort[] tris = Indices(n.face);
        mesh.SetIndexBufferParams(tris.Length, IndexFormat.UInt16);
        mesh.SetIndexBufferData(tris, 0, 0, tris.Length, flags);
        mesh.subMeshCount = 2;
        mesh.SetSubMesh(0, new SubMeshDescriptor(0, mainIndexCount) { bounds = n.localBounds }, flags);
        mesh.SetSubMesh(1, new SubMeshDescriptor(mainIndexCount, skirtIndexCount) { bounds = n.localBounds }, flags);
        mesh.bounds = n.localBounds;
        mesh.UploadMeshData(true);
        n.mesh = mesh;
        ReleaseJob(n);
        n.state = Node.State.Ready;
        loaded.Add(n);
        ChunksBuilt++;
    }

    static void ReleaseJob(Node n)
    {
        n.job.Complete();
        if (n.tanU.IsCreated) n.tanU.Dispose();
        if (n.tanV.IsCreated) n.tanV.Dispose();
        if (n.positions.IsCreated) n.positions.Dispose();
        if (n.shading.IsCreated) n.shading.Dispose();
        if (n.vertices.IsCreated) n.vertices.Dispose();
        if (n.packed.IsCreated) n.packed.Dispose();
        if (n.result.IsCreated) n.result.Dispose();
        if (n.state == Node.State.Building)
            n.state = Node.State.Empty;
    }

    static void DestroyMesh(Node n)
    {
        if (n.mesh != null)
        {
            if (Application.isPlaying) Destroy(n.mesh);
            else DestroyImmediate(n.mesh);
        }
        n.mesh = null;
        n.state = Node.State.Empty;
    }

    /// <summary>
    /// Triangles of a chunk on a face (the collision tile's, same diagonal and winding), then
    /// its skirts, both sides.
    /// </summary>
    ushort[] Indices(int face)
    {
        if (indices[face] != null)
            return indices[face];
        int[] main = new TerrainTileGrid(1, QuadsPerChunk).Triangles(face);
        var list = new List<ushort>(main.Length + 4 * QuadsPerChunk * 12);
        foreach (int t in main)
            list.Add((ushort)t);
        mainIndexCount = main.Length;
        int inner = Side * Side;
        for (int edge = 0; edge < 4; edge++)
            for (int k = 0; k < QuadsPerChunk; k++)
            {
                int a = EdgeVertex(edge, k), b = EdgeVertex(edge, k + 1);
                int c = inner + edge * Side + k, d = c + 1;
                list.AddRange(new[] { (ushort)a, (ushort)b, (ushort)c, (ushort)b, (ushort)d, (ushort)c });
                list.AddRange(new[] { (ushort)a, (ushort)c, (ushort)b, (ushort)b, (ushort)c, (ushort)d });
            }
        skirtIndexCount = list.Count - mainIndexCount;
        indices[face] = list.ToArray();
        return indices[face];
    }

    static int EdgeVertex(int edge, int k) => edge switch
    {
        0 => k,
        1 => k * Side + Side - 1,
        2 => (Side - 1) * Side + k,
        _ => k * Side,
    };

    void Evict(double now)
    {
        // Chunks not used this frame and without loaded children, least recently used first.
        scratch.Clear();
        foreach (Node n in loaded)
            if (n.level > 0 && n.lastUsed < now &&
                (n.children == null || Array.TrueForAll(n.children, c => c.state == Node.State.Empty)))
                scratch.Add(n);
        scratch.Sort((a, b) => a.lastUsed.CompareTo(b.lastUsed));
        foreach (Node n in scratch)
        {
            if (now - n.lastUsed < keepSeconds && loaded.Count <= maxChunks)
                break;
            DestroyMesh(n);
            n.children = null;
            loaded.Remove(n);
            if (n.parent != null && n.parent.children != null &&
                Array.TrueForAll(n.parent.children, c => c.state == Node.State.Empty))
                n.parent.children = null;
        }
        if (loaded.Count <= maxChunks)
            return;

        // Still over: drop inner chunks covered by their drawn children, finest first. They
        // are only needed again when the camera backs away, and their children are drawn
        // until they are rebuilt.
        scratch.Clear();
        foreach (Node n in loaded)
            if (n.level > 0 && n.split && n.children != null &&
                Array.TrueForAll(n.children, c => c.state == Node.State.Ready))
                scratch.Add(n);
        scratch.Sort((a, b) => b.level.CompareTo(a.level));
        foreach (Node n in scratch)
        {
            if (loaded.Count <= maxChunks)
                break;
            DestroyMesh(n);
            loaded.Remove(n);
        }
    }

    // ---- drawing --------------------------------------------------------------------------

    void Draw()
    {
        int deepest = 0;
        var rp = new RenderParams(material)
        {
            layer = layer,
            renderingLayerMask = renderingLayerMask,
            receiveShadows = true,
            lightProbeUsage = LightProbeUsage.Off,
            reflectionProbeUsage = ReflectionProbeUsage.Off,
        };
        foreach (Node n in Drawn)
        {
            Matrix4x4 matrix = Matrix4x4.TRS(BodyToScene(n.pivot).ToVector3(), sceneRotation, Vector3.one);
            rp.worldBounds = TransformBounds(matrix, n.localBounds);
            rp.shadowCastingMode = ShadowCastingMode.On;
            Graphics.RenderMesh(rp, n.mesh, 0, matrix);
            rp.shadowCastingMode = ShadowCastingMode.Off;
            Graphics.RenderMesh(rp, n.mesh, 1, matrix);
            deepest = Math.Max(deepest, n.level);
        }
        DrawnChunks = Drawn.Count;
        DeepestDrawnLevel = deepest;
    }

    void PrepareFrame()
    {
        frame = SceneFrame.Current;
        fixedFrame = frame.IsBodyFixed && frame.body == body;
        sceneRotation = fixedFrame ? Quaternion.identity : frame.WorldToSceneRotation(body.worldRotation).ToQuaternion();
    }

    /// <summary>A body-space point in the scene, as SurfaceAnchor places it.</summary>
    Vector3D BodyToScene(double3 bodyPoint)
    {
        Vector3D p = TerrainTileGrid.ToVector3D(bodyPoint);
        if (fixedFrame)
            return p - frame.anchor;
        return frame.WorldToScene(body.worldPosition + body.worldRotation * p);
    }

    double3 SceneToBody(Vector3 scenePoint)
    {
        Vector3D p = new(scenePoint);
        if (fixedFrame)
            return TerrainTileGrid.ToDouble3(p + frame.anchor);
        Vector3D world = frame.SceneToWorld(p);
        return TerrainTileGrid.ToDouble3(body.worldRotation.inverse * (world - body.worldPosition));
    }

    static Bounds TransformBounds(Matrix4x4 m, Bounds b)
    {
        Vector3 centre = m.MultiplyPoint3x4(b.center);
        Vector3 e = b.extents;
        Vector3 x = m.MultiplyVector(new Vector3(e.x, 0, 0));
        Vector3 y = m.MultiplyVector(new Vector3(0, e.y, 0));
        Vector3 z = m.MultiplyVector(new Vector3(0, 0, e.z));
        Vector3 extents = new(
            Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
            Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
            Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
        return new Bounds(centre, extents * 2f);
    }

    // ---- tests and tools ------------------------------------------------------------------

    /// <summary>
    /// The largest level difference between drawn chunks that touch, from points just outside
    /// three places on each edge of every drawn chunk (across cube faces too).
    /// </summary>
    public int MaxLevelStep()
    {
        var drawn = new HashSet<Node>(Drawn);
        int worst = 0;
        foreach (Node n in Drawn)
        {
            double m = (double)QuadsPerChunk * (1 << n.level);
            double x0 = n.i * QuadsPerChunk, y0 = n.j * QuadsPerChunk, s = QuadsPerChunk;
            const double e = 0.25;
            for (int k = 0; k < 3; k++)
            {
                double t = (k + 0.5) / 3 * s;
                worst = Math.Max(worst, Step(n, x0 - e, y0 + t));
                worst = Math.Max(worst, Step(n, x0 + s + e, y0 + t));
                worst = Math.Max(worst, Step(n, x0 + t, y0 - e));
                worst = Math.Max(worst, Step(n, x0 + t, y0 + s + e));
            }

            int Step(Node node, double gx, double gy)
            {
                double a = Math.Tan((gx / m * 2 - 1) * Math.PI / 4), b = Math.Tan((gy / m * 2 - 1) * Math.PI / 4);
                double3 d = math.normalize(TerrainTileGrid.FaceNormal(node.face) + a * TerrainTileGrid.FaceAxisU(node.face) +
                                           b * TerrainTileGrid.FaceAxisV(node.face));
                Node other = roots[TerrainTileGrid.FaceOf(d)];
                while (other.split && other.children != null)
                {
                    TileKey key = new TerrainTileGrid(1 << (other.level + 1), QuadsPerChunk).TileOf(d);
                    other = Array.Find(other.children, c => c.i == key.i && c.j == key.j);
                }
                return drawn.Contains(other) ? Math.Abs(other.level - node.level) : 0;
            }
        }
        return worst;
    }

    /// <summary>A chunk's vertices built now (tests): inner grid first, then the four skirts.</summary>
    public static TerrainVertex[] BuildChunk(MoonHeightField height, MoonShadingField shading, double radius,
        int face, int level, int i, int j, out double3 pivot, out double skirtDepth)
    {
        var tree = new GameObject("Chunk Builder").AddComponent<TerrainQuadtree>();
        try
        {
            tree.radius = radius;
            tree.heightField = height;
            tree.shadingField = shading;
            var n = new Node(face, level, i, j, null);
            tree.Schedule(n);
            n.job.Complete();
            TerrainVertex[] result = n.vertices.ToArray();
            pivot = n.pivot;
            skirtDepth = n.result[2].z;
            ReleaseJob(n);
            return result;
        }
        finally
        {
            DestroyImmediate(tree.gameObject);
        }
    }
}
