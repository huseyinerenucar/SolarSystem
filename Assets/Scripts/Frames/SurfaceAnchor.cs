using UnityEngine;

/// <summary>
/// Pins a scene root (a terrain chunk, a building, a parked vehicle's ground) to a point
/// fixed on a celestial body, kept in double precision relative to the body's centre.
///
/// A collider that is a child of the body sits about one body radius from the body's pivot,
/// so float rounding moves it by millimetres whenever the origin shifts; on the Moon that is
/// about 4 mm, more than the contact offset, and wheels resting on it lose contact. An
/// anchored root is placed from its double position on every frame change instead, so it is
/// exact to float precision near the scene origin.
/// </summary>
[DefaultExecutionOrder(-95)]
public class SurfaceAnchor : MonoBehaviour
{
    public CelestialBody body;
    [Tooltip("Pivot position in the body's axes, metres from its centre.")]
    public Vector3D bodyPosition;
    [Tooltip("Pivot orientation in the body's axes.")]
    public Quaternion bodyRotation = Quaternion.identity;

    static readonly System.Collections.Generic.List<SurfaceAnchor> active = new();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => active.Clear();

    void OnEnable()
    {
        SceneFrame.Changed += OnFrameChanged;
        active.Add(this);
        Place();
    }

    void OnDisable()
    {
        SceneFrame.Changed -= OnFrameChanged;
        active.Remove(this);
    }

    /// <summary>
    /// Re-place the main scene's anchors whose body is not still in <paramref name="frame"/>:
    /// in a body-centred (orbit) or inertial frame the body turns and moves, so its ground
    /// must follow every step, not only when the frame changes. Anchors of the body a
    /// body-fixed frame turns with stay put. Called once per physics step.
    /// </summary>
    public static void FollowBodies(in ReferenceFrame frame)
    {
        for (int i = 0; i < active.Count; i++)
        {
            SurfaceAnchor a = active[i];
            if (a.body == null || (frame.IsBodyFixed && frame.body == a.body) || PhysicsIsland.IsIsland(a.gameObject.scene))
                continue;
            a.Place();
        }
    }

    // An island places its own anchors when it shifts; the main frame does not move them.
    void OnFrameChanged(ReferenceFrame previous, ReferenceFrame next)
    {
        if (!PhysicsIsland.IsIsland(gameObject.scene))
            Place();
    }

    /// <summary>Put the transform at its body-fixed pose in its scene's frame.</summary>
    public void Place()
    {
        if (body == null)
            return;
        ReferenceFrame frame = PhysicsIsland.FrameOf(gameObject.scene);
        Vector3D position;
        QuaternionD rotation;
        if (frame.IsBodyFixed && frame.body == body)
        {
            // Subtract in double: the result is small, so the float cast loses nothing.
            position = bodyPosition - frame.anchor;
            rotation = new QuaternionD(bodyRotation);
        }
        else
        {
            QuaternionD bodyRot = body.worldRotation;
            position = frame.WorldToScene(body.worldPosition + bodyRot * bodyPosition);
            rotation = frame.WorldToSceneRotation(bodyRot * new QuaternionD(bodyRotation));
        }
        transform.SetPositionAndRotation(position.ToVector3(), rotation.ToQuaternion());
    }
}
