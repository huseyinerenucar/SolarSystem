using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>Where a part's mass and inertia come from.</summary>
public enum PartMassSource
{
    /// <summary>A prism: material × profile × length.</summary>
    Profile,
    /// <summary>A bought component (wheel, seat, tank, battery) with a fixed mass and inertia.</summary>
    Fixed,
}

/// <summary>What may connect at an attach point.</summary>
public enum AttachKind
{
    /// <summary>Frame to frame: chassis members, brackets, plates.</summary>
    Structural,
    /// <summary>A wheel hub or axle.</summary>
    Axle,
    /// <summary>Cargo beds, tie-down points.</summary>
    Payload,
    /// <summary>Equipment mounts: seats, tanks, batteries, antennas.</summary>
    Mount,
}

/// <summary>
/// Degree of freedom between a part and the part it is attached to. Fixed parts become child
/// colliders of one body (<see cref="PartMass"/>); hinges and sliders need a second body.
/// How those are driven (joints or articulations) is stage 1.9 in docs/yol-haritasi.md.
/// </summary>
public enum PartJoint
{
    Fixed,
    /// <summary>Turns about <see cref="PartDefinition.jointAxis"/>; limits in degrees.</summary>
    Hinge,
    /// <summary>Slides along <see cref="PartDefinition.jointAxis"/>; limits in metres.</summary>
    Slider,
}

/// <summary>What a part does for the vehicle it is on (stage 3.5).</summary>
public enum PartRole
{
    Structure,
    /// <summary>A wheel with its suspension, hub motor and brake: <see cref="PartDefinition.wheel"/>.</summary>
    Wheel,
    /// <summary>Where a driver sits; the vehicle is driven from it.</summary>
    Seat,
    /// <summary>The eye of a remotely driven vehicle, at <see cref="PartDefinition.functionPoint"/>.</summary>
    Camera,
    /// <summary>The radio receiver of a remotely driven vehicle, its antenna at <see cref="PartDefinition.functionPoint"/>.</summary>
    Receiver,
}

public enum PartShapeKind
{
    Box,
    /// <summary>A cylinder along the shape's y axis; size is diameter, length, diameter.</summary>
    Cylinder,
    Sphere,
}

/// <summary>
/// One piece of a part's appearance in the part's axes. Colliders are boxes of the same size
/// (the overlap rule in <see cref="VehicleDesign.Validate"/> tests those boxes).
/// </summary>
[Serializable]
public struct PartShape
{
    public PartShapeKind kind;
    [Tooltip("Centre in the part's axes, m")] public Vector3 position;
    [Tooltip("Degrees")] public Vector3 rotation;
    [Tooltip("Full size, m")] public Vector3 size;
    public bool collider;
    public Material material;

    public Bounds Bounds
    {
        get
        {
            Vector3 x = Quaternion.Euler(rotation) * new Vector3(size.x, 0, 0);
            Vector3 y = Quaternion.Euler(rotation) * new Vector3(0, size.y, 0);
            Vector3 z = Quaternion.Euler(rotation) * new Vector3(0, 0, size.z);
            return new Bounds(position, new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)));
        }
    }
}

/// <summary>
/// The running gear of a wheel part. <see cref="SuspensionVehicle"/> has one set of these for
/// the whole vehicle, so all the wheels of a design must agree (all but steering).
/// </summary>
[Serializable]
public struct WheelSpec
{
    [Tooltip("Top of the suspension in the part's axes, m. The wheel hangs along the vehicle's down axis.")]
    public Vector3 mount;
    public float radius, width;
    [Tooltip("Travel from the mount to the wheel centre at full extension, m")] public float restLength;
    [Tooltip("Compression under the vehicle's own weight that the springs are set for, m")] public float sag;
    [Tooltip("Ground pressure of a flexible tyre, Pa; 0 for a rigid wheel")] public float tyrePressure;
    [Tooltip("Spin inertia, kg·m²")] public float inertia;
    [Tooltip("Motor force at the rim at standstill, N; 0 for an undriven wheel")] public float driveForce;
    [Tooltip("Rim speed where the motor's torque is zero, m/s")] public float topSpeed;
    [Tooltip("Brake force at the rim, N")] public float brakeForce;
    public bool steer;

    /// <summary>Can wheels with these specs be on one vehicle?</summary>
    public bool Matches(in WheelSpec o) =>
        radius == o.radius && width == o.width && restLength == o.restLength && sag == o.sag && tyrePressure == o.tyrePressure
        && inertia == o.inertia && driveForce == o.driveForce && topSpeed == o.topSpeed && brakeForce == o.brakeForce;

    /// <summary>The space the wheel needs over its whole travel, steered straight, in the part's axes.</summary>
    public Bounds Travel => new(mount + Vector3.down * (0.5f * restLength), new Vector3(width, 2f * radius + restLength, 2f * radius));

    public bool Valid => radius > 0 && width > 0 && restLength > 0 && sag > 0 && sag < restLength && tyrePressure >= 0
        && inertia > 0 && driveForce >= 0 && topSpeed > 0 && brakeForce >= 0;
}

/// <summary>A point where another part can attach, in the part's local axes.</summary>
[Serializable]
public struct AttachPoint
{
    [Tooltip("Position in the part's axes, m")] public Vector3 position;
    [Tooltip("Outward direction of the mating face")] public Vector3 normal;
    public AttachKind kind;
    [Tooltip("The point lies on the assembly grid (multiples of PartDefinition.GridSnap)")]
    public bool snapToGrid;

    public AttachPoint(Vector3 position, Vector3 normal, AttachKind kind = AttachKind.Structural, bool snapToGrid = true)
    {
        this.position = position;
        this.normal = normal;
        this.kind = kind;
        this.snapToGrid = snapToGrid;
    }
}

/// <summary>
/// Definition of one kind of vehicle part: what it is made of, its shape, mass, cost, where
/// other parts attach and how it moves (stage 3.1, game design §5). Profile parts are prisms
/// along local z centred on the origin; fixed parts carry their own mass properties.
/// A placed part turns this into a <see cref="PartMass"/> (mass) and colliders.
/// </summary>
[CreateAssetMenu(menuName = "Solar System/Parts/Part", fileName = "Part")]
public class PartDefinition : ScriptableObject
{
    /// <summary>Assembly grid cell, m. Parts snap to whole cells.</summary>
    public const float GridStep = 0.25f;

    /// <summary>
    /// Attach points lie on multiples of half a cell, so that faces and centres of whole
    /// cells (e.g. both ends and the sides of a 0.25 m member) are on the grid.
    /// </summary>
    public const float GridSnap = GridStep / 2;

    /// <summary>Two attach points closer than this are the same point, m.</summary>
    public const float CoincidentDistance = 1e-3f;

    static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9._-]*$", RegexOptions.CultureInvariant);

    [Tooltip("Stable id used by saves and catalogues, e.g. \"beam-box-50x50x3-al\".")]
    public string id;
    public string displayName;

    [Header("Mass")]
    public PartMassSource massSource = PartMassSource.Profile;
    public MaterialDefinition material;
    public Profile profile = Profile.HollowBox(0.05, 0.05, 0.003);
    [Tooltip("Length along local z, m")] public double length = GridStep;
    [Tooltip("Fixed parts: mass, kg")] public double fixedMass;
    [Tooltip("Fixed parts: centre of mass in the part's axes, m")] public Vector3 fixedCentreOfMass;
    [Tooltip("Fixed parts: principal moments about the centre of mass in the part's axes, kg·m²")]
    public Vector3 fixedInertia;

    [Header("Function and appearance")]
    public PartRole role;
    public WheelSpec wheel;
    [Tooltip("Seat: the driver's view. Camera: the eye. Receiver: the antenna. In the part's axes, m")] public Vector3 functionPoint;
    [Tooltip("Space other parts must leave free, such as a seated driver's, in the part's axes. Size 0: none.")]
    public Bounds clearance;
    [Tooltip("Where solid cargo can be secured, in the part's axes. Size 0: none.")]
    public Bounds cargoSpace;
    [Tooltip("Direct capacity of the lashings at the cargo space, N (0: the cargo is held by friction alone).")]
    [Min(0f)] public float cargoTieDown;
    [Tooltip("What is drawn and what collides. Empty for a profile part: a box or tube of its outer size.")]
    public PartShape[] shapes = Array.Empty<PartShape>();
    [Tooltip("Profile parts without shapes: the look of the prism. Wheels: of the tyre.")] public Material surface;
    [Tooltip("Baked prop (PropLibrary key) drawn instead of the shapes, which keep their colliders. A sliced prop is fitted to the shapes' bounds. Empty: the shapes are drawn.")]
    public string prop;

    [Header("Economy")]
    [Tooltip("Fixed parts: price. Profile parts: work added to the material's price.")]
    public double cost;

    [Header("Assembly")]
    public AttachPoint[] attachPoints = Array.Empty<AttachPoint>();
    public PartJoint joint = PartJoint.Fixed;
    [Tooltip("Hinge axis or slide direction in the part's axes")] public Vector3 jointAxis = Vector3.right;
    [Tooltip("Hinge: degrees. Slider: metres.")] public float jointMin;
    [Tooltip("Hinge: degrees. Slider: metres.")] public float jointMax;

    public static bool IsValidId(string id) => !string.IsNullOrEmpty(id) && IdPattern.IsMatch(id);

    /// <summary>Mass, kg.</summary>
    public double Mass => massSource == PartMassSource.Fixed
        ? fixedMass
        : material != null ? profile.Mass(material.density, length) : 0;

    /// <summary>Centre of mass in the part's axes, m.</summary>
    public Vector3D CentreOfMass => massSource == PartMassSource.Fixed
        ? new Vector3D(fixedCentreOfMass)
        : new Vector3D(profile.Centroid.x, profile.Centroid.y, 0);

    /// <summary>Principal moments about the centre of mass, in the part's axes, kg·m².</summary>
    public Vector3D Inertia => massSource == PartMassSource.Fixed
        ? new Vector3D(fixedInertia)
        : material != null ? profile.Inertia(material.density, length) : default;

    /// <summary>Price of one part: fixed price, or material by mass plus work.</summary>
    public double Cost => massSource == PartMassSource.Fixed
        ? cost
        : (material != null ? material.costPerKg * Mass : 0) + cost;

    /// <summary>What is drawn and what collides: the part's shapes, or a profile part's outer prism.</summary>
    public PartShape[] Shapes
    {
        get
        {
            if (massSource == PartMassSource.Fixed || (shapes != null && shapes.Length > 0))
                return shapes ?? Array.Empty<PartShape>();
            bool tube = profile.kind == ProfileKind.Tube;
            float w = (float)profile.width, h = (float)profile.OuterHeight, l = (float)length;
            return new[]
            {
                new PartShape
                {
                    kind = tube ? PartShapeKind.Cylinder : PartShapeKind.Box,
                    rotation = tube ? new Vector3(90, 0, 0) : Vector3.zero,
                    size = tube ? new Vector3(w, l, w) : new Vector3(w, h, l),
                    collider = true,
                    material = surface,
                },
            };
        }
    }

    /// <summary>Axial stiffness E·A/L of a profile part, N/m.</summary>
    public double AxialStiffness => material.youngsModulus * profile.Area / length;

    /// <summary>
    /// Tip stiffness 3·E·I/L³ of a profile part held at one end, for a load along y
    /// (bending about x) and along x (bending about y), N/m.
    /// </summary>
    public (double y, double x) CantileverStiffness
    {
        get
        {
            double k = 3 * material.youngsModulus / (length * length * length);
            return (k * profile.Ix, k * profile.Iy);
        }
    }

    /// <summary>Axial force at which a profile part starts to yield, σy·A, N.</summary>
    public double YieldForce => material.yieldStrength * profile.Area;

    /// <summary>Bending moments at which a profile part starts to yield, σy·S, about x and y, N·m.</summary>
    public (double x, double y) YieldMoment => (material.yieldStrength * profile.Sx, material.yieldStrength * profile.Sy);

    /// <summary>Problems that make the part unusable; empty when it is valid.</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        string label = string.IsNullOrEmpty(id) ? name : id;
        void Add(string message) => errors.Add($"Part '{label}': {message}");

        if (!IsValidId(id))
            Add("id must be non-empty lower-case letters, digits, '-', '_' or '.'.");
        if (!(cost >= 0) || double.IsInfinity(cost))
            Add("cost must be zero or more.");

        if (massSource == PartMassSource.Profile)
        {
            if (material == null)
                Add("material is missing.");
            else
                foreach (string e in material.Validate())
                    errors.Add($"Part '{label}': {e}");
            if (!(length > 0) || double.IsInfinity(length))
                Add("length must be positive.");
            foreach (string e in profile.Validate())
                Add(e);
        }
        else
        {
            if (!(fixedMass > 0) || double.IsInfinity(fixedMass))
                Add("fixed mass must be positive.");
            if (!Finite(fixedCentreOfMass))
                Add("fixed centre of mass must be finite.");
            Vector3 i = fixedInertia;
            if (!Finite(i) || i.x <= 0 || i.y <= 0 || i.z <= 0)
                Add("fixed inertia must be positive on every axis.");
            else
            {
                // A real body's principal moments obey the triangle inequality.
                float slack = 1e-5f * (i.x + i.y + i.z);
                if (i.x + i.y < i.z - slack || i.y + i.z < i.x - slack || i.z + i.x < i.y - slack)
                    Add("fixed inertia is not physical: each moment must be at most the sum of the other two.");
            }
        }

        AttachPoint[] points = attachPoints ?? Array.Empty<AttachPoint>();
        for (int a = 0; a < points.Length; a++)
        {
            AttachPoint p = points[a];
            if (!Finite(p.position))
                Add($"attach point {a} position must be finite.");
            else if (p.snapToGrid && !OnGrid(p.position))
                Add($"attach point {a} at {p.position:F4} is off the {GridSnap} m grid.");
            if (!Finite(p.normal) || p.normal.sqrMagnitude < 1e-8f)
                Add($"attach point {a} needs a normal.");
            for (int b = 0; b < a; b++)
                if ((points[b].position - p.position).sqrMagnitude < CoincidentDistance * CoincidentDistance)
                    Add($"attach points {b} and {a} coincide.");
        }

        if (role == PartRole.Wheel && !wheel.Valid)
            Add("wheel needs a radius, width, inertia, top speed and a sag within its travel.");
        if (!Finite(functionPoint) || !Finite(wheel.mount))
            Add("function point and wheel mount must be finite.");
        foreach (PartShape s in Shapes)
            if (!Finite(s.position) || !Finite(s.rotation) || !Finite(s.size) || Mathf.Min(s.size.x, s.size.y, s.size.z) <= 0)
                Add("every shape needs a finite place and a positive size.");

        if (joint != PartJoint.Fixed)
        {
            if (!Finite(jointAxis) || jointAxis.sqrMagnitude < 1e-8f)
                Add($"{joint} needs a joint axis.");
            if (!float.IsFinite(jointMin) || !float.IsFinite(jointMax) || jointMin > jointMax)
                Add($"{joint} limits must be finite with min ≤ max.");
        }
        return errors;
    }

    /// <summary>
    /// Problems across a set of definitions: each part's own errors and ids used more than once
    /// (saves refer to parts by id).
    /// </summary>
    public static List<string> ValidateCatalogue(IEnumerable<PartDefinition> parts)
    {
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (PartDefinition part in parts)
        {
            if (part == null)
            {
                errors.Add("Catalogue contains a missing part.");
                continue;
            }
            errors.AddRange(part.Validate());
            if (IsValidId(part.id) && !seen.Add(part.id))
                errors.Add($"Part id '{part.id}' is used more than once.");
        }
        return errors;
    }

    static bool OnGrid(Vector3 p) => OnGrid(p.x) && OnGrid(p.y) && OnGrid(p.z);

    static bool OnGrid(float v)
    {
        float cells = v / GridSnap;
        return Mathf.Abs(cells - Mathf.Round(cells)) < 1e-3f;
    }

    static bool Finite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
}
