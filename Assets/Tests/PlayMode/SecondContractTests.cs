using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

/// <summary>
/// Stage 4.4, tutorial steps 2–5: once the first delivery is done the second opens, a relay
/// antenna crate too wide for either starter. The contract panel leads the player through buying
/// the cargo rack, carrying it home and fitting it; with the rack a starter takes the crate and
/// the delivery is paid once. The crate waits for free ground, and saves keep the second contract
/// or give it to a game that has the first delivered without it.
/// </summary>
public partial class DrivingTests
{
    const string Rack = "cargo-rack";

    string AntennaId => job.SecondDefinition.cargoId;

    string SecondTask => ContractView.TaskLine(job.SecondContract, driver.Station, driver.Station != null ? driver.Station.transform : null);

    /// <summary>Deliver the first crate where the manned rover stands, at the base.</summary>
    IEnumerator DeliverTheFirstAtTheBase()
    {
        CargoBay bay = BayOf(PlayerFleet.SeatId);
        Assert.IsNull(bay.Load(Cargo.Find(CrateId)));
        Vector3D zone = job.Contract.zoneCentre;
        job.Contract.zoneCentre = At(bay);
        int steps = 0;
        while (job.Contract.Status == DeliveryContract.State.Open && steps++ < 500)
            loop.Advance(Step);
        Assert.AreEqual(DeliveryContract.State.Delivered, job.Contract.Status);
        yield return Run(1);
        job.Contract.zoneCentre = zone;
        Assert.IsNull(bay.Cargo, "the first crate was not handed over");
    }

    Vector3D PickupGround
    {
        get
        {
            double3 g = surface.Ground(job.Board.PickupFor(job.SecondDefinition));
            return new Vector3D(g.x, g.y, g.z);
        }
    }

    [UnityTest]
    [Timeout(900000)]
    public IEnumerator TheSecondContractNeedsTheCargoRack()
    {
        yield return BuildTrade();
        Assert.IsNull(job.SecondContract, "the second contract opened before the first was delivered");
        yield return DeliverTheFirstAtTheBase();

        DeliveryContract second = job.SecondContract;
        Assert.IsNotNull(second, "the second contract did not open after the first delivery");
        Assert.AreEqual(DeliveryContract.State.Open, second.Status);
        Assert.AreSame(Player, second.company);
        Assert.AreSame(second, job.Board.Current);
        Cargo antenna = Cargo.Find(AntennaId);
        Assert.IsNotNull(antenna?.Standing, "the antenna crate does not stand at the base");
        Assert.Less((antenna.Standing.Anchor.bodyPosition - PickupGround).magnitude, 1.0);
        Assert.GreaterOrEqual((second.zoneCentre - job.Contract.zoneCentre).magnitude, job.SecondDefinition.clearance,
            "the second zone is too close to the first");
        Assert.AreEqual(job.SecondDefinition.cargoSize, antenna.Data.size);

        // Neither starter carries it; the panel sends the player to the depot.
        foreach (string id in new[] { PlayerFleet.SeatId, PlayerFleet.RemoteId })
            Assert.AreEqual("No room for the cargo on this vehicle", BayOf(id).Load(antenna), id);
        StringAssert.Contains("Too large for your vehicles: buy a Cargo Rack at the depot (P)", SecondTask);

        PartOffer offer = trade.Market.Find(PartTrade.SupplierId, PartTrade.DepotSite, Rack);
        Assert.IsNotNull(offer, "the depot does not sell the cargo rack");
        long price = offer.price;
        StringAssert.StartsWith("Bought Cargo Rack", trade.Buy(offer, 1));
        StringAssert.Contains("fetch the Cargo Rack from the depot", SecondTask);

        driver.Take(StationOf(PlayerFleet.SeatId));
        CargoBay bay = BayOf(PlayerFleet.SeatId);
        yield return Run(1);
        yield return DriveTo(trade.DepotCentre, 5f);
        yield return Tap(Key.G);
        Assert.IsNotNull(bay.Cargo, "the rack was not crated");
        Assert.AreEqual(1, Have(Rack, StockLocation.InCargo(bay.Cargo.Data.id)));
        StringAssert.Contains("bring the Cargo Rack to the workshop", SecondTask);

        yield return DriveTo(trade.WorkshopCentre, 12f);
        yield return Tap(Key.G);
        yield return Run(1);
        Assert.AreEqual(1, Have(Rack, trade.Workshop), "the rack was not unpacked in the workshop");
        StringAssert.Contains("fit the Cargo Rack in the garage (V)", SecondTask);

        VehicleAssembly rover = AssemblyOf(PlayerFleet.SeatId);
        VehicleDesign racked = rover.Design.With(new PlacedPart(Rack, new(0, 1, -5)));
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, racked, out AssemblyJob work));
        StringAssert.Contains("the Cargo Rack is being fitted", SecondTask);
        var events = new List<string>();
        yield return FastForward(2 * AssemblyLabour.Seconds(PartCatalogue.Main.Get(Rack)), events);
        Assert.Contains($"Refit done ({work.id})", events);
        yield return null;
        loop.SetSpeed(1f);
        Assert.IsNull(rover.Busy);
        Assert.IsTrue(PartCarrying.Fits(antenna.Data.size, rover.Design, PartCatalogue.Main));
        StringAssert.DoesNotContain("Too large", SecondTask);
        yield return Run(3);
        AssertStands(rover, "with the rack");

        // The racked rover fetches the crate with G; the other starter is told it cannot.
        Assert.IsTrue(driver.Take(StationOf(PlayerFleet.RemoteId)));
        yield return Run(1);
        StringAssert.StartsWith("Too large for Rover", SecondTask);
        Assert.IsTrue(driver.Take(StationOf(PlayerFleet.SeatId)));
        yield return Run(1);
        yield return DriveTo(PickupGround, 3.5f);
        Assert.AreSame(antenna, bay.Nearest(), "the crate is out of reach");
        StringAssert.Contains("Press G to load the cargo", SecondTask);
        yield return Tap(Key.G);
        Assert.IsNotNull(bay.Cargo, "G did not load the antenna crate");
        Assert.AreEqual(AntennaId, bay.Cargo.Data.id);
        yield return Run(3);
        AssertStands(rover, "with the antenna crate");

        Vector3D zone = second.zoneCentre;
        second.zoneCentre = At(bay);
        int steps = 0;
        while (second.Status == DeliveryContract.State.Open && steps++ < 500)
            loop.Advance(Step);
        Assert.AreEqual(DeliveryContract.State.Delivered, second.Status);
        yield return Run(2);
        second.zoneCentre = zone;
        Assert.IsNull(Cargo.Find(AntennaId), "the delivered antenna crate is still in the game");
        Assert.AreEqual(job.Definition.payment + 50000 - price + job.SecondDefinition.payment, Player.Balance);
        int paid = 0;
        foreach (var p in Player.Payments)
            if (p.reference == second.GetComponent<SaveId>().id)
                paid++;
        Assert.AreEqual(1, paid, "the second contract was not paid exactly once");
    }

    /// <summary>
    /// Tutorial step 3: no other purchase may spend the money the cargo rack needs, counting the
    /// first payment while it is still to come; the rack itself is always for sale, and once the
    /// player has it the hold ends.
    /// </summary>
    [UnityTest]
    [Timeout(300000)]
    public IEnumerator TheTutorialKeepsTheMoneyForTheRack()
    {
        yield return BuildTrade();
        PartOffer wheel = WheelOffer, rack = trade.Market.Find(PartTrade.SupplierId, PartTrade.DepotSite, Rack);
        Assert.IsNotNull(rack);

        // Before the first delivery its payment counts: spending everything is allowed.
        Assert.IsTrue(Player.Spend("test-drain", Player.Balance - wheel.price, 0));
        Assert.IsNull(trade.CheckBuy(wheel), "the first payment to come was not counted");

        yield return DeliverTheFirstAtTheBase();
        Assert.IsTrue(Player.Spend("test-drain-2", Player.Balance - (rack.price + wheel.price - 1), 0));
        string held = trade.CheckBuy(wheel);
        StringAssert.StartsWith($"Keep {PartTrade.Amount(rack.price)} for the Cargo Rack", held);
        Assert.AreEqual(held, trade.Buy(wheel), "Buy did not keep the money");
        Assert.AreEqual(rack.price + wheel.price - 1, Player.Balance, "money was spent on a held purchase");
        Assert.IsTrue(Player.Pay("test-grant-2", 1, 0));
        Assert.IsNull(trade.CheckBuy(wheel), "a purchase that leaves the rack's price was held");
        Assert.IsTrue(Player.Spend("test-drain-3", 1, 0));

        Assert.IsNull(trade.CheckBuy(rack), "the rack itself was held");
        StringAssert.StartsWith("Bought Cargo Rack", trade.Buy(rack));
        Assert.IsTrue(Player.Pay("test-grant-3", 1, 0));
        Assert.IsNull(trade.CheckBuy(wheel), "the hold stayed after the rack was bought");
    }

    /// <summary>
    /// The crate waits while something stands on its place, and the panel says so; a save with the
    /// first delivered and no second gets the second on load, and a load keeps it.
    /// </summary>
    [UnityTest]
    [Timeout(600000)]
    public IEnumerator TheSecondContractWaitsForFreeGroundAndSaves()
    {
        yield return BuildJob();
        float clearance = job.pickupClearance;
        job.pickupClearance = 20f; // the rovers at the base now stand on its place
        yield return DeliverTheFirstAtTheBase();
        yield return Run(1);
        Assert.IsNull(job.SecondContract, "the crate was placed on occupied ground");
        StringAssert.Contains("waits for free ground at the base: move Rover", ContractView.TaskLine(job.Contract, null, null));
        byte[] without = GameSave.Capture(loop, null, SaveTime);

        job.pickupClearance = clearance;
        yield return Run(1);
        Assert.IsNotNull(job.SecondContract, "the crate was not placed once its ground was free");
        Assert.AreEqual("Delivered and paid", ContractView.TaskLine(job.Contract, null, null));
        Assert.AreEqual(1, Cargo.All.Count);
        byte[] with = GameSave.Capture(loop, null, SaveTime);

        for (int round = 0; round < 2; round++)
        {
            GameSave.Restore(loop, without);
            yield return null;
            Assert.IsNotNull(job.SecondContract, "a save without the second contract did not get it");
            Assert.IsNotNull(Cargo.Find(AntennaId)?.Standing);
            Assert.AreEqual(1, Cargo.All.Count);

            GameSave.Restore(loop, with);
            yield return null;
            Assert.AreEqual(1, Cargo.All.Count, "a load placed the crate again");
            Assert.AreEqual(DeliveryContract.State.Open, job.SecondContract.Status);
            CollectionAssert.AreEqual(with, GameSave.Capture(loop, null, SaveTime), "the second contract changed in the load");
        }
    }
}
