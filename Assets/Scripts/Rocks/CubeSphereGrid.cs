using UnityEngine;

/// <summary>
/// Equal-angle cube-sphere grid. Every direction maps to one cell of a face; cells
/// have nearly the same size everywhere on the sphere, so they can be used to stream
/// deterministic content (rocks) around a point on a planet.
/// </summary>
public static class CubeSphereGrid
{
    static readonly Vector3[] Normal =
    {
        new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)
    };
    static readonly Vector3[] AxisU =
    {
        new(0, 0, 1), new(0, 0, -1), new(1, 0, 0), new(1, 0, 0), new(-1, 0, 0), new(1, 0, 0)
    };
    static readonly Vector3[] AxisV =
    {
        new(0, 1, 0), new(0, 1, 0), new(0, 0, 1), new(0, 0, -1), new(0, 1, 0), new(0, 1, 0)
    };

    const float QuarterPi = Mathf.PI * 0.25f;

    public static int FaceOf(Vector3 dir)
    {
        float ax = Mathf.Abs(dir.x), ay = Mathf.Abs(dir.y), az = Mathf.Abs(dir.z);
        if (ax >= ay && ax >= az) return dir.x >= 0 ? 0 : 1;
        if (ay >= az) return dir.y >= 0 ? 2 : 3;
        return dir.z >= 0 ? 4 : 5;
    }

    /// <summary>Face index and equal-angle face coordinates in [-1, 1].</summary>
    public static void ToFace(Vector3 dir, out int face, out float a, out float b)
    {
        face = FaceOf(dir);
        float n = Vector3.Dot(dir, Normal[face]);
        a = Mathf.Atan(Vector3.Dot(dir, AxisU[face]) / n) / QuarterPi;
        b = Mathf.Atan(Vector3.Dot(dir, AxisV[face]) / n) / QuarterPi;
    }

    public static Vector3 FromFace(int face, float a, float b)
    {
        return (Normal[face] + Mathf.Tan(a * QuarterPi) * AxisU[face] + Mathf.Tan(b * QuarterPi) * AxisV[face]).normalized;
    }

    public static void CellOf(Vector3 dir, int resolution, out int face, out int i, out int j)
    {
        ToFace(dir, out face, out float a, out float b);
        i = Mathf.Clamp((int)((a + 1f) * 0.5f * resolution), 0, resolution - 1);
        j = Mathf.Clamp((int)((b + 1f) * 0.5f * resolution), 0, resolution - 1);
    }

    /// <summary>Direction of a point inside a cell, with (s, t) in [0, 1].</summary>
    public static Vector3 PointInCell(int face, int i, int j, int resolution, float s, float t)
    {
        float a = (i + s) / resolution * 2f - 1f;
        float b = (j + t) / resolution * 2f - 1f;
        return FromFace(face, a, b);
    }

    public static long Key(int face, int i, int j) => ((long)face << 42) | ((long)i << 21) | (long)j;

    public static void FromKey(long key, out int face, out int i, out int j)
    {
        face = (int)(key >> 42);
        i = (int)((key >> 21) & 0x1FFFFF);
        j = (int)(key & 0x1FFFFF);
    }

    /// <summary>Two unit vectors perpendicular to dir and to each other.</summary>
    public static void Tangents(Vector3 dir, out Vector3 t1, out Vector3 t2)
    {
        Vector3 helper = Mathf.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right;
        t1 = Vector3.Cross(dir, helper).normalized;
        t2 = Vector3.Cross(dir, t1);
    }
}
