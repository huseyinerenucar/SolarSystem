using NUnit.Framework;
using UnityEngine;

public class ReferenceFrameTests
{
    // A body-fixed frame without a CelestialBody: only the fields matter for the maths.
    static ReferenceFrame Frame(Vector3D centre, QuaternionD rotation, Vector3D anchor, Vector3D velocity, Vector3D omega) => new()
    {
        centre = centre,
        rotation = rotation,
        anchor = anchor,
        velocity = velocity,
        angularVelocity = omega,
    };

    static void AssertClose(Vector3D expected, Vector3D actual, double tolerance)
    {
        Assert.That((expected - actual).magnitude, Is.LessThan(tolerance), $"expected {expected}, got {actual}");
    }

    [Test]
    public void QuaternionD_MatchesUnityRotation()
    {
        Quaternion q = Quaternion.Euler(30, 70, -20);
        var v = new Vector3(1, 2, 3);
        Vector3D rotated = new QuaternionD(q) * new Vector3D(v);
        AssertClose(new Vector3D(q * v), rotated, 1e-5);
        AssertClose(new Vector3D(v), new QuaternionD(q).inverse * rotated, 1e-12);
    }

    [Test]
    public void FromToRotation_TurnsOneDirectionIntoTheOther()
    {
        var a = new Vector3D(1, 2, -0.5);
        var b = new Vector3D(-3, 0.2, 1);
        AssertClose(b.normalized, QuaternionD.FromToRotation(a, b) * a.normalized, 1e-12);
        AssertClose(-a.normalized, QuaternionD.FromToRotation(a, -a) * a.normalized, 1e-12);
    }

    [Test]
    public void AngularVelocity_RecoversRate()
    {
        var axis = new Vector3D(0.3, 1, -0.2).normalized;
        QuaternionD from = new(Quaternion.Euler(10, 20, 30));
        QuaternionD to = QuaternionD.AngleAxis(1.8e-5 * 0.02, axis) * from;
        AssertClose(axis * 1.8e-5, QuaternionD.AngularVelocity(from, to, 0.02), 1e-12);
    }

    [Test]
    public void Positions_RoundTripAtMoonDistanceToMillimetres()
    {
        // The Moon about 3e9 m from the world origin, scene origin on its surface.
        var frame = Frame(new Vector3D(2.9e9, 1.1e8, -3.3e8), new QuaternionD(Quaternion.Euler(12, 250, 4)),
                          new Vector3D(0, 36000, 0), Vector3D.zero, Vector3D.zero);
        var p = new Vector3D(812.25, -3.5, 410.125);
        AssertClose(p, frame.WorldToScene(frame.SceneToWorld(p)), 1e-3);
        // The body centre is at minus the anchor.
        AssertClose(-frame.anchor, frame.WorldToScene(frame.centre), 1e-6);
    }

    [Test]
    public void Velocities_RoundTripAndIncludeSpin()
    {
        var omega = new Vector3D(0, 1.8e-5, 0);
        var frame = Frame(new Vector3D(1e9, 0, 0), QuaternionD.identity, new Vector3D(36000, 0, 0),
                          new Vector3D(0, 0, 4200), omega);
        // A point resting on the equator moves with the body plus omega x r (0.65 m/s).
        Vector3D world = frame.SceneToWorldVelocity(Vector3D.zero, Vector3D.zero);
        AssertClose(new Vector3D(0, 0, 4200) + Vector3D.Cross(omega, new Vector3D(36000, 0, 0)), world, 1e-9);
        Assert.That(Vector3D.Cross(omega, new Vector3D(36000, 0, 0)).magnitude, Is.EqualTo(0.648).Within(1e-3));

        var p = new Vector3D(5, 1, -2);
        var v = new Vector3D(3, 0, 1);
        Vector3D w = frame.SceneToWorld(p);
        AssertClose(v, frame.WorldToSceneVelocity(w, frame.SceneToWorldVelocity(p, v)), 1e-9);
    }

    [Test]
    public void SceneAcceleration_IsGravityTowardCentreOnTheSurface()
    {
        // Surface gravity 1.62 at 36 km; the frame body free-falls at a, the point feels gravity + a.
        var a = new Vector3D(0.003, 0, -0.001);
        var frame = Frame(Vector3D.zero, new QuaternionD(Quaternion.Euler(0, 90, 0)), new Vector3D(0, 36000, 0),
                          Vector3D.zero, Vector3D.zero);
        frame.acceleration = a;
        Vector3D down = frame.SceneToWorldDirection(new Vector3D(0, -1, 0));
        Vector3D scene = frame.SceneAcceleration(Vector3D.zero, Vector3D.zero, down * 1.62 + a);
        AssertClose(new Vector3D(0, -1.62, 0), scene, 1e-12);
    }

    [Test]
    public void SceneAcceleration_AddsCoriolis()
    {
        var omega = new Vector3D(0, 1e-3, 0);
        var frame = Frame(Vector3D.zero, QuaternionD.identity, Vector3D.zero, Vector3D.zero, omega);
        var v = new Vector3D(10, 0, 0);
        Vector3D scene = frame.SceneAcceleration(Vector3D.zero, v, Vector3D.zero);
        AssertClose(-2.0 * Vector3D.Cross(omega, v), scene, 1e-12);
    }

    [Test]
    public void SceneAcceleration_AddsEuler()
    {
        // A frame whose turn speeds up: a point at rest at r is left behind by -dΩ/dt × r.
        var frame = Frame(Vector3D.zero, new QuaternionD(Quaternion.Euler(0, 30, 0)), new Vector3D(36000, 0, 0),
                          Vector3D.zero, Vector3D.zero);
        frame.angularAcceleration = new Vector3D(0, 4e-11, 0);
        Vector3D r = new Vector3D(36000, 0, 0);
        Vector3D expected = -Vector3D.Cross(frame.rotation.inverse * frame.angularAcceleration, r);
        Vector3D scene = frame.SceneAcceleration(Vector3D.zero, Vector3D.zero, Vector3D.zero);
        AssertClose(expected, scene, 1e-18);
        Assert.Greater(scene.magnitude, 1e-6);
    }
}
