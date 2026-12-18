using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

/// <summary>
/// Stage 3.6: the first contract. The crate beside the base goes onto a rover and off again, loads
/// its wheels, and is delivered to the zone by the manned and by the unmanned rover, once paid;
/// saves keep it on the ground, on the rover and after the delivery.
/// </summary>
public partial class DrivingTests
{
    FirstContract job;

    /// <summary>The base of <see cref="Build"/> with the first contract, its zone close by.</summary>
    IEnumerator BuildJob()
    {
        yield return Build();
        GameObject go = Make("First Contract");
        go.SetActive(false);
        job = go.AddComponent<FirstContract>();
        job.fleet = fleet;
        job.minDistance = 50;
        job.maxDistance = 300;
        job.maxZoneSlope = 12;
        job.maxWaySlope = 18;
        go.SetActive(true);
        for (int i = 0; i < 100 && !job.Ready; i++)
            yield return null;
        Assert.IsTrue(job.Ready, "the contract did not start");
        yield return Run(5);
    }

    [TearDown]
    public void RemoveTheJob()
    {
        if (job == null)
            return;
        foreach (SaveId id in Object.FindObjectsByType<SaveId>(FindObjectsSortMode.None))
            if (id.kind == StandingCargo.Kind || id.kind == LooseCargo.Kind || id.kind == FirstContract.CompanyKind || id.kind == FirstContract.ContractKind
                || id.kind == PartTrade.StockKind)
                Object.DestroyImmediate(id.gameObject);
        foreach (string name in new[] { "Delivery Zone", "Supplier Depot" })
        {
            GameObject placed = GameObject.Find(name);
            if (placed != null)
                Object.DestroyImmediate(placed);
        }
        job = null;
    }

    static CargoBay BayOf(string id) => SaveId.Find(id).GetComponent<CargoBay>();

    static float MassOf(Component c) => c.GetComponent<Rigidbody>().mass;

    /// <summary>Drive with the keys to a point in body axes and stop there.</summary>
    IEnumerator DriveTo(Vector3D target, float within)
    {
        for (int turn = 0; turn < 600; turn++)
        {
            DriveStation s = driver.Station;
            Vector3 to = BodyAxes.ToSceneRotation(moon, s.gameObject.scene) * (target - At(s)).ToVector3();
            to = Vector3.ProjectOnPlane(to, s.transform.up);
            float speed = s.ForwardSpeed;
            if (to.magnitude < within)
                break;
            float angle = Vector3.SignedAngle(s.transform.forward, to, s.transform.up);
            var keys = new List<Key>();
            if (speed < Mathf.Min(4f, Mathf.Sqrt(0.4f * to.magnitude)))
                keys.Add(Key.W);
            if (Mathf.Abs(angle) > 4f)
                keys.Add(angle > 0 ? Key.D : Key.A);
            yield return Press(keys.ToArray());
            yield return Run(0.2f);
        }
        yield return Press();
        for (int i = 0; i < 100 && !driver.Station.AtRest; i++)
            yield return Run(0.2f);
        Assert.IsTrue(driver.Station.AtRest, "the rover did not stop");
    }

    void AssertPaidOnce()
    {
        Assert.AreEqual(DeliveryContract.State.Delivered, job.Contract.Status);
        Assert.AreEqual(1, job.Company.Payments.Count);
        Assert.AreEqual(job.payment, job.Company.Balance);
        Assert.IsNull(Cargo.Find(FirstContract.CargoId), "the delivered cargo is still in the game");
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator CargoGoesOnAndOffAParkedRover()
    {
        yield return BuildJob();
        foreach (string id in new[] { PlayerFleet.SeatId, PlayerFleet.RemoteId })
        {
            CargoBay bay = BayOf(id);
            float empty = MassOf(bay);
            Cargo crate = Cargo.Find(FirstContract.CargoId);
            Assert.AreSame(crate, bay.Nearest(), $"{id}: the crate is out of reach");
            StringAssert.Contains("secured", bay.Toggle());
            Assert.AreEqual(1, Cargo.All.Count);
            Assert.IsNull(Cargo.Find(FirstContract.CargoId).Standing);
            Assert.AreEqual(empty + job.cargoMass, MassOf(bay), 0.01f);
            Assert.AreEqual("The vehicle already carries cargo", bay.Load(null));
            VehicleAssembly rover = AssemblyOf(id);
            StringAssert.Contains("cargo aboard", string.Join(" ", rover.Refit(Heavy(rover.Design))));
            yield return Run(5);
            AssertStands(rover, "loaded");

            StringAssert.Contains("unloaded", bay.Toggle());
            Assert.AreEqual(1, Cargo.All.Count);
            Assert.IsNull(bay.Cargo);
            Assert.AreEqual(empty, MassOf(bay), 0.01f);
            StandingCargo standing = Cargo.Find(FirstContract.CargoId).Standing;
            double3 at = new(standing.Anchor.bodyPosition.x, standing.Anchor.bodyPosition.y, standing.Anchor.bodyPosition.z);
            Assert.AreEqual(0.5 * job.cargoSize.y, surface.Altitude(at), 0.1, "the crate does not stand on the ground");
            yield return Run(3);
            AssertStands(rover, "unloaded");
            Assert.AreSame(standing.GetComponent<Cargo>(), bay.Nearest(), "what was put down cannot be taken up again");

            // Back to its place for the next rover.
            (standing.Anchor.bodyPosition, standing.Anchor.bodyRotation) =
                StandingCargo.Pose(surface, job.cargoSize, SurfaceSite.Offset(surface, fleet.Site, job.cargoPlace.x, job.cargoPlace.y));
            standing.Anchor.Place();
        }
    }

    IEnumerator Deliver(string id)
    {
        yield return BuildJob();
        driver.Take(StationOf(id));
        yield return Run(1);
        StringAssert.Contains("Press G", ContractView.TaskLine(job.Contract, driver.Station, driver.Station.transform));
        yield return Tap(Key.G);
        CargoBay bay = BayOf(id);
        Assert.IsNotNull(bay.Cargo, "G did not load the cargo");
        StringAssert.Contains("Bring the cargo", ContractView.TaskLine(job.Contract, driver.Station, driver.Station.transform));
        float loaded = MassOf(bay);

        yield return Press(Key.W);
        yield return Run(3);
        yield return Tap(Key.G);
        Assert.IsNotNull(bay.Cargo, "unloaded on the move");
        Assert.AreEqual(DeliveryContract.State.Open, job.Contract.Status);

        var events = new List<string>();
        loop.Clock.EventsFired += fired =>
        {
            foreach (ClockEvent e in fired)
                events.Add(e.Name);
        };
        yield return DriveTo(job.Contract.zoneCentre, 5f);
        yield return Run(5);
        Debug.Log($"zone {(job.Contract.zoneCentre - new Vector3D(surface.Ground(fleet.Site).x, surface.Ground(fleet.Site).y, surface.Ground(fleet.Site).z)).magnitude:F0} m from the base; stopped {(At(bay) - job.Contract.zoneCentre).magnitude:F1} m from its centre");
        AssertPaidOnce();
        Assert.IsNull(bay.Cargo, "the delivered cargo stayed aboard");
        Assert.AreEqual(loaded - job.cargoMass, MassOf(bay), 0.01f);
        CollectionAssert.Contains(events, $"First delivery: delivered, {DeliveryContract.Amount(job.payment)} paid");
        Assert.AreEqual("Delivered and paid", ContractView.TaskLine(job.Contract, driver.Station, driver.Station.transform));
        yield return Run(5);
        AssertPaidOnce();
        AssertStands(AssemblyOf(id), "after the delivery");
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator TheMannedRoverDeliversTheFirstContract() => Deliver(PlayerFleet.SeatId);

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator TheUnmannedRoverDeliversTheFirstContract() => Deliver(PlayerFleet.RemoteId);

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator SavesKeepTheCargoAndThePayment()
    {
        yield return BuildJob();
        byte[] standing = GameSave.Capture(loop, null, SaveTime);
        float empty = MassOf(BayOf(PlayerFleet.SeatId));
        Assert.IsNull(BayOf(PlayerFleet.SeatId).Load(Cargo.Find(FirstContract.CargoId)));
        yield return Run(5);
        byte[] carried = GameSave.Capture(loop, null, SaveTime);

        // Unloaded inside the zone it counts as delivered too; saved before the crate is handed over.
        Vector3D zone = job.Contract.zoneCentre;
        job.Contract.zoneCentre = At(BayOf(PlayerFleet.SeatId));
        int steps = 0;
        while (job.Contract.Status == DeliveryContract.State.Open && steps++ < 500)
            loop.Advance(Step);
        Assert.AreEqual(DeliveryContract.State.Delivered, job.Contract.Status);
        Assert.IsNotNull(BayOf(PlayerFleet.SeatId).Cargo);
        byte[] delivered = GameSave.Capture(loop, null, SaveTime);
        job.Contract.zoneCentre = zone;

        for (int round = 0; round < 2; round++)
        {
            GameSave.Restore(loop, standing);
            Assert.AreEqual(1, Cargo.All.Count);
            Assert.IsNotNull(Cargo.Find(FirstContract.CargoId).Standing);
            Assert.AreEqual(0, job.Company.Balance);
            Assert.AreEqual(empty, MassOf(BayOf(PlayerFleet.SeatId)), 0.01f);
            CollectionAssert.AreEqual(standing, GameSave.Capture(loop, null, SaveTime), "standing cargo changed in the load");
            yield return null;

            GameSave.Restore(loop, carried);
            Assert.AreEqual(1, Cargo.All.Count);
            Assert.IsNotNull(BayOf(PlayerFleet.SeatId).Cargo);
            Assert.AreEqual(empty + job.cargoMass, MassOf(BayOf(PlayerFleet.SeatId)), 0.01f);
            CollectionAssert.AreEqual(carried, GameSave.Capture(loop, null, SaveTime), "carried cargo changed in the load");
            Assert.AreEqual((zone - job.Contract.zoneCentre).magnitude, 0, "the loaded contract is not tied to the zone");
            yield return Run(2);
            AssertStands(AssemblyOf(PlayerFleet.SeatId), "loaded with cargo");

            GameSave.Restore(loop, delivered);
            yield return Run(4);
            AssertPaidOnce();
            Assert.IsNull(BayOf(PlayerFleet.SeatId).Cargo);
            Assert.AreEqual(empty, MassOf(BayOf(PlayerFleet.SeatId)), 0.01f);
        }
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator ASaveFromBeforeTheContractGetsIt()
    {
        yield return Build();
        yield return Run(4);
        byte[] old = GameSave.Capture(loop);
        yield return Run(1);
        GameObject go = Make("First Contract");
        go.SetActive(false);
        job = go.AddComponent<FirstContract>();
        job.fleet = fleet;
        job.minDistance = 50;
        job.maxZoneSlope = 12;
        job.maxWaySlope = 18;
        go.SetActive(true);
        yield return null;
        yield return null;
        Assert.IsTrue(job.Ready);
        GameSave.Restore(loop, old);
        yield return Run(1);
        Assert.AreEqual(DeliveryContract.State.Open, job.Contract.Status);
        Assert.AreSame(job.Company, job.Contract.company);
        Assert.AreEqual(1, Cargo.All.Count);
        Assert.AreSame(Cargo.Find(FirstContract.CargoId), BayOf(PlayerFleet.SeatId).Nearest());
    }
}
