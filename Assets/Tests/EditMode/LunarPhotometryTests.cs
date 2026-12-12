using NUnit.Framework;
using UnityEngine;

public class LunarPhotometryTests
{
    [Test]
    public void NormalIncidenceAndViewAtZeroPhaseIsOne()
    {
        Assert.AreEqual(1f, LunarPhotometry.RadianceFactor(1f, 1f, 0f), 1e-4f);
    }

    [Test]
    public void BrightnessFallsWithPhaseAngle()
    {
        float previous = float.MaxValue;
        for (int degrees = 0; degrees <= 150; degrees += 10)
        {
            float phase = degrees * Mathf.Deg2Rad;
            // Sun overhead, viewer tilted by the phase angle.
            float value = LunarPhotometry.RadianceFactor(1f, Mathf.Cos(phase), phase);
            Assert.Less(value, previous, $"phase {degrees}");
            previous = value;
        }
    }

    [Test]
    public void PhaseFunctionMatchesIntegratedLunarPhaseCurve()
    {
        // At quadrature the integrated Moon is about 2.6 mag fainter than full Moon. A
        // Lommel-Seeliger sphere alone loses a factor 0.377 at 90 degrees, so the
        // remaining phase function should be about 10^(-0.4 * 2.6) / 0.377 = 0.24.
        float phase = 90f * Mathf.Deg2Rad;
        float lommelSeeligerOnly = LunarPhotometry.RadianceFactor(0.5f, 0.5f, phase) / (2f * 0.5f / 1f);
        float l = 1f + 90f * (-0.019f + 90f * (2.42e-4f - 90f * 1.46e-6f));
        float phaseFunction = lommelSeeligerOnly / (l + (1f - l) * 0.5f);
        Assert.AreEqual(0.24f, phaseFunction, 0.03f);
    }

    [Test]
    public void SunBelowHorizonGivesNoLight()
    {
        Assert.AreEqual(0f, LunarPhotometry.RadianceFactor(-0.1f, 1f, 1f));
    }

    [Test]
    public void FullEarthLightsTheMoonWithAboutThirteenLux()
    {
        // Full Earth seen from the Moon: 0.367 * 128 klx * (6371 / 384400)^2 = 12.9 lux,
        // in line with measured earthshine of order 10 lux.
        float lux = Earthshine.Illuminance(128000f, 6371f, 384400f, 0f);
        Assert.AreEqual(12.9f, lux, 0.2f);
    }

    [Test]
    public void EarthshineFollowsTheLambertPhaseCurve()
    {
        Assert.AreEqual(1f, Earthshine.LambertPhase(0f), 1e-5f);
        Assert.AreEqual(1f / Mathf.PI, Earthshine.LambertPhase(Mathf.PI / 2f), 1e-5f);
        Assert.AreEqual(0f, Earthshine.LambertPhase(Mathf.PI), 1e-5f);
        // Scale invariance: the same ratio of radius to distance gives the same light.
        Assert.AreEqual(Earthshine.Illuminance(1f, 1f, 60f, 1f), Earthshine.Illuminance(1f, 20f, 1200f, 1f), 1e-7f);
    }

    [Test]
    public void EarthshineTintHasUnitLuminance()
    {
        Color t = Earthshine.Tint;
        Assert.AreEqual(1f, 0.2126f * t.r + 0.7152f * t.g + 0.0722f * t.b, 0.01f);
        Assert.Greater(t.b, t.r);
    }
    [Test]
    public void FullMoonLightsTheEarthWithAboutAThirdOfALux()
    {
        // 0.12 * 128 klx * (1737.4 / 384400)^2 = 0.31 lux; measured full moonlight is 0.1-0.3 lux.
        float lux = Moonlight.Illuminance(128000f, 1737.4f, 384400f, 0f);
        Assert.AreEqual(0.31f, lux, 0.02f);
    }

    [Test]
    public void QuarterMoonGivesAboutATenthOfFullMoonlight()
    {
        Assert.AreEqual(1f, Moonlight.Phase(0f), 1e-5f);
        // 0.026 * 90 + 4e-9 * 90^4 = 2.60 magnitudes: 0.091 of full.
        Assert.AreEqual(0.091f, Moonlight.Phase(Mathf.PI / 2f), 0.003f);
        Assert.Less(Moonlight.Phase(2.8f), 0.005f);
    }

    [Test]
    public void RocksAreBrighterThanMatureHighlandSoil()
    {
        float fresh = LunarPhotometry.RockAlbedo(0f);
        float weathered = LunarPhotometry.RockAlbedo(1f);
        Assert.Greater(weathered, LunarPhotometry.HighlandAlbedo);
        Assert.Greater(fresh, weathered);
        Assert.That(fresh / LunarPhotometry.HighlandAlbedo, Is.InRange(1.5f, 2.1f));
        Assert.AreEqual(LunarPhotometry.FreshTintLoss, LunarPhotometry.RockTintLoss(0f), 1e-6f);
        Assert.AreEqual(0f, LunarPhotometry.RockTintLoss(1f), 1e-6f);
    }

    [Test]
    public void MareRocksKeepTheirContrastWithTheDarkerGround()
    {
        Assert.AreEqual(1f, LunarPhotometry.MareWeight(0.1f, 0.5f, 0.08f), 1e-6f);
        Assert.AreEqual(0f, LunarPhotometry.MareWeight(0.9f, 0.5f, 0.08f), 1e-6f);
        Assert.AreEqual(0.5f, LunarPhotometry.MareWeight(0.5f, 0.5f, 0.08f), 1e-6f);

        Assert.AreEqual(1f, LunarPhotometry.RockGroundScale(0f), 1e-6f);
        float mareRock = LunarPhotometry.RockAlbedo(1f) * LunarPhotometry.RockGroundScale(1f);
        Assert.AreEqual(LunarPhotometry.RockAlbedo(1f) / LunarPhotometry.HighlandAlbedo,
            mareRock / LunarPhotometry.MareAlbedo, 1e-5f);
        Assert.Greater(mareRock, LunarPhotometry.MareAlbedo);
        Assert.Less(mareRock, LunarPhotometry.HighlandAlbedo);
    }
}
