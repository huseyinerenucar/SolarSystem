using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

public class RockCollisionCellTests
{
    const float Radius = 100f;
    const float MinDiameter = 0.3f;
    const float Reach = 30f;
    RockFieldSettings settings;
    RockDistribution distribution;
    RockCollisionCells cells;
    int queries;

    bool Sphere(Vector3 dir, out Vector3 point, out Vector3 normal)
    {
        queries++;
        normal = point = dir.normalized;
        return true;
    }

    [SetUp]
    public void SetUp()
    {
        settings = ScriptableObject.CreateInstance<RockFieldSettings>();
        settings.sizeClasses = 3;
        settings.slopeBoost = 0f;
        var variants = new[] { new RockVariantInfo { diameter = 1f, height = 1f, bottom = -0.5f } };
        distribution = new RockDistribution(settings, Radius, new Vector3[0], new float[0], variants);
        cells = new RockCollisionCells(distribution, Sphere, variants);
        queries = 0;
    }

    [TearDown]
    public void TearDown() => Object.DestroyImmediate(settings);

    [TestCase(1, 0, 0)]
    [TestCase(0, -1, 1)]
    [TestCase(-1, 1, -1)]
    public void MatchesFullPopulationIncludingFaceSeams(int x, int y, int z)
    {
        Vector3 centre = new Vector3(x, y, z).normalized * Radius;
        // Generate every cell of the small moon and apply QueryRocks' centre-distance
        // test, expanded by each rock's own radius.
        var expected = new List<RockInstance>();
        var scratch = new List<RockInstance>();
        for (int k = 0; k < settings.sizeClasses; k++)
        {
            int res = distribution.CellResolution(k);
            for (int f = 0; f < 6; f++)
                for (int i = 0; i < res; i++)
                    for (int j = 0; j < res; j++)
                    {
                        scratch.Clear();
                        distribution.GenerateCell(k, CubeSphereGrid.Key(f, i, j), Sphere, scratch);
                        foreach (RockInstance rock in scratch)
                            if (rock.diameter >= MinDiameter &&
                                Vector3.Distance(rock.position * Radius, centre) <= Reach + rock.diameter / 2f)
                                expected.Add(rock);
                    }
        }

        var hits = new List<(int, long, int, RockInstance)>();
        cells.Append(centre, Reach, MinDiameter, hits);
        Assert.IsNotEmpty(expected);
        CollectionAssert.AreEqual(expected, hits.ConvertAll(h => h.Item4));
    }

    [Test]
    public void SharesCellsBetweenVehiclesAndRegeneratesIdenticallyAfterEviction()
    {
        var first = new List<(int, long, int, RockInstance)>();
        var second = new List<(int, long, int, RockInstance)>();
        Vector3 centre = Vector3.up * Radius;
        cells.Append(centre, Reach, MinDiameter, first);
        Assert.IsNotEmpty(first);
        int initial = queries;
        cells.Append(centre, Reach, MinDiameter, second);
        cells.Trim();
        Assert.AreEqual(initial, queries);
        CollectionAssert.AreEqual(first, second);

        cells.Trim(); // No vehicles remain.
        second.Clear();
        cells.Append(centre, Reach, MinDiameter, second);
        Assert.Greater(queries, initial);
        CollectionAssert.AreEqual(first, second);
    }
}
