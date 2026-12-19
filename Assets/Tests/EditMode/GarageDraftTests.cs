using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEngine;

/// <summary>Editing in vehicle axes, without a scene or a physics query.</summary>
public class GarageDraftTests
{
    static PartCatalogue Catalogue => PartCatalogue.Main;
    static VehicleDesign Starter => Catalogue.Starter("starter-manned");

    static int At(VehicleDesign design, int x, int y, int z) =>
        design.parts.FindIndex(p => p.cell == new Vector3Int(x, y, z));

    static List<string> Loose(VehicleDesign design) =>
        design.Validate(Catalogue).FindAll(e => e.Contains("is not attached"));

    static Quaternion Rotation(Vector3Int turns) => Quaternion.Euler((Vector3)turns * 90f);

    [Test]
    public void CanonicalTurnsCoverAllCubeOrientations()
    {
        var seen = new HashSet<Vector3Int>();
        for (int x = 0; x < 4; x++)
            for (int y = 0; y < 4; y++)
                for (int z = 0; z < 4; z++)
                {
                    var turns = new Vector3Int(x, y, z);
                    var canonical = CubeRotations.Canonical(turns);
                    Assert.AreEqual(canonical, CubeRotations.Canonical(canonical));
                    Assert.Greater(Mathf.Abs(Quaternion.Dot(Rotation(turns), Rotation(canonical))), 0.99999f);
                    seen.Add(canonical);
                }
        Assert.AreEqual(24, seen.Count);
        CollectionAssert.AreEquivalent(seen, CubeRotations.All);
    }

    [Test]
    public void TurnsAreInVehicleAxesEvenAtAPole()
    {
        foreach (var start in CubeRotations.All)
            foreach (var axis in new[] { Vector3Int.right, Vector3Int.up, Vector3Int.forward })
            {
                var turns = start;
                for (int i = 0; i < 4; i++)
                    turns = CubeRotations.Turn(turns, axis, 1);
                Assert.AreEqual(start, turns);
                Assert.AreEqual(CubeRotations.Turn(start, axis, -1), CubeRotations.Turn(start, -axis, 1));
            }
        var x = CubeRotations.Turn(default, Vector3Int.right, 1);
        var xy = CubeRotations.Turn(x, Vector3Int.up, 1);
        Assert.AreEqual(Vector3Int.right, Vector3Int.RoundToInt(Rotation(xy) * Vector3.up));
        Assert.AreEqual(Vector3Int.down, Vector3Int.RoundToInt(Rotation(xy) * Vector3.forward));
    }

    [Test]
    public void HistoryKeepsWheelOrderAndOwnsItsSnapshots()
    {
        var original = new VehicleDesign(Starter.id, Starter.displayName, Starter.parts);
        var draft = new GarageDraft(Catalogue, original);
        original.parts.Clear();
        draft.Design.parts.Clear();
        Assert.IsTrue(draft.Design.SameParts(Starter));
        Assert.IsFalse(draft.Undo());
        int rear = At(Starter, 6, 0, -10);
        draft.Remove(rear);
        CollectionAssert.IsNotEmpty(draft.Errors);
        Assert.IsTrue(draft.Undo());
        CollectionAssert.IsEmpty(draft.Errors);
        Assert.IsTrue(draft.Design.SameParts(Starter));
        Assert.IsTrue(draft.Redo());
        Assert.IsTrue(draft.Design.SameParts(Starter.Without(rear)));
        draft.Undo();
        var moved = new PlacedPart(Starter.parts[rear].part, new(6, 0, 0), new(0, 2, 0));
        draft.Move(rear, moved.cell, moved.turns);
        Assert.AreEqual(moved, draft.Design.parts[rear]);
        Assert.IsFalse(draft.Redo());
        draft.Undo();
        Assert.IsTrue(draft.Design.SameParts(Starter));
    }

    [Test]
    public void PickHitsTyreTravelAndTheTopOfTheBeam()
    {
        var draft = new GarageDraft(Catalogue, Starter);
        draft.Remove(At(Starter, 6, 0, 10));
        var across = new Ray(new Vector3(2, -0.5f, 1.25f), Vector3.left);
        Assert.IsTrue(draft.Pick(across, out int tyre, out var point, out var normal));
        Assert.AreEqual(At(draft.Design, -6, 0, 10), tyre);
        Assert.AreEqual(Vector3.right, normal);
        Assert.AreEqual(-1.085f, point.x, 1e-5f);

        var down = new Ray(new Vector3(0.625f, 2, 1.25f), Vector3.down);
        Assert.IsTrue(draft.Pick(down, out int beam, out point, out normal));
        Assert.AreEqual(At(draft.Design, 5, 0, 0), beam);
        Assert.AreEqual(Vector3.up, normal);
        Assert.AreEqual(0.125f, point.y, 1e-5f);
        Assert.IsFalse(draft.Pick(new Ray(Vector3.one * 5, Vector3.up), out _, out _, out _));
    }

    [Test]
    public void PickIncludesTheCameraLensAndFindsAnExitFromInside()
    {
        var draft = new GarageDraft(Catalogue, new VehicleDesign().With(new PlacedPart("camera", default)));
        var ray = new Ray(new Vector3(0, 0.125f, 1), Vector3.back);
        Assert.IsTrue(draft.Pick(ray, out _, out var hit, out var normal));
        Assert.AreEqual(0.16f, hit.z, 1e-5f);
        Assert.AreEqual(Vector3.forward, normal);
        ray = new Ray(new Vector3(0, 0.125f, 0), Vector3.left);
        Assert.IsTrue(draft.Pick(ray, out _, out hit, out normal));
        Assert.AreEqual(-0.15f, hit.x, 1e-5f);
        Assert.AreEqual(Vector3.left, normal);
    }

    [Test]
    public void SnapUsesOnlyFreePointsOnTheHitPart()
    {
        var draft = new GarageDraft(Catalogue, Starter);
        int front = At(Starter, 6, 0, 10);
        var wheel = Starter.parts[front];
        int beam = At(Starter, 5, 0, 0);
        Assert.IsTrue(draft.Snap(wheel.part, wheel.turns, beam, wheel.Position, out var next));
        Assert.AreEqual(new Vector3Int(6, 0, 5), next.cell);
        Assert.IsFalse(draft.Snap(wheel.part, wheel.turns, front, wheel.Position, out _));
        draft.Remove(front);
        Assert.IsTrue(draft.Snap(wheel.part, wheel.turns, beam, wheel.Position, out var placed));
        Assert.AreEqual(wheel, placed);
        draft.Place(placed);
        Assert.AreEqual(wheel, draft.Design.parts[Starter.parts.Count - 1]);
        CollectionAssert.IsEmpty(draft.Errors);
    }

    [Test]
    public void MirrorMatchesBothLeftWheelsAndKeepsTheCrossBeam()
    {
        var draft = new GarageDraft(Catalogue, new VehicleDesign());
        foreach (int z in new[] { 10, -10 })
        {
            var right = Starter.parts[At(Starter, 6, 0, z)];
            var left = Starter.parts[At(Starter, -6, 0, z)];
            Assert.IsTrue(draft.Mirror(right, out var mirrored));
            Assert.AreEqual(left, mirrored);
            Assert.IsTrue(draft.Mirror(left, out mirrored));
            Assert.AreEqual(right, mirrored);
            draft.PlaceMirrored(right);
            CollectionAssert.AreEqual(new[] { right, left }, draft.Design.parts);
            Assert.IsTrue(draft.Undo());
            CollectionAssert.IsEmpty(draft.Design.parts);
        }
        var beam = Starter.parts[At(Starter, 0, 0, 10)];
        Assert.IsTrue(draft.Mirror(beam, out var same));
        Assert.AreEqual(beam, same);
        draft.PlaceMirrored(beam);
        CollectionAssert.AreEqual(new[] { beam }, draft.Design.parts);
    }

    [TestCase("seat")]
    [TestCase("camera")]
    [TestCase("receiver")]
    public void UniqueEquipmentIsOnlyPlacedOnce(string id)
    {
        var draft = new GarageDraft(Catalogue, new VehicleDesign());
        var p = new PlacedPart(id, new(3, 1, 3));
        draft.PlaceMirrored(p);
        CollectionAssert.AreEqual(new[] { p }, draft.Design.parts);
    }

    [Test]
    public void RejectsChiralGeometryAndPointsThatMissTheGrid()
    {
        var wheel = Object.Instantiate(Catalogue.Get("wheel-mesh-400"));
        var custom = Object.Instantiate(Catalogue);
        try
        {
            wheel.id = "offset-wheel";
            wheel.functionPoint = new Vector3(0.01f, 0.02f, 0.03f);
            wheel.attachPoints = new[] { new AttachPoint(new Vector3(0.01f, 0, 0), Vector3.left, AttachKind.Axle, false) };
            custom.parts = new List<PartDefinition>(Catalogue.parts) { wheel }.ToArray();
            custom.Reindex();
            var draft = new GarageDraft(custom, Starter);
            Assert.IsFalse(draft.Mirror(new PlacedPart(wheel.id, default), out _));
            int beam = At(Starter, 5, 0, 0);
            Assert.IsFalse(draft.Snap(wheel.id, default, beam, Vector3.zero, out _));
            wheel.attachPoints[0].position = Vector3.right * (PartDefinition.CoincidentDistance / 2);
            Assert.IsTrue(draft.Snap(wheel.id, default, beam, Vector3.zero, out _));
        }
        finally
        {
            Object.DestroyImmediate(custom);
            Object.DestroyImmediate(wheel);
        }
    }

    static byte[] Write(SubAssembly assembly)
    {
        using var stream = new MemoryStream();
        using (var writer = new SaveWriter(stream))
            assembly.Write(writer);
        return stream.ToArray();
    }

    static SubAssembly Read(byte[] data)
    {
        using var stream = new MemoryStream(data);
        using var reader = new SaveReader(stream);
        var result = SubAssembly.Read(reader);
        Assert.IsTrue(reader.AtEnd);
        return result;
    }

    [Test]
    public void CaptureRefusesAPartAnUndoTookAway()
    {
        var draft = new GarageDraft(Catalogue, Starter);
        int added = Starter.parts.Count;
        draft.Place(new PlacedPart("camera", new(3, 9, 3)));
        Assert.IsNull(draft.CheckCapture(new[] { 0, added }));
        Assert.AreEqual(2, draft.Capture("Pair", new[] { 0, added }).Parts.Count);

        // The index picked before the undo points past the design now.
        Assert.IsTrue(draft.Undo());
        StringAssert.Contains("no longer in the design", draft.CheckCapture(new[] { 0, added }));
        var refused = Assert.Throws<System.ArgumentException>(() => draft.Capture("Pair", new[] { 0, added }));
        StringAssert.Contains("no longer in the design", refused.Message);
        Assert.IsNotNull(draft.CheckCapture(new[] { -1 }));
        Assert.IsNull(draft.CheckCapture(new[] { 0 }));
        Assert.AreEqual(Starter.parts.Count, draft.Design.parts.Count, "a refused capture changed the draft");

        Assert.IsTrue(draft.Redo());
        Assert.IsNull(draft.CheckCapture(new[] { added }));
    }

    [Test]
    public void CapturedWheelRoundTripsAndSnapsBackIntoPlace()
    {
        var draft = new GarageDraft(Catalogue, Starter);
        int front = At(Starter, 6, 0, 10);
        var wheel = Starter.parts[front];
        var bytes = Write(draft.Capture("Front wheel", new[] { front }));
        var group = Read(bytes);
        Assert.AreEqual("Front wheel", group.Name);
        Assert.AreEqual(Vector3Int.zero, group.Parts[0].cell);
        CollectionAssert.AreEqual(bytes, Write(group));
        draft.Remove(front);
        Assert.IsTrue(draft.SnapSubAssembly(group, default, At(Starter, 5, 0, 0), wheel.Position, out var placed));
        CollectionAssert.AreEqual(new[] { wheel }, placed);
        draft.PlaceAll(placed);
        CollectionAssert.IsEmpty(draft.Errors);

        bytes[bytes.Length - 1] = 1;
        Assert.Throws<InvalidDataException>(() => Read(bytes));
        System.Array.Resize(ref bytes, bytes.Length - 1);
        Assert.Throws<InvalidDataException>(() => Read(bytes));
    }

    [Test]
    public void BadSubAssemblyRecordsAreRejected()
    {
        using var stream = new MemoryStream();
        using (var writer = new SaveWriter(stream))
        {
            writer.Write("Group");
            writer.Write(1);
            writer.Write("bad id");
            for (int i = 0; i < 6; i++)
                writer.Write(0);
        }
        Assert.Throws<InvalidDataException>(() => Read(stream.ToArray()));
    }

    [Test]
    public void RotatedGroupSnapsByItsOuterEndAndUndoesTogether()
    {
        const string beam = "beam-box-250-1000-al";
        var pair = new VehicleDesign().With(new PlacedPart(beam, new(1, 0, 1)))
            .With(new PlacedPart(beam, new(1, 0, 9)));
        var group = new GarageDraft(Catalogue, pair).Capture("Pair", new[] { 1, 0 });
        var target = new VehicleDesign().With(new PlacedPart("wheel-mesh-400", default));
        var draft = new GarageDraft(Catalogue, target);
        var across = new Vector3Int(0, 1, 0);
        Assert.IsTrue(draft.SnapSubAssembly(group, across, 0, Vector3.zero, out var placed));
        CollectionAssert.AreEqual(new[]
        {
            new PlacedPart(beam, new(-12, 0, 0), across),
            new PlacedPart(beam, new(-4, 0, 0), across)
        }, placed);
        draft.PlaceAll(placed);
        Assert.AreEqual(3, draft.Design.parts.Count);
        Assert.IsTrue(draft.Undo());
        Assert.IsTrue(draft.Design.SameParts(target));
    }

    [Test]
    public void PickAndSnapAverageUnderOneMillisecondForAHundredParts()
    {
        var design = new VehicleDesign();
        for (int i = 0; i < 100; i++)
            design.parts.Add(new PlacedPart("beam-box-250-2750-al", new(0, 0, i * 22)));
        var draft = new GarageDraft(Catalogue, design);
        bool Query(int i)
        {
            var ray = new Ray(design.parts[i].Position + Vector3.right, Vector3.left);
            return draft.Pick(ray, out int index, out var point, out _)
                && index == i && draft.Snap("wheel-mesh-400", default, index, point, out _);
        }

        Assert.IsTrue(Query(0));
        int iterations = design.parts.Count;
        var timer = Stopwatch.StartNew();
        int hits = 0;
        for (int i = 0; i < iterations; i++)
            if (Query(i))
                hits++;
        timer.Stop();
        Assert.AreEqual(iterations, hits);
        Assert.Less(timer.Elapsed.TotalMilliseconds / iterations, 1.0);
    }

    [Test]
    public void OnlyPartsOutsideTheLargestGroupAreLoose()
    {
        // Removing the left beam frees both left wheels. Moving it away also leaves
        // the first part isolated, which used to make the entire chassis look loose.
        VehicleDesign bare = Starter.Without(0);
        var expected = new List<string>();
        foreach (PlacedPart p in bare.parts)
            if (p.cell.x == -6)
                expected.Add($"{Catalogue.Get(p.part).displayName} at {p.Position} is not attached to the rest.");
        Assert.AreEqual(2, expected.Count);
        CollectionAssert.AreEqual(expected, Loose(bare));

        var beam = new PlacedPart(Starter.parts[0].part, new(-20, 0, 0));
        bare.parts.Insert(0, beam);
        expected.Insert(0, $"{Catalogue.Get(beam.part).displayName} at {beam.Position} is not attached to the rest.");
        CollectionAssert.AreEqual(expected, Loose(bare));
    }

    [Test]
    public void FirstGroupWinsATie()
    {
        var pair = new VehicleDesign().With(Starter.parts[0]).With(Starter.parts[1]);
        CollectionAssert.AreEqual(new[]
        {
            $"{Catalogue.Get(pair.parts[1].part).displayName} at {pair.parts[1].Position} is not attached to the rest."
        }, Loose(pair));
    }
}
