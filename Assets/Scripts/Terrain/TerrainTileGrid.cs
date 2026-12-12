using System;
using Unity.Mathematics;
using UnityEngine;

/// <summary>Address of a terrain tile: cube face and tile column/row on it.</summary>
public readonly struct TileKey : IEquatable<TileKey>
{
    public readonly int face, i, j;

    public TileKey(int face, int i, int j)
    {
        this.face = face;
        this.i = i;
        this.j = j;
    }

    public bool Equals(TileKey other) => face == other.face && i == other.i && j == other.j;
    public override bool Equals(object obj) => obj is TileKey other && Equals(other);
    public override int GetHashCode() => (face * 73856093) ^ (i * 19349663) ^ (j * 83492791);
    public override string ToString() => $"face {face} ({i}, {j})";
}

/// <summary>
/// The equal-angle cube-sphere grid terrain tiles sample, in double precision. Each face has
/// <see cref="TilesPerFace"/>² tiles of <see cref="QuadsPerTile"/>² quads; grid point (gx, gy)
/// of a face, 0 to <see cref="PointsPerFace"/>, has face coordinates a = 2gx/M − 1.
///
/// Neighbouring tiles share their edge points bit for bit, across cube faces too: a point is
/// computed from integer grid coordinates with an odd, exact tangent (±1 at the face edge),
/// and the cube axes put the same numbers in the same components on both faces, so both
/// faces build the same double vector and the same height. The tests check every face pair.
/// </summary>
public readonly struct TerrainTileGrid
{
    public readonly int TilesPerFace;
    public readonly int QuadsPerTile;

    public TerrainTileGrid(int tilesPerFace, int quadsPerTile)
    {
        TilesPerFace = tilesPerFace;
        QuadsPerTile = quadsPerTile;
    }

    /// <summary>Grid points per face edge minus one (M).</summary>
    public int PointsPerFace => TilesPerFace * QuadsPerTile;
    public int VerticesPerSide => QuadsPerTile + 1;
    public int VertexCount => VerticesPerSide * VerticesPerSide;

    /// <summary>Approximate tile edge on a body of the given radius, metres.</summary>
    public double TileSize(double radius) => radius * Math.PI * 0.5 / TilesPerFace;

    // Same axes as CubeSphereGrid.
    static readonly double3[] Normal =
    {
        new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)
    };
    static readonly double3[] AxisU =
    {
        new(0, 0, 1), new(0, 0, -1), new(1, 0, 0), new(1, 0, 0), new(-1, 0, 0), new(1, 0, 0)
    };
    static readonly double3[] AxisV =
    {
        new(0, 1, 0), new(0, 1, 0), new(0, 0, 1), new(0, 0, -1), new(0, 1, 0), new(0, 1, 0)
    };

    public static double3 FaceNormal(int face) => Normal[face];
    public static double3 FaceAxisU(int face) => AxisU[face];
    public static double3 FaceAxisV(int face) => AxisV[face];

    /// <summary>
    /// tan(k·π/(4M)) for the grid offset k = 2g − M, odd in k and exactly ±1 at the face edge,
    /// so the same edge point comes out the same from either face.
    /// </summary>
    public static double EdgeExactTan(int k, int m)
    {
        if (k == 0)
            return 0;
        int n = Math.Abs(k);
        double t = n == m ? 1.0 : Math.Tan(n * (Math.PI / 4) / m);
        return k < 0 ? -t : t;
    }

    /// <summary>Unit direction of grid point (gx, gy) of a face.</summary>
    public double3 Direction(int face, int gx, int gy)
    {
        int m = PointsPerFace;
        double tu = EdgeExactTan(2 * gx - m, m);
        double tv = EdgeExactTan(2 * gy - m, m);
        double3 n = Normal[face], u = AxisU[face], v = AxisV[face];
        // Component by component, so a zero axis entry adds exactly nothing.
        double3 p = new(n.x + tu * u.x + tv * v.x, n.y + tu * u.y + tv * v.y, n.z + tu * u.z + tv * v.z);
        double len = Math.Sqrt(p.x * p.x + p.y * p.y + p.z * p.z);
        return new double3(p.x / len, p.y / len, p.z / len);
    }

    /// <summary>Direction of vertex (x, y) of a tile, 0 to <see cref="QuadsPerTile"/>.</summary>
    public double3 Direction(TileKey key, int x, int y) =>
        Direction(key.face, key.i * QuadsPerTile + x, key.j * QuadsPerTile + y);

    public static int FaceOf(double3 d)
    {
        double ax = Math.Abs(d.x), ay = Math.Abs(d.y), az = Math.Abs(d.z);
        if (ax >= ay && ax >= az) return d.x >= 0 ? 0 : 1;
        if (ay >= az) return d.y >= 0 ? 2 : 3;
        return d.z >= 0 ? 4 : 5;
    }

    /// <summary>Face and continuous grid coordinates (0 to M) of a direction.</summary>
    public void ToGrid(double3 d, out int face, out double gx, out double gy)
    {
        face = FaceOf(d);
        double n = math.dot(d, Normal[face]);
        double a = Math.Atan(math.dot(d, AxisU[face]) / n) / (Math.PI / 4);
        double b = Math.Atan(math.dot(d, AxisV[face]) / n) / (Math.PI / 4);
        gx = (a + 1) * 0.5 * PointsPerFace;
        gy = (b + 1) * 0.5 * PointsPerFace;
    }

    public TileKey TileOf(double3 direction)
    {
        ToGrid(direction, out int face, out double gx, out double gy);
        int i = Math.Clamp((int)Math.Floor(gx / QuadsPerTile), 0, TilesPerFace - 1);
        int j = Math.Clamp((int)Math.Floor(gy / QuadsPerTile), 0, TilesPerFace - 1);
        return new TileKey(face, i, j);
    }

    /// <summary>
    /// Triangle indices of a tile on a face, wound so Unity's front side (and the collider's
    /// hit side) faces out of the body: the face axes are right- or left-handed depending on
    /// the face. Both triangles of a quad share the diagonal from (x+1, y) to (x, y+1).
    /// </summary>
    public int[] Triangles(int face)
    {
        double3 n = Normal[face];
        bool rightHanded = math.dot(math.cross(AxisU[face], AxisV[face]), n) > 0;
        int side = VerticesPerSide;
        var tris = new int[QuadsPerTile * QuadsPerTile * 6];
        int t = 0;
        for (int y = 0; y < QuadsPerTile; y++)
            for (int x = 0; x < QuadsPerTile; x++)
            {
                int v00 = y * side + x, v10 = v00 + 1, v01 = v00 + side, v11 = v01 + 1;
                if (rightHanded)
                {
                    tris[t++] = v00; tris[t++] = v10; tris[t++] = v01;
                    tris[t++] = v10; tris[t++] = v11; tris[t++] = v01;
                }
                else
                {
                    tris[t++] = v00; tris[t++] = v01; tris[t++] = v10;
                    tris[t++] = v10; tris[t++] = v01; tris[t++] = v11;
                }
            }
        return tris;
    }

    /// <summary>Body-space pivot of a tile: its centre direction at the body radius.</summary>
    public double3 Pivot(TileKey key, double radius) =>
        Direction(key, QuadsPerTile / 2, QuadsPerTile / 2) * radius;

    public static Vector3D ToVector3D(double3 v) => new(v.x, v.y, v.z);
    public static double3 ToDouble3(Vector3D v) => new(v.x, v.y, v.z);
}
