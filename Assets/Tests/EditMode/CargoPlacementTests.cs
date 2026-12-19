using System.Linq;
using NUnit.Framework;
using UnityEngine;

/// <summary>
/// Where long cargo stands (stage 4.4, <see cref="CargoPlacement"/>): the third tutorial job's
/// girder needs several level cargo spaces in line with a clear lane, which no starter has until
/// its cargo bed is lengthened from the starting stock.
/// </summary>
public class CargoPlacementTests
{
    static PartCatalogue Catalogue => PartCatalogue.Main;

    static ContractDefinition Girder => ContractDefinition.Load(FirstContract.ThirdDefinitionId);

    static CargoPlacement.Shape GirderShape => Girder.CargoItem().Shape;

    /// <summary>The unmanned starter with its mast and camera moved to the left side, out of the lane.</summary>
    static VehicleDesign MastAside(params PlacedPart[] more)
    {
        VehicleDesign starter = Catalogue.Starter(PlayerFleet.RemoteStarter);
        var parts = starter.parts.Where(p => p.part != "mast-tube-60-1250-al" && p.part != "camera").ToList();
        parts.Add(new PlacedPart("mast-tube-60-1250-al", new(-5, 6, 10), new(-1, 0, 0)));
        parts.Add(new PlacedPart("camera", new(-5, 11, 10)));
        parts.AddRange(more);
        return new VehicleDesign("mast-aside", "Mast aside", parts);
    }

    /// <summary>The starting stock's two 1 m beams and deck panel lengthen the cargo bed behind the front cross beam.</summary>
    static VehicleDesign Extended() => MastAside(
        new PlacedPart("beam-box-250-1000-al", new(-5, 0, 15)),
        new PlacedPart("beam-box-250-1000-al", new(5, 0, 15)),
        new PlacedPart("deck-1000", new(0, 0, 15)));

    [Test]
    public void TheGirderContractIsValid()
    {
        ContractDefinition girder = Girder;
        CollectionAssert.IsEmpty(girder.Validate());
        Assert.AreEqual(FirstContract.ThirdDefinitionId, girder.id);
        Assert.IsTrue(string.IsNullOrEmpty(girder.solution), "the girder job is solved in the garage, not by buying a part");
        Assert.AreEqual(5f, girder.cargoSize.z);
        Assert.Greater(girder.cargoOverhang, 0f);
        CollectionAssert.Contains(girder.clearOf, FirstContract.DefinitionId);
        CollectionAssert.Contains(girder.clearOf, FirstContract.SecondDefinitionId);
        Assert.IsTrue(GirderShape.Spans);
    }

    [Test]
    public void NeitherStarterCarriesTheGirder()
    {
        Assert.IsFalse(PartCarrying.Fits(GirderShape, Catalogue.Starter(PlayerFleet.SeatStarter), Catalogue, out string manned));
        Assert.AreEqual("Support span 2.20 / 2.50 m · lane blocked by Seat", manned);
        Assert.IsFalse(PartCarrying.Fits(GirderShape, Catalogue.Starter(PlayerFleet.RemoteStarter), Catalogue, out string unmanned));
        StringAssert.StartsWith("Support span 2.20 / 2.50 m · lane blocked by ", unmanned);
        StringAssert.Contains("Mast", unmanned);
    }

    [Test]
    public void MovingTheMastAloneIsNotEnough()
    {
        VehicleDesign design = MastAside();
        CollectionAssert.IsEmpty(design.Validate(Catalogue));
        Assert.IsFalse(PartCarrying.Fits(GirderShape, design, Catalogue, out string why));
        Assert.AreEqual("Support span 2.20 / 2.50 m", why);
    }

    [Test]
    public void TheStartingStockLengthensTheBedEnough()
    {
        VehicleDesign design = Extended();
        CollectionAssert.IsEmpty(design.Validate(Catalogue));
        Assert.IsTrue(CargoPlacement.TryFind(design, Catalogue, GirderShape, out CargoPlacement at, out string why), why);
        Assert.IsTrue(at.spans);
        Assert.AreEqual(3, at.supports.Length, "battery bay, deck panel and the new deck panel");
        Assert.AreEqual(-1.075f, at.footMin, 1e-4f);
        Assert.AreEqual(2.375f, at.footMax, 1e-4f);
        Assert.AreEqual(0.65f, at.centre.z, 1e-4f);
        Assert.AreEqual(0f, at.centre.x, 1e-4f);
        Assert.AreEqual(0.125f + 0.125f, at.centre.y, 1e-4f, "the girder lies on the floors");
        Assert.AreEqual(Catalogue.Get("battery-1000").cargoTieDown + 2 * Catalogue.Get("deck-1000").cargoTieDown, at.tieDown, 1e-3f);

        // The deck panel alone, without the beams beside it, is the shortest way.
        VehicleDesign deckOnly = MastAside(new PlacedPart("deck-1000", new(0, 0, 15)));
        CollectionAssert.IsEmpty(deckOnly.Validate(Catalogue));
        Assert.IsTrue(PartCarrying.Fits(GirderShape, deckOnly, Catalogue, out why), why);
    }

    [Test]
    public void ThePlacementIsFoundAgainFromWhereTheCargoStands()
    {
        VehicleDesign design = Extended();
        Assert.IsTrue(CargoPlacement.TryFind(design, Catalogue, GirderShape, out CargoPlacement found, out _));
        CargoPlacement again = CargoPlacement.At(design, Catalogue, GirderShape, found.centre);
        Assert.AreEqual(found.centre, again.centre);
        Assert.AreEqual(found.tieDown, again.tieDown);
        Assert.AreEqual(found.footMin, again.footMin);
        Assert.AreEqual(found.footMax, again.footMax);
        CollectionAssert.AreEqual(found.supports.Select(s => s.part), again.supports.Select(s => s.part));
    }

    [Test]
    public void TheOverhangAndTheWeightMustBeOverTheSupports()
    {
        VehicleDesign design = Extended();
        CargoPlacement.Shape tight = GirderShape;
        tight.overhang = 0.1f; // 0.5 m allowed; the bed leaves 0.775 m at each end
        Assert.IsFalse(PartCarrying.Fits(tight, design, Catalogue, out string why));
        StringAssert.StartsWith("Support span 3.45 / 4.00 m", why);

        CargoPlacement.Shape heavyEnd = GirderShape;
        heavyEnd.centreOfMass = new Vector3(0, 0, 2.4f);
        Assert.IsFalse(PartCarrying.Fits(heavyEnd, design, Catalogue, out why));
        Assert.AreEqual("Its weight is not over the supports", why);
    }

    [Test]
    public void OrdinaryCratesKeepTheirPlaces()
    {
        // A crate still stands on one cargo space; the girder's rule is opt-in.
        foreach (string id in new[] { PlayerFleet.SeatStarter, PlayerFleet.RemoteStarter })
        {
            VehicleDesign starter = Catalogue.Starter(id);
            Assert.IsTrue(CargoPlacement.TryFind(starter, Catalogue, CargoPlacement.Shape.Box(new Vector3(0.5f, 0.3f, 0.5f)), out CargoPlacement at, out _), id);
            Assert.IsFalse(at.spans);
            Assert.AreEqual(1, at.supports.Length);
            Assert.IsFalse(PartCarrying.Fits(new Vector3(0.25f, 0.25f, 5f), starter, Catalogue), $"{id}: a 5 m crate fits");
        }
    }

    [Test]
    public void ALashingFarFromThePivotKeepsTheGirderFromTipping()
    {
        // Braking with the weight near the front support: the girder pivots on the front edge of
        // the footprint. A lashing at that edge has no lever; one at the rear support has 3 m.
        Cargo.Item item = Girder.CargoItem();
        item.centreOfMass = new Vector3(0, 0, 1.6f);
        var load = item.Restraint(8000f);
        load.footMin = -1.725f;
        load.footMax = 1.725f;
        var braking = new Vector3(0, 1.62f, -3f);

        load.lashings = new[] { new CargoRestraint.Lashing { z = 1.725f, capacity = 8000f } };
        Assert.AreEqual(CargoRestraint.Outcome.Tips, CargoRestraint.Check(load, braking).outcome);
        Assert.AreEqual(CargoRestraint.Outcome.Tips, CargoRestraint.Check(load, braking + new Vector3(0.1f, 0, 0)).outcome,
            "a slight sideways push must not borrow the side edge's lever against tipping forward");

        load.lashings = new[] { new CargoRestraint.Lashing { z = -1.4f, capacity = 8000f } };
        Assert.AreEqual(CargoRestraint.Outcome.Held, CargoRestraint.Check(load, braking).outcome);
    }

    [Test]
    public void AHeavyEndMovesTheGirderOverTheSupports()
    {
        CargoPlacement.Shape shape = GirderShape;
        shape.centreOfMass = new Vector3(0, 0, 2f);
        Assert.IsTrue(CargoPlacement.TryFind(Extended(), Catalogue, shape, out CargoPlacement at, out string why), why);
        float mass = at.centre.z + shape.centreOfMass.z;
        Assert.Greater(mass, at.footMin);
        Assert.Less(mass, at.footMax);
        Assert.Less(at.centre.z, 0.65f, "the girder did not move back to bring its weight over the supports");
    }

    [Test]
    public void AnUpsideDownDeckIsNoSupport()
    {
        var flipped = new Vector3Int(0, 0, 2);
        var design = new VehicleDesign("flipped", "Flipped", new[]
        {
            new PlacedPart("deck-1000", new(0, 0, 0), flipped),
            new PlacedPart("deck-1000", new(0, 0, 20), flipped),
        }.ToList());
        Assert.IsFalse(CargoPlacement.TryFind(design, Catalogue, GirderShape, out _, out string why));
        Assert.AreEqual("No cargo space wide enough", why);
    }

    [Test]
    public void SidewaysTheLongRuleMatchesTheOrdinaryOne()
    {
        Cargo.Item item = Girder.CargoItem();
        CargoRestraint.Load box = item.Restraint(6000f);
        CargoRestraint.Load spanning = box;
        spanning.footMin = -1.725f;
        spanning.footMax = 1.725f;
        spanning.lashings = new[]
        {
            new CargoRestraint.Lashing { z = -1.4f, capacity = 4000f },
            new CargoRestraint.Lashing { z = 1.2f, capacity = 2000f },
        };
        var side = new Vector3(40f, 1.62f, 0f);
        Assert.AreEqual(CargoRestraint.Check(box, side).usage, CargoRestraint.Check(spanning, side).usage, 1e-4f);
    }

    [Test]
    public void TheGirderSavesItsRule()
    {
        Cargo.Item item = Girder.CargoItem();
        using var buffer = new System.IO.MemoryStream();
        using (var w = new SaveWriter(buffer))
            Cargo.Write(w, item);
        using var r = new SaveReader(new System.IO.MemoryStream(buffer.ToArray()));
        Cargo.Item back = Cargo.Read(r, Cargo.Format);
        Assert.AreEqual(item.overhang, back.overhang);
        Assert.AreEqual(item.look, back.look);
        Assert.AreEqual(item.size, back.size);
    }
}
