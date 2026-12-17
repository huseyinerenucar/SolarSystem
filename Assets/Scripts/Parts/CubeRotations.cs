using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>The 24 orientations of a part on the assembly grid, in quarter turns.</summary>
public static class CubeRotations
{
    // Each matrix has three signed unit columns. Two of them identify the rotation.
    static readonly (Vector3Int right, Vector3Int up, Vector3Int forward)[] Matrices =
        new (Vector3Int, Vector3Int, Vector3Int)[64];
    static readonly Dictionary<(Vector3Int up, Vector3Int forward), Vector3Int> Turns = new();

    /// <summary>One Euler triple per orientation, in x, y, z order.</summary>
    public static IReadOnlyList<Vector3Int> All { get; }

    static CubeRotations()
    {
        var all = new List<Vector3Int>();
        for (int x = 0; x < 4; x++)
            for (int y = 0; y < 4; y++)
                for (int z = 0; z < 4; z++)
                {
                    var turns = new Vector3Int(x, y, z);
                    var up = Euler(turns, Vector3Int.up);
                    var forward = Euler(turns, Vector3Int.forward);
                    Matrices[Index(turns)] = (Euler(turns, Vector3Int.right), up, forward);
                    if (Turns.TryAdd((up, forward), turns))
                        all.Add(turns);
                }
        All = all.AsReadOnly();
    }

    // Quaternion.Euler applies z first, then x, then y, all about the original axes.
    static Vector3Int Euler(Vector3Int turns, Vector3Int v)
    {
        for (int i = 0; i < turns.z; i++)
            v = new Vector3Int(-v.y, v.x, v.z);
        for (int i = 0; i < turns.x; i++)
            v = new Vector3Int(v.x, -v.z, v.y);
        for (int i = 0; i < turns.y; i++)
            v = new Vector3Int(v.z, v.y, -v.x);
        return v;
    }

    static int Index(Vector3Int turns) => (turns.x & 3) * 16 + (turns.y & 3) * 4 + (turns.z & 3);

    /// <summary>The smallest Euler triple in [0, 3] for this rotation.</summary>
    public static Vector3Int Canonical(Vector3Int turns)
    {
        var matrix = Matrices[Index(turns)];
        return Turns[(matrix.up, matrix.forward)];
    }

    /// <summary>Turn about a signed unit axis of the vehicle, regardless of the part's orientation.</summary>
    public static Vector3Int Turn(Vector3Int turns, Vector3Int axis, int quarterTurns)
    {
        if (axis != Vector3Int.right && axis != Vector3Int.left &&
            axis != Vector3Int.up && axis != Vector3Int.down &&
            axis != Vector3Int.forward && axis != Vector3Int.back)
            throw new ArgumentException("Expected a signed unit axis.", nameof(axis));
        return Compose(axis * (quarterTurns & 3), turns);
    }

    /// <summary>Apply the inner rotation first, then the outer rotation.</summary>
    internal static Vector3Int Compose(Vector3Int outer, Vector3Int inner)
    {
        var matrix = Matrices[Index(inner)];
        return Turns[(Rotate(outer, matrix.up), Rotate(outer, matrix.forward))];
    }

    internal static Vector3Int Rotate(Vector3Int turns, Vector3Int cell)
    {
        var matrix = Matrices[Index(turns)];
        return matrix.right * cell.x + matrix.up * cell.y + matrix.forward * cell.z;
    }

    internal static Vector3 Rotate(Vector3Int turns, Vector3 point)
    {
        var matrix = Matrices[Index(turns)];
        return (Vector3)matrix.right * point.x + (Vector3)matrix.up * point.y + (Vector3)matrix.forward * point.z;
    }
}
