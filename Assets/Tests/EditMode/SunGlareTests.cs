using NUnit.Framework;
using UnityEngine;

public class SunGlareTests
{
    [Test]
    public void VeilFollowsSevenOverThetaSquaredBetweenFiveAndFifteenDegrees()
    {
        // CIE 146:2002 for a 30 year old eye with average pigmentation.
        foreach (float theta in new[] { 5f, 10f, 15f })
        {
            float veil = SunGlare.VeilPerLux(theta, 30f, 0.5f);
            Assert.AreEqual(7f / (theta * theta), veil, 0.2f * 7f / (theta * theta), $"theta {theta}");
        }
    }

    [Test]
    public void VeilFallsWithAngle()
    {
        float previous = float.MaxValue;
        for (float theta = 0.5f; theta <= 100f; theta += 0.5f)
        {
            float veil = SunGlare.VeilPerLux(theta, 30f, 0.5f);
            Assert.Less(veil, previous);
            previous = veil;
        }
    }

    [Test]
    public void FadeGoesSmoothlyFromOneToZero()
    {
        Assert.AreEqual(1f, SunGlare.Fade(30f, 60f, 100f), 1e-6f);
        Assert.AreEqual(0.5f, SunGlare.Fade(80f, 60f, 100f), 1e-6f);
        Assert.AreEqual(0f, SunGlare.Fade(100f, 60f, 100f), 1e-6f);
    }
}
