using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// A base antenna fixed on a body's ground: unmanned vehicles are driven through it
/// (<see cref="DriveStation"/>). Its position comes from the <see cref="SurfaceAnchor"/> in
/// double, so it does not depend on the scene's frame and serves vehicles in islands too.
/// </summary>
[RequireComponent(typeof(SurfaceAnchor))]
public class CommsAntenna : MonoBehaviour
{
    [Tooltip("Height of the antenna above the anchor, along its up axis, metres.")]
    public float height = 15f;
    [Tooltip("Longest link, metres.")]
    public float range = 10000f;

    static readonly List<CommsAntenna> all = new();
    SurfaceAnchor anchor;

    /// <summary>Enabled base antennas.</summary>
    public static IReadOnlyList<CommsAntenna> All => all;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => all.Clear();

    void Awake() => anchor = GetComponent<SurfaceAnchor>();
    void OnEnable() => all.Add(this);
    void OnDisable() => all.Remove(this);

    public CelestialBody Body => anchor.body;

    /// <summary>The antenna in body axes, metres from the centre.</summary>
    public double3 BodyPoint
    {
        get
        {
            Vector3D p = anchor.bodyPosition + new Vector3D(anchor.bodyRotation * Vector3.up * height);
            return new double3(p.x, p.y, p.z);
        }
    }

    /// <summary>The best link from a point on <paramref name="surface"/>'s body to any base antenna there.</summary>
    public static LinkState Best(MoonSurface surface, Vector3D bodyPoint)
    {
        LinkState best = LinkState.Lost;
        if (surface == null || surface.HeightField == null)
            return best;
        var from = new double3(bodyPoint.x, bodyPoint.y, bodyPoint.z);
        foreach (CommsAntenna antenna in all)
        {
            if (antenna.Body != surface.Body)
                continue;
            LinkState link = RadioLink.Between(surface.HeightField, surface.Body.radius, from, antenna.BodyPoint, antenna.range);
            if (link > best)
                best = link;
        }
        return best;
    }
}
