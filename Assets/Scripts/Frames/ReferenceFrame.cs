using UnityEngine;

/// <summary>
/// The frame Unity's scene (rendering and PhysX) is expressed in, relative to the
/// double-precision N-body world.
///
/// A scene point p maps to the world point C + Q (p + L): C is the frame body's centre,
/// Q the body's orientation and L the scene origin in body axes (the anchor). An inertial
/// frame is a plain floating origin (Q = identity, no motion). A body-fixed frame moves and
/// turns with a body, so that body and everything resting on it stay still in the scene,
/// and the anchor keeps the scene origin near the camera, in metres. A body-centred frame
/// moves with a body but keeps world axes (Q = identity): for flight in orbit around it,
/// where the body's spin would only add Coriolis and centrifugal terms.
/// </summary>
public struct ReferenceFrame
{
    /// <summary>World position of the frame body's centre (or the origin, if inertial).</summary>
    public Vector3D centre;
    /// <summary>World velocity and acceleration of <see cref="centre"/>.</summary>
    public Vector3D velocity, acceleration;
    /// <summary>Scene axes to world axes.</summary>
    public QuaternionD rotation;
    /// <summary>World angular velocity of the scene axes, radians per second.</summary>
    public Vector3D angularVelocity;
    /// <summary>World angular acceleration of the scene axes, radians per second squared.</summary>
    public Vector3D angularAcceleration;
    /// <summary>Scene origin relative to <see cref="centre"/>, in scene (body) axes.</summary>
    public Vector3D anchor;
    /// <summary>The body the frame moves (and, unless <see cref="nonRotating"/>, turns) with; null for an inertial frame.</summary>
    public CelestialBody body;
    /// <summary>With a body: follow its centre but keep world axes (body-centred, not body-fixed).</summary>
    public bool nonRotating;

    /// <summary>Moves and turns with <see cref="body"/>: the body is still in the scene.</summary>
    public readonly bool IsBodyFixed => body != null && !nonRotating;

    /// <summary>Moves with <see cref="body"/>'s centre, world axes: the body turns in the scene.</summary>
    public readonly bool IsBodyCentred => body != null && nonRotating;

    /// <summary>Tracks a body (fixed or centred): origin shifts move <see cref="anchor"/>, not <see cref="centre"/>.</summary>
    public readonly bool TracksBody => body != null;

    public static ReferenceFrame Inertial(Vector3D origin) => new()
    {
        centre = origin,
        rotation = QuaternionD.identity,
    };

    public static ReferenceFrame BodyFixed(CelestialBody body, Vector3D anchor) => new()
    {
        body = body,
        anchor = anchor,
        centre = body.worldPosition,
        velocity = body.worldVelocity,
        acceleration = body.worldAcceleration,
        rotation = body.worldRotation,
        angularVelocity = body.worldAngularVelocity,
        angularAcceleration = body.worldAngularAcceleration,
    };

    /// <summary>
    /// Follows a body's centre with world axes; <paramref name="anchor"/> is the scene origin
    /// relative to the centre, in world axes.
    /// </summary>
    public static ReferenceFrame BodyCentred(CelestialBody body, Vector3D anchor) => new()
    {
        body = body,
        nonRotating = true,
        anchor = anchor,
        centre = body.worldPosition,
        velocity = body.worldVelocity,
        acceleration = body.worldAcceleration,
        rotation = QuaternionD.identity,
    };

    /// <summary>Follow the frame body to its current state. An inertial frame does not move.</summary>
    public void Track()
    {
        if (!body)
            return;
        centre = body.worldPosition;
        velocity = body.worldVelocity;
        acceleration = body.worldAcceleration;
        if (nonRotating)
            return;
        rotation = body.worldRotation;
        angularVelocity = body.worldAngularVelocity;
        angularAcceleration = body.worldAngularAcceleration;
    }

    // Positions

    public readonly Vector3D SceneToWorld(Vector3D p) => centre + rotation * (p + anchor);

    public readonly Vector3D WorldToScene(Vector3D w) => rotation.inverse * (w - centre) - anchor;

    // Directions and rotations

    public readonly Vector3D SceneToWorldDirection(Vector3D d) => rotation * d;

    public readonly Vector3D WorldToSceneDirection(Vector3D d) => rotation.inverse * d;

    public readonly QuaternionD SceneToWorldRotation(QuaternionD r) => rotation * r;

    public readonly QuaternionD WorldToSceneRotation(QuaternionD r) => rotation.inverse * r;

    // Velocities

    /// <summary>World velocity of a point moving at <paramref name="v"/> in the scene.</summary>
    public readonly Vector3D SceneToWorldVelocity(Vector3D p, Vector3D v)
    {
        Vector3D r = rotation * (p + anchor);
        return velocity + rotation * v + Vector3D.Cross(angularVelocity, r);
    }

    /// <summary>Scene velocity of a point at world position <paramref name="w"/> moving at <paramref name="v"/>.</summary>
    public readonly Vector3D WorldToSceneVelocity(Vector3D w, Vector3D v)
    {
        Vector3D r = w - centre;
        return rotation.inverse * (v - velocity - Vector3D.Cross(angularVelocity, r));
    }

    /// <summary>
    /// Scene acceleration of a free body at scene position <paramref name="p"/> moving at
    /// <paramref name="v"/>, given the gravitational acceleration <paramref name="gravity"/>
    /// at that point in world axes. Removes the frame's own acceleration (what is left of
    /// other bodies' pull is the tide) and adds the Coriolis, centrifugal and Euler terms of
    /// a turning frame.
    /// </summary>
    public readonly Vector3D SceneAcceleration(Vector3D p, Vector3D v, Vector3D gravity)
    {
        QuaternionD toScene = rotation.inverse;
        Vector3D omega = toScene * angularVelocity;
        Vector3D omegaDot = toScene * angularAcceleration;
        Vector3D r = p + anchor;
        return toScene * (gravity - acceleration)
               - 2.0 * Vector3D.Cross(omega, v)
               - Vector3D.Cross(omega, Vector3D.Cross(omega, r))
               - Vector3D.Cross(omegaDot, r);
    }
}
