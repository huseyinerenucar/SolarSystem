using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Stage 1.3: the terrain tile grid and the CPU height field. Tiles that meet, on one cube
/// face or across a face edge, share their edge points exactly; triangles face out; the CPU
/// height function matches the height shader the far-view sphere uses.
/// </summary>
public class TerrainTileTests
{
    const double MoonRadius = 36195.83;

    static readonly TerrainTileGrid GameGrid = new(256, 64);

    static MoonHeightField GentleField() => new(
        new[] { new CraterData { centre = math.normalize(new float3(1, 1, 0.01f)), radius = 0.004f, floor = -0.6f, smoothness = 0.8f } },
        0.42f, 1.23f,
        new float[] { 0, 0, 0, 4, 0.5f, 2, 400, 0.004f, 0 },
        null, null);

    [Test]
    public void FaceEdgePointsAreBitIdenticalOnEveryFace()
    {
        TerrainTileGrid grid = GameGrid;
        int m = grid.PointsPerFace;
        // Each edge point of every face, keyed by its direction rounded well above the error
        // of a mismatch; every group must hold exactly equal vectors from two or three faces.
        var groups = new Dictionary<(long, long, long), List<double3>>();
        for (int face = 0; face < 6; face++)
            for (int k = 0; k <= m; k++)
                foreach (var (gx, gy) in new[] { (0, k), (m, k), (k, 0), (k, m) })
                {
                    double3 d = grid.Direction(face, gx, gy);
                    var key = ((long)System.Math.Round(d.x * 1e9), (long)System.Math.Round(d.y * 1e9), (long)System.Math.Round(d.z * 1e9));
                    if (!groups.TryGetValue(key, out var list))
                        groups[key] = list = new List<double3>();
                    list.Add(d);
                }

        int shared = 0;
        foreach (var list in groups.Values)
        {
            // Corners of a face are listed twice by the face itself.
            Assert.GreaterOrEqual(list.Count, 2, "an edge point belongs to one face only");
            foreach (double3 d in list)
                Assert.IsTrue(d.Equals(list[0]), $"edge point differs between faces: {d} vs {list[0]}");
            shared++;
        }
        Assert.AreEqual(12 * (m - 1) + 8, shared, "wrong number of distinct edge points");
    }

    [Test]
    public void TrianglesFaceOutOnEveryFace()
    {
        var grid = new TerrainTileGrid(4, 8);
        for (int face = 0; face < 6; face++)
        {
            var key = new TileKey(face, 1, 2);
            int[] tris = grid.Triangles(face);
            for (int t = 0; t < tris.Length; t += 3)
            {
                double3 a = Vertex(grid, key, tris[t]), b = Vertex(grid, key, tris[t + 1]), c = Vertex(grid, key, tris[t + 2]);
                // Unity's front side: the normal of (a, b, c) is cross(b − a, c − a).
                double3 n = math.cross(b - a, c - a);
                Assert.Greater(math.dot(n, a), 0, $"face {face} triangle {t / 3} faces in");
            }
        }
    }

    static double3 Vertex(TerrainTileGrid grid, TileKey key, int index) =>
        grid.Direction(key, index % grid.VerticesPerSide, index / grid.VerticesPerSide);

    [Test]
    public void TilesAcrossAFaceEdgeShareTheirEdgeVertices()
    {
        TerrainTileGrid grid = GameGrid;
        int q = grid.QuadsPerTile, side = grid.VerticesPerSide, last = grid.TilesPerFace - 1;
        using MoonHeightField field = GentleField();
        // The +X face's top row (v = +1, the y = x edge) meets the +Y face's last column
        // (u = +1): both tiles at the middle of the edge. Pivot zero: equal body-space points
        // give equal floats.
        int mid = grid.TilesPerFace / 2;
        var a = new TileKey(0, mid, last);
        var b = new TileKey(2, last, mid);
        float3[] va = TerrainChunkStreamer.BuildVertices(field, grid, a, MoonRadius, double3.zero);
        float3[] vb = TerrainChunkStreamer.BuildVertices(field, grid, b, MoonRadius, double3.zero);

        var edgeB = new HashSet<float3>();
        for (int y = 0; y < side; y++)
            edgeB.Add(vb[y * side + q]);
        int matched = 0;
        for (int x = 0; x < side; x++)
            if (edgeB.Contains(va[q * side + x]))
                matched++;
        Assert.AreEqual(side, matched, "edge vertices of tiles on two faces differ");

        // Neighbours on one face, too.
        var c = new TileKey(0, mid + 1, last);
        float3[] vc = TerrainChunkStreamer.BuildVertices(field, grid, c, MoonRadius, double3.zero);
        for (int y = 0; y < side; y++)
            Assert.AreEqual(va[y * side + q], vc[y * side], "edge vertices of tiles on one face differ");
    }

    [Test]
    public void CpuHeightsMatchTheHeightShader()
    {
        var shape = AssetDatabase.LoadAssetAtPath<MoonShape>("Assets/Scripts/Graphic Scripts/Renderers/Moon/MoonShape.asset");
        Assert.IsNotNull(shape, "Moon shape asset not found");
        if (!SystemInfo.supportsComputeShaders)
            Assert.Ignore("No compute shaders on this device");

        const int Count = 4096;
        var random = new Unity.Mathematics.Random(12345);
        var directions = new Vector3[Count];
        for (int i = 0; i < Count; i++)
            directions[i] = random.NextFloat3Direction();
        // Some points near crater centres, where the crater terms dominate.
        using MoonHeightField field = shape.CreateHeightField();
        for (int i = 0; i < 64 && i < shape.craterSettings.cachedCraters.Length; i++)
            directions[i] = shape.craterSettings.cachedCraters[i].centre.normalized;

        var buffer = new ComputeBuffer(Count, 12);
        float[] gpu;
        try
        {
            buffer.SetData(directions);
            gpu = shape.CalculateHeights(buffer);
        }
        finally
        {
            buffer.Release();
            shape.ReleaseBuffers();
        }

        var differences = new double[Count];
        double worst = 0;
        for (int i = 0; i < Count; i++)
        {
            double cpu = 1.0 + field.Offset(directions[i]);
            differences[i] = System.Math.Abs(cpu - gpu[i]) * MoonRadius;
            worst = System.Math.Max(worst, differences[i]);
        }
        System.Array.Sort(differences);
        double median = differences[Count / 2];
        Debug.Log($"CPU vs GPU height over {Count} points: median {median * 1000:F2} mm, " +
                  $"99th percentile {differences[Count * 99 / 100] * 1000:F1} mm, worst {worst * 1000:F1} mm");
        // The ridge noise is evaluated in float at inputs of several hundred: one float step
        // in the direction moves the surface by up to about 6 cm, and the shader compiler
        // fuses some products and sums that the CPU rounds separately. Most points agree to
        // millimetres; a wrong port (a parameter or a gradient off) is off by metres.
        Assert.Less(median, 0.01, "CPU height function differs from the shader");
        Assert.Less(worst, 0.25, "CPU height function differs from the shader");
    }
}
