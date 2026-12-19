using System;

/// <summary>
/// Earth's clear-sky atmosphere: Rayleigh air, Mie aerosols and ozone, with the lookup
/// tables the SolarSystem/Atmosphere shader reads. Pure C#, lengths in kilometres of the
/// real Earth; the shader divides scene positions by the scene's scale, so a scaled
/// planet keeps the real optical depths and colours.
///
/// Method: Hillaire, "A Scalable and Production Ready Sky and Atmosphere Rendering
/// Technique" (EGSR 2020): a transmittance table in Bruneton's (r, mu) mapping, a
/// multiple-scattering table (the infinite series as a geometric sum of the second
/// order), and single scattering marched per pixel. Coefficients are the three-band
/// values of Bruneton and Neyret (2008) at 680, 550 and 440 nm, used as linear sRGB.
/// All radiances are per unit of solar illuminance: multiply by lux to get cd/m^2.
///
/// The shader (Includes/AtmosphereScattering.hlsl) repeats the table mappings, the
/// sample distribution and the march: change both together. The constants reach the
/// shader as globals from PlanetAtmosphere, so they live only here.
/// </summary>
public sealed class AtmosphereModel
{
    public const double GroundRadius = 6371.0;
    /// <summary>Top of the modelled air: the Karman line.</summary>
    public const double TopRadius = 6471.0;
    public const double RayleighScaleHeight = 8.0;
    public const double MieScaleHeight = 1.2;
    /// <summary>Ozone layer: a tent centred at 25 km, zero 15 km above and below.</summary>
    public const double OzoneCentre = 25.0, OzoneHalfWidth = 15.0;
    /// <summary>Scattering and absorption at sea level, per km, at 680, 550 and 440 nm.</summary>
    public static readonly Vector3D RayleighScattering = new(5.802e-3, 13.558e-3, 33.1e-3);
    public const double MieScattering = 3.996e-3, MieExtinction = 4.40e-3;
    public static readonly Vector3D OzoneAbsorption = new(0.650e-3, 1.881e-3, 0.085e-3);
    /// <summary>Asymmetry of the aerosol phase function (Cornette-Shanks).</summary>
    public const double MieAnisotropy = 0.8;
    /// <summary>Mean ground albedo seen by the multiple scattering.</summary>
    public const double GroundAlbedo = 0.3;
    /// <summary>Angular radius of the Sun, radians: softens the terminator.</summary>
    public const double SunAngularRadius = 0.004654;

    public const int TransmittanceWidth = 256, TransmittanceHeight = 64;
    public const int MultiScatteringSize = 32;
    public const int IrradianceSize = 64;

    /// <summary>RGBA float texels, row by row from v = 0.</summary>
    public readonly float[] Transmittance = new float[TransmittanceWidth * TransmittanceHeight * 4];
    public readonly float[] MultiScattering = new float[MultiScatteringSize * MultiScatteringSize * 4];
    public readonly float[] Irradiance = new float[IrradianceSize * 4];

    static readonly double TopHorizon = Math.Sqrt(TopRadius * TopRadius - GroundRadius * GroundRadius);

    public AtmosphereModel()
    {
        BuildTransmittance();
        BuildMultiScattering();
        BuildIrradiance();
    }

    // ---- Medium -------------------------------------------------------------------

    /// <summary>Scattering and extinction per km at an altitude in km.</summary>
    public static void Medium(double altitude, out Vector3D rayleigh, out double mie, out Vector3D extinction)
    {
        altitude = Math.Max(altitude, 0.0);
        double densityR = Math.Exp(-altitude / RayleighScaleHeight);
        double densityM = Math.Exp(-altitude / MieScaleHeight);
        double densityO = Math.Max(0.0, 1.0 - Math.Abs(altitude - OzoneCentre) / OzoneHalfWidth);
        rayleigh = RayleighScattering * densityR;
        mie = MieScattering * densityM;
        extinction = rayleigh + Uniform(MieExtinction * densityM) + OzoneAbsorption * densityO;
    }

    public static double RayleighPhase(double cosTheta) => 3.0 / (16.0 * Math.PI) * (1.0 + cosTheta * cosTheta);

    public static double MiePhase(double cosTheta)
    {
        const double g = MieAnisotropy;
        double k = 3.0 / (8.0 * Math.PI) * (1.0 - g * g) / (2.0 + g * g);
        return k * (1.0 + cosTheta * cosTheta) / Math.Pow(1.0 + g * g - 2.0 * g * cosTheta, 1.5);
    }

    /// <summary>
    /// Share of the solar disc above the horizon of the ground sphere, for a point at
    /// radius r and the cosine mu of the Sun's zenith angle there.
    /// </summary>
    public static double SunVisibility(double r, double mu)
    {
        double horizon = -Math.Sqrt(Math.Max(1.0 - GroundRadius * GroundRadius / (r * r), 0.0));
        return SmoothStep(-SunAngularRadius, SunAngularRadius, mu - horizon);
    }

    // ---- Tables -------------------------------------------------------------------

    // A table of n texels holds the values at x = 0 and x = 1 in its first and last texel.
    static double TexelCoordinate(double x, int n) => Math.Clamp(x, 0.0, 1.0) * (n - 1);

    /// <summary>
    /// Bruneton's mapping of (r, mu) for rays that reach the top: x from the distance to
    /// the top between its least (straight up) and greatest (along the horizon) value, y
    /// from the distance to the horizon. Rays below the horizon clamp to it.
    /// </summary>
    public static void TransmittanceCoordinates(double r, double mu, out double x, out double y)
    {
        r = Math.Clamp(r, GroundRadius, TopRadius);
        double rho = Math.Sqrt(Math.Max(r * r - GroundRadius * GroundRadius, 0.0));
        double d = Math.Max(-r * mu + Math.Sqrt(Math.Max(r * r * (mu * mu - 1.0) + TopRadius * TopRadius, 0.0)), 0.0);
        double dMin = TopRadius - r, dMax = rho + TopHorizon;
        x = Math.Clamp((d - dMin) / (dMax - dMin), 0.0, 1.0);
        y = rho / TopHorizon;
    }

    static void TransmittanceArguments(double x, double y, out double r, out double mu)
    {
        double rho = TopHorizon * y;
        r = Math.Sqrt(rho * rho + GroundRadius * GroundRadius);
        double dMin = TopRadius - r, dMax = rho + TopHorizon;
        double d = dMin + x * (dMax - dMin);
        mu = d <= 0.0 ? 1.0 : Math.Clamp((TopHorizon * TopHorizon - rho * rho - d * d) / (2.0 * r * d), -1.0, 1.0);
    }

    void BuildTransmittance()
    {
        const int steps = 40;
        for (int j = 0; j < TransmittanceHeight; j++)
        for (int i = 0; i < TransmittanceWidth; i++)
        {
            TransmittanceArguments(i / (TransmittanceWidth - 1.0), j / (TransmittanceHeight - 1.0), out double r, out double mu);
            // Distance to the top along (r, mu); the ray's lowest point is where s = 0.
            double sStart = r * mu;
            double d2 = Math.Max(r * r - sStart * sStart, 0.0);
            double sEnd = Math.Sqrt(Math.Max(TopRadius * TopRadius - d2, 0.0));
            Vector3D depth = Vector3D.zero;
            for (int k = 0; k < steps; k++)
            {
                Segment(sStart, sEnd, k, steps, out double s, out double ds);
                Medium(Math.Sqrt(d2 + s * s) - GroundRadius, out _, out _, out Vector3D extinction);
                depth += extinction * ds;
            }
            Store(Transmittance, (j * TransmittanceWidth + i) * 4, Exp(-depth));
        }
    }

    /// <summary>Transmittance from radius r to the top along a ray with zenith cosine mu.</summary>
    public Vector3D TransmittanceToTop(double r, double mu)
    {
        TransmittanceCoordinates(r, mu, out double x, out double y);
        return Bilinear(Transmittance, TransmittanceWidth, TransmittanceHeight,
                        TexelCoordinate(x, TransmittanceWidth), TexelCoordinate(y, TransmittanceHeight));
    }

    /// <summary>Sunlight reaching radius r, per unit above the atmosphere.</summary>
    public Vector3D Sunlight(double r, double mu) => TransmittanceToTop(r, mu) * SunVisibility(r, mu);

    void BuildMultiScattering()
    {
        const int steps = 20, sqrtDirections = 8;
        for (int j = 0; j < MultiScatteringSize; j++)
        for (int i = 0; i < MultiScatteringSize; i++)
        {
            double muSun = i / (MultiScatteringSize - 1.0) * 2.0 - 1.0;
            double r = GroundRadius + j / (MultiScatteringSize - 1.0) * (TopRadius - GroundRadius);
            r = Math.Clamp(r, GroundRadius + 1e-3, TopRadius - 1e-3);
            var origin = new Vector3D(0.0, r, 0.0);
            var sun = new Vector3D(Math.Sqrt(Math.Max(1.0 - muSun * muSun, 0.0)), muSun, 0.0);
            Vector3D second = Vector3D.zero, transfer = Vector3D.zero;
            for (int a = 0; a < sqrtDirections; a++)
            for (int b = 0; b < sqrtDirections; b++)
            {
                double azimuth = 2.0 * Math.PI * (a + 0.5) / sqrtDirections;
                double cosPolar = 1.0 - 2.0 * (b + 0.5) / sqrtDirections;
                double sinPolar = Math.Sqrt(Math.Max(1.0 - cosPolar * cosPolar, 0.0));
                var direction = new Vector3D(sinPolar * Math.Cos(azimuth), cosPolar, sinPolar * Math.Sin(azimuth));
                March(origin, direction, sun, steps, isotropic: true, out Vector3D radiance, out Vector3D scattered);
                second += radiance;
                transfer += scattered;
            }
            const double inverse = 1.0 / (sqrtDirections * sqrtDirections);
            second *= inverse;
            transfer *= inverse;
            // Every further order is the previous one times the transfer: a geometric series.
            var psi = new Vector3D(second.x / (1.0 - transfer.x), second.y / (1.0 - transfer.y), second.z / (1.0 - transfer.z));
            Store(MultiScattering, (j * MultiScatteringSize + i) * 4, psi);
        }
    }

    /// <summary>
    /// Radiance of second and higher orders that a unit of scattering coefficient emits in
    /// every direction at radius r, per unit of solar illuminance.
    /// </summary>
    public Vector3D MultipleScattering(double r, double muSun)
    {
        double y = (Math.Clamp(r, GroundRadius, TopRadius) - GroundRadius) / (TopRadius - GroundRadius);
        return Bilinear(MultiScattering, MultiScatteringSize, MultiScatteringSize,
                        TexelCoordinate(muSun * 0.5 + 0.5, MultiScatteringSize), TexelCoordinate(y, MultiScatteringSize));
    }

    void BuildIrradiance()
    {
        const int polar = 8, azimuths = 16, steps = 16;
        var origin = new Vector3D(0.0, GroundRadius + 1e-3, 0.0);
        for (int i = 0; i < IrradianceSize; i++)
        {
            double muSun = i / (IrradianceSize - 1.0) * 2.0 - 1.0;
            var sun = new Vector3D(Math.Sqrt(Math.Max(1.0 - muSun * muSun, 0.0)), muSun, 0.0);
            Vector3D sum = Vector3D.zero;
            for (int a = 0; a < polar; a++)
            for (int b = 0; b < azimuths; b++)
            {
                double cosPolar = (a + 0.5) / polar;
                double sinPolar = Math.Sqrt(1.0 - cosPolar * cosPolar);
                double azimuth = 2.0 * Math.PI * (b + 0.5) / azimuths;
                var direction = new Vector3D(sinPolar * Math.Cos(azimuth), cosPolar, sinPolar * Math.Sin(azimuth));
                sum += SkyRadiance(origin, direction, sun, steps) * cosPolar;
            }
            Store(Irradiance, i * 4, sum * (2.0 * Math.PI / (polar * azimuths)));
        }
    }

    /// <summary>
    /// Illuminance of level ground at sea level from the sky alone, per unit of solar
    /// illuminance above the atmosphere, for the cosine of the Sun's zenith angle.
    /// </summary>
    public Vector3D SkyIrradiance(double muSun) =>
        Bilinear(Irradiance, IrradianceSize, 1, TexelCoordinate(muSun * 0.5 + 0.5, IrradianceSize), 0.0);

    // ---- Rays ---------------------------------------------------------------------

    /// <summary>
    /// The part of a ray inside the atmosphere, as distances s along it from its closest
    /// point to the centre (so the radius at s is sqrt(d2 + s^2), free of the cancellation
    /// a far-away origin would bring). False when the ray misses the air.
    /// </summary>
    public static bool Interval(Vector3D origin, Vector3D direction, out Vector3D closest, out double d2,
                                out double sStart, out double sEnd, out bool hitsGround)
    {
        double along = Vector3D.Dot(origin, direction);
        closest = origin - direction * along;
        d2 = closest.sqrMagnitude;
        sStart = sEnd = 0.0;
        hitsGround = false;
        if (d2 >= TopRadius * TopRadius)
            return false;
        double sTop = Math.Sqrt(TopRadius * TopRadius - d2);
        sStart = Math.Max(along, -sTop);
        sEnd = sTop;
        if (d2 < GroundRadius * GroundRadius)
        {
            double sGround = -Math.Sqrt(GroundRadius * GroundRadius - d2);
            if (sStart < sGround)
            {
                sEnd = sGround;
                hitsGround = true;
            }
            else if (sStart < -sGround)
                return false; // under the ground
        }
        return sEnd > sStart;
    }

    /// <summary>
    /// Sample k of n on [sStart, sEnd]: uniform in sign(s) sqrt|s|, so the samples
    /// gather where the ray is lowest and the air densest.
    /// </summary>
    public static void Segment(double sStart, double sEnd, int k, int n, out double s, out double ds)
    {
        double gStart = Warp(sStart), gEnd = Warp(sEnd);
        double g0 = gStart + (gEnd - gStart) * k / n;
        double g1 = gStart + (gEnd - gStart) * (k + 1) / n;
        ds = Unwarp(g1) - Unwarp(g0);
        s = Unwarp(0.5 * (g0 + g1));
    }

    static double Warp(double s) => Math.Sign(s) * Math.Sqrt(Math.Abs(s));
    static double Unwarp(double g) => g * Math.Abs(g);

    /// <summary>
    /// Light scattered towards the origin along a ray, per unit of solar illuminance.
    /// Positions are relative to the planet's centre, in km; directions are unit vectors.
    /// </summary>
    public Vector3D SkyRadiance(Vector3D origin, Vector3D direction, Vector3D sun, int steps)
    {
        March(origin, direction, sun, steps, isotropic: false, out Vector3D radiance, out _);
        return radiance;
    }

    // isotropic: the table's own integral, with a uniform phase function, the ground's
    // bounce and no higher orders; it also returns the scattered share of a unit of
    // isotropic light (the transfer factor).
    void March(Vector3D origin, Vector3D direction, Vector3D sun, int steps, bool isotropic,
               out Vector3D radiance, out Vector3D scattered)
    {
        radiance = scattered = Vector3D.zero;
        if (!Interval(origin, direction, out Vector3D closest, out double d2, out double sStart, out double sEnd, out bool hitsGround))
            return;
        double cosTheta = Vector3D.Dot(direction, sun);
        double phaseR = isotropic ? 1.0 / (4.0 * Math.PI) : RayleighPhase(cosTheta);
        double phaseM = isotropic ? 1.0 / (4.0 * Math.PI) : MiePhase(cosTheta);
        double sunAlong = Vector3D.Dot(direction, sun), sunAcross = Vector3D.Dot(closest, sun);
        Vector3D through = Vector3D.one;
        for (int k = 0; k < steps; k++)
        {
            Segment(sStart, sEnd, k, steps, out double s, out double ds);
            double r = Math.Sqrt(d2 + s * s);
            double muSun = (sunAcross + sunAlong * s) / r;
            Medium(r - GroundRadius, out Vector3D rayleigh, out double mie, out Vector3D extinction);
            Vector3D scattering = rayleigh + Uniform(mie);
            Vector3D source = Vector3D.Scale(rayleigh * phaseR + Uniform(mie * phaseM), Sunlight(r, muSun));
            if (!isotropic)
                source += Vector3D.Scale(MultipleScattering(r, muSun), scattering);
            // The source is constant over the step; its transmittance is integrated exactly.
            Vector3D step = Exp(-extinction * ds);
            Vector3D weight = Vector3D.Scale(through, Divide(Vector3D.one - step, extinction));
            radiance += Vector3D.Scale(source, weight);
            scattered += Vector3D.Scale(scattering, weight);
            through = Vector3D.Scale(through, step);
        }
        if (isotropic && hitsGround)
        {
            double muSun = (sunAcross + sunAlong * sEnd) / GroundRadius;
            Vector3D ground = Sunlight(GroundRadius, muSun) * (Math.Max(muSun, 0.0) * GroundAlbedo / Math.PI);
            radiance += Vector3D.Scale(through, ground);
        }
    }

    /// <summary>
    /// Transmittance along a ray from its origin to the ground or out of the air, or to
    /// maxDistance (km) if that comes first, from the table. 1 when the ray misses the air.
    /// </summary>
    public Vector3D ViewTransmittance(Vector3D origin, Vector3D direction, double maxDistance = double.PositiveInfinity)
    {
        if (!Interval(origin, direction, out _, out double d2, out double sStart, out double sEnd, out _))
            return Vector3D.one;
        sEnd = Math.Min(sEnd, Vector3D.Dot(origin, direction) + maxDistance);
        return sEnd > sStart ? TransmittanceBetween(d2, sStart, sEnd) : Vector3D.one;
    }

    /// <summary>
    /// Transmittance between the points at a and b (a &lt; b) on a ray whose closest point to
    /// the centre is sqrt(d2) away, with no ground between them. The table holds paths to
    /// the top: outwards from s >= 0, and read backwards from s &lt;= 0.
    /// </summary>
    public Vector3D TransmittanceBetween(double d2, double a, double b)
    {
        if (a >= 0.0)
            return Ratio(Outward(d2, a), Outward(d2, b));
        if (b <= 0.0)
            return Ratio(Outward(d2, -b), Outward(d2, -a));
        Vector3D lowest = TransmittanceToTop(Math.Sqrt(d2), 0.0);
        return Vector3D.Scale(Ratio(lowest, Outward(d2, -a)), Ratio(lowest, Outward(d2, b)));
    }

    // To the top from the point |s| past the closest point, moving away from it.
    Vector3D Outward(double d2, double s)
    {
        double r = Math.Sqrt(d2 + s * s);
        return TransmittanceToTop(r, s / r);
    }

    static Vector3D Ratio(Vector3D a, Vector3D b) => new(Ratio(a.x, b.x), Ratio(a.y, b.y), Ratio(a.z, b.z));

    static double Ratio(double a, double b) => Math.Min(a / Math.Max(b, 1e-30), 1.0);

    // ---- Helpers ------------------------------------------------------------------

    static Vector3D Uniform(double v) => new(v, v, v);
    static Vector3D Exp(Vector3D v) => new(Math.Exp(v.x), Math.Exp(v.y), Math.Exp(v.z));
    static Vector3D Divide(Vector3D a, Vector3D b) => new(a.x / b.x, a.y / b.y, a.z / b.z);

    static double SmoothStep(double a, double b, double x)
    {
        double t = Math.Clamp((x - a) / (b - a), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    static void Store(float[] table, int index, Vector3D value)
    {
        table[index] = (float)value.x;
        table[index + 1] = (float)value.y;
        table[index + 2] = (float)value.z;
        table[index + 3] = 1f;
    }

    static Vector3D Bilinear(float[] table, int width, int height, double x, double y)
    {
        int x0 = Math.Min((int)x, width - 1), y0 = Math.Min((int)y, height - 1);
        int x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        double fx = x - x0, fy = y - y0;
        return Texel(table, y0 * width + x0) * ((1.0 - fx) * (1.0 - fy)) + Texel(table, y0 * width + x1) * (fx * (1.0 - fy))
             + Texel(table, y1 * width + x0) * ((1.0 - fx) * fy) + Texel(table, y1 * width + x1) * (fx * fy);
    }

    static Vector3D Texel(float[] table, int index) => new(table[index * 4], table[index * 4 + 1], table[index * 4 + 2]);
}
