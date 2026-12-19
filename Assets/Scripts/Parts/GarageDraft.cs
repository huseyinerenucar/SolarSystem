using System.Collections.Generic;
using UnityEngine;
using Connections = VehicleDesign.Connections;

/// <summary>
/// An editable vehicle in its own axes. An edit can leave the vehicle unbuildable while
/// the player works on it. Only edits change the history, never picking or snapping.
/// </summary>
public sealed class GarageDraft
{
    readonly PartCatalogue catalogue;
    readonly Stack<VehicleDesign> undo = new();
    readonly Stack<VehicleDesign> redo = new();
    readonly List<(int index, Bounds bounds)> boxes = new();
    VehicleDesign design;
    Connections[] connections;
    List<AttachPoint>[] free;

    public GarageDraft(PartCatalogue catalogue, VehicleDesign design)
    {
        this.catalogue = catalogue;
        SetDesign(new VehicleDesign(design.id, design.displayName, design.parts));
    }

    /// <summary>A snapshot the caller can change independently of the draft.</summary>
    public VehicleDesign Design => new(design.id, design.displayName, design.parts);
    public IReadOnlyList<string> Errors { get; private set; }

    void SetDesign(VehicleDesign next)
    {
        design = next;
        Errors = design.Validate(catalogue).AsReadOnly();
        boxes.Clear();
        connections = new Connections[design.parts.Count];
        free = new List<AttachPoint>[connections.Length];
        for (int i = 0; i < connections.Length; i++)
        {
            var p = design.parts[i];
            var d = catalogue.Find(p.part);
            connections[i] = new Connections(p, d);
            if (d == null)
                continue;
            foreach (var shape in d.Shapes)
                boxes.Add((i, p.ToVehicle(shape.Bounds)));
            if (d.role == PartRole.Wheel)
                boxes.Add((i, p.ToVehicle(d.wheel.Travel)));
        }
    }

    void Edit(VehicleDesign next)
    {
        undo.Push(design);
        redo.Clear();
        SetDesign(next);
    }

    public void Place(PlacedPart part) => Edit(design.With(part));
    public void Remove(int index) => Edit(design.Without(index));

    public void Move(int index, Vector3Int cell, Vector3Int turns)
    {
        var next = Design;
        next.parts[index] = new PlacedPart(next.parts[index].part, cell, turns);
        Edit(next);
    }

    /// <summary>Append the whole group as a single edit, preserving wheel order.</summary>
    public void PlaceAll(List<PlacedPart> parts)
    {
        if (parts.Count == 0)
            return;
        var next = Design;
        next.parts.AddRange(parts);
        Edit(next);
    }

    public bool Undo() => Restore(undo, redo);
    public bool Redo() => Restore(redo, undo);

    bool Restore(Stack<VehicleDesign> from, Stack<VehicleDesign> to)
    {
        if (from.Count == 0)
            return false;
        to.Push(design);
        SetDesign(from.Pop());
        return true;
    }

    /// <summary>First visible box face along the ray, including the tyre's travel.</summary>
    public bool Pick(Ray rayInVehicleAxes, out int index, out Vector3 point, out Vector3 normal)
    {
        index = -1;
        point = normal = default;
        float nearest = float.PositiveInfinity;
        foreach (var box in boxes)
        {
            if (!Intersect(rayInVehicleAxes, box.bounds, out float distance, out var face) || distance >= nearest)
                continue;
            nearest = distance;
            index = box.index;
            normal = face;
        }
        if (index < 0)
            return false;
        point = rayInVehicleAxes.GetPoint(nearest);
        return true;
    }

    // Intersect the three slab intervals. A ray starting inside meets the exit face.
    static bool Intersect(Ray ray, Bounds box, out float distance, out Vector3 normal)
    {
        distance = 0;
        normal = default;
        float enter = float.NegativeInfinity, exit = float.PositiveInfinity;
        int nearAxis = -1, farAxis = -1;
        var min = box.min;
        var max = box.max;
        for (int i = 0; i < 3; i++)
        {
            float origin = ray.origin[i], direction = ray.direction[i];
            if (direction == 0)
            {
                if (origin < min[i] || origin > max[i])
                    return false;
                continue;
            }
            float a = (min[i] - origin) / direction, b = (max[i] - origin) / direction;
            if (a > b)
                (a, b) = (b, a);
            if (a > enter)
            {
                enter = a;
                nearAxis = i;
            }
            if (b < exit)
            {
                exit = b;
                farAxis = i;
            }
            if (enter > exit || exit < 0)
                return false;
        }
        if (farAxis < 0)
            return false;
        distance = enter >= 0 ? enter : exit;
        int axis = enter >= 0 ? nearAxis : farAxis;
        normal[axis] = (enter >= 0 ? -1 : 1) * Mathf.Sign(ray.direction[axis]);
        return true;
    }

    /// <summary>Find the closest free connection on the hit part. Overlaps are reported on placement.</summary>
    public bool Snap(string part, Vector3Int turns, int hitIndex, Vector3 hitPoint, out PlacedPart placed)
    {
        placed = default;
        var definition = catalogue.Find(part);
        if (definition == null)
            return false;
        var p = new PlacedPart(part, default, CubeRotations.Canonical(turns));
        var source = new Connections(p, definition);
        if (!FindOffset(source.points, hitIndex, hitPoint, out p.cell))
            return false;
        placed = p;
        return true;
    }

    static bool Occupied(Connections[] group, int owner, AttachPoint point)
    {
        for (int i = 0; i < group.Length; i++)
            if (i != owner && group[i].HasMate(point))
                return true;
        return false;
    }

    static List<AttachPoint> FreePoints(Connections[] group, int owner)
    {
        var result = new List<AttachPoint>();
        foreach (var point in group[owner].points)
            if (!Occupied(group, owner, point))
                result.Add(point);
        return result;
    }

    bool FindOffset(IReadOnlyList<AttachPoint> source, int hitIndex, Vector3 hitPoint, out Vector3Int offset)
    {
        offset = default;
        if (hitIndex < 0 || hitIndex >= connections.Length)
            return false;
        float nearest = float.PositiveInfinity;
        free[hitIndex] ??= FreePoints(connections, hitIndex);
        foreach (var target in free[hitIndex])
        {
            float distance = (target.position - hitPoint).sqrMagnitude;
            if (distance >= nearest)
                continue;
            for (int i = 0; i < source.Count; i++)
            {
                var candidate = source[i];
                var cell = Vector3Int.RoundToInt((target.position - candidate.position) / PartDefinition.GridSnap);
                candidate.position += (Vector3)cell * PartDefinition.GridSnap;
                if (!VehicleDesign.Mates(target, candidate))
                    continue;
                nearest = distance;
                offset = cell;
                break;
            }
        }
        return nearest < float.PositiveInfinity;
    }

    /// <summary>Reflect through the vehicle's x = 0 plane if this part has a matching orientation.</summary>
    public bool Mirror(PlacedPart p, out PlacedPart mirrored) =>
        PartMirror.TryMirror(catalogue.Get(p.part), p, out mirrored);

    public void PlaceMirrored(PlacedPart p)
    {
        var role = catalogue.Get(p.part).role;
        if (role is PartRole.Seat or PartRole.Camera or PartRole.Receiver ||
            !Mirror(p, out var other) || other.Equals(p))
            Place(p);
        else
            PlaceAll(new List<PlacedPart> { p, other });
    }

    /// <summary>
    /// Why these parts cannot be captured, or null: an index picked before an undo or a redo may
    /// no longer be in the design.
    /// </summary>
    public string CheckCapture(IEnumerable<int> indices)
    {
        foreach (int i in indices)
            if (i < 0 || i >= design.parts.Count)
                return "A picked part is no longer in the design; pick the parts again";
        return null;
    }

    /// <summary>
    /// Keep design order and use the first selected part in that order as the origin. Throws
    /// <see cref="System.ArgumentException"/> where <see cref="CheckCapture"/> refuses.
    /// </summary>
    public SubAssembly Capture(string name, IEnumerable<int> indices)
    {
        if (CheckCapture(indices) is string refused)
            throw new System.ArgumentException(refused, nameof(indices));
        var selected = new SortedSet<int>(indices);
        var parts = new List<PlacedPart>(selected.Count);
        var origin = Vector3Int.zero;
        foreach (int i in selected)
        {
            var p = design.parts[i];
            if (parts.Count == 0)
                origin = p.cell;
            p.cell -= origin;
            parts.Add(p);
        }
        return new SubAssembly(name, parts);
    }

    /// <summary>Rotate the group about its origin, then translate it by one common grid offset.</summary>
    public bool SnapSubAssembly(SubAssembly assembly, Vector3Int turns, int hitIndex, Vector3 hitPoint,
        out List<PlacedPart> placed)
    {
        placed = new List<PlacedPart>();
        var group = new Connections[assembly.Parts.Count];
        var rotated = new List<PlacedPart>(group.Length);
        for (int i = 0; i < group.Length; i++)
        {
            var p = assembly.Parts[i];
            var d = catalogue.Find(p.part);
            if (d == null)
                return false;
            p.cell = CubeRotations.Rotate(turns, p.cell);
            p.turns = CubeRotations.Compose(turns, p.turns);
            group[i] = new Connections(p, d);
            rotated.Add(p);
        }
        var external = new List<AttachPoint>();
        for (int i = 0; i < group.Length; i++)
            external.AddRange(FreePoints(group, i));
        if (!FindOffset(external, hitIndex, hitPoint, out var offset))
            return false;
        foreach (var p in rotated)
            placed.Add(new PlacedPart(p.part, p.cell + offset, p.turns));
        return true;
    }
}
