using NUnit.Framework;

public class Vector3DTests
{
    [Test]
    public void CrossFollowsUnityHandedness()
    {
        var result = Vector3D.Cross(Vector3D.right, Vector3D.up);
        Assert.AreEqual(Vector3D.forward, result);
    }

    [Test]
    public void NormalizedHasUnitLength()
    {
        var v = new Vector3D(3, -4, 12).normalized;
        Assert.AreEqual(1.0, v.magnitude, 1e-12);
    }

    [Test]
    public void RelativePositionKeepsMetrePrecisionFarFromOrigin()
    {
        // The Moon sits about 3e9 m from the simulation origin; float spacing there is 256 m.
        var moonCentre = new Vector3D(3.0e9, 1.0e3, -2.0e9);
        var rover = moonCentre + new Vector3D(36196.25, 0.5, -0.125);

        var local = (rover - moonCentre).ToVector3();

        Assert.AreEqual(36196.25f, local.x, 1e-3f);
        Assert.AreEqual(0.5f, local.y, 1e-6f);
        Assert.AreEqual(-0.125f, local.z, 1e-6f);
    }
}
