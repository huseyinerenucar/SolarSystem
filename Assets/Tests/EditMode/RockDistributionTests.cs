using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

public class RockDistributionTests
{
    const float MoonRadius = 36195.83f;

    static readonly RockVariantInfo[] Variants =
    {
        new() { erosion = 0f, diameter = 1.6f, bottom = -0.5f, height = 1f },
        new() { erosion = 0.8f, diameter = 1.4f, bottom = -0.4f, height = 0.8f },
    };

    static bool Sphere(Vector3 dir, out Vector3 point, out Vector3 normal)
    {
        point = dir.normalized;
        normal = point;
        return true;
    }

    static RockFieldSettings FlatSettings()
    {
        var s = ScriptableObject.CreateInstance<RockFieldSettings>();
        s.backgroundNoiseRange = new Vector2(1f, 1f);
        return s;
    }

    static RockDistribution Make(RockFieldSettings s, Vector3[] centres = null, float[] radii = null) =>
        new(s, MoonRadius, centres ?? new Vector3[0], radii ?? new float[0], Variants);

    static List<long> CellsAround(RockDistribution d, int sizeClass, Vector3 dir, int half)
    {
        int res = d.CellResolution(sizeClass);
        CubeSphereGrid.CellOf(dir.normalized, res, out int face, out int ci, out int cj);
        var keys = new List<long>();
        for (int i = ci - half; i <= ci + half; i++)
            for (int j = cj - half; j <= cj + half; j++)
                keys.Add(CubeSphereGrid.Key(face, i, j));
        return keys;
    }

    static float CellArea(RockDistribution d, int sizeClass, long key)
    {
        CubeSphereGrid.FromKey(key, out int face, out int i, out int j);
        int res = d.CellResolution(sizeClass);
        Vector3 c00 = CubeSphereGrid.PointInCell(face, i, j, res, 0, 0);
        Vector3 c10 = CubeSphereGrid.PointInCell(face, i, j, res, 1, 0);
        Vector3 c01 = CubeSphereGrid.PointInCell(face, i, j, res, 0, 1);
        return Vector3.Cross(c10 - c00, c01 - c00).magnitude * MoonRadius * MoonRadius;
    }

    [Test]
    public void CubeSphereGrid_RoundTripsDirections()
    {
        var rng = new RockDistribution.Rng(5);
        for (int n = 0; n < 1000; n++)
        {
            var dir = new Vector3(rng.NextFloat() - 0.5f, rng.NextFloat() - 0.5f, rng.NextFloat() - 0.5f).normalized;
            CubeSphereGrid.ToFace(dir, out int face, out float a, out float b);
            Assert.That((CubeSphereGrid.FromFace(face, a, b) - dir).magnitude, Is.LessThan(1e-5f));
        }
    }

    [Test]
    public void GenerateCell_IsDeterministic()
    {
        var d = Make(FlatSettings());
        long key = CellsAround(d, 2, Vector3.forward, 0)[0];
        var a = new List<RockInstance>();
        var b = new List<RockInstance>();
        d.GenerateCell(2, key, Sphere, a);
        Make(FlatSettings()).GenerateCell(2, key, Sphere, b);
        Assert.That(a.Count, Is.GreaterThan(0));
        Assert.That(b.Count, Is.EqualTo(a.Count));
        for (int i = 0; i < a.Count; i++)
        {
            Assert.That(b[i].position, Is.EqualTo(a[i].position));
            Assert.That(b[i].diameter, Is.EqualTo(a[i].diameter));
            Assert.That(b[i].variant, Is.EqualTo(a[i].variant));
        }
    }

    [Test]
    public void AreaFraction_MatchesPowerLawIntegral()
    {
        // Integrate (pi/4) D^2 dN over D >= 1 m numerically; must return the input fraction.
        var d = Make(FlatSettings());
        double covered = 0;
        for (float x = 1f; x < 2000f; x *= 1.001f)
        {
            float x2 = x * 1.001f;
            double n = d.CumulativeDensity(x, 0.01f) - d.CumulativeDensity(x2, 0.01f);
            double mid = 0.5 * (x + x2);
            covered += n * Mathf.PI * 0.25 * mid * mid;
        }
        Assert.That(covered, Is.EqualTo(0.01).Within(0.0005));
    }

    [TestCase(0)]
    [TestCase(2)]
    [TestCase(4)]
    public void BackgroundCount_MatchesExpectedDensity(int sizeClass)
    {
        var s = FlatSettings();
        var d = Make(s);
        var rocks = new List<RockInstance>();
        double expected = 0;
        float density = d.DensityInRange(d.ClassMinDiameter(sizeClass), d.ClassMaxDiameter(sizeClass),
            s.backgroundAreaFraction, s.backgroundMaxDiameter);
        foreach (long key in CellsAround(d, sizeClass, new Vector3(0.3f, 0.2f, 1f), 12))
        {
            d.GenerateCell(sizeClass, key, Sphere, rocks);
            expected += CellArea(d, sizeClass, key) * density;
        }
        Assert.That(expected, Is.GreaterThan(200), "test needs enough rocks for statistics");
        Assert.That(rocks.Count, Is.EqualTo(expected).Within(expected * 0.1 + 3 * System.Math.Sqrt(expected)));
        foreach (var r in rocks)
        {
            Assert.That(r.diameter, Is.InRange(d.ClassMinDiameter(sizeClass), d.ClassMaxDiameter(sizeClass)));
            Assert.That(r.diameter, Is.LessThanOrEqualTo(s.backgroundMaxDiameter));
        }
    }

    [Test]
    public void YoungCraterRim_HasMoreAndLargerRocks()
    {
        var s = FlatSettings();
        s.maxCraterAge = 1f; // every crater about 0.5 Myr old: fresh ejecta
        Vector3 centre = Vector3.forward;
        float radius = 1000f;
        var d = Make(s, new[] { centre }, new[] { radius });
        Assert.That(d.Craters.Length, Is.EqualTo(1));

        // A point on the rim and one far outside the ejecta.
        Vector3 t1 = Vector3.right;
        Vector3 rim = (centre + t1 * (radius / MoonRadius)).normalized;
        Vector3 far = (centre + t1 * (12 * radius / MoonRadius)).normalized;

        const int sizeClass = 3; // 0.8-1.6 m
        var rimRocks = new List<RockInstance>();
        var farRocks = new List<RockInstance>();
        foreach (long key in CellsAround(d, sizeClass, rim, 1)) d.GenerateCell(sizeClass, key, Sphere, rimRocks);
        foreach (long key in CellsAround(d, sizeClass, far, 1)) d.GenerateCell(sizeClass, key, Sphere, farRocks);
        Assert.That(rimRocks.Count, Is.GreaterThan(5 * Mathf.Max(1, farRocks.Count)));

        // Blocks above the background cap exist only near the crater, and never exceed Moore's limit.
        var big = new List<RockInstance>();
        foreach (long key in CellsAround(d, 6, rim, 1)) d.GenerateCell(6, key, Sphere, big); // 6.4-12.8 m
        float moore = s.mooreK * Mathf.Pow(2 * radius, 2f / 3f);
        Assert.That(big.Count, Is.GreaterThan(0));
        foreach (var r in big)
            Assert.That(r.diameter, Is.LessThanOrEqualTo(moore + 1e-3f));
    }

    [Test]
    public void OldCraters_LoseTheirRockyEjecta()
    {
        var s = FlatSettings();
        var d = Make(s);
        Assert.That(d.RimAreaFraction(1f), Is.GreaterThan(d.RimAreaFraction(100f)));
        Assert.That(d.RimAreaFraction(100f), Is.GreaterThan(d.RimAreaFraction(500f)));
        Assert.That(d.RimAreaFraction(s.haloEraseAge), Is.EqualTo(0f));
    }

    [Test]
    public void MeshSurfaceSampler_HitsTheMeshSurface()
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        try
        {
            var sampler = new MeshSurfaceSampler(go.GetComponent<MeshFilter>().sharedMesh, 16);
            var rng = new RockDistribution.Rng(11);
            for (int n = 0; n < 500; n++)
            {
                var dir = new Vector3(rng.NextFloat() - 0.5f, rng.NextFloat() - 0.5f, rng.NextFloat() - 0.5f).normalized;
                Assert.That(sampler.Raycast(dir, out Vector3 p, out Vector3 normal), Is.True);
                Assert.That(p.magnitude, Is.EqualTo(0.5f).Within(0.01f));
                Assert.That(Vector3.Angle(normal, dir), Is.LessThan(15f));
            }
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }

    [Test]
    public void CraterAgesAreDeterministicAndSpreadOverTheAgeRange()
    {
        var s = FlatSettings();
        float sum = 0f;
        int young = 0;
        const int count = 2000;
        for (int c = 0; c < count; c++)
        {
            float age = RockDistribution.CraterAge(s, c);
            Assert.AreEqual(age, RockDistribution.CraterAge(s, c));
            Assert.That(age, Is.InRange(0f, s.maxCraterAge));
            sum += age;
            if (age < 1000f)
                young++;
        }
        // Uniform ages: mean near half the range, about 1000/3500 of craters still have
        // immature (bright) ejecta.
        Assert.That(sum / count, Is.EqualTo(s.maxCraterAge / 2f).Within(s.maxCraterAge * 0.05f));
        Assert.That(young / (float)count, Is.EqualTo(1000f / s.maxCraterAge).Within(0.04f));
        Object.DestroyImmediate(s);
    }
}
