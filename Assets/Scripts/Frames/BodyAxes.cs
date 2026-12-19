using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Scene poses in a body's own axes and back, through the frame of the scene they are in (the
/// main scene's or an island's). Body axes turn with the body, so a point on the ground keeps
/// its coordinates. Positions are in metres from the body's centre, in double.
/// </summary>
public static class BodyAxes
{
    public static Vector3D FromScene(CelestialBody body, Scene scene, Vector3 point)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(scene);
        Vector3D p = new(point);
        if (frame.IsBodyFixed && frame.body == body)
            return p + frame.anchor;
        return body.worldRotation.inverse * (frame.SceneToWorld(p) - body.worldPosition);
    }

    public static Vector3 ToScene(CelestialBody body, Scene scene, Vector3D bodyPoint)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(scene);
        if (frame.IsBodyFixed && frame.body == body)
            return (bodyPoint - frame.anchor).ToVector3();
        return frame.WorldToScene(body.worldPosition + body.worldRotation * bodyPoint).ToVector3();
    }

    /// <summary>The rotation that takes a direction in body axes to scene axes.</summary>
    public static Quaternion ToSceneRotation(CelestialBody body, Scene scene)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(scene);
        if (frame.IsBodyFixed && frame.body == body)
            return Quaternion.identity;
        return frame.WorldToSceneRotation(body.worldRotation).ToQuaternion();
    }
}
