using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// Where solid cargo stands on a vehicle of a design (stage 4.4): one rule for loading, the
/// garage, the contract panel and the depot's packing. Pure C#, vehicle axes, metres.
///
/// Ordinary cargo stands on the floor of one cargo space (<see cref="PartDefinition.cargoSpace"/>)
/// that it fits inside, clear of the other parts; the best lashed such space is taken.
///
/// Long cargo (<see cref="Shape.overhang"/> above zero, such as a girder) lies along the vehicle's
/// z axis across several cargo spaces whose floors are level (within <see cref="LevelTolerance"/>)
/// and whose centres are in line. Every such space under it that is as wide as the cargo supports
/// it; it needs at least <see cref="MinSupports"/>. It is centred between the outermost edges of a
/// pair of supports, may reach past the supports by at most <see cref="Shape.overhang"/> of its
/// length at each end, its centre of mass must lie over the supports, and the box it fills must be
/// clear of every part but its supports. The valid placement with the most lashing is taken. The
/// limit is a transport rule, not a stress analysis: for a uniform beam on two narrow supports the
/// largest bending moment is least with the supports about 21 % of the length from each end, and
/// a quarter keeps near that.
/// </summary>
public struct CargoPlacement
{
    /// <summary>How far apart two floors may be and still both carry long cargo, metres.</summary>
    public const float LevelTolerance = 0.01f;
    /// <summary>The fewest cargo spaces long cargo rests on.</summary>
    public const int MinSupports = 2;

    /// <summary>What the rule needs to know of the cargo.</summary>
    public struct Shape
    {
        /// <summary>Full size, metres, cargo axes; long cargo is long along z.</summary>
        public Vector3 size;
        /// <summary>Centre of mass from the box's centre, metres.</summary>
        public Vector3 centreOfMass;
        /// <summary>0 for ordinary cargo; otherwise the share of its length that may reach past the supports at each end.</summary>
        public float overhang;

        public bool Spans => overhang > 0f;

        public static Shape Box(Vector3 size) => new() { size = size };
    }

    /// <summary>A cargo space the cargo rests on: the design's part index, the contact along z and its lashings.</summary>
    public struct Support
    {
        public int part;
        public float zMin, zMax;
        /// <summary>Direct lashing capacity, N.</summary>
        public float tieDown;
    }

    /// <summary>Centre of the cargo's box, vehicle axes.</summary>
    public Vector3 centre;
    /// <summary>Lashing capacity of all supports together, N.</summary>
    public float tieDown;
    /// <summary>Whether this is long cargo across supports.</summary>
    public bool spans;
    /// <summary>The supports' footprint along z, vehicle axes (long cargo).</summary>
    public float footMin, footMax;
    public Support[] supports;

    /// <summary>What the restraint checks for <paramref name="item"/> standing here.</summary>
    public CargoRestraint.Load Restraint(in Cargo.Item item)
    {
        CargoRestraint.Load load = item.Restraint(tieDown);
        if (!spans)
            return load;
        load.footMin = footMin - centre.z;
        load.footMax = footMax - centre.z;
        load.lashings = new CargoRestraint.Lashing[supports?.Length ?? 0];
        for (int i = 0; i < load.lashings.Length; i++)
            load.lashings[i] = new CargoRestraint.Lashing
            {
                z = 0.5f * (supports[i].zMin + supports[i].zMax) - centre.z,
                capacity = supports[i].tieDown,
            };
        return load;
    }

    /// <summary>
    /// Where cargo of <paramref name="shape"/> can stand on an empty vehicle of
    /// <paramref name="design"/>. False with <paramref name="why"/> for the player
    /// ("Support span 2.20 / 2.50 m · lane blocked by Mast 1.25 m") when nowhere.
    /// </summary>
    public static bool TryFind(VehicleDesign design, PartCatalogue catalogue, in Shape shape, out CargoPlacement placement, out string why)
    {
        return shape.Spans ? TryFindSpanning(design, catalogue, shape, out placement, out why)
            : TryFindBox(design, catalogue, shape.size, out placement, out why);
    }

    /// <summary>
    /// The placement of cargo already standing at <paramref name="centre"/>, such as after a
    /// load: the supports it rests on there, found again without searching or moving it.
    /// </summary>
    public static CargoPlacement At(VehicleDesign design, PartCatalogue catalogue, in Shape shape, Vector3 centre)
    {
        var placement = new CargoPlacement { centre = centre, spans = shape.Spans, supports = System.Array.Empty<Support>() };
        if (!shape.Spans)
        {
            // The first cargo space that holds the centre, as it always was.
            for (int i = 0; i < design.parts.Count; i++)
            {
                PartDefinition d = catalogue.Find(design.parts[i].part);
                if (d == null || d.cargoSpace.size == Vector3.zero)
                    continue;
                Bounds space = design.parts[i].ToVehicle(d.cargoSpace);
                if (!space.Contains(centre))
                    continue;
                placement.tieDown = d.cargoTieDown;
                placement.supports = new[] { new Support { part = i, zMin = space.min.z, zMax = space.max.z, tieDown = d.cargoTieDown } };
                break;
            }
            return placement;
        }
        List<Space> spaces = Spaces(design, catalogue, shape.size);
        float floor = centre.y - 0.5f * shape.size.y;
        Gather(spaces, centre.x, floor, centre.z, shape.size, ref placement);
        // As saved, not as found again: a float sum need not give the same last bit.
        placement.centre = centre;
        return placement;
    }

    /// <summary>The design's collider shapes together, vehicle axes: how far the vehicle reaches.</summary>
    public static Bounds Extent(VehicleDesign design, PartCatalogue catalogue)
    {
        bool any = false;
        var extent = new Bounds();
        foreach (PlacedPart p in design.parts)
        {
            PartDefinition d = catalogue.Find(p.part);
            if (d == null)
                continue;
            foreach (PartShape s in d.Shapes)
            {
                if (!s.collider)
                    continue;
                Bounds b = p.ToVehicle(s.Bounds);
                if (any)
                    extent.Encapsulate(b);
                else
                    extent = b;
                any = true;
            }
        }
        return extent;
    }

    struct Space
    {
        public int part;
        public Bounds bounds;
        public float tieDown;
    }

    static bool TryFindBox(VehicleDesign design, PartCatalogue catalogue, Vector3 size, out CargoPlacement placement, out string why)
    {
        placement = default;
        bool any = false, large = false;
        string blocked = null;
        float best = -1f;
        for (int i = 0; i < design.parts.Count; i++)
        {
            PlacedPart p = design.parts[i];
            PartDefinition d = catalogue.Find(p.part);
            if (d == null || d.cargoSpace.size == Vector3.zero)
                continue;
            any = true;
            Bounds space = p.ToVehicle(d.cargoSpace);
            if (Vector3.Min(space.size, size) != size)
                continue;
            large = true;
            var at = new Vector3(space.center.x, space.min.y + 0.5f * size.y, space.center.z);
            PartDefinition blocker = Blocker(design, catalogue, new Bounds(at, size), new[] { i });
            if (blocker != null)
            {
                blocked ??= blocker.displayName;
                continue;
            }
            if (d.cargoTieDown <= best)
                continue;
            best = d.cargoTieDown;
            placement = new CargoPlacement
            {
                centre = at,
                tieDown = d.cargoTieDown,
                supports = new[] { new Support { part = i, zMin = space.min.z, zMax = space.max.z, tieDown = d.cargoTieDown } },
            };
        }
        why = best >= 0f ? null
            : !any ? "No cargo space"
            : !large ? "No cargo space large enough"
            : $"Cargo space blocked by {blocked}";
        return best >= 0f;
    }

    static bool TryFindSpanning(VehicleDesign design, PartCatalogue catalogue, in Shape shape, out CargoPlacement placement, out string why)
    {
        placement = default;
        Vector3 size = shape.size;
        float length = size.z;
        float allowed = shape.overhang * length;
        float need = length - 2f * allowed;
        List<Space> spaces = Spaces(design, catalogue, size);
        bool found = false, inLine = false;
        float best = -1f, widest = -1f;
        Bounds widestBox = default;
        int[] widestSupports = null;
        string blocked = null;

        for (int i = 0; i < spaces.Count; i++)
            for (int j = i + 1; j < spaces.Count; j++)
            {
                Bounds a = spaces[i].bounds, b = spaces[j].bounds;
                if (Mathf.Abs(a.min.y - b.min.y) > LevelTolerance || Mathf.Abs(a.center.x - b.center.x) > LevelTolerance)
                    continue;
                inLine = true;
                float lo = Mathf.Min(a.min.z, b.min.z), hi = Mathf.Max(a.max.z, b.max.z);
                // The middle of the pair, or, if the overhang or the centre of mass rule it out,
                // the middle of the centres both allow.
                float z = 0.5f * (lo + hi);
                float zLo = Mathf.Max(lo + 0.5f * length - allowed, lo - shape.centreOfMass.z);
                float zHi = Mathf.Min(hi - 0.5f * length + allowed, hi - shape.centreOfMass.z);
                if (zLo <= zHi && (z < zLo || z > zHi))
                    z = 0.5f * (zLo + zHi);
                float floor = Mathf.Max(a.min.y, b.min.y);
                var candidate = new CargoPlacement { spans = true };
                Gather(spaces, a.center.x, floor, z, size, ref candidate);
                var box = new Bounds(candidate.centre, size);
                int[] under = Parts(candidate.supports);
                float span = candidate.footMax - candidate.footMin;
                if (span > widest)
                {
                    widest = span;
                    widestBox = box;
                    widestSupports = under;
                }
                float ends = z - 0.5f * length, tips = z + 0.5f * length;
                float mass = z + shape.centreOfMass.z;
                if (candidate.supports.Length < MinSupports || candidate.footMin - ends > allowed + 1e-4f || tips - candidate.footMax > allowed + 1e-4f
                    || mass < candidate.footMin || mass > candidate.footMax)
                    continue;
                PartDefinition blocker = Blocker(design, catalogue, box, under);
                if (blocker != null)
                {
                    blocked ??= blocker.displayName;
                    continue;
                }
                if (candidate.tieDown <= best)
                    continue;
                best = candidate.tieDown;
                placement = candidate;
                found = true;
            }

        why = null;
        if (found)
            return true;
        if (spaces.Count == 0)
            why = "No cargo space wide enough";
        else if (!inLine)
            why = $"Needs {MinSupports} level cargo spaces in line";
        else if (widest < need - 1e-4f)
        {
            why = $"Support span {Metres(widest)} / {Metres(need)} m";
            PartDefinition lane = Blocker(design, catalogue, widestBox, widestSupports);
            if (lane != null)
                why += $" · lane blocked by {lane.displayName}";
        }
        else
            why = blocked != null ? $"Lane blocked by {blocked}" : "Its weight is not over the supports";
        return false;
    }

    static string Metres(float m) => m.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Cargo spaces wide and tall enough for long cargo of this size, floor up.</summary>
    static List<Space> Spaces(VehicleDesign design, PartCatalogue catalogue, Vector3 size)
    {
        var spaces = new List<Space>();
        for (int i = 0; i < design.parts.Count; i++)
        {
            PartDefinition d = catalogue.Find(design.parts[i].part);
            if (d == null || d.cargoSpace.size == Vector3.zero)
                continue;
            if ((design.parts[i].Rotation * Vector3.up).y < 0.999f)
                continue;
            Bounds space = design.parts[i].ToVehicle(d.cargoSpace);
            if (space.size.x + 1e-4f >= size.x && space.size.y + 1e-4f >= size.y)
                spaces.Add(new Space { part = i, bounds = space, tieDown = d.cargoTieDown });
        }
        return spaces;
    }

    /// <summary>
    /// Long cargo centred at (<paramref name="x"/>, its floor, <paramref name="z"/>): the level,
    /// in-line spaces under it that it touches, their footprint and lashings.
    /// </summary>
    static void Gather(List<Space> spaces, float x, float floor, float z, Vector3 size, ref CargoPlacement placement)
    {
        float length = size.z;
        float ends = z - 0.5f * length, tips = z + 0.5f * length;
        var supports = new List<Support>();
        float footMin = float.PositiveInfinity, footMax = float.NegativeInfinity, lashing = 0f;
        foreach (Space s in spaces)
        {
            if (Mathf.Abs(s.bounds.min.y - floor) > LevelTolerance || Mathf.Abs(s.bounds.center.x - x) > LevelTolerance)
                continue;
            float lo = Mathf.Max(s.bounds.min.z, ends), hi = Mathf.Min(s.bounds.max.z, tips);
            if (hi - lo < 0.01f)
                continue;
            supports.Add(new Support { part = s.part, zMin = lo, zMax = hi, tieDown = s.tieDown });
            footMin = Mathf.Min(footMin, lo);
            footMax = Mathf.Max(footMax, hi);
            lashing += s.tieDown;
        }
        placement.spans = true;
        placement.supports = supports.ToArray();
        placement.tieDown = lashing;
        placement.footMin = supports.Count > 0 ? footMin : z;
        placement.footMax = supports.Count > 0 ? footMax : z;
        placement.centre = new Vector3(x, floor + 0.5f * size.y, z);
    }

    static int[] Parts(Support[] supports)
    {
        var parts = new int[supports.Length];
        for (int i = 0; i < parts.Length; i++)
            parts[i] = supports[i].part;
        return parts;
    }

    /// <summary>The first part, other than <paramref name="skip"/>, whose colliders or clearance volume the box enters.</summary>
    static PartDefinition Blocker(VehicleDesign design, PartCatalogue catalogue, Bounds box, int[] skip)
    {
        for (int i = 0; i < design.parts.Count; i++)
        {
            if (skip != null && System.Array.IndexOf(skip, i) >= 0)
                continue;
            PlacedPart p = design.parts[i];
            PartDefinition d = catalogue.Find(p.part);
            if (d == null)
                continue;
            if (d.clearance.size != Vector3.zero && Overlaps(p.ToVehicle(d.clearance)))
                return d;
            foreach (PartShape s in d.Shapes)
                if (s.collider && Overlaps(p.ToVehicle(s.Bounds)))
                    return d;
        }
        return null;

        bool Overlaps(Bounds other)
        {
            Vector3 depth = Vector3.Min(box.max, other.max) - Vector3.Max(box.min, other.min);
            return Mathf.Min(depth.x, depth.y, depth.z) > 1e-3f;
        }
    }
}
