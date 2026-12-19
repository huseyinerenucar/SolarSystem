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

    /// <summary>The first contract's crate.</summary>
    string CrateId => job.Definition.cargoId;
    static Company Player => CompanyRegistry.Player;

    /// <summary>The first delivery with its zone close by (the game's is 300–900 m out).</summary>
    static ContractDefinition NearbyDelivery()
    {
        ContractDefinition near = Object.Instantiate(ContractDefinition.Load(FirstContract.DefinitionId));
        near.minDistance = 50;
        near.maxDistance = 300;
        near.maxZoneSlope = 12;
        near.maxWaySlope = 18;
        return near;
    }

    /// <summary>The second delivery with its zone close by (the game's is 500–1200 m out).</summary>
    static ContractDefinition NearbySecond()
    {
        ContractDefinition near = Object.Instantiate(ContractDefinition.Load(FirstContract.SecondDefinitionId));
        near.minDistance = 150;
        near.maxDistance = 400;
        near.clearance = 100;
        near.maxZoneSlope = 12;
        near.maxWaySlope = 18;
        return near;
    }

    /// <summary>The tutorial with the nearby deliveries, inactive until the caller turns it on.</summary>
    FirstContract MakeJob()
    {
        GameObject go = Make("First Contract");
        go.SetActive(false);
        FirstContract made = go.AddComponent<FirstContract>();
        made.fleet = fleet;
        made.definition = NearbyDelivery();
        made.second = NearbySecond();
        return made;
    }

    /// <summary>The base of <see cref="Build"/> with the first contract, its zone close by.</summary>
    IEnumerator BuildJob()
    {
        yield return Build();
        job = MakeJob();
        job.gameObject.SetActive(true);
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
            if (id.kind == StandingCargo.Kind || id.kind == LooseCargo.Kind || id.kind == CompanyRegistry.Kind || id.kind == ContractBoard.ContractKind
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
        Assert.AreEqual(1, Player.Payments.Count);
        Assert.AreEqual(job.Definition.payment, Player.Balance);
        Assert.IsNull(Cargo.Find(CrateId), "the delivered cargo is still in the game");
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
            Cargo crate = Cargo.Find(CrateId);
            Assert.AreSame(crate, bay.Nearest(), $"{id}: the crate is out of reach");
            StringAssert.Contains("secured", bay.Toggle());
            Assert.AreEqual(1, Cargo.All.Count);
            Assert.IsNull(Cargo.Find(CrateId).Standing);
            Assert.AreEqual(empty + job.Definition.cargoMass, MassOf(bay), 0.01f);
            Assert.AreEqual("The vehicle already carries cargo", bay.Load(null));
            VehicleAssembly rover = AssemblyOf(id);
            StringAssert.Contains("cargo aboard", string.Join(" ", rover.Refit(Heavy(rover.Design))));
            yield return Run(5);
            AssertStands(rover, "loaded");

            StringAssert.Contains("unloaded", bay.Toggle());
            Assert.AreEqual(1, Cargo.All.Count);
            Assert.IsNull(bay.Cargo);
            Assert.AreEqual(empty, MassOf(bay), 0.01f);
            StandingCargo standing = Cargo.Find(CrateId).Standing;
            double3 at = new(standing.Anchor.bodyPosition.x, standing.Anchor.bodyPosition.y, standing.Anchor.bodyPosition.z);
            Assert.AreEqual(0.5 * job.Definition.cargoSize.y, surface.Altitude(at), 0.1, "the crate does not stand on the ground");
            yield return Run(3);
            AssertStands(rover, "unloaded");
            Assert.AreSame(standing.GetComponent<Cargo>(), bay.Nearest(), "what was put down cannot be taken up again");

            // Back to its place for the next rover.
            (standing.Anchor.bodyPosition, standing.Anchor.bodyRotation) =
                StandingCargo.Pose(surface, job.Definition.cargoSize, SurfaceSite.Offset(surface, fleet.Site, job.Definition.pickupOffset.x, job.Definition.pickupOffset.y));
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
        Assert.AreEqual(loaded - job.Definition.cargoMass, MassOf(bay), 0.01f);
        CollectionAssert.Contains(events, $"First delivery: delivered, {DeliveryContract.Amount(job.Definition.payment)} paid");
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
        Assert.IsNull(BayOf(PlayerFleet.SeatId).Load(Cargo.Find(CrateId)));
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
            Assert.IsNotNull(Cargo.Find(CrateId).Standing);
            Assert.AreEqual(0, Player.Balance);
            Assert.AreEqual(empty, MassOf(BayOf(PlayerFleet.SeatId)), 0.01f);
            CollectionAssert.AreEqual(standing, GameSave.Capture(loop, null, SaveTime), "standing cargo changed in the load");
            yield return null;

            GameSave.Restore(loop, carried);
            Assert.AreEqual(1, Cargo.All.Count);
            Assert.IsNotNull(BayOf(PlayerFleet.SeatId).Cargo);
            Assert.AreEqual(empty + job.Definition.cargoMass, MassOf(BayOf(PlayerFleet.SeatId)), 0.01f);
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

    /// <summary>
    /// The board indexes the first contract, the world is built in order, and a contract state
    /// from before version 3 (without its terms) gets the first delivery's terms and today's
    /// sites back, keeping its progress.
    /// </summary>
    [UnityTest]
    [Timeout(300000)]
    public IEnumerator AnOldContractStateGetsItsTerms()
    {
        yield return BuildJob();
        Assert.IsNull(WorldBootstrap.NotReadyReason());
        var stages = new List<WorldStage>();
        foreach (IWorldPart part in WorldBootstrap.Parts)
            stages.Add(part.Stage);
        CollectionAssert.IsOrdered(stages);
        CollectionAssert.IsSubsetOf(new[] { WorldStage.Fleet, WorldStage.Contracts, WorldStage.Tutorial }, stages);

        ContractBoard board = job.Board;
        DeliveryContract contract = job.Contract;
        Assert.AreSame(contract, board.OpenForCargo(CrateId));
        Assert.AreSame(contract, board.Current);
        Assert.AreSame(Player, contract.company);
        Assert.AreEqual(CompanyRole.Player, CompanyRegistry.RoleOf(CompanyRegistry.PlayerId));
        Vector3D zone = contract.zoneCentre, pickup = contract.pickup;
        Assert.AreEqual(0, (zone - board.ZoneFor(job.Definition)).magnitude);

        // A version 2 state: progress only, the terms were the contract builder's.
        using var buffer = new System.IO.MemoryStream();
        using (var w = new SaveWriter(buffer))
        {
            w.Write((int)DeliveryContract.State.Open);
            w.Write(1.25);
            w.Write(true);
            w.Write(0.0);
            w.Write(0f);
        }
        contract.zoneCentre = new Vector3D(1, 2, 3);
        contract.pickup = default;
        contract.payment = 1;
        contract.title = "stale";
        contract.definitionId = null;
        contract.company = null;
        SaveReader.Open(buffer.ToArray(), contract.ReadState, 2);
        Assert.IsTrue(contract.LegacyTerms);
        board.Adopt();

        Assert.IsFalse(contract.LegacyTerms);
        Assert.AreEqual(1.25, contract.Dwell);
        Assert.IsTrue(contract.CargoInZone);
        Assert.AreEqual(DeliveryContract.State.Open, contract.Status);
        Assert.AreEqual(FirstContract.DefinitionId, contract.definitionId);
        Assert.AreEqual(job.Definition.payment, contract.payment);
        Assert.AreEqual(job.Definition.title, contract.title);
        Assert.AreEqual(0, (zone - contract.zoneCentre).magnitude, "the old contract's zone moved");
        Assert.AreEqual(0, (pickup - contract.pickup).magnitude, "the old contract's pickup moved");
        Assert.AreSame(Player, contract.company);
        Assert.AreEqual(1, Cargo.All.Count, "the board placed a second crate");
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator ASaveFromBeforeTheContractGetsIt()
    {
        yield return Build();
        yield return Run(4);
        byte[] old = GameSave.Capture(loop);
        yield return Run(1);
        job = MakeJob();
        job.gameObject.SetActive(true);
        for (int i = 0; i < 100 && !job.Ready; i++)
            yield return null;
        Assert.IsTrue(job.Ready);
        GameSave.Restore(loop, old);
        yield return Run(1);
        Assert.AreEqual(DeliveryContract.State.Open, job.Contract.Status);
        Assert.AreSame(Player, job.Contract.company);
        Assert.AreEqual(1, Cargo.All.Count);
        Assert.AreSame(Cargo.Find(CrateId), BayOf(PlayerFleet.SeatId).Nearest());
    }
}
