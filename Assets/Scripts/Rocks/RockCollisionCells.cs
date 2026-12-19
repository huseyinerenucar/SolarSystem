using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Vehicle queries in body axes, independent of the camera's streamed cells.
/// A generated rock's ordinal within its cell is stable, even across eviction.
/// </summary>
public sealed class RockCollisionCells
{
    readonly RockDistribution distribution;
    readonly CelestialBody body;
    int clearingVersion;
    readonly SurfaceQuery surface;
    readonly float maxLiftPerDiameter;
    readonly Dictionary<(int, long), List<RockInstance>> cells = new();
    readonly Stack<List<RockInstance>> pool = new();
    readonly HashSet<(int, long)> used = new();
    readonly List<(int, long)> stale = new();

    public RockCollisionCells(RockDistribution distribution, SurfaceQuery surface, RockVariantInfo[] variants, CelestialBody body = null)
    {
        this.distribution = distribution;
        this.body = body;
        clearingVersion = RockClearing.Version;
        this.surface = surface;
        // GenerateCell offsets the pivot from its sampled direction along the tilted rock up.
        // Burial is a fraction of height, so either end of the mesh bounds that displacement.
        foreach (var v in variants)
        {
            float lift = Mathf.Max(Mathf.Abs(v.bottom), Mathf.Abs(v.bottom + v.height));
            maxLiftPerDiameter = Mathf.Max(maxLiftPerDiameter, lift / v.diameter);
        }
    }

    // Project the query onto every cube face it can touch, including edges and corners.
    // In each face axis the sphere projects to a disc subtending +/- asin(reach / distance).
    static void Range(float along, float across, float reach, int res, out int lo, out int hi)
    {
        if (along <= reach)
        {
            lo = 0;
            hi = res - 1;
            return;
        }
        float angle = Mathf.Atan2(across, along);
        float spread = Mathf.Asin(reach / Mathf.Sqrt(along * along + across * across));
        lo = Mathf.Clamp(Mathf.FloorToInt((0.5f + (angle - spread) * (2f / Mathf.PI)) * res), 0, res - 1);
        hi = Mathf.Clamp(Mathf.FloorToInt((0.5f + (angle + spread) * (2f / Mathf.PI)) * res), 0, res - 1);
    }

    /// <summary>Append full-size rocks within radius plus their own radius. All distances in metres.</summary>
    public void Append(Vector3 centre, float radius, float minDiameter,
        List<(int sizeClass, long cell, int index, RockInstance rock)> result)
    {
        if (clearingVersion != RockClearing.Version)
        {
            // Cells made before a clearing changed hold the wrong rocks and ordinals.
            clearingVersion = RockClearing.Version;
            used.Clear();
            Trim();
        }
        float bodyRadius = distribution.BodyRadius;
        float largest = Mathf.Max(Mathf.Abs(centre.x), Mathf.Max(Mathf.Abs(centre.y), Mathf.Abs(centre.z)));
        for (int k = 0; k < distribution.Settings.sizeClasses; k++)
        {
            float maxDiameter = distribution.ClassMaxDiameter(k);
            if (maxDiameter < minDiameter)
                continue;
            int res = distribution.CellResolution(k);
            float reach = radius + (0.5f + maxLiftPerDiameter) * maxDiameter + 1e-6f * bodyRadius;
            for (int face = 0; face < 6; face++)
            {
                Vector3 normal = CubeSphereGrid.FromFace(face, 0, 0);
                float along = Vector3.Dot(centre, normal);
                if (along + reach < largest - reach)
                    continue;
                Vector3 u = (CubeSphereGrid.FromFace(face, 1, 0) - CubeSphereGrid.FromFace(face, -1, 0)).normalized;
                Vector3 v = (CubeSphereGrid.FromFace(face, 0, 1) - CubeSphereGrid.FromFace(face, 0, -1)).normalized;
                Range(along, Vector3.Dot(centre, u), reach, res, out int i0, out int i1);
                Range(along, Vector3.Dot(centre, v), reach, res, out int j0, out int j1);
                for (int i = i0; i <= i1; i++)
                    for (int j = j0; j <= j1; j++)
                    {
                        long key = CubeSphereGrid.Key(face, i, j);
                        var rocks = GetCell(k, key);
                        for (int r = 0; r < rocks.Count; r++)
                        {
                            RockInstance rock = rocks[r];
                            float distance = radius + 0.5f * rock.diameter;
                            if (rock.diameter >= minDiameter &&
                                (rock.position * bodyRadius - centre).sqrMagnitude <= distance * distance)
                                result.Add((k, key, r, rock));
                        }
                    }
            }
        }
    }

    List<RockInstance> GetCell(int sizeClass, long key)
    {
        var id = (sizeClass, key);
        used.Add(id);
        if (!cells.TryGetValue(id, out var rocks))
        {
            rocks = pool.Count > 0 ? pool.Pop() : new List<RockInstance>();
            distribution.GenerateCell(sizeClass, key, surface, rocks);
            RockClearing.Remove(body, distribution.BodyRadius, rocks);
            cells.Add(id, rocks);
        }
        return rocks;
    }

    /// <summary>After querying all vehicles, recycle cells outside their combined reach.</summary>
    public void Trim()
    {
        stale.Clear();
        foreach (var id in cells.Keys)
            if (!used.Contains(id))
                stale.Add(id);
        foreach (var id in stale)
        {
            var rocks = cells[id];
            rocks.Clear();
            pool.Push(rocks);
            cells.Remove(id);
        }
        used.Clear();
    }
}
