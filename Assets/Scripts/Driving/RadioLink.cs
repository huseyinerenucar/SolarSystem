using Unity.Burst;
using Unity.Mathematics;

/// <summary>Quality of a radio link, worst first.</summary>
public enum LinkState
{
    /// <summary>The ground is in the way, or the antennas are too far apart.</summary>
    Lost,
    /// <summary>In sight, but the ground reaches into the first Fresnel zone.</summary>
    Weak,
    Good,
}

/// <summary>
/// Line of sight between two antennas over the terrain. The path is marched through the height
/// field in body axes, so the body's curvature (a 36 km Moon: the horizon is 350 m away from a
/// 1.7 m antenna) and its hills block it alike. A path whose clearance is under 0.6 of the first
/// Fresnel zone's radius is in sight but loses signal to diffraction: weak.
///
/// Simple on purpose (stage 3.3): no relays, power or data rates; those are stage 8.
/// </summary>
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
public static class RadioLink
{
    /// <summary>S band, about 2.2 GHz, in metres.</summary>
    public const double Wavelength = 0.136;
    /// <summary>Share of the first Fresnel zone that must be clear for an unweakened link.</summary>
    public const double ClearShare = 0.6;

    /// <summary>The link between two points in body axes, metres from the centre.</summary>
    public static LinkState Between(MoonHeightField field, double bodyRadius, double3 a, double3 b, double range)
    {
        if (field == null || math.distance(a, b) > range)
            return LinkState.Lost;
        double clear = Clearance(ref field.Function, ref a, ref b, bodyRadius, Wavelength);
        return clear <= 0 ? LinkState.Lost : clear < ClearShare ? LinkState.Weak : LinkState.Good;
    }

    /// <summary>
    /// Smallest clearance of the path above the ground, in first Fresnel zone radii; zero or
    /// less if the ground blocks it. Steps grow with the clearance: ground no steeper than
    /// about 60° cannot rise into the path within one step.
    /// </summary>
    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public static double Clearance(ref HeightFunction height, ref double3 a, ref double3 b, double bodyRadius, double wavelength)
    {
        double length = math.distance(a, b);
        double least = double.MaxValue;
        for (double s = 1; s < length - 1;)
        {
            double3 p = math.lerp(a, b, s / length);
            double r = math.length(p);
            double above = r - bodyRadius * (1.0 + height.Offset((float3)(p / r)));
            if (above <= 0)
                return above;
            least = math.min(least, above / math.sqrt(wavelength * s * (length - s) / length));
            s += math.max(2.0, 0.5 * above);
        }
        return least;
    }
}
