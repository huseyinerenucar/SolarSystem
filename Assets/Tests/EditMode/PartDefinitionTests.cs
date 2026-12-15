using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Part definitions (stage 3.1): section properties against independent formulas, profile
/// mass and inertia, and the errors <see cref="PartDefinition.Validate"/> reports.
/// </summary>
public class PartDefinitionTests
{
    const double Rel = 1e-9;
    readonly List<Object> created = new();

    [TearDown]
    public void TearDown()
    {
        foreach (Object o in created)
            Object.DestroyImmediate(o);
        created.Clear();
    }

    static void Near(double expected, double actual, string what) =>
        Assert.That(actual, Is.EqualTo(expected).Within(Math.Abs(expected) * Rel), what);

    MaterialDefinition Aluminium6061()
    {
        var m = ScriptableObject.CreateInstance<MaterialDefinition>();
        created.Add(m);
        m.id = "al-6061-t6";
        m.density = 2700;
        m.youngsModulus = 68.9e9;
        m.yieldStrength = 276e6;
        m.costPerKg = 4;
        return m;
    }

    PartDefinition Beam(MaterialDefinition material, double length = 1)
    {
        var p = ScriptableObject.CreateInstance<PartDefinition>();
        created.Add(p);
        p.id = "beam-box-50x50x3";
        p.material = material;
        p.profile = Profile.HollowBox(0.05, 0.05, 0.003);
        p.length = length;
        p.attachPoints = new[]
        {
            new AttachPoint(new Vector3(0, 0, -0.5f), Vector3.back),
            new AttachPoint(new Vector3(0, 0, 0.5f), Vector3.forward),
        };
        return p;
    }

    PartDefinition Wheel()
    {
        var p = ScriptableObject.CreateInstance<PartDefinition>();
        created.Add(p);
        p.id = "wheel-60";
        p.massSource = PartMassSource.Fixed;
        p.fixedMass = 20;
        p.fixedInertia = new Vector3(0.9f, 0.5f, 0.5f);
        p.cost = 1200;
        p.attachPoints = new[] { new AttachPoint(Vector3.zero, Vector3.left, AttachKind.Axle) };
        return p;
    }

    // ---- Section properties -------------------------------------------------------------

    [Test]
    public void SolidBoxMatchesTextbook()
    {
        Profile p = Profile.SolidBox(0.04, 0.1);
        Near(0.004, p.Area, "A");
        Near(0.04 * 1e-3 / 12, p.Ix, "Ix = b h³/12");
        Near(0.1 * 6.4e-5 / 12, p.Iy, "Iy = h b³/12");
        Near(0.04 * 0.01 / 6, p.Sx, "Sx = b h²/6");
        Near(0.1 * 0.0016 / 6, p.Sy, "Sy = h b²/6");
        Assert.AreEqual(Vector2.zero, p.Centroid);
    }

    [Test]
    public void TubeMatchesTextbook()
    {
        const double D = 0.1, t = 0.005, d = D - 2 * t;
        Profile p = Profile.Tube(D, t);
        Near(Math.PI * t * (D - t), p.Area, "A = π t (D − t)");
        double i = p.Area * (D * D + d * d) / 16;
        Near(i, p.Ix, "I = A (D² + d²)/16");
        Near(i, p.Iy, "round tube is the same about both axes");
        Near(2 * i, p.PolarMoment, "J = 2I");
        Near(i / (D / 2), p.Sx, "S = I / (D/2)");
        Near(D, p.OuterHeight, "tube height is its diameter");
    }

    [Test]
    public void IBeamMatchesThreeRectangles()
    {
        // Flanges 120 × 10 mm, web 6 mm, height 200 mm; summed as rectangles with the
        // parallel axis theorem instead of the closed form.
        const double b = 0.12, h = 0.2, tw = 0.006, tf = 0.01;
        Profile p = Profile.IBeam(b, h, tw, tf);
        double hw = h - 2 * tf;
        double flangeA = b * tf, webA = tw * hw;
        double arm = h / 2 - tf / 2;
        double ix = 2 * (b * tf * tf * tf / 12 + flangeA * arm * arm) + tw * hw * hw * hw / 12;
        double iy = 2 * (tf * b * b * b / 12) + hw * tw * tw * tw / 12;
        Near(2 * flangeA + webA, p.Area, "A");
        Near(ix, p.Ix, "Ix");
        Near(iy, p.Iy, "Iy");
        Near(ix / (h / 2), p.Sx, "Sx");
        Near(iy / (b / 2), p.Sy, "Sy");
    }

    [Test]
    public void HollowBoxIsOuterMinusInner()
    {
        Profile p = Profile.HollowBox(0.08, 0.05, 0.004);
        Profile outer = Profile.SolidBox(0.08, 0.05), inner = Profile.SolidBox(0.072, 0.042);
        Near(outer.Area - inner.Area, p.Area, "A");
        Near(outer.Ix - inner.Ix, p.Ix, "Ix");
        Near(outer.Iy - inner.Iy, p.Iy, "Iy");
    }

    [Test]
    public void PlateIsAThinBox()
    {
        Profile p = Profile.Plate(0.5, 0.004), box = Profile.SolidBox(0.5, 0.004);
        Near(box.Area, p.Area, "A");
        Near(box.Ix, p.Ix, "Ix");
        Near(box.Iy, p.Iy, "Iy");
    }

    [Test]
    public void SectionsAgreeWithNumericalIntegration()
    {
        // Midpoint integration over the bounding box: an independent check of every shape.
        foreach (Profile p in new[]
                 {
                     Profile.SolidBox(0.06, 0.03), Profile.HollowBox(0.06, 0.04, 0.005),
                     Profile.Tube(0.05, 0.004), Profile.IBeam(0.1, 0.15, 0.008, 0.012),
                 })
        {
            const int n = 1200;
            double w = p.width, h = p.OuterHeight, dx = w / n, dy = h / n;
            double a = 0, ix = 0, iy = 0;
            for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double x = -w / 2 + (i + 0.5) * dx, y = -h / 2 + (j + 0.5) * dy;
                if (!Inside(p, x, y))
                    continue;
                a += dx * dy;
                ix += y * y * dx * dy;
                iy += x * x * dx * dy;
            }
            Assert.That(p.Area, Is.EqualTo(a).Within(a * 5e-3), $"{p.kind} A");
            Assert.That(p.Ix, Is.EqualTo(ix).Within(ix * 5e-3), $"{p.kind} Ix");
            Assert.That(p.Iy, Is.EqualTo(iy).Within(iy * 5e-3), $"{p.kind} Iy");
        }
    }

    static bool Inside(Profile p, double x, double y)
    {
        double ax = Math.Abs(x), ay = Math.Abs(y);
        switch (p.kind)
        {
            case ProfileKind.HollowBox:
                return ax > p.width / 2 - p.wall || ay > p.height / 2 - p.wall;
            case ProfileKind.Tube:
            {
                double r = Math.Sqrt(x * x + y * y);
                return r <= p.width / 2 && r >= p.width / 2 - p.wall;
            }
            case ProfileKind.IBeam:
                return ay >= p.height / 2 - p.flange || ax <= p.wall / 2;
            default:
                return true;
        }
    }

    // ---- Mass, inertia, cost and strength ------------------------------------------------

    [Test]
    public void Aluminium6061BoxBeamMass()
    {
        // 50 × 50 × 3 mm box, 1 m: A = 0.05² − 0.044² = 564 mm², m = 2700 × 564e-6 = 1.5228 kg.
        PartDefinition beam = Beam(Aluminium6061());
        Near(1.5228, beam.Mass, "mass");
        Near(4 * 1.5228, beam.Cost, "material price only");
        beam.cost = 3;
        Near(4 * 1.5228 + 3, beam.Cost, "material plus work");
        Assert.AreEqual(Vector3D.zero, beam.CentreOfMass);
    }

    [Test]
    public void SolidPrismInertiaMatchesBoxFormula()
    {
        Profile p = Profile.SolidBox(0.2, 0.1);
        const double rho = 7850, l = 1.5;
        double m = p.Mass(rho, l);
        Vector3D inertia = p.Inertia(rho, l);
        Near(m / 12 * (0.1 * 0.1 + l * l), inertia.x, "Ixx = m(h² + L²)/12");
        Near(m / 12 * (0.2 * 0.2 + l * l), inertia.y, "Iyy = m(w² + L²)/12");
        Near(m / 12 * (0.2 * 0.2 + 0.1 * 0.1), inertia.z, "Izz = m(w² + h²)/12");
    }

    [Test]
    public void ThinTubeInertiaAboutItsAxisIsMR2()
    {
        // As the wall shrinks, Izz → m r² with r the mean radius.
        Profile p = Profile.Tube(0.2, 1e-5);
        double m = p.Mass(1000, 1), r = (0.2 - 1e-5) / 2;
        Assert.That(p.Inertia(1000, 1).z, Is.EqualTo(m * r * r).Within(m * r * r * 1e-8));
    }

    [Test]
    public void StiffnessAndStrengthFollowTheSection()
    {
        PartDefinition beam = Beam(Aluminium6061(), 2);
        Profile p = beam.profile;
        Near(68.9e9 * p.Area / 2, beam.AxialStiffness, "EA/L");
        Near(3 * 68.9e9 * p.Ix / 8, beam.CantileverStiffness.y, "3EI/L³");
        Near(276e6 * p.Area, beam.YieldForce, "σy A");
        Near(276e6 * p.Sx, beam.YieldMoment.x, "σy S");
    }

    [Test]
    public void FixedPartUsesItsOwnMassProperties()
    {
        PartDefinition wheel = Wheel();
        Assert.AreEqual(20, wheel.Mass);
        Assert.AreEqual(1200, wheel.Cost);
        Assert.AreEqual(new Vector3D(0.9f, 0.5f, 0.5f), wheel.Inertia);
    }

    // ---- Validation ----------------------------------------------------------------------

    static void HasError(List<string> errors, string fragment) =>
        Assert.That(errors.Any(e => e.Contains(fragment)), $"expected an error containing \"{fragment}\", got:\n{string.Join("\n", errors)}");

    [Test]
    public void ValidPartsHaveNoErrors()
    {
        CollectionAssert.IsEmpty(Beam(Aluminium6061()).Validate());
        CollectionAssert.IsEmpty(Wheel().Validate());
        CollectionAssert.IsEmpty(Aluminium6061().Validate());
    }

    [Test]
    public void MissingMaterial()
    {
        HasError(Beam(null).Validate(), "material is missing");
    }

    [Test]
    public void ZeroOrNegativeLength()
    {
        HasError(Beam(Aluminium6061(), 0).Validate(), "length must be positive");
        HasError(Beam(Aluminium6061(), -1).Validate(), "length must be positive");
        HasError(Beam(Aluminium6061(), double.NaN).Validate(), "length must be positive");
    }

    [Test]
    public void CoincidentAttachPoints()
    {
        PartDefinition beam = Beam(Aluminium6061());
        beam.attachPoints = new[]
        {
            new AttachPoint(new Vector3(0, 0, 0.5f), Vector3.forward),
            new AttachPoint(new Vector3(0, 0, 0.5f), Vector3.up),
        };
        HasError(beam.Validate(), "attach points 0 and 1 coincide");
    }

    [Test]
    public void AttachPointOffTheGrid()
    {
        PartDefinition beam = Beam(Aluminium6061());
        beam.attachPoints = new[] { new AttachPoint(new Vector3(0, 0, 0.3f), Vector3.forward) };
        HasError(beam.Validate(), "off the");
        beam.attachPoints[0].snapToGrid = false;
        CollectionAssert.IsEmpty(beam.Validate());
    }

    [Test]
    public void AttachPointWithoutNormal()
    {
        PartDefinition beam = Beam(Aluminium6061());
        beam.attachPoints = new[] { new AttachPoint(Vector3.zero, Vector3.zero) };
        HasError(beam.Validate(), "needs a normal");
    }

    [Test]
    public void BadSection()
    {
        PartDefinition beam = Beam(Aluminium6061());
        beam.profile = Profile.HollowBox(0.05, 0.05, 0.03);
        HasError(beam.Validate(), "less than half");
        beam.profile = Profile.IBeam(0.1, 0.1, 0.006, 0.05);
        HasError(beam.Validate(), "flanges must be thinner");
    }

    [Test]
    public void BadId()
    {
        PartDefinition beam = Beam(Aluminium6061());
        beam.id = "";
        HasError(beam.Validate(), "id must be");
        beam.id = "Box Beam";
        HasError(beam.Validate(), "id must be");
    }

    [Test]
    public void BadFixedMassProperties()
    {
        PartDefinition wheel = Wheel();
        wheel.fixedMass = 0;
        HasError(wheel.Validate(), "fixed mass must be positive");
        wheel.fixedMass = 20;
        wheel.fixedInertia = new Vector3(3, 1, 1);
        HasError(wheel.Validate(), "not physical");
        wheel.fixedInertia = new Vector3(1, 0, 1);
        HasError(wheel.Validate(), "positive on every axis");
    }

    [Test]
    public void BadMaterialIsReportedThroughThePart()
    {
        MaterialDefinition m = Aluminium6061();
        m.density = 0;
        m.emissivity = 2;
        List<string> errors = Beam(m).Validate();
        HasError(errors, "density must be positive");
        HasError(errors, "emissivity must be between 0 and 1");
    }

    [Test]
    public void MovingJointNeedsAxisAndOrderedLimits()
    {
        PartDefinition hinge = Beam(Aluminium6061());
        hinge.joint = PartJoint.Hinge;
        hinge.jointAxis = Vector3.zero;
        hinge.jointMin = 30;
        hinge.jointMax = -30;
        List<string> errors = hinge.Validate();
        HasError(errors, "needs a joint axis");
        HasError(errors, "min ≤ max");
    }

    [Test]
    public void CatalogueRejectsDuplicateIds()
    {
        MaterialDefinition al = Aluminium6061();
        List<string> errors = PartDefinition.ValidateCatalogue(new[] { Beam(al), Beam(al), Wheel() });
        HasError(errors, "'beam-box-50x50x3' is used more than once");
        Assert.AreEqual(1, errors.Count);
    }

    [Test]
    public void ThermalDiffusivity()
    {
        MaterialDefinition m = Aluminium6061();
        Near(167 / (2700 * 896.0), m.Diffusivity, "k / (ρ c)");
    }
}
