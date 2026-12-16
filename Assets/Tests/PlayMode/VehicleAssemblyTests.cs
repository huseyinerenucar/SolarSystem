using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

/// <summary>
/// Stage 3.5 on the base of <see cref="DrivingTests"/>: the starter rovers are built from parts,
/// their parts can be changed while they stand, and a save keeps the design.
/// </summary>
public partial class DrivingTests
{
    static readonly DateTime SaveTime = new(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc);

    static VehicleAssembly AssemblyOf(string id) => SaveId.Find(id).GetComponent<VehicleAssembly>();

    static int IndexOf(VehicleDesign d, string part) => d.parts.FindIndex(p => p.part == part);

    /// <summary>Steel side beams and a third axle.</summary>
    static VehicleDesign Heavy(VehicleDesign d)
    {
        VehicleDesign next = d
            .With(new PlacedPart("wheel-mesh-400", new(-6, 0, 0), new(0, 2, 0)))
            .With(new PlacedPart("wheel-mesh-400", new(6, 0, 0)));
        for (int i = 0; i < next.parts.Count; i++)
            if (next.parts[i].part == "beam-box-250-2750-al")
                next.parts[i] = new PlacedPart("beam-box-250-2750-st", next.parts[i].cell, next.parts[i].turns);
        return next;
    }

    void AssertStands(VehicleAssembly a, string when)
    {
        var v = a.GetComponent<SuspensionVehicle>();
        Assert.IsTrue(a.GetComponent<DriveStation>().AtRest, $"{when}: it does not stand still");
        Assert.Greater(Vector3.Dot(a.transform.up, Up(a)), 0.95f, $"{when}: it leans");
        foreach (SuspensionVehicle.Wheel w in v.wheels)
            Assert.IsTrue(w.Grounded, $"{when}: a wheel is off the ground");
    }

    Vector3 Up(Component c) => BodyAxes.ToSceneRotation(moon, c.gameObject.scene) * At(c).ToVector3().normalized;

    /// <summary>Replace a string of the save by another of the same length.</summary>
    static byte[] Replace(byte[] save, string from, string to)
    {
        byte[] a = Encoding.UTF8.GetBytes(from), b = Encoding.UTF8.GetBytes(to), result = (byte[])save.Clone();
        Assert.AreEqual(a.Length, b.Length);
        int found = 0;
        for (int i = 0; i + a.Length <= result.Length; i++)
            if (result.AsSpan(i, a.Length).SequenceEqual(a))
            {
                b.CopyTo(result, i);
                found++;
            }
        Assert.Greater(found, 0, $"'{from}' is not in the save");
        return result;
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator PartsOfAParkedRoverCanBeChanged()
    {
        yield return Build();
        yield return Run(6);
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        var body = rover.GetComponent<Rigidbody>();
        DriveStation station = rover.GetComponent<DriveStation>();
        PartCatalogue parts = PartCatalogue.Main;
        VehicleDesign starter = rover.Design;
        Assert.AreEqual(starter.Mass(parts), body.mass, 0.01);
        AssertStands(rover, "starter");
        Assert.IsTrue(PhysicsIsland.IsIsland(rover.gameObject.scene));

        // Invalid designs change nothing.
        Assert.IsNotEmpty(rover.Refit(starter.Without(IndexOf(starter, "wheel-mesh-400"))));
        Assert.AreSame(starter, rover.Design);

        CollectionAssert.IsEmpty(rover.Refit(Heavy(starter)));
        Assert.AreEqual(Heavy(starter).Mass(parts), body.mass, 0.01);
        Assert.Greater(body.mass, starter.Mass(parts) + 100);
        Assert.AreEqual(6, station.Vehicle.wheels.Length);
        foreach (Renderer r in rover.GetComponentsInChildren<Renderer>(true))
            Assert.IsTrue(r.forceRenderingOff, $"{r.name} is drawn in the island's axes");
        yield return Run(6);
        AssertStands(rover, "six wheels");
        yield return Run(10);
        Assert.IsTrue(body.IsSleeping(), "the refitted rover does not go to sleep");

        // Without the receiver nobody can operate it; with it again, they can.
        Assert.IsTrue(station.CanOperate);
        VehicleDesign full = rover.Design;
        int receiver = IndexOf(full, "receiver");
        CollectionAssert.IsEmpty(rover.Refit(full.Without(receiver)));
        Assert.IsFalse(station.CanOperate);
        CollectionAssert.IsEmpty(rover.Refit(rover.Design.With(full.parts[receiver])));
        Assert.IsTrue(station.CanOperate);
        yield return Run(4);

        // And back to the starter.
        CollectionAssert.IsEmpty(rover.Refit(starter));
        yield return Run(6);
        Assert.AreEqual(4, station.Vehicle.wheels.Length);
        Assert.AreEqual(starter.Mass(parts), body.mass, 0.01);
        AssertStands(rover, "starter again");
    }

    /// <summary>
    /// The free camera starts where the vehicle's camera was, inside the vehicle. It must not
    /// push it: a 1 kg rig in the way threw a rover that a refit had just woken.
    /// </summary>
    [UnityTest]
    [Timeout(300000)]
    public IEnumerator TheFreeCameraDoesNotPushARover()
    {
        yield return Build();
        yield return Run(6);
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        var body = rover.GetComponent<Rigidbody>();
        Assert.IsTrue(driver.Take(rover.GetComponent<DriveStation>()));
        yield return Run(4);
        driver.Leave();
        yield return Run(1);

        // The worst place: in the chassis, between the wheels.
        var rig = driver.GetComponent<Rigidbody>();
        rig.position = rig.transform.position = body.worldCenterOfMass;
        Physics.SyncTransforms();
        Vector3D before = At(rover);
        CollectionAssert.IsEmpty(rover.Refit(Heavy(rover.Design)));
        float fastest = 0f;
        yield return Run(5, () => fastest = Mathf.Max(fastest, body.linearVelocity.magnitude));
        Debug.Log($"refit under the free camera: fastest {fastest:F3} m/s, moved {(At(rover) - before).magnitude:F3} m");
        Assert.Less(fastest, 0.2f, "the free camera pushed the rover");
        Assert.Less((At(rover) - before).magnitude, 0.1, "the free camera moved the rover");
        AssertStands(rover, "under the free camera");
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator ARoverInUseKeepsItsParts()
    {
        yield return Build();
        yield return Run(4);
        VehicleAssembly rover = AssemblyOf(PlayerFleet.SeatId);
        VehicleDesign starter = rover.Design;
        Assert.AreEqual(starter.Mass(PartCatalogue.Main) + 175, rover.GetComponent<Rigidbody>().mass, 0.01, "the driver is not on the scales");

        StringAssert.Contains("sits in the seat", string.Join(" ", rover.Refit(starter.Without(IndexOf(starter, "seat")))));
        yield return Tap(Key.F);
        StringAssert.Contains("parked", string.Join(" ", rover.Refit(Heavy(starter))));
        yield return Press(Key.W);
        yield return Run(4);
        yield return Press();
        yield return Tap(Key.F);
        StringAssert.Contains("parked", string.Join(" ", rover.Refit(Heavy(starter))), "refitted while it still rolls");
        Assert.AreSame(starter, rover.Design);
        yield return Run(8);

        // Parked and left: its driver stays seated and the new parts drive.
        Transform seated = rover.transform.Find("Driver");
        CollectionAssert.IsEmpty(rover.Refit(Heavy(starter)));
        Assert.AreEqual(Heavy(starter).Mass(PartCatalogue.Main) + 175, rover.GetComponent<Rigidbody>().mass, 0.01);
        Assert.AreSame(seated, rover.transform.Find("Driver"));
        yield return Run(4);
        yield return Tap(Key.F);
        Vector3D start = At(rover);
        yield return Press(Key.W);
        yield return Run(8);
        Assert.Greater((At(rover) - start).magnitude, 5.0, "the refitted rover does not drive");
        yield return Press(Key.S);
        yield return Run(2);
        yield return Press();
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator ASaveKeepsTheDesign()
    {
        yield return Build();
        yield return Run(4);
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        VehicleDesign starter = rover.Design;
        byte[] before = GameSave.Capture(loop, null, SaveTime);
        CollectionAssert.IsEmpty(rover.Refit(Heavy(starter)));
        yield return Run(5);
        byte[] after = GameSave.Capture(loop, null, SaveTime);

        GameSave.Restore(loop, before);
        yield return null;
        Assert.IsTrue(AssemblyOf(PlayerFleet.RemoteId).Design.SameParts(starter));
        GameSave.Restore(loop, after);
        rover = AssemblyOf(PlayerFleet.RemoteId);
        Assert.IsTrue(rover.Design.SameParts(Heavy(starter)), "the load lost the new parts");
        Assert.IsTrue(rover.DesignLoaded);
        Assert.AreEqual(6, rover.GetComponent<SuspensionVehicle>().wheels.Length);
        CollectionAssert.AreEqual(after, GameSave.Capture(loop, null, SaveTime), "the loaded rover is not the saved one");
        yield return Run(4);
        AssertStands(rover, "loaded");

        // A part this build does not know: refused before anything changes.
        byte[] unknown = Replace(after, "beam-box-250-2750-st", "beam-box-250-2750-xx");
        Assert.Throws<InvalidDataException>(() => GameSave.Restore(loop, unknown));
        Assert.AreSame(rover, AssemblyOf(PlayerFleet.RemoteId), "a refused save destroyed the rover");
        yield return Run(1);
        AssertStands(rover, "after the refused load");
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator ASaveFromBeforePartsLoadsTheStarter()
    {
        yield return Build();
        yield return Run(4);
        // The box rovers of stage 3.3 weighed 800 kg and their saves have no design.
        foreach (string id in new[] { PlayerFleet.SeatId, PlayerFleet.RemoteId })
            SaveId.Find(id).GetComponent<Rigidbody>().mass = 800;
        byte[] old = Replace(GameSave.Capture(loop), nameof(VehicleAssembly), "VehicleAssemblx");
        LogAssert.ignoreFailingMessages = true;
        GameSave.Restore(loop, old);
        LogAssert.ignoreFailingMessages = false;
        yield return Run(6);
        VehicleAssembly rover = AssemblyOf(PlayerFleet.RemoteId);
        Assert.IsFalse(rover.DesignLoaded);
        Assert.AreEqual(rover.Design.Mass(PartCatalogue.Main), rover.GetComponent<Rigidbody>().mass, 0.01);
        AssertStands(rover, "old save");
        AssertStands(AssemblyOf(PlayerFleet.SeatId), "old save, manned");
    }
}
