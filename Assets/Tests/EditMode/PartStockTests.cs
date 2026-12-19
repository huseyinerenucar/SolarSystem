using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>Stage 4.1: the part ledger, the market, packing and refit bills, without a running game.</summary>
public class PartStockTests
{
    const string Me = "player", Seller = "supplier";
    static readonly StockLocation Depot = StockLocation.Site("depot"), Workshop = StockLocation.Site("workshop"),
        Crate = StockLocation.InCargo("crate-1");

    static PartCatalogue Catalogue => PartCatalogue.Main;

    class Account : IAccount
    {
        public string AccountId { get; }
        public long Balance { get; private set; }
        public readonly List<(string reference, long amount)> ledger = new();

        public Account(string id, long balance)
        {
            AccountId = id;
            Balance = balance;
        }

        public bool Spend(string reference, long amount, double time)
        {
            if (amount > Balance || ledger.Any(e => e.reference == reference))
                return false;
            Balance -= amount;
            ledger.Add((reference, -amount));
            return true;
        }

        public bool Pay(string reference, long amount, double time)
        {
            if (ledger.Any(e => e.reference == reference))
                return false;
            Balance += amount;
            ledger.Add((reference, amount));
            return true;
        }
    }

    static byte[] Write(Action<SaveWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var w = new SaveWriter(buffer))
            body(w);
        return buffer.ToArray();
    }

    static void Read(byte[] data, Action<SaveReader> body)
    {
        using var buffer = new MemoryStream(data);
        using var r = new SaveReader(buffer);
        body(r);
    }

    [Test]
    public void LedgerKeepsOwnerAndPlaceApart()
    {
        var ledger = new PartLedger();
        ledger.Add("camera", Me, Depot, 2);
        ledger.Add("camera", Seller, Depot, 5);
        ledger.Add("seat", Me, Workshop);

        Assert.AreEqual(2, ledger.Count("camera", Me, Depot));
        Assert.AreEqual(5, ledger.Count("camera", Seller, Depot));
        Assert.AreEqual(0, ledger.Count("camera", Me, Workshop));
        Assert.AreEqual(2, ledger.CountAt(Depot, Me));
        CollectionAssert.AreEqual(new[] { Depot, Workshop }, ledger.Places(Me));

        Assert.IsTrue(ledger.Move("camera", Me, Depot, Crate));
        Assert.IsFalse(ledger.Move("camera", Me, Depot, Crate, 2), "only one camera is left at the depot");
        Assert.AreEqual(1, ledger.Count("camera", Me, Depot));
        Assert.AreEqual(1, ledger.Count("camera", Me, Crate));

        Assert.AreEqual(1, ledger.MoveAll(Me, Crate, Workshop));
        Assert.AreEqual(0, ledger.CountAt(Crate, Me));
        CollectionAssert.AreEquivalent(new[] { ("camera", 1), ("seat", 1) }, ledger.At(Workshop, Me));

        Assert.IsFalse(ledger.Remove("seat", Me, Workshop, 2));
        Assert.IsTrue(ledger.Remove("seat", Me, Workshop));
        Assert.AreEqual(0, ledger.Count("seat", Me, Workshop));
        CollectionAssert.DoesNotContain(ledger.At(Workshop, Me).Select(e => e.part), "seat", "empty entries are dropped");
    }

    [Test]
    public void LedgerRefusesBadCounts()
    {
        var ledger = new PartLedger();
        ledger.Add("camera", Me, Depot, 0);
        Assert.IsEmpty(ledger.Entries.ToList(), "adding none leaves no entry");
        Assert.Throws<ArgumentOutOfRangeException>(() => ledger.Add("camera", Me, Depot, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ledger.Remove("camera", Me, Depot, -1));
    }

    [Test]
    public void LedgerSavesAndRefusesMalformedData()
    {
        var ledger = new PartLedger();
        ledger.Add("wheel-mesh-400", Me, Depot, 3);
        ledger.Add("camera", Me, Crate);
        ledger.Add("seat", Seller, Workshop, 2);
        byte[] saved = Write(ledger.Write);

        var copy = new PartLedger();
        copy.Add("junk", Me, Depot);
        Read(saved, r => copy.Read(r));
        CollectionAssert.AreEqual(ledger.Entries.ToList(), copy.Entries.ToList());

        // A negative count must throw and leave the ledger as it was.
        byte[] bad = Write(w =>
        {
            w.Write(1);
            w.Write("camera");
            w.Write(Me);
            w.Write((int)StockLocation.Kind.Site);
            w.Write("depot");
            w.Write(-2);
        });
        Assert.Throws<InvalidDataException>(() => Read(bad, r => copy.Read(r)));
        CollectionAssert.AreEqual(ledger.Entries.ToList(), copy.Entries.ToList());
    }

    const string Wheel = "wheel-mesh-400";

    [Test]
    public void UsedPartsKeepTheirIdAndWearThroughMoves()
    {
        var ledger = new PartLedger();
        PartLedger.UsedPart worn = ledger.AddUsed(Wheel, Me, Workshop, 0.2f);
        PartLedger.UsedPart light = ledger.AddUsed(Wheel, Me, Workshop, 0.125f);
        ledger.Add(Wheel, Me, Workshop);
        Assert.AreNotEqual(worn.id, light.id);
        Assert.AreEqual(3, ledger.Count(Wheel, Me, Workshop));
        CollectionAssert.AreEqual(new[] { light, worn }, ledger.Used(Wheel, Me, Workshop), "least worn first");
        CollectionAssert.AreEqual(new[] { (Wheel, 3) }, ledger.At(Workshop, Me));

        // New parts go first, then the least worn.
        CollectionAssert.AreEqual(new[] { 0f, 0.125f }, ledger.Peek(Wheel, Me, Workshop, 2));
        Assert.IsNull(ledger.Peek(Wheel, Me, Workshop, 4));
        Assert.IsTrue(ledger.Move(Wheel, Me, Workshop, Crate, 2));
        CollectionAssert.AreEqual(new[] { light }, ledger.Used(Wheel, Me, Crate));
        Assert.AreEqual(2, ledger.Count(Wheel, Me, Crate));
        CollectionAssert.AreEqual(new[] { worn }, ledger.Used(Wheel, Me, Workshop));

        Assert.AreEqual(2, ledger.MoveAll(Me, Crate, Workshop));
        CollectionAssert.AreEqual(new[] { light, worn }, ledger.Used(Wheel, Me, Workshop));
        Assert.IsTrue(ledger.Remove(Wheel, Me, Workshop, 2));
        CollectionAssert.AreEqual(new[] { worn }, ledger.Used(Wheel, Me, Workshop));
        Assert.IsTrue(ledger.Remove(Wheel, Me, Workshop));
        Assert.IsEmpty(ledger.Entries.ToList(), "a pile with only used parts is dropped when empty");

        Assert.Throws<ArgumentOutOfRangeException>(() => ledger.AddUsed(Wheel, Me, Workshop, 0f));
        Assert.Throws<ArgumentOutOfRangeException>(() => ledger.AddUsed(Wheel, Me, Workshop, float.NaN));
    }

    [Test]
    public void UsedPartsAreSavedAndOldLedgersReadAsNew()
    {
        var ledger = new PartLedger();
        ledger.Add("camera", Me, Depot, 2);
        PartLedger.UsedPart used = ledger.AddUsed(Wheel, Me, Workshop, 0.125f);
        byte[] saved = Write(ledger.Write);

        var copy = new PartLedger();
        Read(saved, r => copy.Read(r));
        CollectionAssert.AreEqual(ledger.Entries.ToList(), copy.Entries.ToList());
        CollectionAssert.AreEqual(new[] { used }, copy.Used(Wheel, Me, Workshop));
        Assert.AreNotEqual(used.id, copy.AddUsed(Wheel, Me, Workshop, 0.5f).id, "ids keep counting after a load");
        var again = new PartLedger();
        Read(saved, r => again.Read(r));
        CollectionAssert.AreEqual(saved, Write(again.Write), "a loaded ledger writes the same bytes");

        // A ledger from before used parts holds only counts.
        byte[] old = Write(w =>
        {
            w.Write(1);
            w.Write(Wheel);
            w.Write(Me);
            w.Write((int)StockLocation.Kind.Site);
            w.Write("workshop");
            w.Write(2);
        });
        Read(old, r => copy.Read(r, withUsed: false));
        Assert.AreEqual(2, copy.Count(Wheel, Me, Workshop));
        Assert.IsEmpty(copy.Used(Wheel, Me, Workshop));

        // A repeated id or a wear out of range throws and leaves the ledger as it was.
        foreach (float wear in new[] { 0f, 1.5f, float.NaN })
        {
            byte[] bad = Write(w =>
            {
                w.Write(0);
                w.Write(1);
                w.Write(1);
                w.Write(Wheel);
                w.Write(Me);
                w.Write((int)StockLocation.Kind.Site);
                w.Write("workshop");
                w.Write("part-1");
                w.Write(wear);
            });
            Assert.Throws<InvalidDataException>(() => Read(bad, r => copy.Read(r)));
            Assert.AreEqual(2, copy.Count(Wheel, Me, Workshop));
        }
        byte[] ahead = Write(w =>
        {
            w.Write(0);
            w.Write(3);
            w.Write(1);
            w.Write(Wheel);
            w.Write(Me);
            w.Write((int)StockLocation.Kind.Site);
            w.Write("workshop");
            w.Write("part-7");
            w.Write(0.1f);
        });
        Assert.Throws<InvalidDataException>(() => Read(ahead, r => copy.Read(r)), "an id past the counter would come again");
        byte[] twice = Write(w =>
        {
            w.Write(0);
            w.Write(2);
            w.Write(2);
            for (int i = 0; i < 2; i++)
            {
                w.Write(Wheel);
                w.Write(Me);
                w.Write((int)StockLocation.Kind.Site);
                w.Write("workshop");
                w.Write("part-1");
                w.Write(0.1f);
            }
        });
        Assert.Throws<InvalidDataException>(() => Read(twice, r => copy.Read(r)));
        Assert.AreEqual(2, copy.Count(Wheel, Me, Workshop));
    }

    [Test]
    public void RefitFitsStockWheelsWithTheirWearAndReturnsWornOnesUsed()
    {
        var ledger = new PartLedger();
        ledger.AddUsed(Wheel, Me, Workshop, 0.125f);
        var from = new VehicleDesign();
        var to = new VehicleDesign();
        to.parts.Add(new PlacedPart(Wheel, Vector3Int.zero));
        RefitBill bill = RefitBill.Of(from, to);
        Func<string, float> fit = bill.Fitting(ledger, Me, Workshop);
        Assert.AreEqual(0.125f, fit(Wheel));
        Assert.AreEqual(0f, fit(Wheel), "nothing more was taken");
        bill.Apply(ledger, Me, Workshop);
        Assert.AreEqual(0, ledger.Count(Wheel, Me, Workshop));

        RefitBill back = RefitBill.Of(to, from, new[] { (Wheel, 0.125f) });
        back.Apply(ledger, Me, Workshop);
        Assert.AreEqual(0.125f, ledger.Used(Wheel, Me, Workshop).Single().wear);
    }

    static (PartMarket market, PartOffer offer, Account buyer, Account seller, PartLedger ledger) Market(long money = 10000)
    {
        var market = new PartMarket();
        var offer = new PartOffer { seller = Seller, site = "depot", part = "camera", price = 1500, quantity = 3 };
        market.AddOffer(offer);
        return (market, offer, new Account(Me, money), new Account(Seller, 0), new PartLedger());
    }

    [Test]
    public void BuyingPaysAndLeavesThePartsAtTheSellersSite()
    {
        var (market, offer, buyer, seller, ledger) = Market();
        Assert.IsNull(market.Buy(buyer, seller, offer, 2, ledger, 10));
        Assert.AreEqual(10000 - 3000, buyer.Balance);
        Assert.AreEqual(3000, seller.Balance);
        Assert.AreEqual(1, offer.quantity);
        Assert.AreEqual(2, ledger.Count("camera", Me, Depot));
        Assert.AreEqual(0, ledger.Count("camera", Me, Workshop), "bought parts are not in the workshop until carried");

        Assert.IsNull(market.Buy(buyer, seller, offer, 1, ledger, 20));
        var references = buyer.ledger.Select(e => e.reference).ToList();
        Assert.AreEqual(2, references.Distinct().Count(), "every order has its own reference");
        Assert.AreEqual("Sold out", market.Buy(buyer, seller, offer, 1, ledger, 30));
    }

    [Test]
    public void BuyingIsRefusedWithoutChangingAnything()
    {
        var (market, offer, buyer, seller, ledger) = Market(money: 2000);
        Assert.AreEqual("Not enough money", market.Buy(buyer, seller, offer, 2, ledger, 0));
        Assert.AreEqual("Only 3 left", market.Buy(buyer, seller, offer, 4, ledger, 0));
        Assert.AreEqual("Nothing to buy", market.Buy(buyer, seller, offer, 0, ledger, 0));
        Assert.IsNotNull(market.Buy(seller, seller, offer, 1, ledger, 0), "a company does not buy from itself");
        Assert.AreEqual("No such offer", market.CheckBuy(buyer, new PartOffer { seller = Seller, site = "depot", part = "camera", price = 1, quantity = 1 }, 1));

        market.SetRelation(Seller, Me, Relation.Hostile);
        Assert.AreEqual("The seller does not deal with this company", market.Buy(buyer, seller, offer, 1, ledger, 0));

        Assert.AreEqual(2000, buyer.Balance);
        Assert.AreEqual(0, seller.Balance);
        Assert.AreEqual(3, offer.quantity);
        Assert.IsEmpty(ledger.Entries.ToList());
        Assert.AreEqual(0, market.Orders);

        market.SetRelation(Seller, Me, Relation.Friendly);
        Assert.IsNull(market.Buy(buyer, seller, offer, 1, ledger, 0));
    }

    [Test]
    public void MarketSavesQuantitiesAndOrders()
    {
        var (market, offer, buyer, seller, ledger) = Market();
        market.Buy(buyer, seller, offer, 2, ledger, 0);
        byte[] saved = Write(market.Write);

        // The game sets up its offers anew; the save brings back what is left and the order count.
        var (again, fresh, _, _, _) = Market();
        again.AddOffer(new PartOffer { seller = Seller, site = "depot", part = "seat", price = 100, quantity = 4 });
        Read(saved, again.Read);
        Assert.AreEqual(1, fresh.quantity);
        Assert.AreEqual(4, again.Find(Seller, "depot", "seat").quantity, "an offer the save does not know keeps its quantity");
        Assert.AreEqual(1, again.Orders);

        // A buyer after the load does not reuse an order reference.
        var buyer2 = new Account(Me, 10000);
        buyer2.ledger.AddRange(buyer.ledger);
        Assert.IsNull(again.Buy(buyer2, new Account(Seller, 0), fresh, 1, new PartLedger(), 0));
    }

    [Test]
    public void CompanySpendIsRefusedWhenShortOrRepeated()
    {
        var go = new GameObject("company");
        try
        {
            var company = go.AddComponent<Company>();
            Assert.IsTrue(company.Pay("contract", 5000, 0));
            Assert.IsFalse(company.Spend("order-1", 6000, 1));
            Assert.IsTrue(company.Spend("order-1", 2000, 1));
            Assert.IsFalse(company.Spend("order-1", 100, 2), "a reference is spent once");
            Assert.AreEqual(3000, company.Balance);
            Assert.AreEqual(-2000, company.Payments[^1].amount);
            Assert.Throws<ArgumentOutOfRangeException>(() => company.Spend("order-2", -1, 3));
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }

    [Test]
    public void PartsLieWithTheirLongestSideAlong()
    {
        foreach (PartDefinition part in Catalogue.parts)
        {
            Vector3 lying = PartPacking.LyingSize(part);
            Assert.That(lying.x, Is.GreaterThanOrEqualTo(lying.z), part.id);
            Assert.That(lying.z, Is.GreaterThanOrEqualTo(lying.y), part.id);
            Assert.That(lying.y, Is.GreaterThan(0), part.id);
        }
        PartDefinition wheel = Catalogue.Get("wheel-mesh-400");
        Assert.AreEqual(2 * wheel.wheel.radius, PartPacking.LyingSize(wheel).x, 1e-4f, "a wheel's box includes its tyre");
    }

    [Test]
    public void CratesStackAndWeighTheirParts()
    {
        PartDefinition camera = Catalogue.Get("camera"), wheel = Catalogue.Get("wheel-mesh-400");
        var (one, oneMass) = PartPacking.Crate(new[] { (wheel, 1) });
        var (two, twoMass) = PartPacking.Crate(new[] { (wheel, 2) });
        Assert.AreEqual(PartPacking.LyingSize(wheel).y + 2 * PartPacking.Margin, one.y, 1e-5f);
        Assert.AreEqual(2 * PartPacking.LyingSize(wheel).y + 2 * PartPacking.Margin, two.y, 1e-5f);
        Assert.AreEqual(one.x, two.x, 1e-6f);
        Assert.AreEqual(wheel.Mass * (1 + PartPacking.PackingPerKg) + PartPacking.CrateMass, oneMass, 1e-3);
        Assert.Greater(twoMass, oneMass);

        var (mixed, _) = PartPacking.Crate(new[] { (wheel, 1), (camera, 1) });
        Assert.AreEqual(Mathf.Max(PartPacking.LyingSize(wheel).x, PartPacking.LyingSize(camera).x) + 2 * PartPacking.Margin, mixed.x, 1e-5f);
    }

    [Test]
    public void ChoosingTakesWhatFitsAndLeavesTheRest()
    {
        PartDefinition camera = Catalogue.Get("camera"), wheel = Catalogue.Get("wheel-mesh-400");
        float limit = PartPacking.Crate(new[] { (wheel, 2) }).size.y + 1e-4f;
        bool Fits(Vector3 size) => size.y <= limit && size.x <= 1f;

        var waiting = new List<(PartDefinition, int)> { (wheel, 5), (camera, 1) };
        var chosen = PartPacking.Choose(waiting, Fits);
        Assert.AreEqual(1, chosen.Count, "two wheels fill the crate; the camera waits");
        Assert.AreEqual((wheel, 2), chosen[0]);

        Assert.IsEmpty(PartPacking.Choose(waiting, _ => false), "nothing is packed when nothing fits");
        StringAssert.Contains("2 × ", PartPacking.Describe(chosen));
    }

    [Test]
    public void EveryStarterCarriesASpareWheel()
    {
        // The tutorial's bought part must come home in a starter's cargo space.
        Vector3 crate = PartPacking.Crate(new[] { (Catalogue.Get("wheel-mesh-400"), 1) }).size;
        foreach (string id in new[] { PlayerFleet.SeatStarter, PlayerFleet.RemoteStarter })
        {
            VehicleDesign design = Catalogue.Starter(id);
            // As VehicleAssembly.TryPlaceCargo: on the floor of a cargo space, clear of the other parts.
            bool fits = design.parts.Any(p =>
            {
                Bounds space = p.ToVehicle(Catalogue.Get(p.part).cargoSpace);
                var box = new Bounds(new Vector3(space.center.x, space.min.y + 0.5f * crate.y, space.center.z), crate);
                return Vector3.Min(space.size, crate) == crate && design.parts.All(o =>
                {
                    if (o.Equals(p))
                        return true;
                    PartDefinition d = Catalogue.Get(o.part);
                    if (d.clearance.size != Vector3.zero && Overlaps(o.ToVehicle(d.clearance), box))
                        return false;
                    return d.Shapes.All(s => !s.collider || !Overlaps(o.ToVehicle(s.Bounds), box));
                });
            });
            Assert.IsTrue(fits, $"{id}: no cargo space holds a {crate} crate");
        }
    }

    [Test]
    public void OffersNoStarterCanCarryAreKnown()
    {
        PartDefinition wheel = Catalogue.Get("wheel-mesh-400"), deck = Catalogue.Get("deck-1000");
        var starters = new List<VehicleDesign>();
        foreach (string id in new[] { PlayerFleet.SeatStarter, PlayerFleet.RemoteStarter })
        {
            VehicleDesign design = Catalogue.Starter(id);
            starters.Add(design);
            Assert.IsTrue(PartCarrying.Fits(wheel, design, Catalogue), $"{id}: a crated wheel does not fit");
            Assert.IsFalse(PartCarrying.Fits(deck, design, Catalogue), $"{id}: a crated 1 m deck fits a 1 m cargo space");
            // The crate itself, not only the part: the same answer as for its size.
            Assert.AreEqual(PartCarrying.Fits(deck, design, Catalogue),
                PartCarrying.Fits(PartPacking.Crate(new[] { (deck, 1) }).size, design, Catalogue));
        }
        Assert.IsFalse(PartCarrying.TooLarge(wheel, starters, Catalogue));
        Assert.IsTrue(PartCarrying.TooLarge(deck, starters, Catalogue));
        Assert.IsFalse(PartCarrying.TooLarge(deck, new List<VehicleDesign>(), Catalogue), "without vehicles nothing is marked");

        // A vehicle without a cargo space carries nothing.
        var bare = new VehicleDesign("bare", "Bare", starters[0].parts.FindAll(p => Catalogue.Get(p.part).cargoSpace.size == Vector3.zero));
        Assert.IsFalse(PartCarrying.Fits(wheel, bare, Catalogue));
    }

    [Test]
    public void TheCargoRackCarriesWhatTheStartersCannot()
    {
        // The second job's cargo, the relay antenna crate.
        ContractDefinition second = ContractDefinition.Load(FirstContract.SecondDefinitionId);
        CollectionAssert.IsEmpty(second.Validate());
        Assert.AreEqual("cargo-rack", second.solution);
        CollectionAssert.Contains(second.clearOf, FirstContract.DefinitionId);
        Vector3 wide = second.cargoSize;
        PartDefinition rack = Catalogue.Get(second.solution);
        Assert.IsEmpty(rack.Validate());
        foreach (string id in new[] { PlayerFleet.SeatStarter, PlayerFleet.RemoteStarter })
        {
            VehicleDesign starter = Catalogue.Starter(id);
            Assert.IsFalse(PartCarrying.Fits(wide, starter, Catalogue), $"{id}: the wide crate fits without the rack");
            // The rack comes home crated on the vehicle it is for.
            Assert.IsTrue(PartCarrying.Fits(rack, starter, Catalogue), $"{id}: the crated rack does not fit");

            // Fitted on the battery bay, as the garage would.
            var fitted = new VehicleDesign(id + "-rack", "With rack", starter.parts.Append(new PlacedPart("cargo-rack", new(0, 1, -5))));
            CollectionAssert.IsEmpty(fitted.Validate(Catalogue), $"{id} with the rack");
            Assert.IsTrue(PartCarrying.Fits(wide, fitted, Catalogue), $"{id}: the wide crate does not fit on the rack");
        }

        // The first delivery pays for it.
        var go = new GameObject("Part Trade");
        try
        {
            long price = go.AddComponent<PartTrade>().Price(rack);
            Assert.LessOrEqual(price, ContractDefinition.Load(FirstContract.DefinitionId).payment);
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }

    static bool Overlaps(Bounds a, Bounds b)
    {
        Vector3 depth = Vector3.Min(a.max, b.max) - Vector3.Max(a.min, b.min);
        return Mathf.Min(depth.x, depth.y, depth.z) > 1e-3f;
    }

    [Test]
    public void RefitBillCountsOnlyTheDifference()
    {
        VehicleDesign from = Catalogue.Starter(PlayerFleet.RemoteStarter);
        var to = new VehicleDesign(from.id, from.displayName, from.parts);
        PlacedPart camera = to.parts.First(p => p.part == "camera");
        to.parts.Remove(camera);
        to.parts.Add(new PlacedPart("seat", camera.cell, camera.turns));

        RefitBill bill = RefitBill.Of(from, to);
        CollectionAssert.AreEqual(new[] { ("seat", 1) }, bill.needed);
        CollectionAssert.AreEqual(new[] { ("camera", 1) }, bill.returned);
        Assert.IsEmpty(RefitBill.Of(from, from).needed);

        var ledger = new PartLedger();
        Assert.AreEqual(1, bill.Missing(ledger, Me, Workshop, id => id).Count);
        ledger.Add("seat", Me, Depot);
        Assert.AreEqual(1, bill.Missing(ledger, Me, Workshop, id => id).Count, "a seat at the depot is not in the workshop");
        ledger.Add("seat", Me, Workshop);
        Assert.IsEmpty(bill.Missing(ledger, Me, Workshop, id => id));

        bill.Apply(ledger, Me, Workshop);
        Assert.AreEqual(0, ledger.Count("seat", Me, Workshop));
        Assert.AreEqual(1, ledger.Count("camera", Me, Workshop));
        Assert.Throws<InvalidOperationException>(() => bill.Apply(ledger, Me, Workshop));
    }
}
