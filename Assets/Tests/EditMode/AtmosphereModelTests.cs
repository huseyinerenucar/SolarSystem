using System;
using NUnit.Framework;

public class AtmosphereModelTests
{
    const double Lux = 128000.0; // sunlight above the atmosphere
    const double Ground = AtmosphereModel.GroundRadius;

    AtmosphereModel model;

    [OneTimeSetUp]
    public void Build() => model = new AtmosphereModel();

    static double Luminance(Vector3D rgb) => 0.2126 * rgb.x + 0.7152 * rgb.y + 0.0722 * rgb.z;

    static Vector3D Direction(double elevationDegrees, double azimuthDegrees = 0.0)
    {
        double e = elevationDegrees * Math.PI / 180.0, a = azimuthDegrees * Math.PI / 180.0;
        return new Vector3D(Math.Cos(e) * Math.Cos(a), Math.Sin(e), Math.Cos(e) * Math.Sin(a));
    }

    static Vector3D SeaLevel => new(0.0, Ground + 0.002, 0.0);

    [Test]
    public void ZenithTransmittanceMatchesVerticalOpticalDepth()
    {
        // Rayleigh beta * H, aerosol extinction * H, ozone absorption * half width (a tent's area).
        Vector3D rayleigh = AtmosphereModel.RayleighScattering * AtmosphereModel.RayleighScaleHeight;
        double mie = AtmosphereModel.MieExtinction * AtmosphereModel.MieScaleHeight;
        Vector3D ozone = AtmosphereModel.OzoneAbsorption * AtmosphereModel.OzoneHalfWidth;
        Vector3D through = model.TransmittanceToTop(Ground, 1.0);
        Assert.AreEqual(Math.Exp(-(rayleigh.x + mie + ozone.x)), through.x, 0.01);
        Assert.AreEqual(Math.Exp(-(rayleigh.y + mie + ozone.y)), through.y, 0.01);
        Assert.AreEqual(Math.Exp(-(rayleigh.z + mie + ozone.z)), through.z, 0.01);
        // Clear air passes about 0.87 of the light of a Sun overhead.
        Assert.AreEqual(0.87, Luminance(through), 0.03);
    }

    [Test]
    public void LowSunIsRed()
    {
        Vector3D through = model.TransmittanceToTop(Ground, 0.0);
        Assert.Greater(through.x, through.y);
        Assert.Greater(through.y, through.z);
        Assert.That(through.x, Is.InRange(0.02, 0.4));
        Assert.Less(through.z, 1e-3);
    }

    [Test]
    public void DaytimeZenithIsBlueAndAsBrightAsARealClearSky()
    {
        Vector3D zenith = model.SkyRadiance(SeaLevel, Direction(90.0), Direction(60.0), 32);
        Assert.Greater(zenith.z, zenith.y);
        Assert.Greater(zenith.y, zenith.x);
        // Measured clear-sky zenith luminance with the Sun 60 degrees up is a few thousand cd/m^2.
        Assert.That(Luminance(zenith) * Lux, Is.InRange(1500.0, 8000.0));
    }

    [Test]
    public void SkyLightsLevelGroundWithAboutATenthOfSunlight()
    {
        // Diffuse horizontal illuminance under a clear sky and a high Sun: 10-20 klx.
        double sky = Luminance(model.SkyIrradiance(1.0)) * Lux;
        Assert.That(sky, Is.InRange(8000.0, 25000.0));
        Assert.Less(Luminance(model.SkyIrradiance(-0.5)) * Lux, 1.0);
    }

    [Test]
    public void SunsetHorizonIsRedUnderABlueZenith()
    {
        Vector3D sun = Direction(1.0);
        Vector3D horizon = model.SkyRadiance(SeaLevel, Direction(1.0, 8.0), sun, 48);
        Vector3D zenith = model.SkyRadiance(SeaLevel, Direction(90.0), sun, 48);
        Assert.Greater(horizon.x, horizon.z);
        Assert.Greater(zenith.z, zenith.x);
        Assert.Greater(Luminance(horizon), Luminance(zenith));
    }

    [Test]
    public void NightSideIsDark()
    {
        Vector3D night = model.SkyRadiance(SeaLevel, Direction(45.0), Direction(-30.0), 32);
        Assert.Less(Luminance(night) * Lux, 1e-3);
    }

    [Test]
    public void ViewTransmittanceMatchesDirectIntegration()
    {
        // Down to the ground from orbit, through the limb from far away, and up, down and
        // level from inside.
        var cases = new (Vector3D origin, Vector3D direction)[]
        {
            (new Vector3D(0.0, Ground + 400.0, 0.0), Direction(-70.0)),
            (new Vector3D(-384000.0, Ground + 20.0, 0.0), new Vector3D(1.0, 0.0, 0.0)),
            (new Vector3D(-384000.0, Ground + 2.0, 0.0), new Vector3D(1.0, 0.0, 0.0)),
            (new Vector3D(0.0, Ground + 10.0, 0.0), Direction(30.0)),
            (new Vector3D(0.0, Ground + 10.0, 0.0), Direction(-20.0)),
            (new Vector3D(0.0, Ground + 10.0, 0.0), Direction(-1.0)),
        };
        foreach (var (origin, direction) in cases)
        {
            Assert.IsTrue(AtmosphereModel.Interval(origin, direction, out _, out double d2, out double sStart, out double sEnd, out _));
            const int steps = 4000;
            Vector3D depth = Vector3D.zero;
            for (int k = 0; k < steps; k++)
            {
                double s = sStart + (sEnd - sStart) * (k + 0.5) / steps;
                AtmosphereModel.Medium(Math.Sqrt(d2 + s * s) - Ground, out _, out _, out Vector3D extinction);
                depth += extinction * ((sEnd - sStart) / steps);
            }
            Vector3D through = model.ViewTransmittance(origin, direction);
            string label = $"{origin} {direction}";
            Assert.AreEqual(Math.Exp(-depth.x), through.x, 0.02, label);
            Assert.AreEqual(Math.Exp(-depth.y), through.y, 0.02, label);
            Assert.AreEqual(Math.Exp(-depth.z), through.z, 0.02, label);
        }
    }

    [Test]
    public void TransmittanceToAnObjectInTheAirMatchesDirectIntegration()
    {
        // A mountain top 300 km away seen level from 5 km up, something 40 km below an
        // orbiting camera, and a craft past the ray's lowest point seen from outside.
        var cases = new (Vector3D origin, Vector3D direction, double distance)[]
        {
            (new Vector3D(0.0, Ground + 5.0, 0.0), Direction(-0.5), 300.0),
            (new Vector3D(0.0, Ground + 400.0, 0.0), Direction(-80.0), 370.0),
            (new Vector3D(-3000.0, Ground + 8.0, 0.0), new Vector3D(1.0, 0.0, 0.0), 3200.0),
        };
        foreach (var (origin, direction, distance) in cases)
        {
            Assert.IsTrue(AtmosphereModel.Interval(origin, direction, out _, out double d2, out double sStart, out double sEnd, out _));
            sEnd = Math.Min(sEnd, Vector3D.Dot(origin, direction) + distance);
            const int steps = 4000;
            Vector3D depth = Vector3D.zero;
            for (int k = 0; k < steps; k++)
            {
                double s = sStart + (sEnd - sStart) * (k + 0.5) / steps;
                AtmosphereModel.Medium(Math.Sqrt(d2 + s * s) - Ground, out _, out _, out Vector3D extinction);
                depth += extinction * ((sEnd - sStart) / steps);
            }
            Vector3D through = model.ViewTransmittance(origin, direction, distance);
            Vector3D whole = model.ViewTransmittance(origin, direction);
            string label = $"{origin} {direction} {distance}";
            Assert.AreEqual(Math.Exp(-depth.y), through.y, 0.02, label);
            Assert.AreEqual(Math.Exp(-depth.z), through.z, 0.02, label);
            Assert.Greater(through.z, whole.z, label);
        }
    }

    [Test]
    public void RaysThatMissTheAirAreClear()
    {
        var origin = new Vector3D(-384000.0, AtmosphereModel.TopRadius + 1.0, 0.0);
        var direction = new Vector3D(1.0, 0.0, 0.0);
        Assert.AreEqual(1.0, model.ViewTransmittance(origin, direction).z);
        Assert.AreEqual(0.0, Luminance(model.SkyRadiance(origin, direction, Direction(60.0), 16)));
    }

    [Test]
    public void EarthFromSpaceHasABlueHazeBrightestAtTheLimb()
    {
        // Sun behind the viewer. The air alone, over a black ground.
        var sun = new Vector3D(-1.0, 0.0, 0.0);
        var direction = new Vector3D(1.0, 0.0, 0.0);
        Vector3D centre = model.SkyRadiance(new Vector3D(-384000.0, 0.0, 0.0), direction, sun, 32);
        Vector3D limb = model.SkyRadiance(new Vector3D(-384000.0, Ground + 5.0, 0.0), direction, sun, 64);
        Assert.Greater(centre.z, 2.0 * centre.x);
        Assert.Greater(Luminance(limb), Luminance(centre));
        // The air adds a few percent of albedo at the disc's centre (Rayleigh's share of Earth's 0.3).
        Assert.That(Luminance(centre) * Math.PI, Is.InRange(0.02, 0.15));
    }

    [Test]
    public void TwoThirdsOfTheSamplesDoFromOutsideDownToTheGround()
    {
        // The shader marches these rays with 16 samples instead of 24.
        foreach (double sunElevation in new[] { 70.0, 25.0, 4.0 })
        foreach (double viewElevation in new[] { -90.0, -60.0, -45.0 })
        {
            Vector3D sun = Direction(sunElevation, 30.0);
            var origin = new Vector3D(0.0, Ground + 1900.0, 0.0);
            Vector3D direction = Direction(viewElevation);
            Assert.IsTrue(AtmosphereModel.Interval(origin, direction, out _, out _, out _, out _, out bool hitsGround));
            Assert.IsTrue(hitsGround);
            double coarse = Luminance(model.SkyRadiance(origin, direction, sun, 16));
            double fine = Luminance(model.SkyRadiance(origin, direction, sun, 512));
            Assert.AreEqual(fine, coarse, 0.05 * fine, $"sun {sunElevation} view {viewElevation}");
        }
    }

    [Test]
    public void MarchConvergesWithTheShaderSampleCount()
    {
        Vector3D sun = Direction(40.0, 30.0);
        var cases = new (Vector3D origin, Vector3D direction)[]
        {
            (SeaLevel, Direction(5.0)),
            (new Vector3D(0.0, Ground + 400.0, 0.0), Direction(-60.0)),
            (new Vector3D(-20000.0, Ground + 10.0, 0.0), new Vector3D(1.0, 0.0, 0.0)),
        };
        foreach (var (origin, direction) in cases)
        {
            double coarse = Luminance(model.SkyRadiance(origin, direction, sun, 24));
            double fine = Luminance(model.SkyRadiance(origin, direction, sun, 512));
            Assert.AreEqual(fine, coarse, 0.08 * fine, $"{origin} {direction}");
        }
    }
}
