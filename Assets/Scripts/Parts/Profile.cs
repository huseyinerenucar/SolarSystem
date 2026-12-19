using System;
using System.Collections.Generic;
using UnityEngine;

public enum ProfileKind
{
    /// <summary>Solid rectangle, <see cref="Profile.width"/> × <see cref="Profile.height"/>.</summary>
    SolidBox,
    /// <summary>Rectangular tube with wall <see cref="Profile.wall"/>.</summary>
    HollowBox,
    /// <summary>Round tube, outer diameter <see cref="Profile.width"/>, wall <see cref="Profile.wall"/>.</summary>
    Tube,
    /// <summary>I beam: flanges <see cref="Profile.width"/> wide and <see cref="Profile.flange"/> thick, web <see cref="Profile.wall"/> thick.</summary>
    IBeam,
    /// <summary>Flat plate, <see cref="Profile.width"/> wide and <see cref="Profile.height"/> thick.</summary>
    Plate,
}

/// <summary>
/// Cross-section of a prismatic part. The section lies in the part's local x (width) and
/// y (height) axes, the length runs along local z, and the part's origin is the centre of its
/// volume. Lengths are metres; properties are computed in <c>double</c>.
/// </summary>
[Serializable]
public struct Profile
{
    public ProfileKind kind;
    [Tooltip("Width along x; outer diameter for a tube, flange width for an I beam (m)")]
    public double width;
    [Tooltip("Height along y; plate thickness for a plate; unused for a tube (m)")]
    public double height;
    [Tooltip("Wall of a hollow box or tube, web of an I beam (m)")]
    public double wall;
    [Tooltip("Flange thickness of an I beam (m)")]
    public double flange;

    public static Profile SolidBox(double width, double height) => new() { kind = ProfileKind.SolidBox, width = width, height = height };
    public static Profile HollowBox(double width, double height, double wall) => new() { kind = ProfileKind.HollowBox, width = width, height = height, wall = wall };
    public static Profile Tube(double diameter, double wall) => new() { kind = ProfileKind.Tube, width = diameter, wall = wall };
    public static Profile IBeam(double width, double height, double web, double flange) => new() { kind = ProfileKind.IBeam, width = width, height = height, wall = web, flange = flange };
    public static Profile Plate(double width, double thickness) => new() { kind = ProfileKind.Plate, width = width, height = thickness };

    /// <summary>Outer height along y (the diameter for a tube).</summary>
    public double OuterHeight => kind == ProfileKind.Tube ? width : height;

    /// <summary>
    /// Centroid of the section in the part's x/y axes. Every shape here is symmetric about
    /// both axes, so it is the origin; the property exists so callers need not assume it.
    /// </summary>
    public Vector2 Centroid => Vector2.zero;

    /// <summary>Cross-sectional area, m².</summary>
    public double Area
    {
        get
        {
            switch (kind)
            {
                case ProfileKind.SolidBox:
                case ProfileKind.Plate:
                    return width * height;
                case ProfileKind.HollowBox:
                    return width * height - (width - 2 * wall) * (height - 2 * wall);
                case ProfileKind.Tube:
                {
                    double d = width - 2 * wall;
                    return Math.PI / 4 * (width * width - d * d);
                }
                case ProfileKind.IBeam:
                    return 2 * width * flange + (height - 2 * flange) * wall;
                default:
                    return 0;
            }
        }
    }

    /// <summary>Second moment of area about the x axis, ∫y² dA (bending in the y direction), m⁴.</summary>
    public double Ix
    {
        get
        {
            switch (kind)
            {
                case ProfileKind.SolidBox:
                case ProfileKind.Plate:
                    return width * Cube(height) / 12;
                case ProfileKind.HollowBox:
                    return (width * Cube(height) - (width - 2 * wall) * Cube(height - 2 * wall)) / 12;
                case ProfileKind.Tube:
                    return TubeI;
                case ProfileKind.IBeam:
                    return (width * Cube(height) - (width - wall) * Cube(height - 2 * flange)) / 12;
                default:
                    return 0;
            }
        }
    }

    /// <summary>Second moment of area about the y axis, ∫x² dA (bending in the x direction), m⁴.</summary>
    public double Iy
    {
        get
        {
            switch (kind)
            {
                case ProfileKind.SolidBox:
                case ProfileKind.Plate:
                    return height * Cube(width) / 12;
                case ProfileKind.HollowBox:
                    return (height * Cube(width) - (height - 2 * wall) * Cube(width - 2 * wall)) / 12;
                case ProfileKind.Tube:
                    return TubeI;
                case ProfileKind.IBeam:
                    return (2 * flange * Cube(width) + (height - 2 * flange) * Cube(wall)) / 12;
                default:
                    return 0;
            }
        }
    }

    /// <summary>Polar second moment of area about the centroid, Ix + Iy, m⁴.</summary>
    public double PolarMoment => Ix + Iy;

    /// <summary>Elastic section modulus about x, Ix / (h/2), m³.</summary>
    public double Sx => Ix / (OuterHeight / 2);

    /// <summary>Elastic section modulus about y, Iy / (w/2), m³.</summary>
    public double Sy => Iy / (width / 2);

    double TubeI
    {
        get
        {
            double d = width - 2 * wall;
            return Math.PI / 64 * (width * width * width * width - d * d * d * d);
        }
    }

    static double Cube(double x) => x * x * x;

    /// <summary>Mass of a prism of this section, <paramref name="length"/> long, kg.</summary>
    public double Mass(double density, double length) => density * Area * length;

    /// <summary>
    /// Principal moments of inertia of a prism of this section about its centre of mass, in
    /// the part's axes (z along the length), kg·m². Exact for a uniform prism:
    /// I_xx = ρL·Ix + mL²/12, I_yy = ρL·Iy + mL²/12, I_zz = ρL·(Ix + Iy).
    /// </summary>
    public Vector3D Inertia(double density, double length)
    {
        double rl = density * length;
        double end = Mass(density, length) * length * length / 12;
        return new Vector3D(rl * Ix + end, rl * Iy + end, rl * PolarMoment);
    }

    /// <summary>Size of the bounding box of a prism of this section, m.</summary>
    public Vector3D Bounds(double length) => new(width, OuterHeight, length);

    /// <summary>Problems with the section's dimensions; empty when it is valid.</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        if (!Finite(width) || width <= 0)
            errors.Add("Profile width must be positive.");
        if (kind != ProfileKind.Tube && (!Finite(height) || height <= 0))
            errors.Add("Profile height must be positive.");
        switch (kind)
        {
            case ProfileKind.HollowBox:
                if (!Finite(wall) || wall <= 0)
                    errors.Add("Hollow box wall must be positive.");
                else if (2 * wall >= Math.Min(width, height))
                    errors.Add("Hollow box wall must be less than half the width and height.");
                break;
            case ProfileKind.Tube:
                if (!Finite(wall) || wall <= 0)
                    errors.Add("Tube wall must be positive.");
                else if (2 * wall > width)
                    errors.Add("Tube wall must be at most half the diameter.");
                break;
            case ProfileKind.IBeam:
                if (!Finite(wall) || wall <= 0)
                    errors.Add("I beam web must be positive.");
                else if (wall >= width)
                    errors.Add("I beam web must be thinner than the flange width.");
                if (!Finite(flange) || flange <= 0)
                    errors.Add("I beam flange must be positive.");
                else if (2 * flange >= height)
                    errors.Add("I beam flanges must be thinner than half the height.");
                break;
        }
        return errors;
    }

    static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
}
