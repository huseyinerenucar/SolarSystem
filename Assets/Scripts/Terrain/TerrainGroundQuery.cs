using System;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The ground of the finest terrain grid (level 8 of <see cref="TerrainQuadtree"/>, the
/// collision grid of <see cref="TerrainChunkStreamer"/>) from the height field alone, without
/// loaded tiles: the triangle a ray from the body centre hits, with the same cells and the same
/// diagonal. Rocks sit on it, so they sit on the drawn and the colliding ground. Results are
/// in units of the body radius (the space <see cref="RockField"/> works in).
/// </summary>
public sealed class TerrainGroundQuery
{
    readonly MoonHeightField height;
    readonly MoonShadingField shading;
    readonly TerrainTileGrid grid;

    public TerrainGroundQuery(MoonHeightField height, MoonShadingField shading, int level = 8)
    {
        this.height = height;
        this.shading = shading;
        grid = new TerrainTileGrid(1 << level, TerrainQuadtree.QuadsPerChunk);
    }

    /// <summary>Ground point and outward triangle normal along dir, in body radii.</summary>
    public bool Raycast(Vector3 dir, out Vector3 point, out Vector3 normal)
    {
        double3 d = math.normalize(new double3(dir.x, dir.y, dir.z));
        grid.ToGrid(d, out int face, out double gx, out double gy);
        int m = grid.PointsPerFace;
        int cx = Math.Clamp((int)Math.Floor(gx), 0, m - 1);
        int cy = Math.Clamp((int)Math.Floor(gy), 0, m - 1);
        // The cell the direction falls in, then its neighbours: cells are not flat in 3D.
        for (int n = 0; n < 10; n++)
        {
            int x = cx + (n == 0 ? 0 : (n - 1) % 3 - 1), y = cy + (n == 0 ? 0 : (n - 1) / 3 - 1);
            if (n == 5 || x < 0 || y < 0 || x >= m || y >= m)
                continue;
            if (RayCell(face, x, y, d, out double t, out double3 nrm))
            {
                point = (float3)(d * t);
                normal = (float3)nrm;
                return true;
            }
        }
        point = dir.normalized;
        normal = point;
        return false;
    }

    /// <summary>Biome distance (uv0.w of the whole-sphere meshes, uv0.y of the chunks) at dir.</summary>
    public float Biome(Vector3 dir) => shading.Data(math.normalize((float3)dir)).y;

    bool RayCell(int face, int x, int y, double3 d, out double t, out double3 normal)
    {
        double3 d00 = grid.Direction(face, x, y), d10 = grid.Direction(face, x + 1, y);
        double3 d01 = grid.Direction(face, x, y + 1), d11 = grid.Direction(face, x + 1, y + 1);
        var dirs = new float4x3(
            new float4((float)d00.x, (float)d10.x, (float)d01.x, (float)d11.x),
            new float4((float)d00.y, (float)d10.y, (float)d01.y, (float)d11.y),
            new float4((float)d00.z, (float)d10.z, (float)d01.z, (float)d11.z));
        MoonSurfaceMath.Offset4(ref height.Function, ref dirs, out float4 o);
        double3 p00 = d00 * (1.0 + o.x), p10 = d10 * (1.0 + o.y), p01 = d01 * (1.0 + o.z), p11 = d11 * (1.0 + o.w);
        return Triangle(p00, p10, p01, d, out t, out normal) || Triangle(p10, p11, p01, d, out t, out normal);
    }

    /// <summary>Möller–Trumbore from the centre, with a little slack at the edges.</summary>
    static bool Triangle(double3 a, double3 b, double3 c, double3 d, out double t, out double3 normal)
    {
        const double slack = 1e-7;
        t = 0;
        double3 e1 = b - a, e2 = c - a;
        normal = math.cross(e1, e2);
        double3 p = math.cross(d, e2);
        double det = math.dot(e1, p);
        if (Math.Abs(det) < 1e-30)
            return false;
        double inv = 1.0 / det;
        double3 s = -a;
        double u = math.dot(s, p) * inv;
        if (u < -slack || u > 1 + slack)
            return false;
        double3 q = math.cross(s, e1);
        double v = math.dot(d, q) * inv;
        if (v < -slack || u + v > 1 + slack)
            return false;
        t = math.dot(e2, q) * inv;
        if (t <= 0)
            return false;
        normal = math.normalize(normal);
        if (math.dot(normal, d) < 0)
            normal = -normal;
        return true;
    }
}
