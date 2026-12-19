using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Ground cleared of rocks, such as a depot's pad: the rock field neither draws nor collides
/// with rocks that reach into it. A clearing lives as long as its component is enabled;
/// adding, moving or removing one makes the field and the rock colliders build their cells
/// again, so the population stays the same function of the clearings everywhere.
/// </summary>
public sealed class RockClearing : MonoBehaviour
{
    static readonly List<RockClearing> all = new();

    CelestialBody body;
    Vector3D centre;
    double radius;

    /// <summary>Changes whenever a clearing is added, moved or removed.</summary>
    public static int Version { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        all.Clear();
        Version++;
    }

    /// <summary>Clear rocks within radius metres of centre, a point in the body's axes in metres.</summary>
    public static RockClearing Add(GameObject owner, CelestialBody body, Vector3D centre, double radius)
    {
        var clearing = owner.AddComponent<RockClearing>();
        clearing.Set(body, centre, radius);
        return clearing;
    }

    public void Set(CelestialBody body, Vector3D centre, double radius)
    {
        this.body = body;
        this.centre = centre;
        this.radius = radius;
        Version++;
    }

    void OnEnable()
    {
        all.Add(this);
        Version++;
    }

    void OnDisable()
    {
        all.Remove(this);
        Version++;
    }

    /// <summary>
    /// Remove the rocks from start on whose disc reaches into a clearing on this body. Rock
    /// positions are in body radii in the body's axes, as RockDistribution makes them.
    /// </summary>
    public static void Remove(CelestialBody body, double bodyRadius, List<RockInstance> rocks, int start = 0)
    {
        if (all.Count == 0 || !body)
            return;
        int keep = start;
        for (int i = start; i < rocks.Count; i++)
        {
            RockInstance rock = rocks[i];
            if (!Cleared(body, bodyRadius, rock))
                rocks[keep++] = rock;
        }
        rocks.RemoveRange(keep, rocks.Count - keep);
    }

    static bool Cleared(CelestialBody body, double bodyRadius, in RockInstance rock)
    {
        Vector3D at = new Vector3D(rock.position) * bodyRadius;
        foreach (var c in all)
        {
            if (c.body != body)
                continue;
            double reach = c.radius + 0.5 * rock.diameter;
            if ((at - c.centre).sqrMagnitude <= reach * reach)
                return true;
        }
        return false;
    }
}
