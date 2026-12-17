using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using static Unity.Mathematics.math;

/// <summary>One crater of the height function, in unit-sphere units (same layout as the shader's).</summary>
public struct CraterData
{
    public float3 centre;
    public float radius;
    public float floor;
    public float smoothness;
}

/// <summary>
/// The Moon's height function (MoonHeight.compute) on the CPU: craters, low-frequency shape
/// noise and two smoothed ridge noises. <see cref="Offset"/> gives the surface radius as a
/// fraction of the body radius minus one; the radius itself, R·(1 + offset), is formed in
/// double by the caller, so the float rounding near 1.0 the shader has does not apply.
///
/// It is a blittable struct so Burst jobs can evaluate it; the crater array belongs to the
/// <see cref="MoonHeightField"/> that made it. The code mirrors Craters.cginc,
/// FractalNoise.cginc and SimplexNoise.cginc line for line; change them together.
/// </summary>
public struct HeightFunction
{
    [ReadOnly] public NativeArray<CraterData> craters;
    public float rimSteepness;
    public float rimWidth;
    public float4 shape0, shape1, shape2;
    public float4 ridge0, ridge1, ridge2;
    public float4 detail0, detail1, detail2;

    const float ElevationMultiplier = 0.01f;

    /// <summary>Surface radius over the body radius, minus one, at a unit direction.</summary>
    public readonly float Offset(float3 pos)
    {
        float craterDepth = CraterDepth(pos);
        float shapeNoise = SimpleNoise(pos, shape0, shape1, shape2);
        float ridgeNoise = SmoothedRidgidNoise(pos, ridge0, ridge1, ridge2);
        float ridgeDetail = SmoothedRidgidNoise(pos, detail0, detail1, detail2);
        return craterDepth + (shapeNoise + ridgeNoise + ridgeDetail) * ElevationMultiplier;
    }

    readonly float CraterDepth(float3 pos)
    {
        float craterHeight = 0;
        for (int i = 0; i < craters.Length; i++)
        {
            CraterData c = craters[i];
            float x = length(pos - c.centre) / max(c.radius, 0.0001f);
            float cavity = x * x - 1;
            float rimX = min(x - 1 - rimWidth, 0);
            float rim = rimSteepness * rimX * rimX;
            float craterShape = SmoothMax(cavity, c.floor, c.smoothness);
            craterShape = SmoothMin(craterShape, rim, c.smoothness);
            craterHeight += craterShape * c.radius;
        }
        return craterHeight;
    }

    static float SmoothMin(float a, float b, float k)
    {
        k = max(0, k);
        float h = max(0, min(1, (b - a + k) / (2 * k)));
        return a * h + b * (1 - h) - k * h * (1 - h);
    }

    static float SmoothMax(float a, float b, float k)
    {
        k = min(0, -k);
        float h = max(0, min(1, (b - a + k) / (2 * k)));
        return a * h + b * (1 - h) - k * h * (1 - h);
    }

    internal static float SimpleNoise(float3 pos, float4 p0, float4 p1, float4 p2)
    {
        float3 offset = p0.xyz;
        int numLayers = (int)p0.w;
        float persistence = p1.x;
        float lacunarity = p1.y;
        float scale = p1.z;
        float multiplier = p1.w;
        float verticalShift = p2.x;

        float noiseSum = 0;
        float amplitude = 1;
        float frequency = scale;
        for (int i = 0; i < numLayers; i++)
        {
            noiseSum += SimplexNoise(pos * frequency + offset) * amplitude;
            amplitude *= persistence;
            frequency *= lacunarity;
        }
        return noiseSum * multiplier + verticalShift;
    }

    static float RidgidNoise(float3 pos, float4 p0, float4 p1, float4 p2)
    {
        float3 offset = p0.xyz;
        int numLayers = (int)p0.w;
        float persistence = p1.x;
        float lacunarity = p1.y;
        float scale = p1.z;
        float multiplier = p1.w;
        float power = p2.x;
        float gain = p2.y;
        float verticalShift = p2.z;

        float noiseSum = 0;
        float amplitude = 1;
        float frequency = scale;
        float ridgeWeight = 1;
        for (int i = 0; i < numLayers; i++)
        {
            float noiseVal = 1 - abs(SimplexNoise(pos * frequency + offset));
            noiseVal = pow(abs(noiseVal), power);
            noiseVal *= ridgeWeight;
            ridgeWeight = saturate(noiseVal * gain);

            noiseSum += noiseVal * amplitude;
            amplitude *= persistence;
            frequency *= lacunarity;
        }
        return noiseSum * multiplier + verticalShift;
    }

    static float SmoothedRidgidNoise(float3 pos, float4 p0, float4 p1, float4 p2)
    {
        float3 sphereNormal = normalize(pos);
        float3 axisA = cross(sphereNormal, float3(0, 1, 0));
        float3 axisB = cross(sphereNormal, axisA);

        float offsetDst = p2.w * 0.01f;
        float sample0 = RidgidNoise(pos, p0, p1, p2);
        float sample1 = RidgidNoise(pos - axisA * offsetDst, p0, p1, p2);
        float sample2 = RidgidNoise(pos + axisA * offsetDst, p0, p1, p2);
        float sample3 = RidgidNoise(pos - axisB * offsetDst, p0, p1, p2);
        float sample4 = RidgidNoise(pos + axisB * offsetDst, p0, p1, p2);
        return (sample0 + sample1 + sample2 + sample3 + sample4) / 5;
    }

    static float3 Mod289(float3 x) => x - floor(x * (1.0f / 289.0f)) * 289.0f;
    static float4 Mod289(float4 x) => x - floor(x * (1.0f / 289.0f)) * 289.0f;
    static float4 Permute(float4 x) => Mod289((x * 34.0f + 1.0f) * x);
    static float4 TaylorInvSqrt(float4 r) => 1.79284291400159f - r * 0.85373472095314f;

    // Divisions by constants are written as products with the reciprocal, as the shader
    // compiler emits them: floor(j / 7) and floor(j * (1 / 7)) differ when j is a multiple
    // of 7, which picks another gradient for about half the points on the sphere.

    /// <summary>3D simplex noise (Ashima Arts webgl-noise via keijiro/NoiseShader, MIT).</summary>
    static float SimplexNoise(float3 v)
    {
        float2 C = float2(1.0f / 6.0f, 1.0f / 3.0f);

        float3 i = floor(v + dot(v, C.yyy));
        float3 x0 = v - i + dot(i, C.xxx);

        float3 g = step(x0.yzx, x0.xyz);
        float3 l = 1.0f - g;
        float3 i1 = min(g.xyz, l.zxy);
        float3 i2 = max(g.xyz, l.zxy);

        float3 x1 = x0 - i1 + C.xxx;
        float3 x2 = x0 - i2 + C.yyy;
        float3 x3 = x0 - 0.5f;

        i = Mod289(i);
        float4 p =
          Permute(Permute(Permute(i.z + float4(0.0f, i1.z, i2.z, 1.0f))
                                + i.y + float4(0.0f, i1.y, i2.y, 1.0f))
                                + i.x + float4(0.0f, i1.x, i2.x, 1.0f));

        float4 j = p - 49.0f * floor(p * (1.0f / 49.0f));

        float4 x_ = floor(j * (1.0f / 7.0f));
        float4 y_ = floor(j - 7.0f * x_);

        float4 x = (x_ * 2.0f + 0.5f) * (1.0f / 7.0f) - 1.0f;
        float4 y = (y_ * 2.0f + 0.5f) * (1.0f / 7.0f) - 1.0f;

        float4 h = 1.0f - abs(x) - abs(y);

        float4 b0 = float4(x.xy, y.xy);
        float4 b1 = float4(x.zw, y.zw);

        float4 s0 = floor(b0) * 2.0f + 1.0f;
        float4 s1 = floor(b1) * 2.0f + 1.0f;
        float4 sh = -step(h, 0.0f);

        float4 a0 = b0.xzyw + s0.xzyw * sh.xxyy;
        float4 a1 = b1.xzyw + s1.xzyw * sh.zzww;

        float3 g0 = float3(a0.xy, h.x);
        float3 g1 = float3(a0.zw, h.y);
        float3 g2 = float3(a1.xy, h.z);
        float3 g3 = float3(a1.zw, h.w);

        float4 norm = TaylorInvSqrt(float4(dot(g0, g0), dot(g1, g1), dot(g2, g2), dot(g3, g3)));
        g0 *= norm.x;
        g1 *= norm.y;
        g2 *= norm.z;
        g3 *= norm.w;

        // Kernel radius^2 0.5, not 0.6: a 0.6 kernel reaches past the cells that use its corner
        // and the noise steps at cell borders (metres of height through the ridge detail).
        // 109 keeps the standard deviation of the old 0.6 / 42 noise.
        float4 m = max(0.5f - float4(dot(x0, x0), dot(x1, x1), dot(x2, x2), dot(x3, x3)), 0.0f);
        m = m * m;
        m = m * m;

        float4 px = float4(dot(x0, g0), dot(x1, g1), dot(x2, g2), dot(x3, g3));
        return 109.0f * dot(m, px);
    }
}

/// <summary>
/// The single source of the Moon's surface height for everything that is not the far-view
/// sphere mesh: terrain chunk colliders and meshes, path finding and line of sight. Built
/// from the same parameters the height shader gets (<see cref="MoonShape.CreateHeightField"/>).
/// <see cref="Version"/> changes whenever any parameter does, so cached tiles can be
/// checked against it. Owns native memory: dispose it after the jobs using it have finished.
/// </summary>
public sealed class MoonHeightField : IDisposable
{
    public HeightFunction Function;

    /// <summary>Hash of every parameter; tiles built from another version are stale.</summary>
    public ulong Version { get; }

    public MoonHeightField(CraterSettings.Crater[] craters, float rimSteepness, float rimWidth,
        float[] shape, float[] ridge, float[] ridgeDetail)
        : this(ToCraterData(craters), rimSteepness, rimWidth, shape, ridge, ridgeDetail)
    {
    }

    public MoonHeightField(CraterData[] craters, float rimSteepness, float rimWidth,
        float[] shape, float[] ridge, float[] ridgeDetail)
    {
        craters ??= Array.Empty<CraterData>();
        Function = new HeightFunction
        {
            craters = new NativeArray<CraterData>(craters, Allocator.Persistent),
            rimSteepness = rimSteepness,
            rimWidth = rimWidth,
        };
        Unpack(shape, out Function.shape0, out Function.shape1, out Function.shape2);
        Unpack(ridge, out Function.ridge0, out Function.ridge1, out Function.ridge2);
        Unpack(ridgeDetail, out Function.detail0, out Function.detail1, out Function.detail2);

        ulong hash = 14695981039346656037UL;
        foreach (CraterData c in craters)
        {
            hash = Mix(hash, c.centre.x); hash = Mix(hash, c.centre.y); hash = Mix(hash, c.centre.z);
            hash = Mix(hash, c.radius); hash = Mix(hash, c.floor); hash = Mix(hash, c.smoothness);
        }
        hash = Mix(hash, rimSteepness);
        hash = Mix(hash, rimWidth);
        foreach (float4 p in new[] { Function.shape0, Function.shape1, Function.shape2, Function.ridge0,
                     Function.ridge1, Function.ridge2, Function.detail0, Function.detail1, Function.detail2 })
        {
            hash = Mix(hash, p.x); hash = Mix(hash, p.y); hash = Mix(hash, p.z); hash = Mix(hash, p.w);
        }
        Version = hash;
    }

    /// <summary>
    /// Offset at a unit direction for one-off queries. It is a Burst direct call: managed code
    /// walks the crater list about 30 times slower, which made site searches at start take minutes.
    /// </summary>
    public float Offset(float3 direction) => HeightFunctionCalls.Offset(in Function, in direction);

    public void Dispose()
    {
        if (Function.craters.IsCreated)
            Function.craters.Dispose();
    }

    static CraterData[] ToCraterData(CraterSettings.Crater[] craters)
    {
        if (craters == null)
            return Array.Empty<CraterData>();
        var data = new CraterData[craters.Length];
        for (int i = 0; i < craters.Length; i++)
        {
            CraterSettings.Crater c = craters[i];
            data[i] = new CraterData
            {
                centre = c.centre,
                radius = c.size,
                floor = c.floorHeight,
                smoothness = c.smoothness,
            };
        }
        return data;
    }

    /// <summary>The shader's float4 params[3] from the flat array SetFloats sends (missing values are 0).</summary>
    static void Unpack(float[] values, out float4 p0, out float4 p1, out float4 p2)
    {
        float Get(int i) => values != null && i < values.Length ? values[i] : 0f;
        p0 = float4(Get(0), Get(1), Get(2), Get(3));
        p1 = float4(Get(4), Get(5), Get(6), Get(7));
        p2 = float4(Get(8), Get(9), Get(10), Get(11));
    }

    static ulong Mix(ulong hash, float value)
    {
        uint bits = asuint(value);
        for (int i = 0; i < 4; i++)
        {
            hash ^= (bits >> (8 * i)) & 0xFF;
            hash *= 1099511628211UL;
        }
        return hash;
    }
}

/// <summary>Burst-compiled entry points that managed code calls directly.</summary>
[BurstCompile]
static class HeightFunctionCalls
{
    [BurstCompile]
    public static float Offset(in HeightFunction function, in float3 direction) => function.Offset(direction);
}
