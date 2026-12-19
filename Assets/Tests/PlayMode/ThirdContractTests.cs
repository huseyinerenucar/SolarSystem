using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// Stage 4.4, the design job: once the antenna is delivered a 5 m steel girder waits at the base.
/// It rests on several cargo spaces (<see cref="CargoPlacement"/>), which neither starter has; the
/// unmanned rover's mast moved aside and its cargo bed lengthened from the starting stock carry
/// it. It loads with G, keeps its supports through a save, is paid once, unloads along the
/// vehicle, breaks loose under a knock and comes home with recovery; it waits for free ground.
/// </summary>
public partial class DrivingTests
{
    string GirderId => job.ThirdDefinition.cargoId;

    string ThirdTask => ContractView.TaskLine(job.ThirdContract, driver.Station, driver.Station != null ? driver.Station.transform : null);

    Vector3D GirderPickup
    {
        get
        {
            double3 g = surface.Ground(job.Board.PickupFor(job.ThirdDefinition));
            return new Vector3D(g.x, g.y, g.z);
        }
    }

    /// <summary>Deliver the first crate, then the antenna crate where it stands, so the girder job opens.</summary>
    IEnumerator DeliverTheFirstTwo()
    {
        yield return DeliverTheFirstAtTheBase();
        DeliveryContract second = job.SecondContract;
        Assert.IsNotNull(second, "the second contract did not open");
        Assert.IsNull(job.ThirdContract, "the third contract opened before the second was delivered");
        Vector3D zone = second.zoneCentre;
        second.zoneCentre = Cargo.Find(AntennaId).Standing.Anchor.bodyPosition;
        int steps = 0;
        while (second.Status == DeliveryContract.State.Open && steps++ < 500)
            loop.Advance(Step);
        Assert.AreEqual(DeliveryContract.State.Delivered, second.Status);
        second.zoneCentre = zone;
        yield return Run(1);
    }

    /// <summary>The unmanned rover with its mast and camera moved aside and the starting stock behind the front cross beam.</summary>
    static VehicleDesign Lengthened(VehicleDesign design)
    {
        var parts = design.parts.Where(p => p.part != "mast-tube-60-1250-al" && p.part != "camera").ToList();
        parts.Add(new PlacedPart("mast-tube-60-1250-al", new(-5, 6, 10), new(-1, 0, 0)));
        parts.Add(new PlacedPart("camera", new(-5, 11, 10)));
        parts.Add(new PlacedPart("beam-box-250-1000-al", new(-5, 0, 15)));
        parts.Add(new PlacedPart("beam-box-250-1000-al", new(5, 0, 15)));
        parts.Add(new PlacedPart("deck-1000", new(0, 0, 15)));
        return new VehicleDesign(design.id, design.displayName, parts);
    }

    /// <summary>Refit the unmanned rover to <see cref="Lengthened"/> in the garage's workshop, from the starting stock.</summary>
    IEnumerator LengthenTheUnmannedRover()
    {
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign longer = Lengthened(rover.Design);
        CollectionAssert.IsEmpty(longer.Validate(PartCatalogue.Main));
        CollectionAssert.IsEmpty(trade.StartAssembly(rover, longer, out AssemblyJob work), "the starting stock does not cover the longer bed");
        var events = new List<string>();
        yield return FastForward(2 * (work.end - work.start), events);
        Assert.Contains($"Refit done ({work.id})", events);
        yield return null;
        loop.SetSpeed(1f);
        Assert.IsNull(rover.Busy);
        Assert.IsTrue(rover.Design.SameParts(longer), "the refit did not end");
        yield return Run(3);
        AssertStands(rover, "with the longer bed");
    }

    /// <summary>Drive the unmanned rover to the girder and load it with G.</summary>
    IEnumerator LoadTheGirder()
    {
        Assert.IsTrue(driver.Take(StationOf(PlayerFleet.RemoteId)));
        yield return Run(1);
        CargoBay bay = BayOf(PlayerFleet.RemoteId);
        yield return DriveTo(GirderPickup, 3.5f);
        Assert.AreSame(Cargo.Find(GirderId), bay.Nearest(), "the girder is out of reach");
        StringAssert.Contains("Press G to load the cargo", ThirdTask);
        yield return Tap(Key.G);
        Assert.IsNotNull(bay.Cargo, "G did not load the girder");
        Assert.AreEqual(GirderId, bay.Cargo.Data.id);
    }

    [UnityTest]
    [Timeout(900000)]
    public IEnumerator TheGirderNeedsALongerCargoBed()
    {
        yield return BuildTrade();
        yield return DeliverTheFirstTwo();

        DeliveryContract third = job.ThirdContract;
        Assert.IsNotNull(third, "the girder contract did not open after the antenna");
        Assert.AreSame(third, job.Board.Current);
        Cargo girder = Cargo.Find(GirderId);
        Assert.IsNotNull(girder?.Standing, "the girder does not stand at the base");
        Assert.Less((girder.Standing.Anchor.bodyPosition - GirderPickup).magnitude, 1.0);
        Assert.AreEqual(job.ThirdDefinition.cargoOverhang, girder.Data.overhang);
        Assert.AreEqual("BeamSteel", girder.Data.look);
        Assert.GreaterOrEqual((third.zoneCentre - job.SecondContract.zoneCentre).magnitude, job.ThirdDefinition.clearance);

        // Neither starter carries it, and the panel says why.
        foreach (string id in new[] { PlayerFleet.SeatId, PlayerFleet.RemoteId })
            StringAssert.StartsWith("No room for the cargo on this vehicle: Support span 2.20 / 2.50 m · lane blocked by ", BayOf(id).Load(girder), id);
        StringAssert.Contains("Too large for your vehicles: ", ThirdTask);
        StringAssert.Contains("Support span 2.20 / 2.50 m", ThirdTask);
        StringAssert.Contains(job.ThirdDefinition.advice, ThirdTask);

        yield return LengthenTheUnmannedRover();
        StringAssert.DoesNotContain("Too large", ThirdTask);
        Assert.IsTrue(driver.Take(StationOf(PlayerFleet.SeatId)));
        yield return Run(1);
        StringAssert.StartsWith("Rover", ThirdTask);
        StringAssert.Contains("cannot carry it (Support span", ThirdTask);

        yield return LoadTheGirder();
        CargoBay bay = BayOf(PlayerFleet.RemoteId);
        CargoPlacement placed = bay.Placement;
        Assert.IsTrue(placed.spans);
        Assert.AreEqual(3, placed.supports.Length);
        Assert.AreEqual(0.65f, bay.Cargo.transform.localPosition.z, 1e-3f);
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        yield return Run(3);
        AssertStands(rover, "with the girder");

        // A short drive: the girder stays aboard.
        float worst = 0f;
        yield return Press(Key.W);
        yield return Run(4, () => worst = Mathf.Max(worst, bay.Restraint.usage));
        yield return Press(Key.B);
        yield return Run(4, () => worst = Mathf.Max(worst, bay.Restraint.usage));
        yield return Press();
        Debug.Log($"girder: worst restraint usage while driving {worst:F3}");
        Assert.IsNotNull(bay.Cargo, "the girder came off in normal driving");
        for (int i = 0; i < 100 && !driver.Station.AtRest; i++)
            yield return Run(0.2f);

        // A save keeps the girder and the supports it rests on.
        var probe = new Vector3(3f, 1.62f, -4f);
        CargoRestraint.Result before = CargoRestraint.Check(bay.Placement.Restraint(bay.Cargo.Data), probe);
        driver.Leave();
        yield return Run(1);
        byte[] saved = GameSave.Capture(loop, null, SaveTime);
        GameSave.Restore(loop, saved);
        // After a drive the rover's rotation, as PhysX wrote it, is an ulp off unit length and
        // the load normalises it; from the first load on, the save is stable byte for byte.
        byte[] loaded = GameSave.Capture(loop, null, SaveTime);
        Assert.AreEqual(saved.Length, loaded.Length, "the girder changed in the load");
        GameSave.Restore(loop, loaded);
        CollectionAssert.AreEqual(loaded, GameSave.Capture(loop, null, SaveTime), "the girder changed in the load");
        yield return null;
        bay = BayOf(PlayerFleet.RemoteId);
        Assert.IsNotNull(bay.Cargo, "the load lost the girder");
        Assert.AreEqual(GirderId, bay.Cargo.Data.id);
        Assert.AreEqual(job.ThirdDefinition.cargoOverhang, bay.Cargo.Data.overhang);
        Assert.AreEqual("BeamSteel", bay.Cargo.Data.look);
        CargoPlacement again = bay.Placement;
        Assert.AreEqual(placed.footMin, again.footMin);
        Assert.AreEqual(placed.footMax, again.footMax);
        Assert.AreEqual(placed.tieDown, again.tieDown);
        CargoRestraint.Result after = CargoRestraint.Check(bay.Placement.Restraint(bay.Cargo.Data), probe);
        Assert.AreEqual(before.usage, after.usage, "the restraint changed in the load");

        third = job.ThirdContract;
        Vector3D zone = third.zoneCentre;
        third.zoneCentre = At(bay);
        int steps = 0;
        while (third.Status == DeliveryContract.State.Open && steps++ < 500)
            loop.Advance(Step);
        Assert.AreEqual(DeliveryContract.State.Delivered, third.Status);
        yield return Run(2);
        third.zoneCentre = zone;
        Assert.IsNull(Cargo.Find(GirderId), "the delivered girder is still in the game");
        int paid = 0;
        foreach (var p in Player.Payments)
            if (p.reference == third.GetComponent<SaveId>().id)
                paid++;
        Assert.AreEqual(1, paid, "the girder contract was not paid exactly once");
    }

    /// <summary>
    /// A fixed concrete-like block pinned to the ground <paramref name="distance"/> metres ahead
    /// of the vehicle, square to its path and as tall as the cargo deck.
    /// </summary>
    GameObject WallAhead(Component vehicle, float distance)
    {
        var wall = new GameObject("Test Wall");
        wall.SetActive(false);
        SceneManager.MoveGameObjectToScene(wall, vehicle.gameObject.scene);
        Quaternion toScene = BodyAxes.ToSceneRotation(moon, vehicle.gameObject.scene);
        Transform t = vehicle.transform;
        var box = wall.AddComponent<BoxCollider>();
        box.size = new Vector3(6f, 3f, 1f);
        var anchor = wall.AddComponent<SurfaceAnchor>();
        anchor.body = moon;
        anchor.bodyPosition = BodyAxes.FromScene(moon, vehicle.gameObject.scene, t.position + distance * t.forward + 0.5f * t.up);
        anchor.bodyRotation = Quaternion.Inverse(toScene) * t.rotation;
        wall.SetActive(true);
        return wall;
    }

    [UnityTest]
    [Timeout(900000)]
    public IEnumerator TheGirderUnloadsBreaksLooseAndComesHome()
    {
        yield return BuildTrade();
        float clearance = job.pickupClearance;
        yield return DeliverTheFirstAtTheBase();

        // Something standing on its place holds the girder back, and the panel says so.
        Cargo antenna = Cargo.Find(AntennaId);
        Vector3D antennaZone = job.SecondContract.zoneCentre;
        job.SecondContract.zoneCentre = antenna.Standing.Anchor.bodyPosition;
        job.pickupClearance = 30f;
        int steps = 0;
        while (job.SecondContract.Status == DeliveryContract.State.Open && steps++ < 500)
            loop.Advance(Step);
        yield return Run(1);
        job.SecondContract.zoneCentre = antennaZone;
        Assert.IsNull(job.ThirdContract, "the girder was placed on occupied ground");
        StringAssert.Contains("waits for free ground at the base: move", ContractView.TaskLine(job.SecondContract, null, null));
        job.pickupClearance = clearance;
        yield return Run(1);
        Assert.IsNotNull(job.ThirdContract, "the girder was not placed once its ground was free");

        yield return LengthenTheUnmannedRover();
        yield return LoadTheGirder();
        CargoBay bay = BayOf(PlayerFleet.RemoteId);

        // Unloading lays it along the vehicle, beside it, on ground under both ends.
        Vector3 forward = bay.transform.forward;
        Assert.IsNull(bay.Unload(), "the girder found no ground beside the vehicle");
        Cargo girder = Cargo.Find(GirderId);
        Assert.IsNotNull(girder.Standing);
        Vector3 along = girder.Standing.transform.forward;
        Assert.Greater(Mathf.Abs(Vector3.Dot(along, forward)), 0.95f, "the girder does not lie along the vehicle");
        Assert.Less((girder.Standing.Anchor.bodyPosition - At(bay)).magnitude, 4.0);
        yield return Tap(Key.G);
        Assert.IsNotNull(bay.Cargo, "G did not take the girder up again");

        // Driven into a wall, it breaks loose; it comes to rest on the ground.
        GameObject wall = WallAhead(bay, 9f);
        float impact = 0f;
        for (int i = 0; i < 100 && bay.Cargo != null; i++)
        {
            impact = Mathf.Max(impact, driver.Station.ForwardSpeed);
            yield return Press(Key.W);
            yield return Run(0.1f);
        }
        Debug.Log($"girder: hit the wall at {impact:0.00} m/s");
        Assert.IsNull(bay.Cargo, "the crash did not free the girder");
        girder = Cargo.Find(GirderId);
        Assert.IsTrue(girder != null && (girder.Loose != null || girder.Standing != null), "the girder is neither loose nor on the ground");
        yield return Press(Key.B);
        for (int i = 0; i < 300 && Cargo.Find(GirderId)?.Standing == null; i++)
            yield return Run(0.2f);
        yield return Press();
        girder = Cargo.Find(GirderId);
        Assert.IsNotNull(girder?.Standing, "the loose girder never came to rest on the ground");
        Assert.AreEqual(job.ThirdDefinition.cargoOverhang, girder.Data.overhang, "the girder lost its rule when it broke loose");
        Object.Destroy(wall);

        // Recovery takes it back to its pickup point with the vehicle.
        Vector3D pickup = GirderPickup;
        driver.Leave();
        yield return Run(1);
        Assert.IsNull(fleet.Recovery.Call(AssemblyOf(PlayerFleet.RemoteId)));
        var fired = new List<string>();
        yield return UntilRecoveryFires(fired);
        yield return null;
        loop.SetSpeed(1f);
        yield return Run(1);
        girder = Cargo.Find(GirderId);
        Assert.IsNotNull(girder?.Standing, "recovery lost the girder");
        Assert.Less((girder.Standing.Anchor.bodyPosition - pickup).magnitude, 1.0, "recovery did not take the girder to its pickup point");
        Assert.AreEqual(1, Cargo.All.Count);
    }
}
