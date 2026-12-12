using UnityEngine;

/// <summary>
/// Lunar surface reflectance, the same model as the "SolarSystem/Lunar Regolith" shader
/// (Assets/Graphics/Shaders/Moon.shader). Keep the constants in step with its defaults.
///
/// Lunar-Lambert function (McEwen 1991) with the lunar L(g) polynomial used by USGS ISIS,
/// times a phase function: Hapke-style opposition surge (B0 = 1, h = 0.07) and
/// exp(-0.5 g), which together follow the integrated lunar phase curve.
/// </summary>
public static class LunarPhotometry
{
    /// <summary>Mean normal albedo of the surface, close to the Moon's geometric albedo.</summary>
    public const float MeanAlbedo = 0.12f;

    const float OppositionAmplitude = 1f;
    const float OppositionWidth = 0.07f;
    const float PhaseDecay = 0.5f;

    /// <summary>
    /// Reflectance relative to a Lambert surface of the same albedo lit at normal
    /// incidence. mu0 and mu are the cosines of incidence and emission, phase in radians.
    /// </summary>
    public static float RadianceFactor(float mu0, float mu, float phase)
    {
        if (mu0 <= 0f)
            return 0f;
        mu = Mathf.Max(mu, 0f);
        float g = phase * Mathf.Rad2Deg;
        float l = Mathf.Clamp01(1f + g * (-0.019f + g * (2.42e-4f - g * 1.46e-6f)));
        float lommelSeeliger = 2f * mu0 / Mathf.Max(mu0 + mu, 1e-4f);
        float surge = 1f + OppositionAmplitude / (1f + Mathf.Tan(phase * 0.5f) / OppositionWidth);
        float phaseFunction = surge / (1f + OppositionAmplitude) * Mathf.Exp(-PhaseDecay * phase);
        return phaseFunction * (l * lommelSeeliger + (1f - l) * mu0);
    }
}

/// <summary>
/// Sunlight reflected by the Earth onto the Moon. The Earth is treated as a Lambert
/// sphere of geometric albedo 0.367: at full phase it gives p * E * (R / d)^2, about
/// 13 lux at the Moon's distance (full Earth is some 50 times brighter than the full
/// Moon seen from Earth), scaled by the Lambert phase function for other phases.
/// Earthshine is slightly bluer than sunlight.
/// </summary>
public static class Earthshine
{
    public const float EarthGeometricAlbedo = 0.367f;

    /// <summary>Colour relative to sunlight, linear RGB with unit luminance.</summary>
    public static readonly Color Tint = new(0.935f, 1.007f, 1.121f);

    /// <summary>Brightness of a Lambert sphere at phase angle alpha (radians), 1 at full phase.</summary>
    public static float LambertPhase(float alpha)
    {
        alpha = Mathf.Clamp(alpha, 0f, Mathf.PI);
        return (Mathf.Sin(alpha) + (Mathf.PI - alpha) * Mathf.Cos(alpha)) / Mathf.PI;
    }

    /// <summary>
    /// Illuminance from the Earth, lux. phaseAngle is the Sun-Earth-observer angle in
    /// radians: 0 when the whole lit side faces the observer.
    /// </summary>
    public static float Illuminance(float sunIlluminance, float earthRadius, float distance, float phaseAngle)
    {
        float ratio = earthRadius / Mathf.Max(distance, earthRadius);
        return EarthGeometricAlbedo * sunIlluminance * ratio * ratio * LambertPhase(phaseAngle);
    }
}

/// <summary>
/// Moonlight on the Earth. Full Moon: p * E * (R / d)^2 with the lunar geometric albedo
/// 0.12, about 0.3 lux at the mean distance (measured 0.1-0.3 lux). Other phases follow
/// the observed lunar phase curve in magnitudes, 0.026 |a| + 4e-9 a^4 with a in degrees
/// (Allen's Astrophysical Quantities): a quarter Moon gives about a tenth of full.
/// On a moonless night starlight and airglow still give about 0.002 lux.
/// </summary>
public static class Moonlight
{
    public const float MoonGeometricAlbedo = 0.12f;
    public const float NightSkyIlluminance = 0.002f;

    /// <summary>Brightness of the Moon at phase angle alpha (radians), 1 at full phase.</summary>
    public static float Phase(float alpha)
    {
        float a = Mathf.Clamp(alpha, 0f, Mathf.PI) * Mathf.Rad2Deg;
        return Mathf.Pow(10f, -0.4f * (0.026f * a + 4e-9f * a * a * a * a));
    }

    /// <summary>
    /// Illuminance from the Moon, lux. phaseAngle is the Sun-Moon-observer angle in
    /// radians: 0 at full Moon.
    /// </summary>
    public static float Illuminance(float sunIlluminance, float moonRadius, float distance, float phaseAngle)
    {
        float ratio = moonRadius / Mathf.Max(distance, moonRadius);
        return MoonGeometricAlbedo * sunIlluminance * ratio * ratio * Phase(phaseAngle);
    }
}
