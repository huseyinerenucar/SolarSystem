using System;

/// <summary>
/// Earth's clouds: a layer with a flat base whose thickness grows with its optical depth,
/// marched as a volume by AtmosphereScattering.hlsl.
///
/// The light is anchored to the two-stream result for a non-absorbing slab: a column of
/// optical depth tau and asymmetry g lit from zenith cosine mu0 reflects
/// (1 - g) tau / ((1 - g) tau + 2 mu0) and passes the rest, part of it as the direct beam
/// exp(-tau / mu0). tau = 10 gives 0.43 under a high Sun, a typical stratocumulus albedo.
/// Inside the volume each point emits a source chosen so that a ray straight down through
/// the whole column collects exactly that reflected radiance, and a ray straight up the
/// scattered light that gets through; partial paths (edges, wisps, a camera inside) get
/// their share. In two-stream terms the upward light falls linearly with optical depth
/// from the top, so the tops are bright and the bases dark.
/// The shader repeats these functions: change both together. Constants reach it as
/// globals from PlanetAtmosphere.
/// </summary>
public static class CloudLayer
{
    /// <summary>Altitude of the cloud base above sea level, km.</summary>
    public const double BaseAltitude = 1.5;
    /// <summary>Thickness in km of a column: Thinnest + PerOpticalDepth * optical depth.</summary>
    public const double Thinnest = 0.5, PerOpticalDepth = 0.18;
    /// <summary>Asymmetry of the droplets' phase function.</summary>
    public const double Anisotropy = 0.85;
    /// <summary>Optical depth of the thickest cloud the cover map can hold.</summary>
    public const double MaxOpticalDepth = 48.0;
    /// <summary>Altitude of the highest cloud top, km.</summary>
    public const double TopAltitude = BaseAltitude + Thinnest + PerOpticalDepth * MaxOpticalDepth;

    /// <summary>Optical depth of a cover map value in 0..1: squared, so thin cloud keeps resolution.</summary>
    public static double OpticalDepth(double stored) => stored * stored * MaxOpticalDepth;

    public static double Thickness(double opticalDepth) => Thinnest + PerOpticalDepth * opticalDepth;

    // Density over the height fraction x of a column (0 base, 1 top): a quick rise above
    // the flat base, a body, a long taper to the top. Its integral over 0..1 is ProfileArea.
    const double ProfileArea = 0.65;

    /// <summary>Density at height fraction x, as a multiple of the column's mean.</summary>
    public static double Profile(double x) =>
        x <= 0.0 || x >= 1.0 ? 0.0 : Math.Min(Math.Min(x / 0.1, 1.0), (1.0 - x) / 0.6) / ProfileArea;

    /// <summary>Share of the column's optical depth below height fraction x.</summary>
    public static double Below(double x)
    {
        x = Math.Clamp(x, 0.0, 1.0);
        double area = x < 0.1 ? x * x / 0.2
                    : x < 0.4 ? 0.05 + (x - 0.1)
                    : 0.35 + (0.36 - (1.0 - x) * (1.0 - x)) / 1.2;
        return area / ProfileArea;
    }

    public static double Reflectance(double opticalDepth, double mu0)
    {
        double a = (1.0 - Anisotropy) * opticalDepth;
        return a / (a + 2.0 * Math.Max(mu0, 0.05));
    }

    /// <summary>Share of a beam that crosses the column unscattered at zenith cosine mu.</summary>
    public static double DirectTransmittance(double opticalDepth, double mu) =>
        Math.Exp(-opticalDepth / Math.Max(mu, 0.03));

    /// <summary>Radiance of the sunlit side per unit of illuminance on a plane facing the Sun.</summary>
    public static double RadianceAbove(double opticalDepth, double mu0) =>
        Math.Max(mu0, 0.0) * Reflectance(opticalDepth, mu0) / Math.PI;

    /// <summary>Radiance of the underside: the scattered light that gets through.</summary>
    public static double RadianceBelow(double opticalDepth, double mu0) =>
        Math.Max(mu0, 0.0) * Math.Max(1.0 - Reflectance(opticalDepth, mu0) - DirectTransmittance(opticalDepth, mu0), 0.0) / Math.PI;

    /// <summary>Share of the sunlight, direct and scattered, that reaches the ground under the cloud.</summary>
    public static double GroundLight(double opticalDepth, double mu0) => 1.0 - Reflectance(opticalDepth, mu0);

    /// <summary>
    /// Source seen by rays going down into the cloud, at a point with the share `below`
    /// of the column's optical depth under it, per unit of illuminance on a plane facing
    /// the Sun. Integrated straight down through the column it gives RadianceAbove.
    /// </summary>
    public static double SourceDown(double opticalDepth, double mu0, double below)
    {
        double tau = Math.Max(opticalDepth, 1e-3);
        double norm = 1.0 - (1.0 - Math.Exp(-tau)) / tau;
        return RadianceAbove(tau, mu0) * below / norm;
    }

    /// <summary>
    /// Source seen by rays going up through the cloud: constant over the column, and
    /// integrated straight up through it gives RadianceBelow.
    /// </summary>
    public static double SourceUp(double opticalDepth, double mu0)
    {
        double tau = Math.Max(opticalDepth, 1e-3);
        return RadianceBelow(tau, mu0) / (1.0 - Math.Exp(-tau));
    }
}
