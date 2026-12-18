using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Stage 4.3: solid cargo under load. Lashed cargo stays through driving and braking; a knock
/// beyond the lashings throws it off as a body of its own, which comes to rest, stands on the
/// ground again and can be taken up; a fall damages it, and the delivery records the damage.
/// </summary>
public partial class DrivingTests
{
    List<string> Events()
    {
        var events = new List<string>();
        loop.Clock.EventsFired += fired =>
        {
            foreach (ClockEvent e in fired)
                events.Add(e.Name);
        };
        return events;
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator CargoHoldsUntilAKnockBeyondItsLashings()
    {
        yield return BuildJob();
        driver.Take(StationOf(PlayerFleet.SeatId));
        yield return Run(1);
        CargoBay bay = BayOf(PlayerFleet.SeatId);
        Rigidbody rover = bay.GetComponent<Rigidbody>();
        StringAssert.Contains("secured, holds to", bay.Toggle());
        Assert.Greater(bay.TieDown, 0f, "the starter's cargo place has no lashings");
        float loaded = rover.mass;

        // Driving off, turning and braking hard: far inside what two straps hold.
        float worst = 0f;
        void Watch() => worst = Mathf.Max(worst, bay.Restraint.usage);
        yield return Press(UnityEngine.InputSystem.Key.W);
        yield return Run(5, Watch);
        yield return Press(UnityEngine.InputSystem.Key.W, UnityEngine.InputSystem.Key.D);
        yield return Run(3, Watch);
        yield return Press(UnityEngine.InputSystem.Key.B);
        yield return Run(4, Watch);
        yield return Press();
        Debug.Log($"lashed crate: worst restraint usage while driving {worst:F3}");
        Assert.IsNotNull(bay.Cargo, "lashed cargo came off in normal driving");
        Assert.Less(worst, 0.5f);
        Assert.AreEqual(0f, bay.Cargo.Data.damage, "driving damaged the cargo");
        for (int i = 0; i < 100 && !driver.Station.AtRest; i++)
            yield return Run(0.2f);

        // A knock of 2.5 m/s in one step asks 12.5 kN of lashings that hold 8.
        List<string> events = Events();
        loop.SetSpeed(1f);
        rover.WakeUp();
        yield return Run(0.04f);
        Vector3 momentum = rover.mass * rover.linearVelocity;
        Vector3 kick = 2.5f * rover.transform.forward;
        rover.AddForce(kick, ForceMode.VelocityChange);
        loop.Advance(Step);
        Assert.IsNull(bay.Cargo, "the knock did not free the cargo");
        Cargo crate = Cargo.Find(FirstContract.CargoId);
        Assert.IsNotNull(crate, "the cargo is gone");
        Assert.IsNotNull(crate.Loose, "the cargo is not loose");
        Assert.AreEqual(1, Cargo.All.Count);
        Assert.AreEqual(loaded - job.cargoMass, rover.mass, 0.01f);
        Assert.AreEqual(rover.gameObject.scene, crate.gameObject.scene);
        Assert.IsTrue(surface.Director.Manages(crate.Loose.Body), "nothing keeps ground under the loose cargo");
        // The crate lags behind the vehicle; together they keep the momentum the knock gave.
        Rigidbody box = crate.Loose.Body;
        Assert.Less(Vector3.Dot(box.linearVelocity - rover.GetPointVelocity(box.worldCenterOfMass), rover.transform.forward), -0.3f);
        Vector3 after = rover.mass * rover.linearVelocity + box.mass * box.linearVelocity;
        Vector3 expected = momentum + loaded * kick;
        // Gravity, the tyres and the spin about the new centre act in the step too.
        Assert.Less((after - expected).magnitude, 0.25f * expected.magnitude, $"momentum {after} after the release, {expected} expected");
        yield return null;
        CollectionAssert.Contains(events, $"{job.cargoName} broke loose: slid off");
        Assert.AreNotEqual(ClockMode.FastForward, loop.Clock.Mode);
        StringAssert.Contains("broke loose", ContractView.TaskLine(job.Contract, driver.Station, driver.Station.transform));

        // A save with the cargo in the air. Nobody at the controls: the view of a driven vehicle
        // is placed anew after a load.
        loop.SetSpeed(1f);
        yield return Run(0.2f);
        yield return Tap(UnityEngine.InputSystem.Key.F);
        Assert.IsFalse(driver.Driving);
        byte[] flying = GameSave.Capture(loop, null, SaveTime);

        // It falls off, comes to rest and stands on the ground again.
        for (int i = 0; i < 150 && Cargo.Find(FirstContract.CargoId).Standing == null; i++)
            yield return Run(0.2f);
        crate = Cargo.Find(FirstContract.CargoId);
        Assert.IsNotNull(crate.Standing, "the loose cargo never came to rest");
        Assert.AreEqual(1, Cargo.All.Count);
        Vector3D at = crate.Standing.Anchor.bodyPosition;
        Assert.Less(surface.Altitude(new double3(at.x, at.y, at.z)), 0.6, "it does not lie on the ground");
        Assert.Less((at - At(bay)).magnitude, 15.0, "it went far");

        GameSave.Restore(loop, flying);
        CollectionAssert.AreEqual(flying, GameSave.Capture(loop, null, SaveTime), "loose cargo changed in the load");
        yield return null;
        crate = Cargo.Find(FirstContract.CargoId);
        Assert.IsNotNull(crate.Loose, "the load lost the loose cargo");
        Assert.IsTrue(crate.Loose.OnCarrier, "the load forgot which vehicle it fell from");
        Assert.IsTrue(surface.Director.Manages(crate.Loose.Body));
        Assert.IsNull(BayOf(PlayerFleet.SeatId).Cargo);
        for (int i = 0; i < 150 && Cargo.Find(FirstContract.CargoId).Standing == null; i++)
            yield return Run(0.2f);
        Assert.IsNotNull(Cargo.Find(FirstContract.CargoId).Standing, "after the load it never came to rest");

        // And goes aboard again.
        bay = BayOf(PlayerFleet.SeatId);
        for (int i = 0; i < 100 && !StationOf(PlayerFleet.SeatId).AtRest; i++)
            yield return Run(0.2f);
        if (bay.Nearest() != null)
            StringAssert.Contains("secured", bay.Toggle());
    }

    [UnityTest]
    [Timeout(600000)]
    public IEnumerator AFallDamagesCargoAndTheDeliveryRecordsIt()
    {
        yield return BuildJob();
        List<string> events = Events();
        Cargo crate = Cargo.Find(FirstContract.CargoId);
        Cargo.Item item = crate.Data;
        crate.Remove();
        yield return null;

        // 8 m up beside the base: it lands at about 5 m/s, 2 m/s above what the crate takes.
        UnityEngine.SceneManagement.Scene scene = StationOf(PlayerFleet.SeatId).gameObject.scene;
        double3 direction = SurfaceSite.Offset(surface, fleet.Site, 20, 12);
        double3 ground = surface.Ground(direction);
        double3 up = math.normalize(ground);
        var start = new Vector3D(ground.x + 8 * up.x, ground.y + 8 * up.y, ground.z + 8 * up.z);
        Quaternion upright = BodyAxes.ToSceneRotation(moon, scene) * Quaternion.FromToRotation(Vector3.up, new Vector3((float)up.x, (float)up.y, (float)up.z));
        LooseCargo loose = LooseCargo.Release(surface, scene, item, BodyAxes.ToScene(moon, scene, start), upright, Vector3.zero, Vector3.zero);
        job.Contract.zoneCentre = new Vector3D(ground.x, ground.y, ground.z);

        loop.SetSpeed(1f);
        yield return Run(1);
        Assert.AreEqual(0f, Cargo.Find(FirstContract.CargoId).Data.damage, "falling freely damaged it");
        float damage = 0f;
        for (int i = 0; i < 100 && job.Contract.Status == DeliveryContract.State.Open; i++)
        {
            Cargo c = Cargo.Find(FirstContract.CargoId);
            if (c != null)
                damage = c.Data.damage;
            yield return Run(0.2f);
        }
        Debug.Log($"crate dropped 8 m: {CargoDamage.Describe(damage)}");
        Assert.Greater(damage, 0.1f, "the fall did not damage it");
        Assert.Less(damage, 1f, "the fall destroyed it");
        Assert.AreEqual(DeliveryContract.State.Delivered, job.Contract.Status, "lying in the zone it was not delivered");
        Assert.AreEqual(damage, job.Contract.DeliveredDamage);
        yield return Run(1);
        AssertPaidOnce();
        string condition = CargoDamage.Describe(damage);
        CollectionAssert.Contains(events, $"First delivery: delivered, cargo {condition}, {DeliveryContract.Amount(job.payment)} paid");
        StringAssert.Contains(condition, ContractView.TaskLine(job.Contract, null, null));

        // The record survives a save.
        byte[] save = GameSave.Capture(loop, null, SaveTime);
        GameSave.Restore(loop, save);
        yield return null;
        Assert.AreEqual(damage, job.Contract.DeliveredDamage);
        CollectionAssert.AreEqual(save, GameSave.Capture(loop, null, SaveTime));
    }
}
