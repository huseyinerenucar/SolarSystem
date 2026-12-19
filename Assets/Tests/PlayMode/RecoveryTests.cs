using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

/// <summary>
/// Recovery (before stage 4.4): a friendly company brings a stranded vehicle back to the base an
/// hour after the call, upright on free ground; the contract crate goes back to its pickup point
/// and a crate of parts to the supplier's depot. It reaches an overturned vehicle, one without a
/// radio link and one whose driver is dead, and survives a save at any point of the hour.
/// </summary>
public partial class DrivingTests
{
    VehicleRecovery Recovery => fleet.Recovery;

    static bool Still(DriveStation s)
    {
        Rigidbody b = s.Vehicle.Body;
        return b.IsSleeping() || (b.linearVelocity.magnitude < 0.05f && b.angularVelocity.magnitude < 0.05f);
    }

    IEnumerator Settle(DriveStation s)
    {
        for (int i = 0; i < 150 && !Still(s); i++)
            yield return Run(0.2f);
        Assert.IsTrue(Still(s), $"{s.displayName} did not come to rest");
    }

    /// <summary>Put a rover down elsewhere, as the director would not, and let it come to rest.</summary>
    IEnumerator Strand(string id, double3 direction)
    {
        DriveStation s = StationOf(id);
        Rigidbody body = s.Vehicle.Body;
        surface.Director.Unregister(body);
        surface.Drop(s.gameObject, math.degrees(math.asin(direction.y)), math.degrees(math.atan2(direction.x, direction.z)), 0,
            PlayerFleet.DropClearance, PlayerFleet.TrackRadius(s.GetComponent<VehicleAssembly>()));
        yield return Run(1);
        yield return Settle(s);
    }

    IEnumerator Strand(string id, double east, double north) => Strand(id, SurfaceSite.Offset(surface, fleet.Site, east, north));

    /// <summary>Lift a rover and let it fall on its back where it stands.</summary>
    IEnumerator Overturn(DriveStation s)
    {
        Rigidbody body = s.Vehicle.Body;
        Vector3 position = body.position + 2.5f * s.transform.up;
        Quaternion rotation = Quaternion.AngleAxis(170f, s.transform.forward) * body.rotation;
        s.transform.SetPositionAndRotation(position, rotation);
        body.position = position;
        body.rotation = rotation;
        body.WakeUp();
        yield return Run(1);
        yield return Settle(s);
    }

    double FromBase(Component c)
    {
        double3 site = surface.Ground(fleet.Site);
        return (At(c) - new Vector3D(site.x, site.y, site.z)).magnitude;
    }

    float Upright(Component c)
    {
        Vector3D at = At(c);
        Vector3 up = BodyAxes.ToSceneRotation(moon, c.gameObject.scene) * (at / at.magnitude).ToVector3();
        return Vector3.Dot(c.transform.up, up);
    }

    /// <summary>
    /// Fast-forward until every recovery event has fired; returns with the last one fired and
    /// nothing moved yet (no frame has passed since that step).
    /// </summary>
    IEnumerator UntilRecoveryFires(List<string> fired)
    {
        int left = 0;
        foreach (ClockEvent e in loop.Clock.Scheduled)
            if (e.Name.Contains(" recovered ("))
                left++;
        Assert.Greater(left, 0, "no recovery event is scheduled");
        void Note(IReadOnlyList<ClockEvent> events)
        {
            foreach (ClockEvent e in events)
                if (e.Name.Contains(" recovered ("))
                {
                    fired.Add(e.Name);
                    left--;
                }
        }
        loop.Clock.EventsFired += Note;
        for (int frames = 0; left > 0; frames++)
        {
            Assert.Less(frames, 20000, "the recovery event never fired");
            if (loop.Clock.Mode != ClockMode.FastForward)
                loop.SetSpeed(1000f);
            loop.Advance(Step);
            if (left > 0)
                yield return null;
        }
        loop.Clock.EventsFired -= Note;
    }

    [UnityTest]
    [Timeout(900000)]
    public IEnumerator RecoveryBringsAnOverturnedRoverAndItsCrateBack()
    {
        yield return BuildJob();
        DriveStation seat = StationOf(PlayerFleet.SeatId);
        driver.Take(seat);
        yield return Run(1);
        CargoBay bay = BayOf(PlayerFleet.SeatId);
        StringAssert.Contains("secured", bay.Toggle());
        driver.Leave();
        double3 pickup = job.PickupPoint;

        // Far from the base the crate is set down beside the rover, then the rover goes on its back.
        yield return Strand(PlayerFleet.SeatId, 140, -90);
        Assert.IsTrue(driver.Take(seat));
        yield return Run(0.2f);
        StringAssert.Contains("unloaded", bay.Toggle());
        driver.Leave();
        yield return Overturn(seat);
        Assert.Less(Upright(seat), -0.5f, "the rover is not on its back");
        Assert.Greater(FromBase(seat), 120);
        Assert.IsNull(bay.Cargo);
        Cargo spilled = Cargo.Find(FirstContract.CargoId);
        Assert.IsNotNull(spilled.Standing, "the crate is not standing beside the rover");
        Assert.Less((spilled.Standing.Anchor.bodyPosition - At(seat)).magnitude, VehicleRecovery.CargoReach);

        // R names the vehicle, R again calls; the driver leaves and the vehicle is locked.
        Assert.IsTrue(driver.Take(seat));
        yield return Tap(Key.R);
        Assert.AreEqual(0, Recovery.Calls.Count, "one press called recovery");
        yield return Tap(Key.R);
        Assert.AreEqual(1, Recovery.Calls.Count, "R twice did not call recovery");
        Assert.IsFalse(driver.Driving, "the driver stayed at the controls");
        Assert.IsNotNull(seat.GetComponent<VehicleAssembly>().Busy);
        Assert.IsFalse(seat.Take(), "a vehicle under recovery can be driven");
        StringAssert.Contains("already", Recovery.Call(seat.GetComponent<VehicleAssembly>()));
        Assert.AreEqual(Recovery.Calls[0].end, loop.Clock.Time + VehicleRecovery.Duration, 0.05);

        // A save while the company is on its way.
        byte[] calling = GameSave.Capture(loop, null, SaveTime);
        var fired = new List<string>();
        yield return UntilRecoveryFires(fired);
        CollectionAssert.AreEqual(new[] { $"{seat.name} recovered ({PlayerFleet.SeatId})" }, fired);
        Assert.Greater(FromBase(seat), 120, "the vehicle moved before the hour was over");
        float damage = Cargo.Find(FirstContract.CargoId).Data.damage;
        // And one after the event, before the frame that moves the vehicle.
        byte[] due = GameSave.Capture(loop, null, SaveTime);
        yield return null;

        void AssertBack(string when)
        {
            DriveStation s = StationOf(PlayerFleet.SeatId);
            Assert.AreEqual(0, Recovery.Calls.Count, $"{when}: the call is still open");
            Assert.IsNull(s.GetComponent<VehicleAssembly>().Busy, $"{when}: the vehicle stays locked");
            Assert.Less(FromBase(s), 65, $"{when}: not at the base");
            Assert.Greater(Upright(s), 0.95f, $"{when}: not upright");
            Assert.IsTrue(surface.Director.Manages(s.Vehicle.Body), $"{when}: nothing keeps ground under it");
            Assert.AreEqual(1, Cargo.All.Count, $"{when}: the crate is doubled or lost");
            Cargo crate = Cargo.Find(FirstContract.CargoId);
            Assert.IsNotNull(crate.Standing, $"{when}: the crate is not standing");
            Vector3D at = crate.Standing.Anchor.bodyPosition;
            double3 ground = surface.Ground(pickup);
            Assert.Less((at - new Vector3D(ground.x, ground.y, ground.z)).magnitude, 1.5, $"{when}: the crate is not at its pickup point");
            Assert.AreEqual(damage, crate.Data.damage, $"{when}: the crate's damage changed");
            Assert.AreEqual(DeliveryContract.State.Open, job.Contract.Status);
        }
        AssertBack("recovered");
        // The event paused the clock.
        loop.SetSpeed(1f);
        yield return Run(2);
        yield return Settle(StationOf(PlayerFleet.SeatId));
        Assert.IsTrue(StationOf(PlayerFleet.SeatId).Take(), "the recovered vehicle cannot be driven");
        StationOf(PlayerFleet.SeatId).Release();

        // A load from the middle of the hour gives the call back, with one event.
        GameSave.Restore(loop, calling);
        yield return null;
        seat = StationOf(PlayerFleet.SeatId);
        Assert.AreEqual(1, Recovery.Calls.Count, "the load lost the call");
        Assert.IsNotNull(seat.GetComponent<VehicleAssembly>().Busy, "the load unlocked the vehicle");
        fired.Clear();
        yield return UntilRecoveryFires(fired);
        Assert.AreEqual(1, fired.Count);
        yield return null;
        AssertBack("loaded mid-recovery");

        // A load from between the event and the move finishes the move once.
        GameSave.Restore(loop, due);
        yield return null;
        yield return null;
        AssertBack("loaded after the event");
        foreach (ClockEvent e in loop.Clock.Scheduled)
            StringAssert.DoesNotContain(" recovered (", e.Name);

        // The recovered crate is delivered once.
        Vector3D standing = Cargo.Find(FirstContract.CargoId).Standing.Anchor.bodyPosition;
        job.Contract.zoneCentre = standing;
        loop.SetSpeed(1f);
        yield return Run(job.Contract.dwellSeconds + 2f);
        AssertPaidOnce();
    }

    [UnityTest]
    [Timeout(900000)]
    public IEnumerator RecoveryReachesADeadDriverAndALostLink()
    {
        yield return Build();
        yield return Run(4);
        DriveStation seat = StationOf(PlayerFleet.SeatId), remote = StationOf(PlayerFleet.RemoteId);
        yield return Strand(PlayerFleet.SeatId, -120, 70);
        yield return Strand(PlayerFleet.RemoteId, -100, 100);
        fleet.Mast.range = 1f;
        seat.Driver.Oxygen.Breathe(seat.Driver.restingWatts, 1e7);
        yield return Run(1);
        Assert.IsFalse(seat.Driver.Alive);
        Assert.IsFalse(seat.CanOperate, "a dead driver's rover can be driven");
        Assert.IsFalse(driver.Take(remote), "the unmanned rover has a link");

        Assert.IsNull(Recovery.Call(seat.GetComponent<VehicleAssembly>()));
        Assert.IsNull(Recovery.Call(remote.GetComponent<VehicleAssembly>()));
        var fired = new List<string>();
        yield return UntilRecoveryFires(fired);
        Assert.AreEqual(2, fired.Count);
        yield return null;
        Assert.AreEqual(0, Recovery.Calls.Count);
        foreach (DriveStation s in new[] { seat, remote })
        {
            Assert.Less(FromBase(s), 65, $"{s.displayName} is not at the base");
            Assert.Greater(Upright(s), 0.95f);
        }
        float apart = (float)(At(seat) - At(remote)).magnitude;
        Assert.Greater(apart, PlayerFleet.TrackRadius(seat.GetComponent<VehicleAssembly>()) + PlayerFleet.TrackRadius(remote.GetComponent<VehicleAssembly>()),
            "the two rovers were put on the same ground");
        loop.SetSpeed(1f);
        yield return Run(2);
        yield return Settle(seat);
        yield return Settle(remote);
        Assert.IsFalse(seat.Driver.Alive, "recovery revived the driver");
        Assert.IsFalse(seat.Take());
        fleet.Mast.range = 10000f;
        Assert.IsTrue(driver.Take(remote), "the recovered unmanned rover cannot be driven");
    }

    [UnityTest]
    [Timeout(900000)]
    public IEnumerator RecoverySendsAPartsCrateBackToTheDepot()
    {
        yield return BuildTrade();
        StringAssert.StartsWith("Bought 2 × Wheel", trade.Buy(WheelOffer, 2));
        int inWorkshop = Have(Wheel, trade.Workshop);
        Vector3D depot = trade.DepotCentre;
        yield return Strand(PlayerFleet.SeatId, math.normalize(new double3(depot.x, depot.y, depot.z)));
        DriveStation seat = StationOf(PlayerFleet.SeatId);
        driver.Take(seat);
        yield return Run(1);
        yield return Tap(Key.G);
        CargoBay bay = BayOf(PlayerFleet.SeatId);
        Assert.IsNotNull(bay.Cargo, "G did not collect the parts");
        string crate = bay.Cargo.Data.id;
        Assert.AreEqual(1, Have(Wheel, StockLocation.InCargo(crate)));
        driver.Leave();

        yield return Strand(PlayerFleet.SeatId, 60, -45);
        Assert.IsNull(Recovery.Call(seat.GetComponent<VehicleAssembly>()));
        var fired = new List<string>();
        yield return UntilRecoveryFires(fired);
        yield return null;
        Assert.Less(FromBase(seat), 65);
        Assert.IsNull(bay.Cargo, "the crate came home with the vehicle");
        Assert.IsNull(Cargo.Find(crate), "the crate is still in the game");
        Assert.AreEqual(0, Have(Wheel, StockLocation.InCargo(crate)));
        Assert.AreEqual(2, Have(Wheel, trade.Depot), "the parts are not back at the depot");
        Assert.AreEqual(inWorkshop, Have(Wheel, trade.Workshop), "recovery carried parts to the workshop");
    }
}
