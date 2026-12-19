using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>One part of a design: which, where on the assembly grid, and turned how.</summary>
[Serializable]
public struct PlacedPart : IEquatable<PlacedPart>
{
    public string part;
    [Tooltip("Origin of the part in the vehicle's axes, in steps of PartDefinition.GridSnap (0.125 m)")]
    public Vector3Int cell;
    [Tooltip("Quarter turns about x, y and z, applied as Unity's Euler angles")]
    public Vector3Int turns;

    public PlacedPart(string part, Vector3Int cell, Vector3Int turns = default)
    {
        this.part = part;
        this.cell = cell;
        this.turns = turns;
    }

    public Vector3 Position => (Vector3)cell * PartDefinition.GridSnap;
    public Quaternion Rotation => Quaternion.Euler((Vector3)turns * 90f);

    /// <summary>A point in the part's axes, in the vehicle's.</summary>
    public Vector3 ToVehicle(Vector3 p) => Position + Rotation * p;

    /// <summary>A box in the part's axes, in the vehicle's. Quarter turns keep it aligned.</summary>
    public Bounds ToVehicle(Bounds b)
    {
        Vector3 size = Rotation * b.size;
        return new Bounds(ToVehicle(b.center), new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)));
    }

    public bool Equals(PlacedPart o) => part == o.part && cell == o.cell && turns == o.turns;
    public override bool Equals(object o) => o is PlacedPart p && Equals(p);
    public override int GetHashCode() => HashCode.Combine(part, cell, turns);
}

/// <summary>
/// A vehicle as a list of parts on the assembly grid (stage 3.5, game design §5). Which parts
/// are connected is not stored: two parts hold each other where an attach point of one meets an
/// attach point of the other face to face. <see cref="VehicleAssembly"/> builds a design;
/// taking a part off or putting one on makes a new design (<see cref="Without"/>,
/// <see cref="With"/>) to validate and build.
/// </summary>
[Serializable]
public class VehicleDesign
{
    /// <summary>Colliders of neighbouring parts may overlap this much, m: float error of touching faces.</summary>
    public const float OverlapTolerance = 2e-3f;

    public string id;
    public string displayName;
    public List<PlacedPart> parts = new();

    public VehicleDesign() { }

    public VehicleDesign(string id, string displayName, IEnumerable<PlacedPart> parts)
    {
        this.id = id;
        this.displayName = displayName;
        this.parts = new List<PlacedPart>(parts);
    }

    public VehicleDesign With(PlacedPart part)
    {
        var next = new VehicleDesign(id, displayName, parts);
        next.parts.Add(part);
        return next;
    }

    public VehicleDesign Without(int index)
    {
        var next = new VehicleDesign(id, displayName, parts);
        next.parts.RemoveAt(index);
        return next;
    }

    /// <summary>The same parts in the same places and order. The order numbers the wheels, so it counts.</summary>
    public bool SameParts(VehicleDesign other)
    {
        if (other == null || other.parts.Count != parts.Count)
            return false;
        for (int i = 0; i < parts.Count; i++)
            if (!parts[i].Equals(other.parts[i]))
                return false;
        return true;
    }

    /// <summary>Index of the first part with this role, or −1.</summary>
    public int IndexOf(PartRole role, PartCatalogue catalogue) =>
        parts.FindIndex(p => catalogue.Find(p.part) is { } d && d.role == role);

    /// <summary>Mass without a driver or cargo, kg.</summary>
    public double Mass(PartCatalogue catalogue)
    {
        double sum = 0;
        foreach (PlacedPart p in parts)
            sum += catalogue.Get(p.part).Mass;
        return sum;
    }

    public double Cost(PartCatalogue catalogue)
    {
        double sum = 0;
        foreach (PlacedPart p in parts)
            sum += catalogue.Get(p.part).Cost;
        return sum;
    }

    /// <summary>
    /// Do two attach points hold each other? Frame members take every kind of part; other
    /// kinds only their own.
    /// </summary>
    public static bool Compatible(AttachKind a, AttachKind b) =>
        a == b || a == AttachKind.Structural || b == AttachKind.Structural;

    /// <summary>Is part <paramref name="a"/> attached to part <paramref name="b"/>?</summary>
    public bool Attached(int a, int b, PartCatalogue catalogue)
    {
        PlacedPart pa = parts[a], pb = parts[b];
        var first = new Connections(pa, catalogue.Get(pa.part));
        return first.AttachedTo(new Connections(pb, catalogue.Get(pb.part)));
    }

    /// <summary>Attach points in vehicle axes, with unit normals for the facing test.</summary>
    internal readonly struct Connections
    {
        public readonly AttachPoint[] points;
        readonly Bounds bounds;

        public Connections(PlacedPart part, PartDefinition definition)
        {
            points = definition == null ? Array.Empty<AttachPoint>() : (AttachPoint[])definition.attachPoints.Clone();
            var rotation = part.Rotation;
            var box = new Bounds(part.Position, Vector3.zero);
            for (int i = 0; i < points.Length; i++)
            {
                points[i].position = part.Position + rotation * points[i].position;
                points[i].normal = rotation * points[i].normal.normalized;
                box.Encapsulate(points[i].position);
            }
            // Skip distant parts before comparing individual points, including off-grid ones.
            box.Expand(2 * PartDefinition.CoincidentDistance);
            bounds = box;
        }

        public bool HasMate(in AttachPoint point)
        {
            if (!bounds.Contains(point.position))
                return false;
            foreach (var other in points)
                if (Mates(point, other))
                    return true;
            return false;
        }

        public bool AttachedTo(in Connections other)
        {
            if (!bounds.Intersects(other.bounds))
                return false;
            foreach (var point in points)
                if (other.HasMate(point))
                    return true;
            return false;
        }
    }

    internal static bool Mates(in AttachPoint a, in AttachPoint b) =>
        (a.position - b.position).sqrMagnitude < PartDefinition.CoincidentDistance * PartDefinition.CoincidentDistance
        && Compatible(a.kind, b.kind) && Vector3.Dot(a.normal, b.normal) < -0.999f;

    /// <summary>
    /// Problems that stop the design from being built or driven; empty when it is valid. Every
    /// part must be held by the rest, nothing may overlap, and it must stand on its wheels.
    /// </summary>
    public List<string> Validate(PartCatalogue catalogue)
    {
        var errors = new List<string>();
        if (parts.Count == 0)
        {
            errors.Add("The design has no parts.");
            return errors;
        }
        foreach (PlacedPart p in parts)
        {
            PartDefinition d = catalogue.Find(p.part);
            if (d == null)
                errors.Add($"Unknown part '{p.part}'.");
            else if (d.joint != PartJoint.Fixed)
                errors.Add($"{d.displayName}: parts that move on a joint are not supported yet.");
        }
        if (errors.Count > 0)
            return errors;

        List<PartDefinition> defs = parts.ConvertAll(p => catalogue.Get(p.part));
        CheckConnections(errors, defs);
        CheckOverlaps(errors, defs);
        CheckEquipment(errors, defs);
        CheckWheels(errors, defs);
        return errors;
    }

    void CheckConnections(List<string> errors, List<PartDefinition> defs)
    {
        var connections = new Connections[parts.Count];
        for (int i = 0; i < parts.Count; i++)
            connections[i] = new Connections(parts[i], defs[i]);

        // Label each group by its first index plus one. Keep the earlier group on a tie.
        var group = new int[parts.Count];
        var open = new Stack<int>();
        int largest = 0, most = 0;
        for (int first = 0; first < parts.Count; first++)
        {
            if (group[first] != 0)
                continue;
            group[first] = first + 1;
            open.Push(first);
            int count = 0;
            while (open.Count > 0)
            {
                int a = open.Pop();
                count++;
                for (int b = first + 1; b < parts.Count; b++)
                    if (group[b] == 0 && connections[a].AttachedTo(connections[b]))
                    {
                        group[b] = group[first];
                        open.Push(b);
                    }
            }
            if (count > most)
            {
                largest = group[first];
                most = count;
            }
        }
        for (int i = 0; i < parts.Count; i++)
            if (group[i] != largest)
                errors.Add($"{defs[i].displayName} at {parts[i].Position} is not attached to the rest.");
    }

    void CheckOverlaps(List<string> errors, List<PartDefinition> defs)
    {
        var volumes = new List<(int part, Bounds box)>();
        for (int i = 0; i < parts.Count; i++)
        {
            foreach (PartShape s in defs[i].Shapes)
                if (s.collider)
                    volumes.Add((i, parts[i].ToVehicle(s.Bounds)));
            if (defs[i].clearance.size != Vector3.zero)
                volumes.Add((i, parts[i].ToVehicle(defs[i].clearance)));
            if (defs[i].role == PartRole.Wheel)
                volumes.Add((i, parts[i].ToVehicle(defs[i].wheel.Travel)));
        }
        var reported = new HashSet<(int, int)>();
        for (int a = 0; a < volumes.Count; a++)
            for (int b = a + 1; b < volumes.Count; b++)
            {
                (int i, Bounds x) = volumes[a];
                (int j, Bounds y) = volumes[b];
                if (i == j)
                    continue;
                Vector3 depth = Vector3.Min(x.max, y.max) - Vector3.Max(x.min, y.min);
                if (Mathf.Min(depth.x, depth.y, depth.z) > OverlapTolerance && reported.Add((i, j)))
                    errors.Add($"{defs[i].displayName} at {parts[i].Position} and {defs[j].displayName} at {parts[j].Position} overlap.");
            }
    }

    void CheckEquipment(List<string> errors, List<PartDefinition> defs)
    {
        foreach (PartRole role in new[] { PartRole.Seat, PartRole.Camera, PartRole.Receiver })
            if (defs.FindAll(d => d.role == role).Count > 1)
                errors.Add($"More than one {role.ToString().ToLowerInvariant()}.");
        for (int i = 0; i < parts.Count; i++)
        {
            Quaternion turn = parts[i].Rotation;
            if (defs[i].role != PartRole.Structure && Vector3.Dot(turn * Vector3.up, Vector3.up) < 0.999f)
                errors.Add($"{defs[i].displayName} must stand upright.");
            if (defs[i].role is PartRole.Seat or PartRole.Camera && Vector3.Dot(turn * Vector3.forward, Vector3.forward) < 0.999f)
                errors.Add($"{defs[i].displayName} must face forward.");
        }
    }

    void CheckWheels(List<string> errors, List<PartDefinition> defs)
    {
        var mounts = new List<Vector3>();
        bool same = true, drive = false, steer = false;
        int first = -1;
        double mass = 0;
        Vector3D weighted = Vector3D.zero;
        for (int i = 0; i < parts.Count; i++)
        {
            PartDefinition d = defs[i];
            mass += d.Mass;
            weighted += new Vector3D(parts[i].ToVehicle(d.CentreOfMass.ToVector3())) * d.Mass;
            if (d.role != PartRole.Wheel)
                continue;
            if (Mathf.Abs(Vector3.Dot(parts[i].Rotation * Vector3.right, Vector3.right)) < 0.999f)
                errors.Add($"{d.displayName} at {parts[i].Position} does not roll forward.");
            mounts.Add(parts[i].ToVehicle(d.wheel.mount));
            drive |= d.wheel.driveForce > 0;
            steer |= d.wheel.steer;
            if (first < 0)
                first = i;
            else
                same &= d.wheel.Matches(defs[first].wheel);
        }
        if (!same)
            errors.Add("All the wheels must have the same size, suspension and motor.");
        if (!drive)
            errors.Add("No wheel is driven.");
        if (!steer)
            errors.Add("No wheel steers.");
        if (!Supports(mounts, (weighted / mass).ToVector3()))
            errors.Add("The centre of mass is not between the wheels: the vehicle would tip over.");
    }

    /// <summary>
    /// Is the point inside the outline of the wheels, seen from above? It is if no half plane
    /// through it is free of wheels: the largest gap between their directions is under 180°.
    /// </summary>
    static bool Supports(List<Vector3> mounts, Vector3 centre)
    {
        if (mounts.Count < 3)
            return false;
        List<float> angles = mounts.ConvertAll(m => Mathf.Atan2(m.x - centre.x, m.z - centre.z) * Mathf.Rad2Deg);
        angles.Sort();
        float gap = angles[0] + 360f - angles[angles.Count - 1];
        for (int i = 1; i < angles.Count; i++)
            gap = Mathf.Max(gap, angles[i] - angles[i - 1]);
        return gap < 179f;
    }
}
