using System.Collections.Generic;
using UnityEngine;

/// <summary>A crater whose ejecta still carries rocks.</summary>
public struct RockCrater
{
    public Vector3 centre;          // unit direction from the body centre
    public float radius;            // metres
    public float age;               // Myr
    public float rimAreaFraction;   // area fraction of 1 m+ rocks at the rim
    public float rimMaxBlock;       // largest block at the rim, metres
}

/// <summary>Shape data of a rock mesh, in mesh metres (Y up).</summary>
public struct RockVariantInfo
{
    public float erosion;   // 0 fresh, 1 rounded
    public float diameter;  // largest horizontal extent
    public float bottom;    // lowest Y
    public float height;    // Y extent
}

/// <summary>One placed rock. Position and scale are in the body's local units (radius 1).</summary>
public struct RockInstance
{
    public Vector3 position;
    public Quaternion rotation;
    public float scale;
    public float diameter;  // metres
    public int variant;
}

public delegate bool SurfaceQuery(Vector3 dir, out Vector3 point, out Vector3 normal);

/// <summary>
/// Deterministic lunar rock population: a power-law size-frequency distribution, a
/// regionally varying background, rocky ejecta around young craters that fades with
/// age, and more rocks on steep slopes. Rocks are generated per cube-sphere cell and
/// size class, so any part of the surface can be rebuilt identically at any time.
/// </summary>
public sealed class RockDistribution
{
    readonly RockFieldSettings settings;
    readonly float bodyRadius;
    readonly RockVariantInfo[] variants;
    readonly int[] freshVariants;
    readonly int[] erodedVariants;
    readonly List<int> cellCraters = new();
    readonly List<float> cellCraterDensity = new();

    public readonly RockCrater[] Craters;

    public float BodyRadius => bodyRadius;
    public RockFieldSettings Settings => settings;

    public RockDistribution(RockFieldSettings settings, float bodyRadius, IList<Vector3> craterCentres,
        IList<float> craterRadii, RockVariantInfo[] variants)
    {
        this.settings = settings;
        this.bodyRadius = bodyRadius;
        this.variants = variants;

        var fresh = new List<int>();
        var eroded = new List<int>();
        for (int v = 0; v < variants.Length; v++)
            (variants[v].erosion < 0.5f ? fresh : eroded).Add(v);
        if (fresh.Count == 0) fresh.AddRange(eroded);
        if (eroded.Count == 0) eroded.AddRange(fresh);
        freshVariants = fresh.ToArray();
        erodedVariants = eroded.ToArray();

        var craters = new List<RockCrater>();
        for (int c = 0; c < craterCentres.Count; c++)
        {
            float age = CraterAge(settings, c);
            float rim = RimAreaFraction(age);
            if (rim <= 2f * settings.backgroundAreaFraction)
                continue;
            float radius = craterRadii[c];
            craters.Add(new RockCrater
            {
                centre = craterCentres[c].normalized,
                radius = radius,
                age = age,
                rimAreaFraction = rim,
                rimMaxBlock = settings.mooreK * Mathf.Pow(2f * radius, 2f / 3f),
            });
        }
        Craters = craters.ToArray();
    }

    /// <summary>
    /// Age in Myr of terrain crater number craterIndex. The Moon shading uses the same
    /// ages for the bright, immature ejecta of young craters, so rocks and rays agree.
    /// </summary>
    public static float CraterAge(RockFieldSettings settings, int craterIndex) =>
        new Rng(Hash(settings.seed, 7919, craterIndex)).NextFloat() * settings.maxCraterAge;

    // ---- Size-frequency distribution -------------------------------------------------

    /// <summary>Number of rocks per m² with diameter of at least d metres.</summary>
    public float CumulativeDensity(float d, float areaFraction)
    {
        float bl = settings.exponentLarge;
        // Area covered by rocks >= 1 m for N = C D^-b is (pi/4) C b / (b - 2).
        float c = areaFraction * 4f * (bl - 2f) / (Mathf.PI * bl);
        return d < 1f ? c * Mathf.Pow(d, -settings.exponentSmall) : c * Mathf.Pow(d, -bl);
    }

    /// <summary>Rocks per m² with diameter in [dMin, min(dMax, cap)).</summary>
    public float DensityInRange(float dMin, float dMax, float areaFraction, float cap)
    {
        float hi = Mathf.Min(dMax, cap);
        if (hi <= dMin || areaFraction <= 0f)
            return 0f;
        return CumulativeDensity(dMin, areaFraction) - CumulativeDensity(hi, areaFraction);
    }

    /// <summary>Inverse-transform sample of a diameter in [dMin, dMax).</summary>
    public float SampleDiameter(float u, float dMin, float dMax)
    {
        float nMin = CumulativeDensity(dMin, 1f);
        float nMax = CumulativeDensity(dMax, 1f);
        float target = nMin - u * (nMin - nMax);
        float n1 = CumulativeDensity(1f, 1f);
        float b = target >= n1 ? settings.exponentSmall : settings.exponentLarge;
        float d = Mathf.Pow(target / n1, -1f / b);
        return Mathf.Clamp(d, dMin, dMax);
    }

    // ---- Crater ejecta ---------------------------------------------------------------

    public float RimAreaFraction(float age)
    {
        float decay = Mathf.Pow(Mathf.Max(age, 0.1f) / 10f, settings.ageExponent);
        float erase = Mathf.Clamp01(1f - age / settings.haloEraseAge);
        return Mathf.Min(settings.maxAreaFraction, settings.rimAreaFractionAt10Myr * decay * erase);
    }

    /// <summary>Ejecta rock density relative to the rim, at x crater radii from the centre.</summary>
    public float HaloProfile(float x)
    {
        float floor = settings.floorFraction;
        if (x < 0.8f) return floor;
        if (x < 1f) return Mathf.Lerp(floor, 1f, (x - 0.8f) / 0.2f);
        float extent = settings.haloExtent;
        if (x >= extent) return 0f;
        float fade = Mathf.Clamp01((extent - x) / (0.2f * extent));
        return fade / (x * x * x);
    }

    /// <summary>Largest ejecta block at x crater radii: biggest at the rim, smaller further out.</summary>
    public static float HaloMaxBlock(float x, float rimMaxBlock) => x <= 1f ? rimMaxBlock : rimMaxBlock / x;

    public float BackgroundMultiplier(Vector3 dir)
    {
        Vector3 p = dir * (bodyRadius / settings.backgroundNoiseWavelength);
        float n = ValueNoise(p, settings.seed);
        return Mathf.Lerp(settings.backgroundNoiseRange.x, settings.backgroundNoiseRange.y, n);
    }

    float SlopeFactor(float slopeDegrees)
    {
        float t = Mathf.InverseLerp(settings.slopeStartDegrees, settings.slopeFullDegrees, slopeDegrees);
        return 1f + settings.slopeBoost * t * t * (3f - 2f * t);
    }

    // ---- Cells -----------------------------------------------------------------------

    public float ClassMinDiameter(int sizeClass) => settings.minDiameter * Mathf.Pow(2f, sizeClass);
    public float ClassMaxDiameter(int sizeClass) => 2f * ClassMinDiameter(sizeClass);
    public float ViewDistance(int sizeClass) => settings.viewDistancePerDiameter * ClassMaxDiameter(sizeClass);

    public int CellResolution(int sizeClass)
    {
        float cellSize = ViewDistance(sizeClass) / settings.cellsPerViewDistance;
        return Mathf.Max(1, Mathf.CeilToInt(Mathf.PI * 0.5f * bodyRadius / cellSize));
    }

    /// <summary>Adds the rocks of one cell and size class to output.</summary>
    public void GenerateCell(int sizeClass, long cellKey, SurfaceQuery surface, List<RockInstance> output)
    {
        CubeSphereGrid.FromKey(cellKey, out int face, out int ci, out int cj);
        int res = CellResolution(sizeClass);
        var rng = new Rng(Hash(settings.seed, sizeClass + 1, cellKey));

        float dMin = ClassMinDiameter(sizeClass);
        float dMax = ClassMaxDiameter(sizeClass);

        Vector3 c00 = CubeSphereGrid.PointInCell(face, ci, cj, res, 0f, 0f);
        Vector3 c10 = CubeSphereGrid.PointInCell(face, ci, cj, res, 1f, 0f);
        Vector3 c01 = CubeSphereGrid.PointInCell(face, ci, cj, res, 0f, 1f);
        Vector3 c11 = CubeSphereGrid.PointInCell(face, ci, cj, res, 1f, 1f);
        Vector3 centre = CubeSphereGrid.PointInCell(face, ci, cj, res, 0.5f, 0.5f);
        float area = Vector3.Cross(c10 - c00, c01 - c00).magnitude * bodyRadius * bodyRadius;
        float halfDiagonal = bodyRadius * Mathf.Max(Mathf.Max((c00 - centre).magnitude, (c11 - centre).magnitude),
            Mathf.Max((c10 - centre).magnitude, (c01 - centre).magnitude));

        // Upper bound of the density anywhere in the cell, for rejection sampling.
        float background = DensityInRange(dMin, dMax, settings.backgroundAreaFraction, settings.backgroundMaxDiameter);
        float bound = background * settings.backgroundNoiseRange.y;

        cellCraters.Clear();
        for (int c = 0; c < Craters.Length; c++)
        {
            RockCrater crater = Craters[c];
            float xMin = Mathf.Max(0f, (centre - crater.centre).magnitude * bodyRadius - halfDiagonal) / crater.radius;
            if (xMin >= settings.haloExtent)
                continue;
            float profile = xMin <= 1f ? 1f : HaloProfile(xMin);
            float d = DensityInRange(dMin, dMax, Mathf.Min(settings.maxAreaFraction, crater.rimAreaFraction * profile),
                HaloMaxBlock(xMin, crater.rimMaxBlock));
            if (d <= 0f)
                continue;
            cellCraters.Add(c);
            bound += d;
        }

        if (bound <= 0f)
            return;

        float slopeMax = 1f + settings.slopeBoost;
        int candidates = rng.Poisson(area * bound * slopeMax);

        for (int n = 0; n < candidates; n++)
        {
            Vector3 dir = CubeSphereGrid.PointInCell(face, ci, cj, res, rng.NextFloat(), rng.NextFloat());

            float bg = background * BackgroundMultiplier(dir);
            float total = bg;
            cellCraterDensity.Clear();
            for (int k = 0; k < cellCraters.Count; k++)
            {
                RockCrater crater = Craters[cellCraters[k]];
                float x = (dir - crater.centre).magnitude * bodyRadius / crater.radius;
                float d = DensityInRange(dMin, dMax,
                    Mathf.Min(settings.maxAreaFraction, crater.rimAreaFraction * HaloProfile(x)),
                    HaloMaxBlock(x, crater.rimMaxBlock));
                cellCraterDensity.Add(d);
                total += d;
            }

            // Draw every random number before any early exit, so the sequence of a cell
            // does not depend on the terrain under it.
            float uAccept = rng.NextFloat();
            float uSlope = rng.NextFloat();
            float uPopulation = rng.NextFloat();
            float uDiameter = rng.NextFloat();
            float uVariant = rng.NextFloat();
            float uEroded = rng.NextFloat();
            float uBurial = rng.NextFloat();
            float uYaw = rng.NextFloat();
            float uTilt = rng.NextFloat();
            float uTiltAxis = rng.NextFloat();

            if (uAccept * bound >= total)
                continue;
            if (!surface(dir, out Vector3 point, out Vector3 normal))
                continue;
            float slope = Vector3.Angle(normal, dir);
            if (uSlope * slopeMax >= SlopeFactor(slope))
                continue;

            // Which population the rock belongs to.
            bool ejecta = false;
            float cap = settings.backgroundMaxDiameter;
            float pick = uPopulation * total - bg;
            for (int k = 0; k < cellCraterDensity.Count && pick >= 0f; k++)
            {
                pick -= cellCraterDensity[k];
                if (pick < 0f)
                {
                    RockCrater crater = Craters[cellCraters[k]];
                    float x = (dir - crater.centre).magnitude * bodyRadius / crater.radius;
                    cap = HaloMaxBlock(x, crater.rimMaxBlock);
                    ejecta = true;
                }
            }

            float diameter = SampleDiameter(uDiameter, dMin, Mathf.Min(dMax, cap));
            bool eroded = !ejecta && uEroded < settings.backgroundErodedChance;
            int[] pool = eroded ? erodedVariants : freshVariants;
            int variant = pool[Mathf.Min(pool.Length - 1, (int)(uVariant * pool.Length))];
            RockVariantInfo info = variants[variant];

            Vector2 burialRange = eroded ? settings.erodedBurial : settings.freshBurial;
            float maxTilt = eroded ? settings.erodedMaxTilt : settings.freshMaxTilt;

            Vector3 up = (dir * 0.4f + normal * 0.6f).normalized;
            CubeSphereGrid.Tangents(up, out Vector3 t1, out Vector3 t2);
            float axisAngle = uTiltAxis * Mathf.PI * 2f;
            Vector3 tiltAxis = Mathf.Cos(axisAngle) * t1 + Mathf.Sin(axisAngle) * t2;
            Quaternion rotation = Quaternion.AngleAxis(uTilt * maxTilt, tiltAxis)
                                  * Quaternion.FromToRotation(Vector3.up, up)
                                  * Quaternion.AngleAxis(uYaw * 360f, Vector3.up);
            Vector3 rockUp = rotation * Vector3.up;

            float metresPerMeshMetre = diameter / info.diameter;
            float burial = Mathf.Lerp(burialRange.x, burialRange.y, uBurial);
            float lift = (-info.bottom - burial * info.height) * metresPerMeshMetre;

            output.Add(new RockInstance
            {
                position = point + rockUp * (lift / bodyRadius),
                rotation = rotation,
                scale = metresPerMeshMetre / bodyRadius,
                diameter = diameter,
                variant = variant,
            });
        }
    }

    // ---- Deterministic randomness ----------------------------------------------------

    public static ulong Hash(long a, long b, long c)
    {
        ulong h = 0x9E3779B97F4A7C15UL;
        h = Mix(h ^ (ulong)a);
        h = Mix(h ^ (ulong)b);
        h = Mix(h ^ (ulong)c);
        return h;
    }

    static ulong Mix(ulong z)
    {
        z += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    static float ValueNoise(Vector3 p, int seed)
    {
        int x0 = Mathf.FloorToInt(p.x), y0 = Mathf.FloorToInt(p.y), z0 = Mathf.FloorToInt(p.z);
        float fx = p.x - x0, fy = p.y - y0, fz = p.z - z0;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        fz = fz * fz * (3f - 2f * fz);
        float Lattice(int x, int y, int z) =>
            (Hash(seed, ((long)x << 32) ^ (uint)y, z) >> 40) / (float)(1UL << 24);
        float x00 = Mathf.Lerp(Lattice(x0, y0, z0), Lattice(x0 + 1, y0, z0), fx);
        float x10 = Mathf.Lerp(Lattice(x0, y0 + 1, z0), Lattice(x0 + 1, y0 + 1, z0), fx);
        float x01 = Mathf.Lerp(Lattice(x0, y0, z0 + 1), Lattice(x0 + 1, y0, z0 + 1), fx);
        float x11 = Mathf.Lerp(Lattice(x0, y0 + 1, z0 + 1), Lattice(x0 + 1, y0 + 1, z0 + 1), fx);
        return Mathf.Lerp(Mathf.Lerp(x00, x10, fy), Mathf.Lerp(x01, x11, fy), fz);
    }

    /// <summary>SplitMix64 generator: same sequence on every platform and runtime.</summary>
    public struct Rng
    {
        ulong state;

        public Rng(ulong seed) => state = seed;

        public ulong NextULong()
        {
            state += 0x9E3779B97F4A7C15UL;
            ulong z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>Uniform in [0, 1).</summary>
        public float NextFloat() => (NextULong() >> 40) / (float)(1UL << 24);

        public int Poisson(float mean)
        {
            if (mean <= 0f)
                return 0;
            if (mean > 30f)
            {
                // Normal approximation (Box-Muller) for large means.
                float u1 = Mathf.Max(NextFloat(), 1e-7f);
                float u2 = NextFloat();
                float g = Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
                return Mathf.Max(0, Mathf.RoundToInt(mean + Mathf.Sqrt(mean) * g));
            }
            float limit = Mathf.Exp(-mean);
            float product = NextFloat();
            int count = 0;
            while (product > limit)
            {
                count++;
                product *= NextFloat();
            }
            return count;
        }
    }
}
