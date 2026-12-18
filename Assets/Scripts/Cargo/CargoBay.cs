using System;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Secures one piece of solid cargo to a vehicle (stage 3.6). Carried cargo is a child box of the
/// vehicle's rigidbody, weighed with its parts, so it loads the suspension and the tyres and
/// cannot shift. Loading and unloading happen at rest, between physics steps.
///
/// The bay saves what it carries and builds it again on a load; the vehicle's mass properties
/// come from the save. It goes on the root after <see cref="VehicleAssembly"/>, whose parts must
/// be there first.
/// </summary>
[RequireComponent(typeof(VehicleAssembly), typeof(DriveStation))]
public class CargoBay : MonoBehaviour, ISaveable
{
    public MoonSurface surface;
    [Tooltip("Distance from the vehicle's origin to cargo it can load, metres.")]
    public float reach = 5f;

    /// <summary>Where cargo is put down, in the vehicle's axes; the first free place is taken.</summary>
    static readonly Vector3[] spots = { new(2.5f, 0, 0), new(-2.5f, 0, 0), new(0, 0, -3.5f), new(0, 0, 3.5f) };

    /// <summary>The cargo aboard, or null.</summary>
    public Cargo Cargo { get; private set; }

    /// <summary>The nearest standing cargo within reach, or null.</summary>
    public Cargo Nearest()
    {
        Vector3D here = BodyAxes.FromScene(surface.Body, gameObject.scene, transform.position);
        Cargo nearest = null;
        double best = reach;
        foreach (Cargo c in Cargo.All)
        {
            if (c.Standing == null || c.Standing.Anchor.body != surface.Body)
                continue;
            double distance = (c.Standing.Anchor.bodyPosition - here).magnitude;
            if (distance > best)
                continue;
            best = distance;
            nearest = c;
        }
        return nearest;
    }

    /// <summary>Unload what is aboard, or load the nearest cargo. Returns what happened, for the player.</summary>
    public string Toggle()
    {
        if (Cargo != null)
        {
            string unloaded = Cargo.Data.displayName;
            return Unload() ?? $"{unloaded} unloaded";
        }
        Cargo near = Nearest();
        return near == null ? "No cargo within reach" : Load(near) ?? $"{Cargo.Data.displayName} secured";
    }

    /// <summary>Take standing cargo aboard. Returns why it was refused, or null when done.</summary>
    public string Load(Cargo standing)
    {
        string refused = CheckStill();
        if (refused != null)
            return refused;
        if (Cargo != null)
            return "The vehicle already carries cargo";
        if (standing == null || standing.Standing == null)
            return "No cargo there";
        Cargo.Item item = standing.Data;
        var assembly = GetComponent<VehicleAssembly>();
        if (!assembly.TryPlaceCargo(item.size, out Vector3 position))
            return "No room for the cargo on this vehicle";
        standing.Remove();
        Secure(item, position);
        return null;
    }

    /// <summary>
    /// Load cargo that is not standing anywhere yet, such as a crate packed at a depot. Returns
    /// why it was refused (nothing changes then), or null when it is aboard.
    /// </summary>
    public string Take(in Cargo.Item item)
    {
        string refused = CheckStill();
        if (refused != null)
            return refused;
        if (Cargo != null)
            return "The vehicle already carries cargo";
        if (!GetComponent<VehicleAssembly>().TryPlaceCargo(item.size, out Vector3 position))
            return "No room for the cargo on this vehicle";
        Secure(item, position);
        return null;
    }

    /// <summary>Whether cargo of this size would fit aboard now, the bay being empty.</summary>
    public bool Fits(Vector3 size) => GetComponent<VehicleAssembly>().TryPlaceCargo(size, out _);

    void Secure(in Cargo.Item item, Vector3 position)
    {
        Attach(item, position);
        var assembly = GetComponent<VehicleAssembly>();
        assembly.Redraw();
        assembly.Reweigh();
    }

    /// <summary>Put the cargo down beside the vehicle. Returns why it was refused, or null when done.</summary>
    public string Unload()
    {
        string refused = CheckStill();
        if (refused != null)
            return refused;
        if (Cargo == null)
            return "No cargo aboard";
        Cargo.Item item = Cargo.Data;
        if (!TryFindSpot(item.size, out double3 direction))
            return "No free ground beside the vehicle";
        Remove();
        StandingCargo.Place(surface, item, direction);
        return null;
    }

    /// <summary>Take the cargo off the vehicle and out of the game: it was delivered.</summary>
    public void Remove()
    {
        if (Cargo == null)
            return;
        CheckBetweenSteps();
        Cargo.Remove();
        Cargo = null;
        var assembly = GetComponent<VehicleAssembly>();
        assembly.Redraw();
        assembly.Reweigh();
    }

    string CheckStill()
    {
        CheckBetweenSteps();
        string busy = GetComponent<VehicleAssembly>().Busy;
        if (busy != null)
            return busy;
        return GetComponent<DriveStation>().AtRest && !GetComponent<Rigidbody>().isKinematic ? null : "Stop the vehicle to handle cargo";
    }

    static void CheckBetweenSteps()
    {
        if (SimulationLoop.Instance != null && SimulationLoop.Instance.Stepping)
            throw new InvalidOperationException("Handle cargo between physics steps, not from a step callback.");
    }

    void Attach(in Cargo.Item item, Vector3 position)
    {
        var root = new GameObject(item.displayName);
        root.transform.SetParent(transform, false);
        root.transform.localPosition = position;
        Cargo = root.AddComponent<Cargo>();
        Cargo.Build(item);
        var weight = root.AddComponent<PartMass>();
        weight.mass = item.mass;
        weight.centreOffset = item.centreOfMass;
    }

    /// <summary>Ground beside, behind or in front of the vehicle with nothing else on it.</summary>
    bool TryFindSpot(Vector3 size, out double3 direction)
    {
        PhysicsScene physics = PhysicsIsland.PhysicsOf(gameObject.scene);
        Quaternion toScene = BodyAxes.ToSceneRotation(surface.Body, gameObject.scene);
        var hits = new Collider[16];
        foreach (Vector3 offset in spots)
        {
            Vector3D at = BodyAxes.FromScene(surface.Body, gameObject.scene, transform.TransformPoint(offset));
            direction = math.normalize(new double3(at.x, at.y, at.z));
            (Vector3D centre, Quaternion rotation) = StandingCargo.Pose(surface, size, direction);
            int count = physics.OverlapBox(BodyAxes.ToScene(surface.Body, gameObject.scene, centre), 0.5f * size, hits, toScene * rotation,
                Physics.AllLayers, QueryTriggerInteraction.Ignore);
            bool free = true;
            // The terrain's tiles are the only mesh colliders, and the cargo is meant to touch them.
            for (int i = 0; i < count; i++)
                free &= hits[i] is MeshCollider;
            if (free)
                return true;
        }
        direction = default;
        return false;
    }

    /// <summary>Version 2: the cargo's stage 4.3 data (<see cref="Cargo.Write"/>).</summary>
    public int StateVersion => 2;

    public void WriteState(SaveWriter w)
    {
        w.Write(Cargo != null);
        if (Cargo == null)
            return;
        Cargo.Write(w, Cargo.Data);
        w.Write(Cargo.transform.localPosition);
    }

    public void ReadState(SaveReader r)
    {
        if (!r.ReadBool())
            return;
        Cargo.Item item = Cargo.Read(r, r.StateVersion);
        Attach(item, r.ReadVector3());
        GetComponent<VehicleAssembly>().Redraw();
    }
}
