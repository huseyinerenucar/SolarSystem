using System;
using UnityEngine;

/// <summary>Find a rotation of the same part that reproduces its reflection in vehicle axes.</summary>
internal static class PartMirror
{
    internal static bool TryMirror(PartDefinition d, PlacedPart p, out PlacedPart mirrored)
    {
        var shapes = d.Shapes;
        var up = CubeRotations.Rotate(p.turns, Vector3Int.up);
        var forward = CubeRotations.Rotate(p.turns, Vector3Int.forward);
        int best = -1;
        mirrored = default;
        foreach (var turns in CubeRotations.All)
        {
            // All is in canonical order. Break ties by keeping the original up, then forward.
            int score = CubeRotations.Rotate(turns, Vector3Int.up) == up ? 2 : 0;
            if (CubeRotations.Rotate(turns, Vector3Int.forward) == forward)
                score++;
            if (score <= best || !Matches(d, shapes, p.turns, turns))
                continue;
            best = score;
            var cell = new Vector3Int(-p.cell.x, p.cell.y, p.cell.z);
            mirrored = cell == p.cell && turns == CubeRotations.Canonical(p.turns)
                ? p : new PlacedPart(p.part, cell, turns);
            if (score == 3)
                break;
        }
        return best >= 0;
    }

    static bool Matches(PartDefinition d, PartShape[] shapes, Vector3Int original, Vector3Int candidate)
    {
        // Express the reflected part in the candidate's local axes. The change of basis
        // only permutes and negates coordinates, so all boxes stay axis aligned.
        var right = CubeRotations.Rotate(candidate, Vector3.right);
        var up = CubeRotations.Rotate(candidate, Vector3.up);
        var forward = CubeRotations.Rotate(candidate, Vector3.forward);
        Vector3 Reflect(Vector3 v)
        {
            v = CubeRotations.Rotate(original, v);
            v.x = -v.x;
            return new Vector3(Vector3.Dot(right, v), Vector3.Dot(up, v), Vector3.Dot(forward, v));
        }

        bool SameBox(Bounds a, Bounds b)
        {
            var size = Reflect(a.size);
            return Near(Reflect(a.center), b.center)
                && Near(new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)), b.size);
        }

        var centre = d.CentreOfMass.ToVector3();
        if (!Near(Reflect(centre), centre) || !Near(Reflect(d.functionPoint), d.functionPoint)
            || !SameBox(d.clearance, d.clearance) || !SameBox(d.cargoSpace, d.cargoSpace))
            return false;
        if (d.role == PartRole.Wheel && (!Near(Reflect(d.wheel.mount), d.wheel.mount)
            || !SameBox(d.wheel.Travel, d.wheel.Travel)))
            return false;

        return SameSet(shapes, (a, b) => a.collider == b.collider && a.kind == b.kind && SameBox(a.Bounds, b.Bounds))
            && SameSet(d.attachPoints, (a, b) => a.kind == b.kind && Near(Reflect(a.position), b.position)
                && Vector3.Dot(Reflect(a.normal.normalized), b.normal.normalized) > 0.999f);
    }

    static bool Near(Vector3 a, Vector3 b) =>
        (a - b).sqrMagnitude < PartDefinition.CoincidentDistance * PartDefinition.CoincidentDistance;

    // Symmetric features can swap places. Each must have its own counterpart.
    static bool SameSet<T>(T[] items, Func<T, T, bool> match)
    {
        var used = new bool[items.Length];
        foreach (var item in items)
        {
            int i = 0;
            while (i < items.Length && (used[i] || !match(item, items[i])))
                i++;
            if (i == items.Length)
                return false;
            used[i] = true;
        }
        return true;
    }
}
