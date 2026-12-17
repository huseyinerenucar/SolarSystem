using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

/// <summary>
/// Stage 4.1: parts are bought at the supplier's depot, wait there, are carried home in a crate
/// with G and go into the workshop's stock when the crate is put down there; refits take their
/// parts from that stock. Saves keep the money, the parts and the crate on the way.
/// </summary>
public partial class DrivingTests
{
    const string Wheel = "wheel-mesh-400";
    PartTrade trade;

    /// <summary>The contract of <see cref="BuildJob"/> with the part trade, its depot close by.</summary>
    IEnumerator BuildTrade()
    {
        yield return BuildJob();
        yield return BuildTradeOnly();
    }

    int Have(string part, StockLocation at) => trade.Ledger.Count(part, job.Company.AccountId, at);

    PartOffer WheelOffer => trade.Market.Find(PartTrade.SupplierId, PartTrade.DepotSite, Wheel);

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator BoughtPartsAreCarriedHomeInACrate()
    {
        yield return BuildTrade();
        foreach (PartTrade.Lot lot in trade.startingStock)
            Assert.AreEqual(lot.count, Have(lot.part, trade.Workshop), "the base did not start with its stock");
        PartOffer offer = WheelOffer;
        int offered = offer.quantity;
        StringAssert.StartsWith("Bought 2 × Wheel", trade.Buy(offer, 2));
        Assert.AreEqual(50000 - 2 * offer.price, job.Company.Balance);
        Assert.AreEqual(2 * offer.price, trade.Supplier.Balance);
        Assert.AreEqual(offered - 2, offer.quantity);
        Assert.AreEqual(2, Have(Wheel, trade.Depot));
        Assert.AreEqual(0, Have(Wheel, trade.Workshop), "bought parts are in the workshop before they were carried");
        StringAssert.Contains("At the depot: 2 × Wheel", PartsView.Holdings(trade));

        driver.Take(StationOf(PlayerFleet.SeatId));
        CargoBay bay = BayOf(PlayerFleet.SeatId);
        float empty = MassOf(bay);
        yield return Run(1);
        Assert.IsFalse(trade.HasWaiting(bay), "the workshop's own parts would be packed");
        yield return DriveTo(trade.DepotCentre, 5f);
        Assert.AreEqual(PartTrade.DepotSite, trade.SiteOf(bay));
        Assert.IsTrue(trade.HasWaiting(bay));
        yield return Tap(Key.G);
        Assert.IsNotNull(bay.Cargo, "G did not collect the parts");
        string crate = bay.Cargo.Data.id;
        // A crated wheel is 0.61 m tall: one fits in the 0.8 m cargo space, the other waits.
        Assert.AreEqual(1, Have(Wheel, StockLocation.InCargo(crate)));
        Assert.AreEqual(1, Have(Wheel, trade.Depot));
        Assert.Greater(MassOf(bay), empty + (float)PartCatalogue.Main.Get(Wheel).Mass);
        yield return Run(3);
        AssertStands(AssemblyOf(PlayerFleet.SeatId), "with the crate");

        yield return DriveTo(trade.WorkshopCentre, 12f);
        Assert.AreEqual(PartTrade.WorkshopSite, trade.SiteOf(bay));
        yield return Tap(Key.G);
        Assert.IsNull(bay.Cargo, "G did not put the crate down");
        yield return Run(1);
        Assert.IsNull(Cargo.Find(crate), "the crate was not unpacked");
        Assert.AreEqual(1, Have(Wheel, trade.Workshop));
        Assert.AreEqual(0, Have(Wheel, StockLocation.InCargo(crate)));
        Assert.AreEqual(empty, MassOf(bay), 0.01f);
        Assert.AreEqual(1, Cargo.All.Count, "only the contract's crate is left");
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator RefitsTakeTheirPartsFromTheWorkshop()
    {
        yield return BuildTrade();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign before = rover.Design;
        VehicleDesign axle = before
            .With(new PlacedPart(Wheel, new(-6, 0, 0), new(0, 2, 0)))
            .With(new PlacedPart(Wheel, new(6, 0, 0)));

        StringAssert.Contains("2 × Wheel not in the workshop", string.Join(" ", trade.Refit(rover, axle)));
        Assert.AreSame(before, rover.Design);

        // Two wheels bought but still at the depot do not count.
        trade.Buy(WheelOffer, 2);
        StringAssert.Contains("not in the workshop", string.Join(" ", trade.Refit(rover, axle)));

        trade.Ledger.Move(Wheel, job.Company.AccountId, trade.Depot, trade.Workshop, 2);
        CollectionAssert.IsEmpty(trade.Refit(rover, axle));
        Assert.AreEqual(axle.parts.Count, rover.Design.parts.Count);
        Assert.AreEqual(0, Have(Wheel, trade.Workshop));
        yield return Run(3);
        AssertStands(rover, "with a third axle");

        CollectionAssert.IsEmpty(trade.Refit(rover, before));
        Assert.AreEqual(2, Have(Wheel, trade.Workshop), "the wheels taken off did not go back to the stock");
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator SavesKeepThePartsAndTheCrateOnTheWay()
    {
        yield return BuildTrade();
        trade.Buy(WheelOffer, 1);
        long balance = job.Company.Balance;
        CargoBay bay = BayOf(PlayerFleet.SeatId);

        // A crate packed at the base stands in for one packed at the depot.
        trade.Ledger.Move(Wheel, job.Company.AccountId, trade.Depot, StockLocation.Site("test-site"));
        var item = new Cargo.Item { id = trade.Stock.NextCrateId(), displayName = "Parts (Wheel)", mass = 40, size = PartPacking.Crate(new[] { (PartCatalogue.Main.Get(Wheel), 1) }).size };
        Assert.IsNull(bay.Take(item));
        trade.Ledger.Move(Wheel, job.Company.AccountId, StockLocation.Site("test-site"), StockLocation.InCargo(item.id));
        yield return Run(3);
        byte[] carried = GameSave.Capture(loop, null, SaveTime);
        int left = WheelOffer.quantity;

        trade.Buy(WheelOffer, 3);
        StringAssert.Contains("unloaded", bay.Toggle());
        yield return Run(1);
        Assert.AreEqual(1, Have(Wheel, trade.Workshop));

        for (int round = 0; round < 2; round++)
        {
            GameSave.Restore(loop, carried);
            yield return null;
            Assert.AreEqual(balance, job.Company.Balance);
            Assert.AreEqual(left, WheelOffer.quantity, "the depot's quantities were not saved");
            Assert.AreEqual(1, Have(Wheel, StockLocation.InCargo(item.id)));
            Assert.AreEqual(0, Have(Wheel, trade.Workshop));
            Assert.IsNotNull(BayOf(PlayerFleet.SeatId).Cargo);
            Assert.AreEqual(item.id, BayOf(PlayerFleet.SeatId).Cargo.Data.id);
            CollectionAssert.AreEqual(carried, GameSave.Capture(loop, null, SaveTime), "the parts changed in the load");
            yield return Run(2);
            AssertStands(AssemblyOf(PlayerFleet.SeatId), "loaded with parts");

            // New crates after the load do not reuse the saved one's id, nor orders their references.
            Assert.AreNotEqual(item.id, trade.Stock.NextCrateId());
            StringAssert.StartsWith("Bought", trade.Buy(WheelOffer, 1));

            StringAssert.Contains("unloaded", BayOf(PlayerFleet.SeatId).Toggle());
            yield return Run(1);
            Assert.AreEqual(1, Have(Wheel, trade.Workshop), "the loaded crate was not unpacked");
        }
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator ASaveFromBeforeTheTradeGetsTheStartingStock()
    {
        yield return BuildJob();
        yield return Run(1);
        byte[] old = GameSave.Capture(loop);
        yield return BuildTradeOnly();
        trade.Buy(WheelOffer, 1);
        GameSave.Restore(loop, old);
        yield return null;
        Assert.IsNotNull(trade.Stock, "the stock was not made again");
        Assert.AreEqual(0, Have(Wheel, trade.Depot));
        foreach (PartTrade.Lot lot in trade.startingStock)
            Assert.AreEqual(lot.count, Have(lot.part, trade.Workshop));
        Assert.AreEqual(0, job.Company.Balance);
        Assert.AreEqual(trade.offers.First(l => l.part == Wheel).count, WheelOffer.quantity);
        Assert.AreEqual(1, Object.FindObjectsByType<PartStock>().Length);
        Assert.AreEqual(2, Object.FindObjectsByType<Company>().Length, "the player's company and the supplier");
    }

    /// <summary><see cref="BuildTrade"/> on a job that is already built.</summary>
    IEnumerator BuildTradeOnly()
    {
        GameObject go = Make("Part Trade");
        go.SetActive(false);
        trade = go.AddComponent<PartTrade>();
        trade.contract = job;
        trade.minDistance = 60;
        trade.maxDistance = 300;
        trade.zoneClearance = 40;
        trade.maxSiteSlope = 12;
        trade.maxWaySlope = 18;
        go.SetActive(true);
        for (int i = 0; i < 100 && !trade.Ready; i++)
            yield return null;
        Assert.IsTrue(trade.Ready, "the part trade did not start");
        Assert.IsTrue(job.Company.Pay("test-grant", 50000, 0));
    }
}
