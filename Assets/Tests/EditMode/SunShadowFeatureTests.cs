using NUnit.Framework;
using UnityEngine;

public class SunShadowFeatureTests
{
    // The cascade sphere must hold every corner of the frustum slice it covers, and be no larger
    // than the sphere through the far corners (or the near and far corners) needs.
    [TestCase(0.1f, 25f, 60f, 16f / 9f)]
    [TestCase(25f, 100f, 60f, 16f / 9f)]
    [TestCase(100f, 350f, 60f, 16f / 9f)]
    [TestCase(350f, 1000f, 60f, 16f / 9f)]
    [TestCase(0.1f, 1000f, 90f, 1f)]
    [TestCase(10f, 12f, 30f, 2f)]
    public void SliceSphereEnclosesTheSlice(float near, float far, float fov, float aspect)
    {
        float tanV = Mathf.Tan(0.5f * fov * Mathf.Deg2Rad), tanH = tanV * aspect;
        Vector2 s = SunShadowFeature.SliceSphere(near, far, tanV * tanV + tanH * tanH);
        Vector3 centre = new Vector3(0, 0, s.x);
        float worst = 0;
        foreach (float z in new[] { near, far })
        foreach (float sx in new[] { -1f, 1f })
        foreach (float sy in new[] { -1f, 1f })
        {
            var corner = new Vector3(sx * tanH * z, sy * tanV * z, z);
            float d = Vector3.Distance(corner, centre);
            Assert.LessOrEqual(d, s.y * (1 + 1e-5f), $"corner {corner} outside the sphere");
            worst = Mathf.Max(worst, d);
        }
        // Tight: some corner lies on the sphere.
        Assert.AreEqual(s.y, worst, s.y * 1e-4f);
    }
}
