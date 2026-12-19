using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Stage 2.3: the quadtree that draws the Moon. A level-8 chunk is the collision tile vertex
/// for vertex; chunks across a cube face edge share edge positions and normals; skirts reach
/// below the gap to a neighbour one level apart; the CPU shading data matches the shader that
/// colours the whole-sphere meshes; the rocks' ground query lands on the chunk triangles.
/// </summary>
public class TerrainQuadtreeTests
{
    const double MoonRadius = 36195.83;
    const string ShapePath = "Assets/Scripts/Graphic Scripts/Renderers/Moon/MoonShape.asset";
    const string ShadingPath = "Assets/Scripts/Graphic Scripts/Renderers/Moon/MoonShading.asset";

    static MoonShape shape;
    static MoonShading shading;
    static MoonHeightField height;
    static MoonShadingField shadingField;

    [OneTimeSetUp]
    public void LoadFields()
    {
        shape = AssetDatabase.LoadAssetAtPath<MoonShape>(ShapePath);
        shading = AssetDatabase.LoadAssetAtPath<MoonShading>(ShadingPath);
        Assert.IsNotNull(shape, "Moon shape asset not found");
        Assert.IsNotNull(shading, "Moon shading asset not found");
        height = shape.CreateHeightField();
        shadingField = shading.CreateShadingField();
    }

    [OneTimeTearDown]
    public void DisposeFields()
    {
        height?.Dispose();
        shadingField?.Dispose();
        shading.ReleaseBuffers();
        shape.ReleaseBuffers();
    }

    static TerrainVertex[] Chunk(int face, int level, int i, int j, out double3 pivot, out double skirt) =>
        TerrainQuadtree.BuildChunk(height, shadingField, MoonRadius, face, level, i, j, out pivot, out skirt);

    [Test]
    public void LevelEightChunksAreTheCollisionTiles()
    {
        var grid = new TerrainTileGrid(256, 64);
        // Inner tiles and tiles on face edges and corners.
        var keys = new[] { new TileKey(0, 100, 37), new TileKey(2, 0, 0), new TileKey(4, 255, 128), new TileKey(5, 17, 255) };
        foreach (TileKey key in keys)
        {
            TerrainVertex[] chunk = Chunk(key.face, 8, key.i, key.j, out double3 pivot, out _);
            double3 tilePivot = grid.Pivot(key, MoonRadius);
            Assert.AreEqual(tilePivot, pivot, $"{key}: pivot");
            float3[] tile = TerrainChunkStreamer.BuildVertices(height, grid, key, MoonRadius, tilePivot);
            Assert.AreEqual(tile.Length, TerrainQuadtree.Side * TerrainQuadtree.Side);
            for (int v = 0; v < tile.Length; v++)
                if (!tile[v].Equals(chunk[v].position))
                    Assert.Fail($"{key} vertex {v}: chunk {chunk[v].position} vs collision {tile[v]}");
        }
    }

    [Test]
    public void ChunksAcrossFaceEdgesShareEdgePositionsAndNormals()
    {
        // Every face's corner chunks at level 3 together cover every cube edge stretch near the corners.
        var seen = new Dictionary<double3, (float3 normal, int face)>();
        int shared = 0;
        int last = (1 << 3) - 1;
        for (int face = 0; face < 6; face++)
            foreach (var (i, j) in new[] { (0, 0), (0, last), (last, 0), (last, last) })
            {
                TerrainVertex[] chunk = Chunk(face, 3, i, j, out double3 pivot, out _);
                for (int v = 0; v < TerrainQuadtree.Side * TerrainQuadtree.Side; v++)
                {
                    int x = v % TerrainQuadtree.Side, y = v / TerrainQuadtree.Side;
                    bool faceEdge = (i == 0 && x == 0) || (j == 0 && y == 0) ||
                                    (i == last && x == TerrainQuadtree.Side - 1) || (j == last && y == TerrainQuadtree.Side - 1);
                    if (!faceEdge)
                        continue;
                    // Positions are relative to different pivots: compare in body space,
                    // rounded to 10 cm (the float offsets from different pivots differ by rounding).
                    double3 p = math.round((pivot + chunk[v].position) * 10);
                    if (seen.TryGetValue(p, out var other))
                    {
                        if (other.face == face)
                            continue;
                        shared++;
                        Assert.Less(math.distance(other.normal, chunk[v].normal), 1e-6f,
                            $"Normals differ across faces {other.face}/{face} at {p / 10}");
                    }
                    else
                        seen[p] = (chunk[v].normal, face);
                }
            }
        Assert.Greater(shared, 1000, "Too few shared face-edge vertices found");
    }

    [Test]
    public void SkirtsReachBelowTheGapToTheNextLevel()
    {
        int side = TerrainQuadtree.Side;
        foreach (var (face, level, i, j) in new[] { (0, 2, 1, 2), (3, 5, 10, 20), (4, 7, 64, 99) })
        {
            TerrainVertex[] parent = Chunk(face, level, i, j, out double3 parentPivot, out double parentSkirt);
            for (int c = 0; c < 4; c++)
            {
                int ci = 2 * i + (c & 1), cj = 2 * j + (c >> 1);
                TerrainVertex[] child = Chunk(face, level + 1, ci, cj, out double3 childPivot, out double childSkirt);
                double worst = 0;
                // Child edges that lie on the parent's edges: child vertex k sits at parent
                // edge position (offset + k) / 2.
                for (int edge = 0; edge < 4; edge++)
                {
                    bool onParentEdge = edge switch { 0 => (c >> 1) == 0, 1 => (c & 1) == 1, 2 => (c >> 1) == 1, _ => (c & 1) == 0 };
                    if (!onParentEdge)
                        continue;
                    int offset = edge is 0 or 2 ? (c & 1) * (side - 1) : (c >> 1) * (side - 1);
                    for (int k = 0; k < side; k++)
                    {
                        double3 fine = childPivot + (double3)child[Edge(edge, k, side)].position;
                        double s = (offset + k) * 0.5;
                        int a = (int)Math.Floor(s), b = Math.Min(a + 1, side - 1);
                        double t = s - a;
                        double3 coarse = parentPivot + math.lerp((double3)parent[Edge(edge, a, side)].position,
                                                                 (double3)parent[Edge(edge, b, side)].position, t);
                        worst = Math.Max(worst, Math.Abs(math.length(fine) - math.length(coarse)));
                    }
                }
                Assert.Less(worst, Math.Min(parentSkirt, childSkirt),
                    $"L{level} ({i},{j}) child {c}: gap {worst:F2} m, skirts {parentSkirt:F2}/{childSkirt:F2} m");
            }
        }
    }

    static int Edge(int edge, int k, int side) => edge switch
    {
        0 => k,
        1 => k * side + side - 1,
        2 => (side - 1) * side + k,
        _ => k * side,
    };

    [Test]
    public void CpuShadingMatchesTheShadingShader()
    {
        if (!SystemInfo.supportsComputeShaders)
            Assert.Ignore("No compute shaders on this device");
        const int Count = 8192;
        var random = new Unity.Mathematics.Random(777);
        var directions = new Vector3[Count];
        for (int i = 0; i < Count; i++)
            directions[i] = random.NextFloat3Direction();

        var buffer = new ComputeBuffer(Count, 12);
        Vector4[] gpu;
        try
        {
            buffer.SetData(directions);
            shading.Initialize(shape);
            gpu = shading.GenerateShadingData(buffer);
        }
        finally
        {
            buffer.Release();
        }

        // The mare threshold the material would get: the given fraction of the surface.
        var biomes = new float[Count];
        for (int i = 0; i < Count; i++)
            biomes[i] = gpu[i].w;
        Array.Sort(biomes);
        float threshold = biomes[(int)(shading.mareSurfaceFraction * Count)];

        var detailErrors = new double[Count];
        var biomeErrors = new double[Count];
        int disagree = 0;
        for (int i = 0; i < Count; i++)
        {
            float2 cpu = shadingField.Data(directions[i]);
            detailErrors[i] = Math.Abs(cpu.x - gpu[i].z);
            biomeErrors[i] = Math.Abs(cpu.y - gpu[i].w);
            if (cpu.y < threshold != gpu[i].w < threshold)
                disagree++;
        }
        Array.Sort(detailErrors);
        Array.Sort(biomeErrors);
        Debug.Log($"CPU vs GPU shading over {Count} points: detail median {detailErrors[Count / 2]:E2}, worst {detailErrors[Count - 1]:E2}; " +
                  $"biome median {biomeErrors[Count / 2]:E2}, 99th percentile {biomeErrors[Count * 99 / 100]:E2}, worst {biomeErrors[Count - 1]:E2} " +
                  $"(range {biomes[0]:F3} to {biomes[Count - 1]:F3}); mare classification differs at {disagree} points");
        // The noise offsets are wrapped near the origin (MoonShape.WrapNoiseOffset), so the
        // remaining differences come from the shader compiler fusing products and sums that the
        // CPU rounds separately (measured: detail worst 1.3e-4, biome 99th percentile 9e-4 and
        // worst 3.6e-3 on a range up to about 32). A wrong port is off everywhere.
        Assert.Less(detailErrors[Count / 2], 1e-5, "Detail noise differs from the shader");
        Assert.Less(detailErrors[Count - 1], 1e-3, "Detail noise differs from the shader");
        Assert.Less(biomeErrors[Count / 2], 1e-3, "Biome distance differs from the shader");
        Assert.Less(biomeErrors[Count * 99 / 100], 3e-3, "Biome distance differs from the shader");
        Assert.Less(biomeErrors[Count - 1], 0.01, "Biome distance differs from the shader");
        Assert.LessOrEqual(disagree, Count / 1000, "Mare classification differs from the shader");
    }

    [Test]
    public void GroundQueryLandsOnTheChunkTriangles()
    {
        var query = new TerrainGroundQuery(height, shadingField);
        var grid = new TerrainTileGrid(256, 64);
        var key = new TileKey(1, 77, 140);
        TerrainVertex[] chunk = Chunk(key.face, 8, key.i, key.j, out double3 pivot, out _);
        var random = new Unity.Mathematics.Random(31);
        int side = TerrainQuadtree.Side;
        for (int n = 0; n < 200; n++)
        {
            // A point inside a random triangle of the chunk.
            int x = random.NextInt(0, side - 1), y = random.NextInt(0, side - 1);
            double3 p00 = pivot + chunk[y * side + x].position, p10 = pivot + chunk[y * side + x + 1].position;
            double3 p01 = pivot + chunk[(y + 1) * side + x].position;
            double u = random.NextDouble(0.05, 0.45), v = random.NextDouble(0.05, 0.45);
            double3 target = p00 + (p10 - p00) * u + (p01 - p00) * v;
            Assert.IsTrue(query.Raycast((float3)math.normalize(target), out Vector3 hit, out Vector3 normal));
            double error = math.length(target) - math.length((double3)(float3)hit) * MoonRadius;
            Assert.Less(Math.Abs(error), 0.02, $"Ground query off the chunk by {error:F3} m");
            Assert.Greater(Vector3.Dot(normal, ((float3)math.normalize(target))), 0.5f);
        }
    }
    /// <summary>
    /// The height cube behind the far terrain shadows: at texel centres it holds the CPU height
    /// field (so its faces have the orientation TextureCube sampling expects), and between
    /// texels it stays within the ground's own variation over a texel.
    /// </summary>
    [Test]
    public void HeightCubeMatchesTheHeightField()
    {
        const string ComputePath = "Assets/Scripts/Graphic Scripts/Renderers/Moon/MoonHeightCube.compute";
        var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.IsNotNull(compute, "height cube compute shader not found");
        const int size = 512;
        using var cube = new TerrainHeightCube(compute, height.Function, MoonRadius, -0.05f, 0.1f, size);

        var random = new System.Random(5);
        var centres = new Vector3[600];
        for (int k = 0; k < centres.Length; k++)
        {
            int face = k % 6;
            float u = (random.Next(size) + 0.5f) * 2f / size - 1, v = (random.Next(size) + 0.5f) * 2f / size - 1;
            Vector3 d = face switch
            {
                0 => new Vector3(1, -v, -u),
                1 => new Vector3(-1, -v, u),
                2 => new Vector3(u, 1, v),
                3 => new Vector3(u, -1, -v),
                4 => new Vector3(u, -v, 1),
                _ => new Vector3(-u, -v, -1),
            };
            centres[k] = d.normalized;
        }
        double[] radii = cube.SampleRadii(compute, centres);
        double step = cube.RadiusScale / 65535;
        var errors = new List<double>();
        for (int k = 0; k < centres.Length; k++)
        {
            double expected = MoonRadius * (1 + height.Offset(centres[k]));
            errors.Add(Math.Abs(radii[k] - expected));
        }
        errors.Sort();
        double worst = errors[^1];
        Debug.Log($"Height cube at texel centres: median {errors[errors.Count / 2]:F3} m, worst {worst:F3} m (16-bit step {step:F3} m)");
        Assert.Less(worst, 0.5, "texel centres must hold the height field");

        // Between texels: bilinear filtering stays within the spread of the four texels around.
        var between = new Vector3[400];
        for (int k = 0; k < between.Length; k++)
            between[k] = new Vector3((float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1),
                (float)(random.NextDouble() * 2 - 1)).normalized;
        radii = cube.SampleRadii(compute, between);
        double texel = 2 * MoonRadius / size;
        int far = 0;
        for (int k = 0; k < between.Length; k++)
        {
            double exact = MoonRadius * (1 + height.Offset(between[k]));
            // Ground slope up to ~45 degrees: a texel of distance moves it at most one texel.
            if (Math.Abs(radii[k] - exact) > texel)
                far++;
        }
        Assert.LessOrEqual(far, 2, "bilinear samples far from the ground");
    }

    /// <summary>
    /// The shaders' hierarchical march (TerrainShadowMarch.hlsl, run in the cube's test kernel)
    /// against a dense march through the same cube every half texel: the bound mips must never
    /// let it skip ground that the dense march sees, near or far, and few rays may need the tail
    /// steps after the iteration budget. Ground points anywhere, Sun from 1.5 degrees below to 10 degrees above
    /// the local horizon.
    /// </summary>
    [Test]
    public void HeightCubeMarchMatchesADenseMarch()
    {
        const string ComputePath = "Assets/Scripts/Graphic Scripts/Renderers/Moon/MoonHeightCube.compute";
        var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        Assert.IsNotNull(compute, "height cube compute shader not found");
        const int size = 2048, count = 3000;
        using var cube = new TerrainHeightCube(compute, height.Function, MoonRadius, -0.05f, 0.1f, size);

        var random = new System.Random(11);
        var dirs = new Vector3[count];
        for (int k = 0; k < count; k++)
            dirs[k] = new Vector3((float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1),
                (float)(random.NextDouble() * 2 - 1)).normalized;
        double[] ground = cube.SampleRadii(compute, dirs);
        var points = new Vector3[count];
        var suns = new Vector3[count];
        for (int k = 0; k < count; k++)
        {
            Vector3 up = dirs[k];
            points[k] = up * (float)ground[k];
            Vector3 side = Vector3.Cross(up, new Vector3((float)random.NextDouble(), (float)random.NextDouble(), 0.3f)).normalized;
            float elevation = Mathf.Lerp(-1.5f, 10f, (float)random.NextDouble()) * Mathf.Deg2Rad;
            suns[k] = (up * Mathf.Sin(elevation) + side * Mathf.Cos(elevation)).normalized;
        }
        Vector2[] marched = cube.March(compute, points, suns);

        // Dense: every half texel from one texel out, until the ray is above all the ground
        // with the whole Sun and climbing.
        double texel = cube.Texel, bias = texel / 6, top = cube.RadiusBase + cube.RadiusScale;
        var samples = new List<Vector3>();
        var owner = new List<(int k, double r, double t)>();
        for (int k = 0; k < count; k++)
        {
            Vector3 p = points[k], d = suns[k];
            for (double t = texel; t < 60000; t += texel * 0.5)
            {
                Vector3 q = p + d * (float)t;
                double r = q.magnitude;
                if (r - top > 0.00465 * t && Vector3.Dot(q, d) > 0)
                    break;
                samples.Add(q.normalized);
                owner.Add((k, r, t));
            }
        }
        double[] radii = cube.SampleRadii(compute, samples.ToArray());
        var dense = new double[count];
        for (int k = 0; k < count; k++)
            dense[k] = 1e9;
        for (int i = 0; i < radii.Length; i++)
        {
            var (k, r, t) = owner[i];
            dense[k] = Math.Min(dense[k], (r - radii[i] + bias) / t);
        }

        static double Light(double lowest) => Math.Clamp(lowest / 0.0093 + 0.5, 0, 1);
        int differ = 0, unfinished = 0, shadowed = 0, maxIterations = 0;
        long totalIterations = 0;
        for (int k = 0; k < count; k++)
        {
            totalIterations += (long)Math.Abs(marched[k].y);
            double a = Light(marched[k].x), b = Light(dense[k]);
            if (Math.Abs(a - b) > 0.25)
                differ++;
            if (b < 0.5)
                shadowed++;
            if (marched[k].y > 0)
                unfinished++;
            maxIterations = Math.Max(maxIterations, (int)Math.Abs(marched[k].y));
        }
        Debug.Log($"Hierarchical march: {count} rays, {shadowed} shadowed (dense), {differ} differ by more than a quarter, " +
                  $"{unfinished} out of iterations, most iterations {maxIterations}, mean {totalIterations / (double)count:F1}, dense samples {radii.Length}");
        Assert.Greater(shadowed, count / 20, "the test should see shadowed rays");
        // Measured at 2048 per face: 11 of 3000 differ (a fixed 32-step geometric march: 44),
        // 65 run out of iterations and finish with the growing tail steps.
        Assert.LessOrEqual(differ, count / 150, "the march must see the ground the dense march sees");
        Assert.LessOrEqual(unfinished, count / 25, "rays must mostly finish within the iteration budget");
    }
}
