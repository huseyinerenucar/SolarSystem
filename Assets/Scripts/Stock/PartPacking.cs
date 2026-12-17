using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// How loose parts travel (stage 4.1): packed lying down in one crate, stacked. A crate is solid
/// cargo like any other; what is in it is kept in the <see cref="PartLedger"/> under the cargo's id.
/// </summary>
public static class PartPacking
{
    /// <summary>Crate wall and padding around the parts, metres per side.</summary>
    public const float Margin = 0.02f;
    /// <summary>Packing material per kilogram of parts, kg; and the empty crate, kg.</summary>
    public const float PackingPerKg = 0.05f, CrateMass = 5f;

    /// <summary>
    /// A part's box lying down: its longest side along x, its shortest up, in metres. A wheel
    /// includes its tyre.
    /// </summary>
    public static Vector3 LyingSize(PartDefinition part)
    {
        Bounds box = default;
        bool any = false;
        foreach (PartShape s in part.Shapes)
            Add(s.Bounds);
        if (part.role == PartRole.Wheel && part.wheel.radius > 0)
            Add(new Bounds(part.wheel.mount, new Vector3(part.wheel.width, 2 * part.wheel.radius, 2 * part.wheel.radius)));
        if (!any)
            return Vector3.one * 0.1f;
        float[] d = { box.size.x, box.size.y, box.size.z };
        Array.Sort(d);
        return new Vector3(d[2], d[0], d[1]);

        void Add(Bounds b)
        {
            if (any)
                box.Encapsulate(b);
            else
                box = b;
            any = true;
        }
    }

    /// <summary>The crate for these parts: its outer size, metres, and its mass with the parts, kg.</summary>
    public static (Vector3 size, float mass) Crate(IEnumerable<(PartDefinition part, int count)> contents)
    {
        Vector3 inner = Vector3.zero;
        double mass = 0;
        foreach (var (part, count) in contents)
        {
            Vector3 lying = LyingSize(part);
            inner.x = Mathf.Max(inner.x, lying.x);
            inner.z = Mathf.Max(inner.z, lying.z);
            inner.y += count * lying.y;
            mass += count * part.Mass;
        }
        return (inner + 2 * Margin * Vector3.one, (float)(mass * (1 + PackingPerKg)) + CrateMass);
    }

    /// <summary>
    /// The parts to pack into one crate, from those waiting in order, taking as many as the crate
    /// can hold: <paramref name="fits"/> says whether a crate of a size can be carried. Parts too
    /// large on their own are left, and so are others that do not fit any more; the rest are taken.
    /// </summary>
    public static List<(PartDefinition part, int count)> Choose(IReadOnlyList<(PartDefinition part, int count)> waiting, Func<Vector3, bool> fits)
    {
        var chosen = new List<(PartDefinition part, int count)>();
        foreach (var (part, count) in waiting)
        {
            int taken = 0;
            while (taken < count)
            {
                var trial = new List<(PartDefinition, int)>(chosen) { (part, taken + 1) };
                if (!fits(Crate(trial).size))
                    break;
                taken++;
            }
            if (taken > 0)
                chosen.Add((part, taken));
        }
        return chosen;
    }

    /// <summary>"2 × Wheel, Camera": what a crate holds, for the player.</summary>
    public static string Describe(IEnumerable<(PartDefinition part, int count)> contents)
    {
        var names = new List<string>();
        foreach (var (part, count) in contents)
            names.Add(count == 1 ? part.displayName : $"{count} × {part.displayName}");
        return string.Join(", ", names);
    }
}
