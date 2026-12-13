using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(menuName = "Celestial Body/Moon/Moon Shading")]
public class MoonShading : CelestialBodyShading
{

    public Color primaryColA = Color.white;
    public Color secondaryColA = Color.black;
    public Color primaryColB = Color.white;
    public Color secondaryColB = Color.black;
    public Color steepCol = Color.black;

    [Header("Shading Data")]
    public int numBiomePoints = 20;
    public Vector2 radiusMinMax = new(0.02f, 0.1f);

    public SimpleNoiseSettings biomeWarpNoise;
    public SimpleNoiseSettings detailNoise;
    public SimpleNoiseSettings detailWarpNoise;

    [Tooltip("Fraction of the surface drawn as dark mare basalt. Maria cover about 16% of the Moon.")]
    [Range(0, 1)]
    public float mareSurfaceFraction = 0.16f;

    [Header("Fresh craters")]
    [Tooltip("Crater ages come from the rock field settings, so rocky and bright ejecta agree.")]
    public RockFieldSettings craterAges;
    [Tooltip("e-folding time of the optical maturity of fresh ejecta, Myr. Rays are gone after about 1 Gyr.")]
    public float maturityTime = 250f;
    [Tooltip("Craters whose immaturity is below this are left out of the shader's list.")]
    public float minimumImmaturity = 0.02f;

    [Header("Rays (legacy compute data, unused by the regolith shader)")]
    [Range(0, 1)]
    public float candidatePoolSize = 0.2f;
    public int desiredNumCraterRays = 2;
    public int ejectaRaySeed;
    public float ejectaRaysScale = 10;

    [Header("Normal maps")]
    public Texture2D[] normalMapsFlat;
    public Texture2D[] normalMapsSteep;

    ComputeBuffer craterBuffer;
    GraphicsBuffer freshCraterBuffer;
    ComputeBuffer pointBuffer;
    MoonShape moonShape;

    public override void Initialize(CelestialBodyShape shape)
    {
        base.Initialize(shape);
        moonShape = shape as MoonShape;
    }

    public override void SetTerrainProperties(Material material, Vector2 heightMinMax, float bodyScale)
    {
        material.SetVector("heightMinMax", heightMinMax);
        material.SetFloat("bodyScale", bodyScale);

        var prng = new RandomHelper(seed);

        if (randomize)
        {
            SetColors(prng, material);

            material.SetFloat("_SmoothnessA", Mathf.Lerp(0f, 0.6f, prng.SmallestRandom01(4)));
            material.SetFloat("_SmoothnessB", Mathf.Lerp(0f, 0.6f, prng.SmallestRandom01(4)));
            material.SetFloat("_Metallic", Mathf.Lerp(0f, 0.5f, prng.SmallestRandom01(3)));

            var randomNormalMapFlat = prng.RandomElement(normalMapsFlat);
            var randomNormalMapSteep = randomNormalMapFlat;
            int loopSafety = 0;
            while (randomNormalMapSteep == randomNormalMapFlat && loopSafety < 20)
            {
                randomNormalMapSteep = prng.RandomElement(normalMapsSteep);
                loopSafety++;
            }
            material.SetTexture("_NormalMapFlat", randomNormalMapFlat);
            material.SetTexture("_NormalMapSteep", randomNormalMapSteep);

            SetBiomeSettings(prng, material);

        }
        else
        {
            material.SetColor("_PrimaryColA", primaryColA);
            material.SetColor("_SecondaryColA", secondaryColA);
            material.SetColor("_PrimaryColB", primaryColB);
            material.SetColor("_SecondaryColB", secondaryColB);
            material.SetColor("_SteepCol", steepCol);
        }

        if (cachedShadingData != null)
        {
            float biomeNoiseSum = 0;
            for (int i = 0; i < cachedShadingData.Length; i++)
                biomeNoiseSum += cachedShadingData[i].w;
            material.SetFloat("_AvgBiomeNoiseDst", biomeNoiseSum / cachedShadingData.Length);
            SetAlbedoStatistics(material);
        }
        else
        {
            Debug.LogError("Cached shading noise null");
            material.SetFloat("_AvgBiomeNoiseDst", 5);
        }
        SetFreshCraters(material);
    }

    /// <summary>
    /// Passes the shading-data statistics the regolith shader needs to the material.
    /// Mare basalts cover about 16% of the lunar surface, so the 16th percentile of the
    /// biome distance (shadingData.w, smaller inside a biome blob) becomes the mare edge.
    /// The detail noise (shadingData.z) is standardised so the shader can apply a fixed
    /// relative albedo spread regardless of the noise settings.
    /// </summary>
    void SetAlbedoStatistics(Material material)
    {
        int step = Mathf.Max(1, cachedShadingData.Length / 65536);
        var biome = new List<float>();
        double sum = 0, sumSq = 0;
        for (int i = 0; i < cachedShadingData.Length; i += step)
        {
            Vector4 d = cachedShadingData[i];
            biome.Add(d.w);
            sum += d.z;
            sumSq += (double)d.z * d.z;
        }
        biome.Sort();
        float mareThreshold = biome[Mathf.Clamp(Mathf.RoundToInt(biome.Count * mareSurfaceFraction), 0, biome.Count - 1)];
        double mean = sum / biome.Count;
        double std = System.Math.Sqrt(System.Math.Max(sumSq / biome.Count - mean * mean, 1e-12));

        material.SetFloat("_MareThreshold", mareThreshold);
        material.SetVector("_DetailNoiseStats", new Vector4((float)mean, (float)std, 0, 0));
    }

    /// <summary>
    /// Lists the craters young enough to still have bright, immature ejecta and rays.
    /// Space weathering darkens and reddens fresh regolith; optical maturity of crater
    /// ejecta approaches the background in roughly a billion years (Grier et al. 2001),
    /// which is why only Copernican craters show rays. Immaturity here is
    /// exp(-age / maturityTime). Each entry is three float4: centre and angular radius,
    /// tangent and immaturity, bitangent and a per-crater seed.
    /// </summary>
    void SetFreshCraters(Material material)
    {
        var entries = new List<Vector4>();
        var craters = moonShape != null && moonShape.craterSettings.enabled ? moonShape.craterSettings.cachedCraters : null;
        if (craters != null && craterAges != null)
        {
            for (int i = 0; i < craters.Length; i++)
            {
                float immaturity = Mathf.Exp(-RockDistribution.CraterAge(craterAges, i) / Mathf.Max(maturityTime, 1f));
                if (immaturity < minimumImmaturity)
                    continue;
                Vector3 centre = craters[i].centre.normalized;
                Vector3 tangent = Vector3.Cross(centre, Mathf.Abs(centre.y) < 0.99f ? Vector3.up : Vector3.right).normalized;
                Vector3 bitangent = Vector3.Cross(centre, tangent);
                entries.Add(new Vector4(centre.x, centre.y, centre.z, craters[i].size));
                entries.Add(new Vector4(tangent.x, tangent.y, tangent.z, immaturity));
                entries.Add(new Vector4(bitangent.x, bitangent.y, bitangent.z, i * 0.618034f % 1f * 100f));
            }
        }
        if (entries.Count == 0)
            entries.Add(Vector4.zero); // a buffer must exist; the count below keeps it unused

        // One buffer is shared by every material this asset shades (the runtime instance
        // and the preview material), so it is reused rather than replaced.
        if (freshCraterBuffer == null || !freshCraterBuffer.IsValid() || freshCraterBuffer.count != entries.Count)
        {
            freshCraterBuffer?.Release();
            freshCraterBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, entries.Count, sizeof(float) * 4);
        }
        freshCraterBuffer.SetData(entries);
        material.SetBuffer("_FreshCraters", freshCraterBuffer);
        material.SetInteger("_FreshCraterCount", entries.Count / 3);
    }

    void OnDisable()
    {
        freshCraterBuffer?.Release();
        freshCraterBuffer = null;
    }

    void SetBiomeSettings(RandomHelper prng, Material material)
    {
        var biomeValues = new Vector4(
            prng.SignedValueBiasExtremes(0.3f),
            prng.SignedValueBiasExtremes(0.3f) * 0.4f,
            prng.SignedValueBiasExtremes(0.3f) * 0.3f,
            prng.SignedValueBiasCentre(0.3f) * .7f
        );
        material.SetVector("_RandomBiomeValues", biomeValues);
        float warpStrength = prng.SignedValueBiasCentre(.65f) * 30;
        material.SetFloat("_BiomeBlendStrength", prng.Range(2f, 12) + Mathf.Abs(warpStrength) / 2);
        material.SetFloat("_BiomeWarpStrength", warpStrength);
    }

    void SetColors(RandomHelper rand, Material material)
    {

        var colChance = new Chance(rand);
        var primaryA_HSV = Vector3.zero;
        var secondaryA_HSV = Vector3.zero;
        var primaryB_HSV = Vector3.zero;
        var secondaryB_HSV = Vector3.zero;

        if (colChance.Percent(25))
        {
            primaryA_HSV = new Vector3(0, 0, Mathf.Lerp(0.55f, 1, rand.ValueBiasUpper(.4f)));
            secondaryA_HSV = primaryA_HSV + new Vector3(0, 0, rand.SignedValueBiasCentre(0.4f));
            primaryB_HSV = new Vector3(0, 0, Mathf.Lerp(0f, 0.45f, rand.ValueBiasLower(.4f)));
            secondaryB_HSV = primaryB_HSV + new Vector3(0, 0, rand.SignedValueBiasCentre(0.4f));
        }
        else if (colChance.Percent(25))
        {
            float greyValue = rand.ValueBiasExtremes(0.8f);
            primaryA_HSV = new Vector3(0, 0, greyValue);
            secondaryA_HSV = new Vector3(0, 0, greyValue + rand.SignedValueBiasCentre(0.5f) * .3f);
            float colourValue = (greyValue < 0.5f) ? rand.ValueBiasUpper(0.7f) : rand.ValueBiasLower(0.7f);
            primaryB_HSV = new Vector3(rand.Value(), rand.Range(0.2f, 0.9f), Mathf.Lerp(0.1f, 0.9f, colourValue));
            secondaryB_HSV = primaryB_HSV + rand.JiggleVector3(0.1f, 0.2f, 0.4f);
        }
        else if (colChance.Percent(25))
        {
            primaryA_HSV = new Vector3(rand.Range(0, 1), rand.Range(0.1f, 0.8f), rand.Range(0.2f, 0.8f));
            secondaryA_HSV = primaryA_HSV + rand.JiggleVector3(0.1f, 0.2f, 0.3f);
            primaryB_HSV = new Vector3(primaryA_HSV.x + rand.Range(0.05f, 0.1f), rand.Range(0.1f, 0.8f), rand.Range(0.2f, 0.8f));
            secondaryB_HSV = primaryB_HSV + rand.JiggleVector3(0.1f, 0.2f, 0.3f);
        }
        else if (colChance.Percent(25))
        {
            primaryA_HSV = new Vector3(rand.Value(), rand.Range(0.2f, 0.9f), rand.Range(0.1f, 0.9f));
            secondaryA_HSV = primaryA_HSV + rand.JiggleVector3(0.1f, 0.2f, 0.3f);
            primaryB_HSV = new Vector3((primaryA_HSV.x + rand.Range(0.2f, 0.8f)) % 1, rand.Range(0.2f, 0.9f), rand.Range(0.1f, 0.9f));
            secondaryB_HSV = primaryB_HSV + rand.JiggleVector3(0.1f, 0.2f, 0.3f);
        }

        material.SetColor("_PrimaryColA", HSVToRGB(primaryA_HSV));
        material.SetColor("_SecondaryColA", HSVToRGB(secondaryA_HSV));
        material.SetColor("_PrimaryColB", HSVToRGB(primaryB_HSV));
        material.SetColor("_SecondaryColB", HSVToRGB(secondaryB_HSV));
    }

    Color GreyscaleColor(float value)
    {
        return new Color(value, value, value, 1);
    }

    Color HSVToRGB(Vector3 col)
    {
        return Color.HSVToRGB(Mathf.Clamp01(col.x), Mathf.Clamp01(col.y), Mathf.Clamp01(col.z));
    }

    protected override void SetShadingDataComputeProperties()
    {
        SetCraters(moonShape);
        SetRandomPoints();
        SetShadingNoise();
    }

    /// <summary>
    /// A CPU copy of the shading data the compute shader produces (detail noise and biome
    /// distance), with the same parameters, for terrain chunks and rocks
    /// (see <see cref="MoonShadingField"/>). Dispose it when done.
    /// </summary>
    public MoonShadingField CreateShadingField()
    {
        float[][] noise = SetShadingNoise();
        return new MoonShadingField(BiomePoints(), noise[0], noise[1], noise[2]);
    }

    /// <summary>Sends the three noise parameter sets to the compute shader and returns them (biome warp, detail warp, detail).</summary>
    float[][] SetShadingNoise()
    {
        const string biomeWarpNoiseSuffix = "_biomeWarp";
        const string detailWarpNoiseSuffix = "_detailWarp";
        const string detailNoiseSuffix = "_detail";

        RandomHelper prng = new(seed);
        RandomHelper prng2 = new(seed);
        if (randomize)
        {
            var randomizedBiomeWarpNoise = new SimpleNoiseSettings
            {
                elevation = prng.Range(0.8f, 3f),
                scale = prng.Range(1f, 3f)
            };
            float[] biomeWarp = Wrap(randomizedBiomeWarpNoise.SetComputeValues(shadingDataCompute, prng2, biomeWarpNoiseSuffix), biomeWarpNoiseSuffix);

            var randomizedDetailWarpNoise = new SimpleNoiseSettings();
            randomizedDetailWarpNoise.scale = prng.Range(1f, 3f);
            randomizedDetailWarpNoise.elevation = prng.Range(1f, 5f);
            float[] detailWarp = Wrap(randomizedDetailWarpNoise.SetComputeValues(shadingDataCompute, prng2, detailWarpNoiseSuffix), detailWarpNoiseSuffix);

            float[] detail = Wrap(detailNoise.SetComputeValues(shadingDataCompute, prng2, detailNoiseSuffix), detailNoiseSuffix);
            return new[] { biomeWarp, detailWarp, detail };
        }
        return new[]
        {
            Wrap(biomeWarpNoise.SetComputeValues(shadingDataCompute, prng2, biomeWarpNoiseSuffix), biomeWarpNoiseSuffix),
            Wrap(detailWarpNoise.SetComputeValues(shadingDataCompute, prng2, detailWarpNoiseSuffix), detailWarpNoiseSuffix),
            Wrap(detailNoise.SetComputeValues(shadingDataCompute, prng2, detailNoiseSuffix), detailNoiseSuffix),
        };
    }

    /// <summary>
    /// Moves a seeded noise offset (up to 10 000) by whole lattice periods to near the origin
    /// (<see cref="MoonShape.WrapNoiseOffset"/>) and sends it to the compute shader again. The
    /// noise is the same, but float rounding of the offset no longer differs between the GPU
    /// and the Burst copy in <see cref="MoonShadingField"/>.
    /// </summary>
    float[] Wrap(float[] noiseParams, string suffix)
    {
        MoonShape.WrapNoiseOffset(noiseParams);
        shadingDataCompute.SetFloats("noiseParams" + suffix, noiseParams);
        return noiseParams;
    }

    /// <summary>Biome blob centres (xyz) and radii (w), from Unity's random generator seeded with the seed.</summary>
    Vector4[] BiomePoints()
    {
        Random.State saved = Random.state;
        Random.InitState(seed);

        int randomizedNumPoints = numBiomePoints;
        if (randomize)
            randomizedNumPoints = Random.Range(15, 50);
        Random.InitState(seed);
        var randomPoints = new Vector4[randomizedNumPoints];
        for (int i = 0; i < randomPoints.Length; i++)
        {
            var point = Random.onUnitSphere;
            var radius = Mathf.Lerp(radiusMinMax.x, radiusMinMax.y, Random.value);
            randomPoints[i] = new Vector4(point.x, point.y, point.z, radius);
        }
        Random.state = saved;
        return randomPoints;
    }

    void SetRandomPoints()
    {
        Vector4[] randomPoints = BiomePoints();
        ComputeHelper.CreateAndSetBuffer<Vector4>(ref pointBuffer, randomPoints, shadingDataCompute, "points");
        shadingDataCompute.SetInt("numRandomPoints", randomPoints.Length);
    }

    void SetCraters(MoonShape moonShape)
    {
        RandomHelper random = new RandomHelper(ejectaRaySeed);

        var sortedCraters = new List<CraterSettings.Crater>(moonShape.craterSettings.cachedCraters);
        sortedCraters.Sort((a, b) => b.size.CompareTo(a.size));
        int poolSize = Mathf.Clamp((int)((sortedCraters.Count - 1) * candidatePoolSize), 1, sortedCraters.Count);
        sortedCraters = sortedCraters.GetRange(0, poolSize);
        random.Shuffle(sortedCraters);

        var chosenCraters = new List<CraterSettings.Crater>();

        for (int i = 0; i < sortedCraters.Count; i++)
        {
            var currentCrater = sortedCraters[i];

            bool overlapsOtherEjecta = false;
            for (int j = 0; j < chosenCraters.Count; j++)
            {
                float dst = (currentCrater.centre - chosenCraters[j].centre).magnitude;
                float ejectaRadiusSum = (currentCrater.size + chosenCraters[j].size) * ejectaRaysScale / 2;

                if (dst < ejectaRadiusSum)
                {
                    overlapsOtherEjecta = true;
                    break;
                }
            }

            if (!overlapsOtherEjecta)
                chosenCraters.Add(currentCrater);
            if (chosenCraters.Count >= desiredNumCraterRays)
                break;
        }

        var ejectaCraters = new Vector4[chosenCraters.Count];
        for (int i = 0; i < chosenCraters.Count; i++)
        {
            var crater = chosenCraters[i];
            ejectaCraters[i] = new Vector4(crater.centre.x, crater.centre.y, crater.centre.z, crater.size * ejectaRaysScale);
        }

        ComputeHelper.CreateAndSetBuffer<Vector4>(ref craterBuffer, ejectaCraters, shadingDataCompute, "ejectaCraters");
        shadingDataCompute.SetInt("numEjectaCraters", chosenCraters.Count);
    }

    public override void ReleaseBuffers()
    {
        base.ReleaseBuffers();
        ComputeHelper.Release(craterBuffer, pointBuffer);
        // freshCraterBuffer is not released here: the generator releases its compute
        // buffers right after generation, but the terrain material keeps drawing with it.
    }

    protected override void OnValidate()
    {
        base.OnValidate();
    }
}