using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

/// <summary>
/// The Moon's shading data (MoonShading.compute) on the CPU: the detail noise and the biome
/// distance the regolith shader turns into albedo and mare. <see cref="Data"/> returns
/// (detail noise, biome distance), the z and w the compute shader writes. Blittable for
/// Burst; the biome points belong to the <see cref="MoonShadingField"/> that made it. The
/// code mirrors MoonShading.compute line for line; change them together.
/// </summary>
public struct ShadingFunction
{
    [ReadOnly] public NativeArray<float4> biomePoints;
    public float4 biomeWarp0, biomeWarp1, biomeWarp2;
    public float4 detailWarp0, detailWarp1, detailWarp2;
    public float4 detail0, detail1, detail2;

    /// <summary>(detail noise, biome distance) at a point on the unit sphere.</summary>
    public readonly float2 Data(float3 pos)
    {
        float3 domainWarp = float3(
            HeightFunction.SimpleNoise(pos, biomeWarp0, biomeWarp1, biomeWarp2),
            HeightFunction.SimpleNoise(pos + 100, biomeWarp0, biomeWarp1, biomeWarp2),
            HeightFunction.SimpleNoise(pos - 100, biomeWarp0, biomeWarp1, biomeWarp2));
        float domainWarp2 = HeightFunction.SimpleNoise(pos, detailWarp0, detailWarp1, detailWarp2);

        float3 warpedPos = pos + domainWarp * 0.1f;
        float sphereNoise = float.PositiveInfinity;
        for (int i = 0; i < biomePoints.Length; i++)
        {
            float4 p = biomePoints[i];
            sphereNoise = min(sphereNoise, length(warpedPos - p.xyz) / p.w);
        }

        float detailNoise = HeightFunction.SimpleNoise(pos + domainWarp2 * 0.1f, detail0, detail1, detail2);
        return float2(detailNoise, sphereNoise);
    }
}

/// <summary>
/// Owns a <see cref="ShadingFunction"/>'s native memory. Built from the parameters the
/// shading compute shader gets (<see cref="MoonShading.CreateShadingField"/>). Dispose it
/// after the jobs using it have finished.
/// </summary>
public sealed class MoonShadingField : IDisposable
{
    public ShadingFunction Function;

    public MoonShadingField(Vector4[] biomePoints, float[] biomeWarp, float[] detailWarp, float[] detail)
    {
        var points = new NativeArray<float4>(biomePoints?.Length ?? 0, Allocator.Persistent);
        for (int i = 0; i < points.Length; i++)
            points[i] = biomePoints[i];
        Function = new ShadingFunction { biomePoints = points };
        Unpack(biomeWarp, out Function.biomeWarp0, out Function.biomeWarp1, out Function.biomeWarp2);
        Unpack(detailWarp, out Function.detailWarp0, out Function.detailWarp1, out Function.detailWarp2);
        Unpack(detail, out Function.detail0, out Function.detail1, out Function.detail2);
    }

    /// <summary>(detail noise, biome distance) at a unit direction, through Burst.</summary>
    public float2 Data(float3 direction)
    {
        MoonSurfaceMath.Shading(ref Function, ref direction, out float2 data);
        return data;
    }

    public void Dispose()
    {
        if (Function.biomePoints.IsCreated)
            Function.biomePoints.Dispose();
    }

    static void Unpack(float[] values, out float4 p0, out float4 p1, out float4 p2)
    {
        float Get(int i) => values != null && i < values.Length ? values[i] : 0f;
        p0 = float4(Get(0), Get(1), Get(2), Get(3));
        p1 = float4(Get(4), Get(5), Get(6), Get(7));
        p2 = float4(Get(8), Get(9), Get(10), Get(11));
    }
}

/// <summary>
/// Single surface queries compiled by Burst and called directly from managed code: the
/// height function with 500 craters costs some 100 µs per call in Mono, a few in Burst.
/// For many points, schedule a job instead.
/// </summary>
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
public static class MoonSurfaceMath
{
    /// <summary>Surface radius over the body radius, minus one (see <see cref="HeightFunction.Offset"/>).</summary>
    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public static float Offset(ref HeightFunction height, ref float3 direction) => height.Offset(direction);

    /// <summary>Offsets at four directions in one call (a grid cell's corners).</summary>
    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public static void Offset4(ref HeightFunction height, ref float4x3 directions, out float4 offsets)
    {
        offsets = float4(
            height.Offset(float3(directions.c0.x, directions.c1.x, directions.c2.x)),
            height.Offset(float3(directions.c0.y, directions.c1.y, directions.c2.y)),
            height.Offset(float3(directions.c0.z, directions.c1.z, directions.c2.z)),
            height.Offset(float3(directions.c0.w, directions.c1.w, directions.c2.w)));
    }

    /// <summary>(detail noise, biome distance), see <see cref="ShadingFunction.Data"/>.</summary>
    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public static void Shading(ref ShadingFunction shading, ref float3 direction, out float2 data) => data = shading.Data(direction);
}
