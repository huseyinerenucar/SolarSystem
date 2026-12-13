using UnityEngine;

[CreateAssetMenu(menuName = "Celestial Body/Moon/Moon Shape")]
public class MoonShape : CelestialBodyShape
{

    public CraterSettings craterSettings;
    public SimpleNoiseSettings shapeNoise;
    public RidgeNoiseSettings ridgeNoise;
    public RidgeNoiseSettings ridgeNoise2;

    public Vector4 testParams;

    // Noise parameters as last sent to the height shader, for the CPU height field.
    float[] shapeParams, ridgeParams, ridge2Params;

    /// <summary>
    /// A CPU copy of the height function with the parameters the shader gets, for terrain
    /// chunks and surface queries (see <see cref="MoonHeightField"/>). Dispose it when done.
    /// </summary>
    public MoonHeightField CreateHeightField()
    {
        SetShapeData();
        return new MoonHeightField(craterSettings.cachedCraters, craterSettings.rimSteepness,
            craterSettings.rimWidth, shapeParams, ridgeParams, ridge2Params);
    }

    protected override void SetShapeData()
    {
        var prng = new RandomHelper(seed);

        SetCraterSettings(prng, seed, randomize);
        SetShapeNoiseSettings(prng, randomize);
        SetRidgeNoiseSettings(prng, randomize);

        heightMapCompute.SetVector("testParams", testParams);
    }

    void SetCraterSettings(RandomHelper prng, int seed, bool randomizeValues)
    {
        if (randomizeValues)
        {
            var chance = new Chance(prng);
            if (chance.Percent(70))
                craterSettings.SetComputeValues(heightMapCompute, seed, prng.Range(100, 700), new Vector2(0.01f, 0.1f), 0.57f);
            else if (chance.Percent(15))
                craterSettings.SetComputeValues(heightMapCompute, seed, prng.Range(800, 1800), new Vector2(0.01f, 0.08f), 0.74f);
            else if (chance.Percent(15))
                craterSettings.SetComputeValues(heightMapCompute, seed, prng.Range(50, 150), new Vector2(0.01f, 0.2f), 0.4f);
        }
        else
            craterSettings.SetComputeValues(heightMapCompute, seed);
    }

    void SetShapeNoiseSettings(RandomHelper prng, bool randomizeValues)
    {
        const string suffix = "_shape";
        if (randomizeValues)
        {
            var chance = new Chance(prng);
            SimpleNoiseSettings randomizedShapeNoise = new SimpleNoiseSettings()
            {
                numLayers = 4,
                lacunarity = 2,
                persistence = 0.5f
            };

            if (chance.Percent(80))
            {
                randomizedShapeNoise.elevation = Mathf.Lerp(0.2f, 3, prng.ValueBiasLower(0.3f));
                randomizedShapeNoise.scale = prng.Range(1.5f, 2.5f);
            }
            else if (chance.Percent(20))
            {
                randomizedShapeNoise.elevation = Mathf.Lerp(3, 8, prng.ValueBiasLower(0.4f));
                randomizedShapeNoise.scale = prng.Range(0.3f, 1);
            }

            shapeParams = WrapOffset(randomizedShapeNoise.SetComputeValues(heightMapCompute, prng, suffix), suffix);

        }
        else
            shapeParams = WrapOffset(shapeNoise.SetComputeValues(heightMapCompute, prng, suffix), suffix);
    }

    /// <summary>
    /// Move a noise offset (the first three parameters) by a period of the simplex noise
    /// lattice to near the origin, and send the result to the height shader again. The noise
    /// is the same, but its input loses far less precision: seeded offsets of several
    /// thousand left steps of up to half a metre in the surface between neighbouring floats.
    /// Simplex noise repeats when the skewed point v + (vx + vy + vz) / 3 moves by multiples
    /// of 289 on each axis (its permutation is taken modulo 289).
    /// </summary>
    float[] WrapOffset(float[] noiseParams, string suffix)
    {
        WrapNoiseOffset(noiseParams);
        heightMapCompute.SetFloats("noiseParams" + suffix, noiseParams);
        return noiseParams;
    }

    /// <summary>Moves a noise offset (the first three parameters) by whole simplex lattice periods to near the origin, in place; see <see cref="WrapOffset"/>.</summary>
    public static float[] WrapNoiseOffset(float[] noiseParams)
    {
        double k = ((double)noiseParams[0] + noiseParams[1] + noiseParams[2]) / 3.0;
        double sx = Wrap289(noiseParams[0] + k), sy = Wrap289(noiseParams[1] + k), sz = Wrap289(noiseParams[2] + k);
        double unskew = (sx + sy + sz) / 6.0;
        noiseParams[0] = (float)(sx - unskew);
        noiseParams[1] = (float)(sy - unskew);
        noiseParams[2] = (float)(sz - unskew);
        return noiseParams;
    }

    static double Wrap289(double x) => x - 289.0 * System.Math.Floor(x / 289.0);

    void SetRidgeNoiseSettings(RandomHelper prng, bool randomizeValues)
    {
        const string ridgeSuffix = "_ridge";
        const string detailSuffix = "_ridge2";
        if (randomizeValues)
        {
            var randomizedMaskNoise = new SimpleNoiseSettings
            {
                numLayers = 4,
                lacunarity = 2,
                persistence = 0.6f,
                elevation = 1,
                scale = prng.Range(0.5f, 2f)
            };

            var chance = new Chance(prng);
            var randomizedRidgeNoise = new RidgeNoiseSettings()
            {
                numLayers = 4,
                power = 3,
                gain = 1,
                peakSmoothing = 2
            };

            randomizedRidgeNoise.elevation = Mathf.Lerp(1, 7, prng.ValueBiasLower(0.3f));
            randomizedRidgeNoise.scale = prng.Range(1f, 3f);
            randomizedRidgeNoise.lacunarity = prng.Range(1f, 5f);
            randomizedRidgeNoise.persistence = 0.42f;
            randomizedRidgeNoise.power = prng.Range(1.5f, 3.5f);

            ridgeParams = WrapOffset(randomizedRidgeNoise.SetComputeValues(heightMapCompute, prng, ridgeSuffix), ridgeSuffix);
            ridge2Params = WrapOffset(randomizedMaskNoise.SetComputeValues(heightMapCompute, prng, detailSuffix), detailSuffix);
        }
        else
        {
            ridgeParams = WrapOffset(ridgeNoise.SetComputeValues(heightMapCompute, prng, ridgeSuffix), ridgeSuffix);
            ridge2Params = WrapOffset(ridgeNoise2.SetComputeValues(heightMapCompute, prng, detailSuffix), detailSuffix);
        }
    }

    public override void ReleaseBuffers()
    {
        base.ReleaseBuffers();
        craterSettings.ReleaseBuffers();
    }

}