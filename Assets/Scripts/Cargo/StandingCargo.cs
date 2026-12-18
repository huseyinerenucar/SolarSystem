using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Cargo standing on the ground: a saved entity of kind <see cref="Kind"/> with the cargo's id.
/// It is pinned to the body by a <see cref="SurfaceAnchor"/> and has no rigidbody, so it needs no
/// terrain tiles and costs no physics. It stands in the main scene; a vehicle in an island does
/// not collide with it, but cargo is only loaded by a vehicle somebody operates, and that one
/// is in the main scene.
/// </summary>
[RequireComponent(typeof(Cargo), typeof(SurfaceAnchor))]
public class StandingCargo : MonoBehaviour, ISaveable
{
    public const string Kind = "cargo";

    SurfaceAnchor anchor;

    public SurfaceAnchor Anchor => anchor != null ? anchor : anchor = GetComponent<SurfaceAnchor>();

    /// <summary>An empty entity for a load to fill in.</summary>
    public static GameObject BuildForLoad(CelestialBody body)
    {
        var root = new GameObject("Cargo");
        root.AddComponent<SaveId>().kind = Kind;
        root.AddComponent<SurfaceAnchor>().body = body;
        root.AddComponent<Cargo>();
        root.AddComponent<StandingCargo>();
        return root;
    }

    /// <summary>Stand cargo on the ground at a direction in body axes.</summary>
    public static StandingCargo Place(MoonSurface surface, in Cargo.Item item, double3 direction)
    {
        (Vector3D centre, Quaternion rotation) = Pose(surface, item.size, direction);
        return Place(surface.Body, item, centre, rotation);
    }

    /// <summary>Stand cargo at a pose in body axes, such as where loose cargo came to rest.</summary>
    public static StandingCargo Place(CelestialBody body, in Cargo.Item item, Vector3D centre, Quaternion rotation)
    {
        GameObject root = BuildForLoad(body);
        var standing = root.GetComponent<StandingCargo>();
        standing.Anchor.bodyPosition = centre;
        standing.Anchor.bodyRotation = rotation;
        standing.Anchor.Place();
        root.GetComponent<Cargo>().Build(item);
        var entity = root.GetComponent<SaveId>();
        entity.id = item.id;
        entity.Register();
        return standing;
    }

    /// <summary>Where a box of this size rests on the ground: its centre and rotation in body axes.</summary>
    public static (Vector3D centre, Quaternion rotation) Pose(MoonSurface surface, Vector3 size, double3 direction)
    {
        double3 up = SurfaceSite.Normal(surface, direction, 0.5 * math.max(size.x, size.z));
        double3 centre = surface.Ground(direction) + up * (0.5 * size.y);
        return (new Vector3D(centre.x, centre.y, centre.z), Quaternion.FromToRotation(Vector3.up, new Vector3((float)up.x, (float)up.y, (float)up.z)));
    }

    /// <summary>Version 2: the cargo's stage 4.3 data (<see cref="Cargo.Write"/>).</summary>
    public int StateVersion => 2;

    public void WriteState(SaveWriter w)
    {
        Cargo.Write(w, GetComponent<Cargo>().Data);
        w.Write(Anchor.bodyPosition);
        w.Write(Anchor.bodyRotation);
    }

    public void ReadState(SaveReader r)
    {
        Cargo.Item item = Cargo.Read(r, r.StateVersion);
        Anchor.bodyPosition = r.ReadVector3D();
        Anchor.bodyRotation = r.ReadQuaternion();
        Anchor.Place();
        GetComponent<Cargo>().Build(item);
    }
}
