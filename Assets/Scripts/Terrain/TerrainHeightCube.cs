using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

/// <summary>
/// The Moon's heights baked once on the GPU into a cube map in Moon axes, from the same
/// parameters as the CPU <see cref="MoonHeightField"/>. The lunar shaders march toward the Sun
/// through it (TerrainShadow in LunarLighting.hlsl), so crater walls and hills shadow the
/// ground at any distance, past the shadow maps' few tens of metres.
/// The ground radius at a texel is <see cref="RadiusBase"/> + <see cref="RadiusScale"/> × value.
/// Mips 1 to <see cref="MaxLevel"/> hold bounds for the hierarchical march: mip L is the maximum
/// over 2^L × 2^L texels (Reduce), then over the 3 × 3 cells around each cell (Dilate, across face
/// edges), so a point-sampled mip L value bounds the bilinear heights within one cell of a point.
/// </summary>
public sealed class TerrainHeightCube : IDisposable
{
    public RenderTexture Texture { get; private set; }
    public int Size { get; }
    /// <summary>Ground radius (metres) for a texel value of 0.</summary>
    public double RadiusBase { get; }
    /// <summary>Ground radius span (metres) of the texel values 0 to 1.</summary>
    public double RadiusScale { get; }
    /// <summary>Unit-sphere offsets the texel values 0 and 1 stand for.</summary>
    public float MinOffset { get; }
    public float MaxOffset { get; }
    /// <summary>Coarsest bound mip.</summary>
    public int MaxLevel { get; }
    /// <summary>
    /// A mip 0 texel at a face centre, at the lowest ground radius (metres): the unit of the
    /// march's cell steps (TerrainShadowMarch.hlsl scales it to the local texel size).
    /// </summary>
    public double CellStep { get; }
    /// <summary>A mip 0 texel at a face centre, at the body radius (metres).</summary>
    public double Texel { get; }

    /// <summary>
    /// Bake the heights between the unit-sphere offsets <paramref name="minOffset"/> and
    /// <paramref name="maxOffset"/> (values outside are clamped). Uses 16-bit values where the
    /// GPU can write them (about 10 cm steps over a few km of relief), else 32-bit floats.
    /// </summary>
    public TerrainHeightCube(ComputeShader compute, in HeightFunction height, double radius,
        float minOffset, float maxOffset, int size = 2048)
    {
        Size = size;
        MinOffset = minOffset;
        MaxOffset = maxOffset;
        RadiusBase = radius * (1.0 + minOffset);
        RadiusScale = radius * ((double)maxOffset - minOffset);
        MaxLevel = Math.Min(10, (int)Math.Log(size, 2));
        CellStep = 2.0 / size * RadiusBase;
        Texel = 2 * radius / size;

        GraphicsFormat format = SystemInfo.IsFormatSupported(GraphicsFormat.R16_UNorm, GraphicsFormatUsage.LoadStore)
            ? GraphicsFormat.R16_UNorm
            : GraphicsFormat.R32_SFloat;
        Texture = new RenderTexture(new RenderTextureDescriptor(size, size, format, GraphicsFormat.None)
        {
            dimension = TextureDimension.Cube,
            useMipMap = true,
            autoGenerateMips = false,
            mipCount = MaxLevel + 1,
            msaaSamples = 1,
        })
        {
            name = "Moon Height Cube",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.HideAndDontSave,
        };
        Texture.Create();
        // Compute shaders cannot write a cube map: bake the faces into an array, then copy.
        var faces = new RenderTexture(new RenderTextureDescriptor(size, size, format, GraphicsFormat.None)
        {
            dimension = TextureDimension.Tex2DArray,
            volumeDepth = 6,
            enableRandomWrite = true,
            useMipMap = false,
            msaaSamples = 1,
        }) { hideFlags = HideFlags.HideAndDontSave };
        faces.Create();

        int kernel = compute.FindKernel("Bake");
        NativeArray<CraterData> craters = height.craters;
        var craterBuffer = new ComputeBuffer(Math.Max(1, craters.Length), 24);
        if (craters.Length > 0)
            craterBuffer.SetData(craters);
        try
        {
            compute.SetBuffer(kernel, "craters", craterBuffer);
            compute.SetInt("numCraters", craters.Length);
            compute.SetFloat("rimSteepness", height.rimSteepness);
            compute.SetFloat("rimWidth", height.rimWidth);
            compute.SetVectorArray("noiseParams_shape", new Vector4[] { height.shape0, height.shape1, height.shape2 });
            compute.SetVectorArray("noiseParams_ridge", new Vector4[] { height.ridge0, height.ridge1, height.ridge2 });
            compute.SetVectorArray("noiseParams_ridge2", new Vector4[] { height.detail0, height.detail1, height.detail2 });
            compute.SetTexture(kernel, "_Result", faces);
            compute.SetInt("_Size", size);
            compute.SetVector("_Range", new Vector4(minOffset, 1f / (maxOffset - minOffset)));
            int groups = (size + 7) / 8;
            compute.Dispatch(kernel, groups, groups, 6);
            for (int face = 0; face < 6; face++)
                Graphics.CopyTexture(faces, face, 0, Texture, face, 0);
            BuildBounds(compute, faces, format);
        }
        finally
        {
            craterBuffer.Release();
            faces.Release();
            UnityEngine.Object.DestroyImmediate(faces);
        }
    }

    void BuildBounds(ComputeShader compute, RenderTexture heights, GraphicsFormat format)
    {
        int reduce = compute.FindKernel("Reduce"), dilate = compute.FindKernel("Dilate");
        RenderTexture source = heights;
        for (int level = 1; level <= MaxLevel; level++)
        {
            int size = Size >> level;
            RenderTexture max = NewArray(size, format), bound = NewArray(size, format);
            int groups = (size + 7) / 8;
            compute.SetInt("_TargetSize", size);
            compute.SetTexture(reduce, "_Source", source);
            compute.SetTexture(reduce, "_Target", max);
            compute.Dispatch(reduce, groups, groups, 6);
            compute.SetTexture(dilate, "_Source", max);
            compute.SetTexture(dilate, "_Target", bound);
            compute.Dispatch(dilate, groups, groups, 6);
            for (int face = 0; face < 6; face++)
                Graphics.CopyTexture(bound, face, 0, Texture, face, level);
            Release(bound);
            if (source != heights)
                Release(source);
            source = max;
        }
        if (source != heights)
            Release(source);
    }

    static RenderTexture NewArray(int size, GraphicsFormat format)
    {
        var rt = new RenderTexture(new RenderTextureDescriptor(size, size, format, GraphicsFormat.None)
        {
            dimension = TextureDimension.Tex2DArray,
            volumeDepth = 6,
            enableRandomWrite = true,
            useMipMap = false,
            msaaSamples = 1,
        }) { hideFlags = HideFlags.HideAndDontSave };
        rt.Create();
        return rt;
    }

    static void Release(RenderTexture rt)
    {
        rt.Release();
        UnityEngine.Object.DestroyImmediate(rt);
    }

    /// <summary>
    /// Run the shaders' march (TerrainShadowMarch.hlsl) on the GPU from points (Moon axes, metres
    /// from the centre) toward unit directions. Returns per point the lowest clearance angle
    /// (radians, 1e9 when clear) and the iterations used (negative when the ray cleared all the
    /// ground before the budget ran out). For tests.
    /// </summary>
    public Vector2[] March(ComputeShader compute, Vector3[] points, Vector3[] directions)
    {
        int kernel = compute.FindKernel("Shadow");
        using var pts = new ComputeBuffer(points.Length, 12);
        using var dirs = new ComputeBuffer(points.Length, 12);
        using var results = new ComputeBuffer(points.Length, 8);
        pts.SetData(points);
        dirs.SetData(directions);
        compute.SetTexture(kernel, "_Cube", Texture);
        compute.SetBuffer(kernel, "_Points", pts);
        compute.SetBuffer(kernel, "_Directions", dirs);
        compute.SetBuffer(kernel, "_Results", results);
        compute.SetInt("_Count", points.Length);
        compute.SetInt("_MaxLevel", MaxLevel);
        compute.SetVector("_MarchParams", MarchParams);
        compute.Dispatch(kernel, (points.Length + 63) / 64, 1, 1);
        var values = new Vector2[points.Length];
        results.GetData(values);
        return values;
    }

    /// <summary>The march's constants: ground radius base and scale, texel, cell step.</summary>
    public Vector4 MarchParams => new((float)RadiusBase, (float)RadiusScale, (float)Texel, (float)CellStep);

    /// <summary>Sample the cube at unit directions in Moon axes (bilinear, on the GPU); returns ground radii in metres. For tests.</summary>
    public double[] SampleRadii(ComputeShader compute, Vector3[] directions)
    {
        int kernel = compute.FindKernel("Probe");
        using var dirs = new ComputeBuffer(directions.Length, 12);
        using var samples = new ComputeBuffer(directions.Length, 4);
        dirs.SetData(directions);
        compute.SetTexture(kernel, "_Cube", Texture);
        compute.SetBuffer(kernel, "_Directions", dirs);
        compute.SetBuffer(kernel, "_Samples", samples);
        compute.SetInt("_Count", directions.Length);
        compute.Dispatch(kernel, (directions.Length + 63) / 64, 1, 1);
        var values = new float[directions.Length];
        samples.GetData(values);
        var radii = new double[values.Length];
        for (int i = 0; i < values.Length; i++)
            radii[i] = RadiusBase + RadiusScale * values[i];
        return radii;
    }

    /// <summary>GPU memory of the cube with its bound mips.</summary>
    public long Bytes
    {
        get
        {
            if (Texture == null)
                return 0;
            long texels = 0;
            for (int level = 0; level <= MaxLevel; level++)
                texels += 6L * (Size >> level) * (Size >> level);
            return texels * (Texture.graphicsFormat == GraphicsFormat.R16_UNorm ? 2 : 4);
        }
    }

    public void Dispose()
    {
        if (Texture != null)
        {
            Texture.Release();
            UnityEngine.Object.DestroyImmediate(Texture);
            Texture = null;
        }
    }
}
