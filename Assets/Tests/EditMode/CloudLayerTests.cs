using NUnit.Framework;

public class CloudLayerTests
{
    [Test]
    public void StratocumulusReflectsAboutFortyPercent()
    {
        // Optical depth 10 under a high Sun: the textbook two-stream albedo 1.5 / 3.5.
        Assert.AreEqual(0.43, CloudLayer.Reflectance(10.0, 1.0), 0.01);
        // Deep convection is nearly white, cirrus nearly clear.
        Assert.Greater(CloudLayer.Reflectance(CloudLayer.MaxOpticalDepth, 1.0), 0.75);
        Assert.Less(CloudLayer.Reflectance(0.3, 1.0), 0.03);
    }

    [Test]
    public void ReflectanceGrowsWithDepthAndWithALowerSun()
    {
        double previous = -1.0;
        for (double depth = 0.0; depth <= 48.0; depth += 0.5)
        {
            double reflectance = CloudLayer.Reflectance(depth, 0.7);
            Assert.Greater(reflectance, previous);
            Assert.Less(reflectance, 1.0);
            previous = reflectance;
        }
        Assert.Greater(CloudLayer.Reflectance(10.0, 0.3), CloudLayer.Reflectance(10.0, 1.0));
    }

    [Test]
    public void NoLightIsLostOrMade()
    {
        foreach (double depth in new[] { 0.0, 0.5, 4.0, 20.0, 48.0 })
        foreach (double mu0 in new[] { 0.1, 0.5, 1.0 })
        {
            double up = CloudLayer.RadianceAbove(depth, mu0) * System.Math.PI;
            double down = CloudLayer.RadianceBelow(depth, mu0) * System.Math.PI;
            double direct = mu0 * CloudLayer.DirectTransmittance(depth, mu0);
            Assert.LessOrEqual(up + down + direct, mu0 + 1e-9, $"depth {depth} mu0 {mu0}");
            Assert.GreaterOrEqual(down, 0.0);
        }
        Assert.AreEqual(1.0, CloudLayer.GroundLight(0.0, 0.8));
        Assert.AreEqual(0.0, CloudLayer.RadianceAbove(0.0, 0.8));
    }

    [Test]
    public void DensityProfileHoldsTheWholeColumn()
    {
        const int n = 20000;
        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            double x = (i + 0.5) / n;
            sum += CloudLayer.Profile(x) / n;
            Assert.AreEqual(sum, CloudLayer.Below(x + 0.5 / n), 1e-3, $"x {x}");
        }
        Assert.AreEqual(1.0, sum, 1e-3);
        Assert.AreEqual(0.0, CloudLayer.Profile(0.0));
        Assert.AreEqual(0.0, CloudLayer.Profile(1.0));
    }

    [Test]
    public void MarchingAColumnGivesTheTwoStreamRadiance()
    {
        // The shader's march, straight down from above and straight up from below.
        foreach (double tau in new[] { 0.2, 2.0, 10.0, 48.0 })
        foreach (double mu0 in new[] { 0.2, 0.7, 1.0 })
        {
            const int n = 4000;
            double down = 0.0, up = 0.0, throughDown = 1.0, throughUp = 1.0;
            for (int i = 0; i < n; i++)
            {
                double xDown = 1.0 - (i + 0.5) / n, xUp = (i + 0.5) / n;
                double stepDown = System.Math.Exp(-tau * CloudLayer.Profile(xDown) / n);
                down += throughDown * (1.0 - stepDown) * CloudLayer.SourceDown(tau, mu0, CloudLayer.Below(xDown));
                throughDown *= stepDown;
                double stepUp = System.Math.Exp(-tau * CloudLayer.Profile(xUp) / n);
                up += throughUp * (1.0 - stepUp) * CloudLayer.SourceUp(tau, mu0);
                throughUp *= stepUp;
            }
            string label = $"tau {tau} mu0 {mu0}";
            Assert.AreEqual(CloudLayer.RadianceAbove(tau, mu0), down, 0.01 * CloudLayer.RadianceAbove(tau, mu0) + 1e-6, label);
            Assert.AreEqual(CloudLayer.RadianceBelow(tau, mu0), up, 0.01 * CloudLayer.RadianceBelow(tau, mu0) + 1e-6, label);
            Assert.AreEqual(System.Math.Exp(-tau), throughDown, 1e-3, label);
        }
    }

    [Test]
    public void ThickCloudsAreTallAndStayUnderTheStratosphere()
    {
        Assert.AreEqual(CloudLayer.Thinnest, CloudLayer.Thickness(0.0));
        Assert.That(CloudLayer.Thickness(10.0), Is.InRange(1.5, 3.5));
        Assert.That(CloudLayer.TopAltitude, Is.InRange(8.0, 13.0));
    }

    [Test]
    public void CoverMapKeepsThinCloudResolution()
    {
        Assert.AreEqual(0.0, CloudLayer.OpticalDepth(0.0));
        Assert.AreEqual(CloudLayer.MaxOpticalDepth, CloudLayer.OpticalDepth(1.0));
        Assert.Less(CloudLayer.OpticalDepth(0.25), 4.0);
    }
}
