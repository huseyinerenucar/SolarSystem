using NUnit.Framework;

public class NightKeyTests
{
    [Test]
    public void DaylightExposureIsUnchanged()
    {
        Assert.AreEqual(0f, SunShadowCaster.NightKeyStops(15f), 1e-6f);
        Assert.AreEqual(0f, SunShadowCaster.NightKeyStops(3f), 1e-6f);
    }

    [Test]
    public void DarkSkyExposureIsAboutTwoAndAHalfStopsDarker()
    {
        // La = 0.216 * 2^-5 = 0.0068 cd/m^2, k = 0.0315: 0.175 of the daylight key 0.18.
        Assert.AreEqual(2.5f, SunShadowCaster.NightKeyStops(-5f), 0.1f);
    }

    [Test]
    public void KeyDarkensMonotonicallyTowardsNight()
    {
        float previous = 0f;
        for (float ev = 4f; ev >= -8f; ev -= 0.5f)
        {
            float stops = SunShadowCaster.NightKeyStops(ev);
            Assert.GreaterOrEqual(stops, previous - 1e-5f);
            previous = stops;
        }
        Assert.LessOrEqual(previous, 2.74f); // clamped at 0.15 of the daylight key
    }
}
