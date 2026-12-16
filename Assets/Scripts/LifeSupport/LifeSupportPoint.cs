using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A base's oxygen supply: a suit in a vehicle standing within <see cref="range"/> breathes from
/// it and fills its tanks. Like <see cref="CommsAntenna"/> it is placed by its
/// <see cref="SurfaceAnchor"/> in double, so it serves vehicles in islands too. The supply has
/// no limit until bases have stores of their own (stage 6.7).
/// </summary>
[RequireComponent(typeof(SurfaceAnchor))]
public class LifeSupportPoint : MonoBehaviour
{
    [Tooltip("Reach of the supply from the anchor on the ground, metres.")]
    public float range = 30f;
    [Tooltip("Time to fill empty suit tanks, seconds.")]
    public float fillTime = 600f;

    static readonly List<LifeSupportPoint> all = new();
    SurfaceAnchor anchor;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => all.Clear();

    void Awake() => anchor = GetComponent<SurfaceAnchor>();
    void OnEnable() => all.Add(this);
    void OnDisable() => all.Remove(this);

    /// <summary>A supply that reaches a point in a body's axes, or null.</summary>
    public static LifeSupportPoint At(CelestialBody body, Vector3D bodyPoint)
    {
        foreach (LifeSupportPoint p in all)
            if (p.anchor.body == body && (p.anchor.bodyPosition - bodyPoint).magnitude <= p.range)
                return p;
        return null;
    }
}
