using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

/// <summary>
/// Stage 4.3: wheels wear on regolith, lose grip and keep their wear through saves and refits.
/// The workshop replaces worn wheels with new ones from stock.
/// </summary>
public partial class DrivingTests
{
    [UnityTest]
    [Timeout(300000)]
    public IEnumerator WheelsWearOnRegolithAndRestWhileParked()
    {
        yield return Build();
        yield return Run(8);
        VehicleAssembly rover = AssemblyOf(PlayerFleet.SeatId);
        SuspensionVehicle vehicle = StationOf(PlayerFleet.SeatId).Vehicle;
        Assert.IsTrue(vehicle.Body.IsSleeping());
        float[] parked = rover.WheelWearByPart();
        yield return Run(2);
        CollectionAssert.AreEqual(parked, rover.WheelWearByPart());

        yield return Tap(Key.F);
        yield return Press(Key.W);
        yield return Run(5);
        yield return Press();
        float[] driven = rover.WheelWearByPart();
        for (int i = 0; i < driven.Length; i++)
            if (PartCatalogue.Main.Get(rover.Design.parts[i].part).role == PartRole.Wheel)
                Assert.Greater(driven[i], parked[i], $"wheel at part {i} did not wear");
            else
                Assert.AreEqual(0f, driven[i]);

        byte[] saved = GameSave.Capture(loop, null, SaveTime);
        GameSave.Restore(loop, saved);
        yield return null;
        float[] loaded = AssemblyOf(PlayerFleet.SeatId).WheelWearByPart();
        Assert.AreEqual(driven.Length, loaded.Length);
        for (int i = 0; i < loaded.Length; i++)
            CollectionAssert.AreEqual(System.BitConverter.GetBytes(driven[i]), System.BitConverter.GetBytes(loaded[i]));
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator WornWheelsGripLessEvenOnHardGroundWhichDoesNotWearThem()
    {
        yield return Build();
        SuspensionVehicle vehicle = StationOf(PlayerFleet.SeatId).Vehicle;
        // With both friction coefficients at one, a new tyre's limit equals its load.
        vehicle.defaultSoil = Soil.Hard(1f, 1f);
        vehicle.RefreshSoil();
        vehicle.SetWear(0, 0.5f);
        yield return Run(5);
        yield return Tap(Key.F);
        yield return Press(Key.W);
        yield return Run(3);
        yield return Press();
        SuspensionVehicle.Wheel worn = vehicle.wheels[0], fresh = vehicle.wheels[1];
        Assert.Greater(vehicle.Body.linearVelocity.magnitude, 0.1f);
        Assert.AreEqual(0.5f, worn.Wear);
        Assert.AreEqual(0f, fresh.Wear);
        Assert.Greater(fresh.Load, 0f);
        Assert.AreEqual(fresh.Load, fresh.TractionLimit);
        Assert.Less(worn.TractionLimit, worn.Load);
        Assert.AreEqual(worn.Load * WheelWear.Grip(0.5f), worn.TractionLimit);
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator RenewalReservesOneWheelAndSurvivesALoad()
    {
        yield return BuildTrade();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign before = rover.Design;
        SuspensionVehicle vehicle = StationOf(PlayerFleet.RemoteId).Vehicle;
        int rear = vehicle.wheels.Length - 1;
        vehicle.SetWear(rear, WheelWear.ScrapAt);
        vehicle.SetWear(rear - 1, 0.125f);
        StringAssert.Contains("1 × Wheel not in the workshop", string.Join(" ", trade.StartRenewal(rover)));
        Assert.IsNull(trade.JobOf(rover));
        Assert.IsNull(rover.Busy);
        Assert.AreEqual(WheelWear.ScrapAt, vehicle.wheels[rear].Wear);

        StockTwoWheels();
        CollectionAssert.IsEmpty(trade.StartRenewal(rover));
        AssemblyJob work = trade.JobOf(rover);
        double labour = 2 * AssemblyLabour.Seconds(PartCatalogue.Main.Get(Wheel));
        Assert.AreEqual(labour, work.end - work.start, 1e-9);
        Assert.AreEqual(1, Have(Wheel, trade.Workshop));
        Assert.AreEqual(1, Have(Wheel, work.Reserved));
        Assert.IsFalse(StationOf(PlayerFleet.RemoteId).Take());
        yield return Run(1);
        Assert.AreEqual(WheelWear.ScrapAt, vehicle.wheels[rear].Wear);
        byte[] saved = GameSave.Capture(loop, null, SaveTime);

        trade.CancelAssembly(work);
        Assert.IsNull(rover.Busy);
        Assert.AreEqual(2, Have(Wheel, trade.Workshop));
        Assert.AreEqual(0, Have(Wheel, work.Reserved));
        Assert.AreEqual(WheelWear.ScrapAt, vehicle.wheels[rear].Wear);

        GameSave.Restore(loop, saved);
        yield return null;
        rover = AssemblyOf(PlayerFleet.RemoteId);
        Assert.IsNotNull(rover.Busy);
        Assert.AreEqual(1, Have(Wheel, trade.JobOf(rover).Reserved));
        CollectionAssert.AreEqual(saved, GameSave.Capture(loop, null, SaveTime));
        yield return FastForward(2 * labour, new List<string>());
        yield return null;
        Assert.AreEqual(work.end, loop.Clock.Time, 0.05);
        loop.SetSpeed(1f);
        Assert.IsNull(trade.JobOf(rover));
        Assert.IsNull(rover.Busy);
        Assert.IsTrue(rover.Design.SameParts(before));
        vehicle = StationOf(PlayerFleet.RemoteId).Vehicle;
        Assert.AreEqual(0f, vehicle.wheels[rear].Wear);
        Assert.AreEqual(0.125f, vehicle.wheels[rear - 1].Wear);
        Assert.AreEqual(1, Have(Wheel, trade.Workshop));
        Assert.AreEqual(0, Have(Wheel, work.Reserved));
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator GarageRenewsTheFittedWheelsOnlyWhenAllKindsAreInStock()
    {
        yield return BuildTrade();
        StockTwoWheels();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.SeatId);
        SuspensionVehicle vehicle = StationOf(PlayerFleet.SeatId).Vehicle;
        int rear = vehicle.wheels.Length - 1;
        vehicle.SetWear(0, 0.5f);
        vehicle.SetWear(rear, WheelWear.ScrapAt);
        var garage = driver.gameObject.AddComponent<Garage>();
        garage.PointerOverride = UnityEngine.Vector2.zero;
        garage.Open(rover);
        Assert.IsTrue(garage.IsOpen);
        int removed = rover.Design.parts.FindLastIndex(p => p.part == Wheel);
        garage.Draft.Remove(removed);
        string status = GarageView.Status(trade, garage);
        StringAssert.Contains("50%*", status);
        StringAssert.Contains("25%*", status);
        StringAssert.Contains("Renew 2", status);
        StringAssert.DoesNotContain("Gives back", status);

        yield return Tap(Key.N);
        Assert.IsNull(garage.Job);
        Assert.IsNull(rover.Busy);
        Assert.AreEqual(2, Have(Wheel, trade.Workshop));
        string steered = rover.Design.parts[rover.Design.IndexOf(PartRole.Wheel, PartCatalogue.Main)].part;
        trade.Ledger.Add(steered, trade.Player.AccountId, trade.Workshop);
        yield return Tap(Key.N);
        Assert.IsNotNull(garage.Job);
        Assert.AreEqual(1, Have(steered, garage.Job.Reserved));
        Assert.AreEqual(1, Have(Wheel, garage.Job.Reserved));
        garage.CancelWork();
        Assert.AreEqual(1, Have(steered, trade.Workshop));
        Assert.AreEqual(2, Have(Wheel, trade.Workshop));
        Assert.AreEqual(rover.Design.parts.Count - 1, garage.Draft.Design.parts.Count);
        garage.Close();
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator RemovingAnAxleReturnsOnlyItsServiceableWheel()
    {
        yield return BuildTrade();
        StockTwoWheels();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign starter = rover.Design;
        SuspensionVehicle vehicle = StationOf(PlayerFleet.RemoteId).Vehicle;
        vehicle.SetWear(0, 0.5f);
        CollectionAssert.IsEmpty(trade.Refit(rover, ThirdAxle(starter)));
        Assert.AreEqual(0.5f, vehicle.wheels[0].Wear);
        yield return Run(5);
        float retained = vehicle.wheels[0].Wear;
        int last = vehicle.wheels.Length - 1;
        vehicle.SetWear(last, 0.75f);
        vehicle.SetWear(last - 1, 0.125f);
        Assert.AreEqual(0.75f, rover.WearOf(rover.Design.parts.Count - 1));
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, starter, out AssemblyJob work));
        Assert.AreEqual(0, Have(Wheel, trade.Workshop));
        yield return FastForward(2 * (work.end - work.start), new List<string>());
        yield return null;
        loop.SetSpeed(1f);
        Assert.IsTrue(rover.Design.SameParts(starter));
        Assert.AreEqual(1, Have(Wheel, trade.Workshop), "the 75% wheel is scrapped");
        Assert.AreEqual(retained, vehicle.wheels[0].Wear);
        string owner = trade.Player.AccountId;
        IReadOnlyList<PartLedger.UsedPart> back = trade.Ledger.Used(Wheel, owner, trade.Workshop);
        Assert.AreEqual(1, back.Count, "the 12.5% wheel goes back used, not new");
        PartLedger.UsedPart used = back[0];
        Assert.AreEqual(0.125f, used.wear);

        // Reserved for a job, given back, saved and fitted again, the used wheel keeps its wear.
        trade.Ledger.Add(Wheel, owner, trade.Workshop);
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, ThirdAxle(starter), out work));
        Assert.AreEqual(0, Have(Wheel, trade.Workshop));
        CollectionAssert.AreEqual(new[] { used }, trade.Ledger.Used(Wheel, owner, work.Reserved));
        trade.CancelAssembly(work);
        CollectionAssert.AreEqual(new[] { used }, trade.Ledger.Used(Wheel, owner, trade.Workshop));
        Assert.AreEqual(2, Have(Wheel, trade.Workshop));
        byte[] saved = GameSave.Capture(loop, null, SaveTime);
        Assert.IsTrue(trade.Ledger.Remove(Wheel, owner, trade.Workshop, 2));

        GameSave.Restore(loop, saved);
        yield return null;
        rover = AssemblyOf(PlayerFleet.RemoteId);
        CollectionAssert.AreEqual(new[] { used }, trade.Ledger.Used(Wheel, owner, trade.Workshop));
        Assert.AreEqual(2, Have(Wheel, trade.Workshop));
        CollectionAssert.IsEmpty(trade.Refit(rover, ThirdAxle(starter)));
        int n = rover.Design.parts.Count;
        Assert.AreEqual(0f, rover.WearOf(n - 2), "the new wheel is fitted first, in design order");
        Assert.AreEqual(0.125f, rover.WearOf(n - 1));
        Assert.AreEqual(0, Have(Wheel, trade.Workshop));
    }

    [UnityTest]
    public IEnumerator OlderSuspensionBlocksStartWithFreshWheels()
    {
        SuspensionVehicle vehicle = Make("Old vehicle").AddComponent<SuspensionVehicle>();
        vehicle.wheels = new[] { new SuspensionVehicle.Wheel(), new SuspensionVehicle.Wheel() };
        for (int version = 1; version <= 2; version++)
        {
            using var buffer = new MemoryStream();
            using (var w = new SaveWriter(buffer))
            {
                w.Write(0f); // throttle
                w.Write(0f); // brake
                w.Write(0f); // steer angle
                w.Write(false);
                w.Write(0); // still steps
                w.Write(vehicle.wheels.Length);
                for (int i = 0; i < vehicle.wheels.Length; i++)
                {
                    vehicle.SetWear(i, 1f);
                    w.Write(true);
                    w.Write(0.1f);
                    w.Write(0.1f);
                    w.Write(0f);
                    w.Write(100f + i);
                    w.Write(false);
                    if (version == 2)
                        w.Write(3f + i);
                }
            }
            buffer.Position = 0;
            using var r = new SaveReader(buffer) { StateVersion = version };
            vehicle.ReadState(r);
            Assert.IsTrue(r.AtEnd);
            for (int i = 0; i < vehicle.wheels.Length; i++)
            {
                Assert.AreEqual(100f + i, vehicle.wheels[i].Load);
                Assert.AreEqual(version == 2 ? 3f + i : 0f, vehicle.wheels[i].Spin);
                Assert.AreEqual(0f, vehicle.wheels[i].Wear);
            }
        }
        yield break;
    }
}
