using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

/// <summary>
/// Stage 3.5: the part catalogue and the starter vehicles are valid, and the rules for putting
/// parts together refuse what cannot be built or would not drive.
/// </summary>
public class VehicleDesignTests
{
    static PartCatalogue Catalogue => PartCatalogue.Main;
    static VehicleDesign Manned => Catalogue.Starter(PlayerFleet.SeatStarter);
    static VehicleDesign Unmanned => Catalogue.Starter(PlayerFleet.RemoteStarter);

    static int Find(VehicleDesign d, string part, int skip = 0) =>
        d.parts.FindIndex(p => p.part == part && skip-- == 0);

    static void Refused(VehicleDesign d, string because)
    {
        List<string> errors = d.Validate(Catalogue);
        Assert.IsTrue(errors.Exists(e => e.Contains(because)), $"expected '{because}', got: {string.Join(" ", errors)}");
    }

    static void Accepted(VehicleDesign d) => CollectionAssert.IsEmpty(d.Validate(Catalogue));

    /// <summary>The design with one part turned into another at the same place.</summary>
    static VehicleDesign Swap(VehicleDesign d, string from, string to)
    {
        var next = new VehicleDesign(d.id, d.displayName, d.parts);
        for (int i = 0; i < next.parts.Count; i++)
            if (next.parts[i].part == from)
                next.parts[i] = new PlacedPart(to, next.parts[i].cell, next.parts[i].turns);
        return next;
    }

    [Test]
    public void CatalogueAndStartersAreValid()
    {
        CollectionAssert.IsEmpty(Catalogue.Validate());
        Assert.AreEqual(364, Manned.Mass(Catalogue), 2);
        Assert.AreEqual(365, Unmanned.Mass(Catalogue), 2);
        Assert.GreaterOrEqual(Manned.IndexOf(PartRole.Seat, Catalogue), 0);
        Assert.Less(Manned.IndexOf(PartRole.Receiver, Catalogue), 0);
        Assert.Less(Unmanned.IndexOf(PartRole.Seat, Catalogue), 0);
        Assert.GreaterOrEqual(Unmanned.IndexOf(PartRole.Camera, Catalogue), 0);
        Assert.GreaterOrEqual(Unmanned.IndexOf(PartRole.Receiver, Catalogue), 0);
    }

    [Test]
    public void PartsCanBeTakenOffSwappedAndAdded()
    {
        VehicleDesign d = Unmanned;
        int count = d.parts.Count;
        VehicleDesign bare = d.Without(Find(d, "receiver"));
        Accepted(bare);
        Assert.AreEqual(count, d.parts.Count, "taking a part off changed the original design");
        Accepted(Swap(d, "beam-box-250-2750-al", "beam-box-250-2750-st"));
        Accepted(Swap(d, "battery-1000", "deck-1000"));
        Accepted(d.With(new PlacedPart("wheel-mesh-400", new(6, 0, 0))).With(new PlacedPart("wheel-mesh-400", new(-6, 0, 0), new(0, 2, 0))));
        Assert.IsTrue(d.SameParts(new VehicleDesign("x", "y", d.parts)));
        Assert.IsFalse(d.SameParts(bare));
    }

    [Test]
    public void LoosePartsAreRefused()
    {
        Refused(Unmanned.Without(Find(Unmanned, "mast-tube-60-1250-al")), "Camera at (0.00, 1.38, 1.25) is not attached");
        Refused(Manned.With(new PlacedPart("receiver", new(0, 20, 0))), "not attached");
        // On the deck but upside down: the attach points face the same way.
        Refused(Manned.With(new PlacedPart("receiver", new(3, 1, -7), new(2, 0, 0))), "not attached");
    }

    [Test]
    public void OverlapsAreRefused()
    {
        Refused(Manned.With(new PlacedPart("deck-1000", new(0, 0, -5))), "overlap");
        // Beside the seat: no collider there, but the seated driver's shoulder is.
        Refused(Manned.With(new PlacedPart("receiver", new(3, 1, 3))), "overlap");
        // Within the reach of the wheel beside it.
        Refused(Manned.With(new PlacedPart("wheel-mesh-400", new(6, 0, -5))), "overlap");
    }

    [Test]
    public void UnknownPartsAndDoubleEquipmentAreRefused()
    {
        Refused(Manned.With(new PlacedPart("warp-drive", default)), "Unknown part 'warp-drive'");
        Refused(new VehicleDesign(), "no parts");
        Refused(Unmanned.With(new PlacedPart("receiver", new(-5, 1, -10))), "More than one receiver");
        VehicleDesign turned = Manned.Without(Find(Manned, "seat")).With(new PlacedPart("seat", new(0, 1, 3), new(0, 2, 0)));
        Refused(turned, "must face forward");
    }

    [Test]
    public void ItMustStandDriveAndSteer()
    {
        VehicleDesign d = Manned;
        int rear = Find(d, "wheel-mesh-400");
        Refused(d.Without(rear), "tip over");
        Refused(d.Without(rear).Without(Find(d.Without(rear), "wheel-mesh-400")), "tip over");
        Refused(Swap(d, "wheel-mesh-400-steer", "wheel-mesh-400"), "No wheel steers");
        VehicleDesign sideways = d.Without(rear).With(new PlacedPart("wheel-mesh-400", new(-5, 0, -11), new(0, 1, 0)));
        Refused(sideways, "does not roll forward");
    }

    [Test]
    public void WheelsMustMatch()
    {
        PartDefinition other = Object.Instantiate(Catalogue.Get("wheel-mesh-400"));
        PartCatalogue mixed = Object.Instantiate(Catalogue);
        try
        {
            other.id = "wheel-other";
            other.wheel.radius = 0.5f;
            mixed.parts = new List<PartDefinition>(Catalogue.parts) { other }.ToArray();
            mixed.Reindex();
            List<string> errors = Swap(Manned, "wheel-mesh-400", "wheel-other").Validate(mixed);
            Assert.IsTrue(errors.Exists(e => e.Contains("same size")), string.Join(" ", errors));
        }
        finally
        {
            Object.DestroyImmediate(other);
            Object.DestroyImmediate(mixed);
        }
    }

    [Test]
    public void BodyWeighsWhatItsPartsDo()
    {
        var root = new GameObject("Body");
        try
        {
            foreach (PlacedPart p in Unmanned.parts)
            {
                var part = new GameObject(p.part);
                part.transform.SetParent(root.transform, false);
                part.transform.SetLocalPositionAndRotation(p.Position, p.Rotation);
                part.AddComponent<PartMass>().definition = Catalogue.Get(p.part);
            }
            var rb = root.AddComponent<Rigidbody>();
            PartMass.Recompute(rb);
            Assert.AreEqual(Unmanned.Mass(Catalogue), rb.mass, 1e-2);

            // Centre of mass and the moment about the vertical axis, summed here in double.
            Vector3D centre = Vector3D.zero;
            foreach (PlacedPart p in Unmanned.parts)
                centre += new Vector3D(p.ToVehicle(Catalogue.Get(p.part).CentreOfMass.ToVector3())) * Catalogue.Get(p.part).Mass;
            centre *= 1 / Unmanned.Mass(Catalogue);
            Assert.Less((centre.ToVector3() - rb.centerOfMass).magnitude, 1e-4f);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }
}
