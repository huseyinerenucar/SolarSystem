using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

public class RockSelectionTests
{
    RockFieldSettings settings;
    RockLibrary library;
    Mesh mesh;
    RockSelection selection;

    [SetUp]
    public void SetUp()
    {
        settings = ScriptableObject.CreateInstance<RockFieldSettings>();
        mesh = new Mesh { bounds = new Bounds(Vector3.zero, Vector3.one) };
        library = ScriptableObject.CreateInstance<RockLibrary>();
        library.variants = new[]
        {
            new RockLibrary.Variant { lods = new[] { mesh } },
            new RockLibrary.Variant { lods = new[] { mesh } }
        };
        selection = new RockSelection(library);
    }

    [TearDown]
    public void TearDown()
    {
        selection.Dispose();
        UnityEngine.Object.DestroyImmediate(library);
        UnityEngine.Object.DestroyImmediate(mesh);
        UnityEngine.Object.DestroyImmediate(settings);
    }

    [Test]
    public void MatchesManagedSelectionIncludingLodAndShadowBoundaries()
    {
        settings.fadeFraction = 0f;
        const float reach = 100f;
        var expected = new List<Matrix4x4>[2, 3, 3, RockSelection.GroundLevels];
        Matrix4x4 world = Matrix4x4.TRS(Vector3.up * 4, Quaternion.Euler(10, 45, 0), Vector3.one);
        int total = 0;
        selection.BeginSelection();
        foreach (bool visible in new[] { true, false })
        {
            int first = selection.Count;
            foreach (float d in new[] { 0.2f, 0.3f, 1f, 2f })
            // Either side of each threshold, never on it: the job takes the distance as a float
            // square root, Mono through a double, and the two can differ by an ulp there.
            foreach (float x in new[]
            {
                1, 24.99f * d, 25.01f * d, 79.99f * d, 80.01f * d, reach + d - 0.01f, reach + d + 1,
                299.9f * d, 301 * d
            })
            {
                int ground = selection.Count % RockSelection.GroundLevels;
                var rock = new RockInstance
                {
                    position = Vector3.right * x, rotation = Quaternion.Euler(10, x, 20),
                    scale = d, diameter = d, variant = selection.Count % 2
                };
                selection.Add(rock, ground, -0.5f);

                // Original managed Draw loop with the camera at the origin and a unit radius.
                float distance = rock.position.magnitude;
                if (distance > settings.viewDistancePerDiameter * d) continue;
                int lod = distance < settings.lod1DistancePerDiameter * d ? 0
                    : distance < settings.lod2DistancePerDiameter * d ? 1 : 2;
                int shadow = d >= settings.shadowMinDiameter ? 1 : 0;
                if (!visible)
                {
                    if (shadow == 0 || distance > reach + d) continue;
                    shadow = 2;
                }
                var list = expected[rock.variant, lod, shadow, ground] ??= new List<Matrix4x4>();
                list.Add(world * Matrix4x4.TRS(rock.position, rock.rotation, Vector3.one * rock.scale));
                total++;
            }
            selection.IncludeCell(first, selection.Count - first, visible);
        }

        Assert.AreEqual(total, selection.Select(Vector3.zero, 1, world, reach, settings));
        for (int v = 0; v < 2; v++)
        for (int l = 0; l < 3; l++)
        for (int s = 0; s < 3; s++)
        for (int g = 0; g < RockSelection.GroundLevels; g++)
        {
            var batch = selection.GetBatch(v, l, s, g);
            var list = expected[v, l, s, g];
            Assert.AreEqual(list?.Count ?? 0, batch.count);
            for (int i = 0; i < batch.count; i++)
            {
                Matrix4x4 actual = selection.MatrixAt(batch.start + i);
                for (int j = 0; j < 16; j++)
                    Assert.AreEqual(list[i][j], actual[j], 0.0001f);
                Assert.IsTrue(batch.bounds.Contains(actual.MultiplyPoint3x4(Vector3.zero)));
            }
        }
    }

    [Test]
    public void BoundsOnlyEncloseInstancesOfTheirBatch()
    {
        foreach (int x in new[] { -15, 10, -10 })
            selection.Add(new RockInstance
            {
                position = Vector3.right * x, rotation = Quaternion.identity, scale = 1, diameter = 1,
                variant = x < 0 ? 0 : 1
            }, 0, -0.5f);
        selection.BeginSelection();
        selection.IncludeCell(0, 3, true);
        Matrix4x4 world = Matrix4x4.Translate(Vector3.right * 100);
        Assert.AreEqual(3, selection.Select(Vector3.zero, 1, world, 10, settings));
        Bounds left = selection.GetBatch(0, 0, 1, 0).bounds;
        Bounds right = selection.GetBatch(1, 0, 1, 0).bounds;
        Assert.AreEqual(84.5f, left.min.x);
        Assert.AreEqual(90.5f, left.max.x);
        Assert.AreEqual(109.5f, right.min.x);
        Assert.AreEqual(110.5f, right.max.x);
    }

    [Test]
    public void FadeIsMonotoneAndOnlyScalesAroundTheBuriedBase()
    {
        Assert.AreEqual(1f, RockSelection.Fade(255, 300, 0.15f));
        Assert.AreEqual(0f, RockSelection.Fade(300, 300, 0.15f));
        float previous = 1;
        for (int i = 0; i <= 300; i++)
        {
            float scale = RockSelection.Fade(i, 300, 0.15f);
            Assert.That(scale, Is.InRange(0f, previous));
            previous = scale;
        }

        var rock = new RockInstance
        {
            position = Vector3.right * 277.5f, diameter = 1, rotation = Quaternion.Euler(20, 10, 30), scale = 1
        };
        selection.Add(rock, 0, -0.5f);
        selection.BeginSelection();
        selection.IncludeCell(0, 1, true);
        Assert.AreEqual(1, selection.Select(Vector3.zero, 1, Matrix4x4.identity, 100, settings));
        Matrix4x4 m = selection.MatrixAt(0);
        Vector3 bottom = Vector3.down * 0.5f;
        Assert.Less(Vector3.Distance(rock.position + rock.rotation * bottom, m.MultiplyPoint3x4(bottom)), 0.0001f);
        Assert.AreEqual(0.5f, m.MultiplyVector(Vector3.up).magnitude, 0.00001f);
        Assert.AreEqual(rock, selection.RockAt(0));
    }

    [Test]
    public void RepackingPreservesRetainedCellsAndDropsOldBatches()
    {
        for (int i = 0; i < 3; i++)
            selection.Add(new RockInstance { position = Vector3.right * i, rotation = Quaternion.identity,
                scale = 1, diameter = 1 }, i, -0.5f);
        selection.BeginSelection();
        selection.IncludeCell(0, 3, true);
        Assert.AreEqual(3, selection.Select(Vector3.zero, 1, Matrix4x4.identity, 10, settings));
        Assert.AreEqual(0, selection.Retain(0, 1));
        Assert.AreEqual(1, selection.Retain(2, 1));
        selection.FinishRetention();
        Assert.AreEqual(Vector3.right * 2, selection.RockAt(1).position);
        selection.BeginSelection();
        selection.IncludeCell(0, 2, true);
        Assert.AreEqual(2, selection.Select(Vector3.zero, 1, Matrix4x4.identity, 10, settings));
        Assert.AreEqual(0, selection.GetBatch(0, 0, 1, 1).count);
    }

    [Test]
    public void WarmSelectionDoesNotAllocateManagedMemory()
    {
        for (int i = 0; i < 400; i++)
            selection.Add(new RockInstance { position = Vector3.right * i, rotation = Quaternion.identity,
                scale = 1, diameter = 1 }, 0, -0.5f);
        int Run(int frame)
        {
            selection.BeginSelection();
            selection.IncludeCell(0, selection.Count, true);
            return selection.Select(Vector3.right * frame, 1, Matrix4x4.identity, 100, settings);
        }
        for (int i = 0; i < 10; i++) Run(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = 0;
        for (int i = 0; i < 32; i++) count += Run(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Greater(count, 0);
        Assert.AreEqual(0L, bytes);
    }
}
