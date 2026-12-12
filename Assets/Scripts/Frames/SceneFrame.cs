using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The frame the scene is currently expressed in (see <see cref="ReferenceFrame"/>), and
/// the gravity that the N-body bodies exert on scene rigidbodies in that frame.
/// </summary>
public static class SceneFrame
{
    public static ReferenceFrame Current = ReferenceFrame.Inertial(Vector3D.zero);

    /// <summary>Raised after the scene moved to a new frame (a switch or an origin shift).</summary>
    public static event System.Action<ReferenceFrame, ReferenceFrame> Changed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay()
    {
        Current = ReferenceFrame.Inertial(Vector3D.zero);
        Changed = null;
    }

    /// <summary>
    /// Back to the inertial frame at the world origin, without moving anything; for tests that
    /// build a new scene after destroying the last one.
    /// </summary>
    public static void Reset() => Set(ReferenceFrame.Inertial(Vector3D.zero));

    /// <summary>Follow the frame body after an N-body step.</summary>
    public static void Track() => Current.Track();

    internal static void Set(ReferenceFrame frame)
    {
        ReferenceFrame previous = Current;
        Current = frame;
        Changed?.Invoke(previous, frame);
    }

    /// <summary>Gravitational acceleration of the bodies at a world point, world axes.</summary>
    public static Vector3D GravityAt(Vector3D worldPoint, IReadOnlyList<CelestialBody> bodies)
    {
        Vector3D g = Vector3D.zero;
        if (bodies == null)
            return g;
        for (int i = 0; i < bodies.Count; i++)
        {
            CelestialBody b = bodies[i];
            Vector3D d = b.worldPosition - worldPoint;
            double r2 = d.sqrMagnitude;
            if (r2 < 1e-6)
                continue;
            double r = System.Math.Sqrt(r2);
            g += d * (StaticVariables.gravitationalConstant * b.mass / (r2 * r));
        }
        return g;
    }

    /// <summary>
    /// Acceleration in the scene of a free point at scene position <paramref name="p"/> moving
    /// at <paramref name="v"/>: gravity of all bodies minus the frame's own acceleration,
    /// plus the Coriolis and centrifugal terms of a turning frame.
    /// </summary>
    public static Vector3 SceneGravity(Vector3 p, Vector3 v, IReadOnlyList<CelestialBody> bodies) =>
        SceneGravity(Current, p, v, bodies);

    /// <summary>As <see cref="SceneGravity(Vector3,Vector3,IReadOnlyList{CelestialBody})"/>, in a given frame (a physics island's).</summary>
    public static Vector3 SceneGravity(in ReferenceFrame f, Vector3 p, Vector3 v, IReadOnlyList<CelestialBody> bodies)
    {
        Vector3D g = GravityAt(f.SceneToWorld(new Vector3D(p)), bodies);
        return f.SceneAcceleration(new Vector3D(p), new Vector3D(v), g).ToVector3();
    }
}
