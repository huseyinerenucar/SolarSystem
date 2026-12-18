using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

/// <summary>Persistent cell storage and draw buffers. All offsets refer to the packed rock array.</summary>
public sealed class RockSelection : IDisposable
{
    public const int GroundLevels = 5;

    struct Entry
    {
        public RockInstance rock;
        public Matrix4x4 local;
        public float bottom;
        public int ground;
    }

    struct CellRange
    {
        public int start, count;
        public bool visible;
    }

    struct Hit
    {
        public int index, batch;
        public float fade;
    }

    public struct Batch
    {
        public int start, count;
        public Bounds bounds;
    }

    NativeList<Entry> rocks = new(Allocator.Persistent);
    NativeList<Entry> retained = new(Allocator.Persistent);
    NativeList<CellRange> ranges = new(Allocator.Persistent);
    NativeList<Hit> hits = new(Allocator.Persistent);
    NativeList<Matrix4x4> matrices = new(Allocator.Persistent);
    NativeArray<Batch> batches;
    NativeArray<Bounds> meshBounds;

    public RockSelection(RockLibrary library)
    {
        meshBounds = new NativeArray<Bounds>(library.variants.Length * 3, Allocator.Persistent);
        for (int v = 0; v < library.variants.Length; v++)
        {
            Mesh[] lods = library.variants[v].lods;
            for (int l = 0; l < 3; l++)
                meshBounds[v * 3 + l] = lods[Mathf.Min(l, lods.Length - 1)].bounds;
        }
        batches = new NativeArray<Batch>(meshBounds.Length * 3 * GroundLevels, Allocator.Persistent);
    }

    public void Dispose()
    {
        rocks.Dispose();
        retained.Dispose();
        ranges.Dispose();
        hits.Dispose();
        matrices.Dispose();
        batches.Dispose();
        meshBounds.Dispose();
    }

    public int Count => rocks.Length;
    public RockInstance RockAt(int index) => rocks[index].rock;
    public Matrix4x4 MatrixAt(int index) => matrices[index];
    internal NativeArray<Matrix4x4> Matrices => matrices.AsArray();

    public void Add(RockInstance rock, int ground, float bottom)
    {
        rocks.Add(new Entry
        {
            rock = rock, ground = ground, bottom = bottom,
            local = Matrix4x4.TRS(rock.position, rock.rotation, Vector3.one * rock.scale)
        });
    }

    // Compact once when cells leave the streaming region. Copy whole ranges, never individual rocks.
    public int Retain(int start, int count)
    {
        int offset = retained.Length;
        if (count > 0)
            retained.AddRange(rocks.AsArray().GetSubArray(start, count));
        return offset;
    }

    public void FinishRetention()
    {
        (rocks, retained) = (retained, rocks);
        retained.Clear();
    }

    public void BeginSelection() => ranges.Clear();

    public void IncludeCell(int start, int count, bool visible) =>
        ranges.Add(new CellRange { start = start, count = count, visible = visible });

    static int Index(int variant, int lod, int shadow, int ground) =>
        ((variant * 3 + lod) * 3 + shadow) * GroundLevels + ground;

    public Batch GetBatch(int variant, int lod, int shadow, int ground) =>
        batches[Index(variant, lod, shadow, ground)];

    public static float Fade(float distance, float limit, float fraction)
    {
        if (fraction <= 0f) return 1f;
        if (distance >= limit) return 0f;
        float start = limit * (1f - fraction);
        if (distance <= start) return 1f;
        float t = (limit - distance) / (limit - start);
        return t * t * (3f - 2f * t);
    }

    public int Select(Vector3 camera, float radius, Matrix4x4 localToWorld, float shadowReach,
        RockFieldSettings settings)
    {
        hits.ResizeUninitialized(Count);
        matrices.ResizeUninitialized(Count);
        new SelectJob
        {
            camera = camera, radius = radius, localToWorld = localToWorld, shadowReach = shadowReach,
            view = settings.viewDistancePerDiameter, fadeFraction = settings.fadeFraction,
            lod1 = settings.lod1DistancePerDiameter, lod2 = settings.lod2DistancePerDiameter,
            shadowMin = settings.shadowMinDiameter,
            rocks = rocks.AsArray(), ranges = ranges.AsArray(), hits = hits.AsArray(),
            matrices = matrices.AsArray(), batches = batches, meshBounds = meshBounds
        }.Run();
        Batch last = batches[batches.Length - 1];
        return last.start + last.count;
    }

    [BurstCompile(FloatMode = FloatMode.Strict)]
    struct SelectJob : IJob
    {
        public Vector3 camera;
        public float radius, shadowReach, view, fadeFraction, lod1, lod2, shadowMin;
        public Matrix4x4 localToWorld;
        [ReadOnly] public NativeArray<Entry> rocks;
        [ReadOnly] public NativeArray<CellRange> ranges;
        [ReadOnly] public NativeArray<Bounds> meshBounds;
        public NativeArray<Hit> hits;
        public NativeArray<Batch> batches;
        [WriteOnly] public NativeArray<Matrix4x4> matrices;

        public void Execute()
        {
            for (int b = 0; b < batches.Length; b++)
                batches[b] = default;

            int total = 0;
            for (int c = 0; c < ranges.Length; c++)
            {
                CellRange cell = ranges[c];
                for (int i = cell.start; i < cell.start + cell.count; i++)
                {
                    Entry entry = rocks[i];
                    RockInstance rock = entry.rock;
                    float d = rock.diameter;
                    float distance = (rock.position - camera).magnitude * radius;
                    if (distance > view * d)
                        continue;
                    int lod = distance < lod1 * d ? 0 : distance < lod2 * d ? 1 : 2;
                    int shadow = d >= shadowMin ? 1 : 0;
                    if (!cell.visible)
                    {
                        if (shadow == 0 || distance > shadowReach + d)
                            continue;
                        shadow = 2;
                    }

                    int b = Index(rock.variant, lod, shadow, entry.ground);
                    Batch batch = batches[b];
                    batch.count++;
                    batches[b] = batch;
                    hits[total++] = new Hit { index = i, batch = b, fade = Fade(distance, view * d, fadeFraction) };
                }
            }

            // Prefix sums give each batch a contiguous slice of the shared instance buffer.
            int offset = 0;
            for (int b = 0; b < batches.Length; b++)
            {
                int count = batches[b].count;
                batches[b] = new Batch { start = offset };
                offset += count;
            }
            for (int i = 0; i < total; i++)
            {
                Hit hit = hits[i];
                Entry entry = rocks[hit.index];
                Matrix4x4 world = localToWorld * entry.local;
                if (hit.fade < 1f)
                {
                    // Scale about (0, bottom, 0) in mesh space, after the large body translation.
                    Vector3 shift = world.MultiplyVector(Vector3.up * (entry.bottom * (1f - hit.fade)));
                    world.m03 += shift.x;
                    world.m13 += shift.y;
                    world.m23 += shift.z;
                    world.m00 *= hit.fade; world.m01 *= hit.fade; world.m02 *= hit.fade;
                    world.m10 *= hit.fade; world.m11 *= hit.fade; world.m12 *= hit.fade;
                    world.m20 *= hit.fade; world.m21 *= hit.fade; world.m22 *= hit.fade;
                }
                Batch batch = batches[hit.batch];
                matrices[batch.start + batch.count] = world;
                Bounds bounds = TransformBounds(world, meshBounds[hit.batch / (3 * GroundLevels)]);
                if (batch.count == 0) batch.bounds = bounds;
                else batch.bounds.Encapsulate(bounds);
                batch.count++;
                batches[hit.batch] = batch;
            }
        }
    }

    internal static Bounds TransformBounds(Matrix4x4 m, Bounds b)
    {
        Vector3 e = b.extents;
        Vector3 extents = new(
            Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z,
            Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z,
            Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z);
        return new Bounds(m.MultiplyPoint3x4(b.center), extents * 2f);
    }
}
