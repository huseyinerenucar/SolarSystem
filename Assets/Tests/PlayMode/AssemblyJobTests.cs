using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

/// <summary>
/// Stage 4.2: a refit in the workshop takes time. The parts it needs leave the stock when it
/// starts, the vehicle keeps its old parts and is locked until it ends, fast-forward stops when it
/// is done, and a cancel gives everything back. Saves keep the work under way.
/// </summary>
public partial class DrivingTests
{
    VehicleDesign ThirdAxle(VehicleDesign d) => d
        .With(new PlacedPart(Wheel, new(-6, 0, 0), new(0, 2, 0)))
        .With(new PlacedPart(Wheel, new(6, 0, 0)));

    void StockTwoWheels()
    {
        trade.Buy(WheelOffer, 2);
        trade.Ledger.Move(Wheel, job.Company.AccountId, trade.Depot, trade.Workshop, 2);
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator ARefitTakesTimeAndLocksTheVehicle()
    {
        yield return BuildTrade();
        StockTwoWheels();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.SeatId);
        VehicleDesign before = rover.Design, axle = ThirdAxle(before);
        double labour = AssemblyLabour.Seconds(before, axle, PartCatalogue.Main);
        Assert.AreEqual(2 * AssemblyLabour.Seconds(PartCatalogue.Main.Get(Wheel)), labour, 1e-9);

        driver.Take(StationOf(PlayerFleet.SeatId));
        yield return Run(1);
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, axle, out AssemblyJob work));
        Assert.IsFalse(StationOf(PlayerFleet.SeatId).Operated, "the driver kept the controls");
        Assert.AreSame(before, rover.Design, "the parts changed before the work was done");
        Assert.AreEqual(0, Have(Wheel, trade.Workshop));
        Assert.AreEqual(2, Have(Wheel, work.Reserved));
        Assert.AreSame(work, trade.JobOf(rover));

        // Locked: no driving, no cargo, no second job, and the wheels are not there twice.
        Assert.IsFalse(StationOf(PlayerFleet.SeatId).Take());
        StringAssert.StartsWith("Refit under way", BayOf(PlayerFleet.SeatId).Toggle());
        CollectionAssert.IsNotEmpty(trade.StartAssembly(rover, before, out _));
        StringAssert.Contains("not in the workshop", string.Join(" ", trade.StartAssembly(AssemblyOf(PlayerFleet.RemoteId), ThirdAxle(AssemblyOf(PlayerFleet.RemoteId).Design), out _)));

        var events = new List<string>();
        yield return FastForward(2 * labour, events);
        Assert.Contains($"Refit done ({work.id})", events, "fast-forward did not stop for the refit");
        Assert.AreEqual(work.end, loop.Clock.Time, 0.05);
        yield return null;
        Assert.IsNull(trade.JobOf(rover));
        Assert.IsNull(rover.Busy);
        Assert.AreEqual(axle.parts.Count, rover.Design.parts.Count);
        Assert.AreEqual(0, Have(Wheel, work.Reserved));
        Assert.AreEqual(0, Have(Wheel, trade.Workshop));
        loop.SetSpeed(1f); // the event paused the clock
        yield return Run(3);
        AssertStands(rover, "after the timed refit");
        Assert.IsTrue(StationOf(PlayerFleet.SeatId).Take(), "the vehicle stayed locked");
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator TheOpenGarageTakesTheFinishedRefit()
    {
        yield return BuildTrade();
        StockTwoWheels();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign before = rover.Design, axle = ThirdAxle(before);
        Garage garage = driver.gameObject.AddComponent<Garage>();
        yield return Run(1);
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, axle, out AssemblyJob work));
        StringAssert.Contains("Refit under way", garage.Open(rover));
        Assert.IsTrue(garage.IsOpen, "the garage did not open on a vehicle being refitted");
        Assert.AreSame(work, garage.Job);
        Assert.IsTrue(garage.Draft.Design.SameParts(before));
        // The garage's view brings the vehicle into the main scene.
        yield return Run(1);

        var events = new List<string>();
        yield return FastForward(2 * (work.end - work.start), events);
        Assert.Contains($"Refit done ({work.id})", events, "fast-forward did not stop for the refit");
        yield return null;
        Assert.IsTrue(garage.IsOpen);
        Assert.IsNull(garage.Job);
        Assert.IsTrue(rover.Design.SameParts(axle), "the refit did not end");
        Assert.IsTrue(garage.Draft.Design.SameParts(rover.Design), "the draft still holds the design from before the refit");
        CollectionAssert.IsEmpty(garage.Picked);

        // Enter on the untouched draft must not start the work back to the old design.
        yield return Tap(Key.Enter);
        yield return null;
        Assert.IsNull(trade.JobOf(rover), "Enter started a refit back to the old design");
        Assert.IsNull(rover.Busy);
        StringAssert.Contains("same as the vehicle's", garage.StartWork());
        Assert.IsTrue(rover.Design.SameParts(axle));
        Assert.AreEqual(0, Have(Wheel, trade.Workshop));
        garage.Close();
        Assert.IsFalse(garage.IsOpen);
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator ARefitEndsOnTheFrameItsEventStopsTheClock()
    {
        yield return BuildTrade();
        StockTwoWheels();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign axle = ThirdAxle(rover.Design);
        yield return Run(1);
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, axle, out AssemblyJob work));

        // 344.4 s of work: start + seconds can round one ulp above the tick count times the step.
        // Where the clock counts from zero the end is put exactly there; the event still fires on
        // that step (GameClock's tolerance) while the clock reads just less than the end.
        const double seconds = 344.4;
        double step = loop.Clock.Step;
        long ticks = (long)System.Math.Round(loop.Clock.Time / step), last = ticks + (long)System.Math.Round(seconds / step);
        double end = work.start + seconds;
        bool counted = ticks * step == loop.Clock.Time;
        if (counted)
            end = System.BitConverter.Int64BitsToDouble(System.BitConverter.DoubleToInt64Bits(last * step) + 1);
        foreach (ClockEvent e in new List<ClockEvent>(loop.Clock.Scheduled))
            if (e.Name == $"Refit done ({work.id})")
                loop.Clock.Cancel(e);
        work.end = end;
        loop.Clock.Schedule($"Refit done ({work.id})", work.end);

        var events = new List<string>();
        yield return FastForward(2 * seconds, events);
        // FastForward returns after the LateUpdate of the frame whose step fired the event.
        Assert.Contains($"Refit done ({work.id})", events, "fast-forward did not stop for the refit");
        Assert.AreEqual(ClockMode.Paused, loop.Clock.Mode);
        if (counted)
            Assert.Less(loop.Clock.Time, work.end, "the clock did not stop one ulp short of the end");
        Assert.IsTrue(loop.Clock.IsDue(work.end));
        Assert.IsNull(trade.JobOf(rover), "the event stopped the clock but the refit is still under way");
        Assert.IsNull(rover.Busy);
        Assert.IsTrue(rover.Design.SameParts(axle));
        Assert.AreEqual(0, Have(Wheel, work.Reserved));
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator ARefitDueWhenSavedEndsOnceAfterALoad()
    {
        yield return BuildTrade();
        StockTwoWheels();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign axle = ThirdAxle(rover.Design);
        yield return Run(1);
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, axle, out AssemblyJob work));
        string name = $"Refit done ({work.id})";

        // As in ARefitEndsOnTheFrameItsEventStopsTheClock: the end one ulp above its step.
        const double seconds = 344.4;
        double step = loop.Clock.Step;
        long ticks = (long)System.Math.Round(loop.Clock.Time / step), last = ticks + (long)System.Math.Round(seconds / step);
        double end = work.start + seconds;
        if (ticks * step == loop.Clock.Time)
            end = System.BitConverter.Int64BitsToDouble(System.BitConverter.DoubleToInt64Bits(last * step) + 1);
        foreach (ClockEvent e in new List<ClockEvent>(loop.Clock.Scheduled))
            if (e.Name == name)
                loop.Clock.Cancel(e);
        work.end = end;
        loop.Clock.Schedule(name, work.end);

        // Save between the event and the LateUpdate that ends the work.
        byte[] saved = null;
        double limit = loop.Clock.Time + 2 * seconds;
        loop.SetSpeed(1000f);
        while (saved == null && loop.Clock.Time < limit)
        {
            loop.Advance(Step);
            if (loop.Clock.Mode != ClockMode.FastForward)
                saved = GameSave.Capture(loop, null, SaveTime);
            else
                yield return null;
        }
        Assert.IsNotNull(saved, "fast-forward did not stop for the refit");
        Assert.IsNotNull(trade.JobOf(rover), "the work ended before the frame's LateUpdate");
        yield return null;
        Assert.IsNull(trade.JobOf(rover));

        GameSave.Restore(loop, saved);
        foreach (ClockEvent e in loop.Clock.Scheduled)
            Assert.AreNotEqual(name, e.Name, "a job already due got a second clock event");
        yield return null;
        rover = AssemblyOf(PlayerFleet.RemoteId);
        Assert.IsNull(trade.JobOf(rover), "the loaded job, already due, did not end");
        Assert.IsNull(rover.Busy);
        Assert.IsTrue(rover.Design.SameParts(axle));
        Assert.AreEqual(0, Have(Wheel, work.Reserved));
        Assert.AreEqual(0, Have(Wheel, trade.Workshop));

        var events = new List<string>();
        yield return FastForward(60, events);
        CollectionAssert.DoesNotContain(events, name, "the finished refit stopped fast-forward again");
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator ACancelledRefitGivesThePartsBack()
    {
        yield return BuildTrade();
        StockTwoWheels();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign before = rover.Design;
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, ThirdAxle(before), out AssemblyJob work));
        trade.CancelAssembly(work);
        Assert.AreEqual(2, Have(Wheel, trade.Workshop));
        Assert.AreEqual(0, Have(Wheel, work.Reserved));
        Assert.IsNull(rover.Busy);
        Assert.AreSame(before, rover.Design);
        foreach (ClockEvent e in loop.Clock.Scheduled)
            Assert.AreNotEqual($"Refit done ({work.id})", e.Name, "the cancelled job still stops the clock");

        // Moving a part changes no stock but still takes work: off and on again.
        int deck = before.parts.FindIndex(p => p.part == "deck-1000");
        PlacedPart moved = before.parts[deck];
        VehicleDesign shifted = before.Without(deck).With(new PlacedPart(moved.part, moved.cell + new Vector3Int(0, 0, 1), moved.turns));
        Assert.AreEqual(2 * AssemblyLabour.Seconds(PartCatalogue.Main.Get("deck-1000")), AssemblyLabour.Seconds(before, shifted, PartCatalogue.Main), 1e-9);
        Assert.AreEqual(0, AssemblyLabour.Seconds(before, before, PartCatalogue.Main));
        StringAssert.Contains("same as the vehicle's", string.Join(" ", trade.StartAssembly(rover, before, out _)));
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator SavesKeepARefitUnderWay()
    {
        yield return BuildTrade();
        StockTwoWheels();
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign axle = ThirdAxle(rover.Design);
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, axle, out AssemblyJob work));
        yield return Run(1);
        byte[] saved = GameSave.Capture(loop, null, SaveTime);
        trade.CancelAssembly(work);

        for (int round = 0; round < 2; round++)
        {
            GameSave.Restore(loop, saved);
            yield return null;
            rover = AssemblyOf(PlayerFleet.RemoteId);
            AssemblyJob loaded = trade.JobOf(rover);
            Assert.IsNotNull(loaded, "the job was not saved");
            Assert.AreEqual(work.end, loaded.end);
            Assert.IsNotNull(rover.Busy, "the loaded vehicle is not locked");
            Assert.AreEqual(2, Have(Wheel, loaded.Reserved));
            Assert.AreEqual(0, Have(Wheel, trade.Workshop));
            CollectionAssert.AreEqual(saved, GameSave.Capture(loop, null, SaveTime), "the job changed in the load");
            int events = 0;
            foreach (ClockEvent e in loop.Clock.Scheduled)
                if (e.Name == $"Refit done ({loaded.id})")
                    events++;
            Assert.AreEqual(1, events, "the job's clock event is missing or doubled");
            Assert.AreNotEqual(loaded.id, trade.Stock.NextJobId(), "a new job reuses the saved one's id");
        }

        var fired = new List<string>();
        yield return FastForward(2 * (work.end - work.start), fired);
        yield return null;
        Assert.IsNull(trade.JobOf(rover));
        Assert.AreEqual(axle.parts.Count, rover.Design.parts.Count);
        Assert.AreEqual(0, Have(Wheel, work.Reserved));

        // Cancelling after a load clears the rebound clock event.
        GameSave.Restore(loop, saved);
        yield return null;
        trade.CancelAssembly(trade.JobOf(AssemblyOf(PlayerFleet.RemoteId)));
        foreach (ClockEvent e in loop.Clock.Scheduled)
            Assert.AreNotEqual($"Refit done ({work.id})", e.Name);
    }
}
