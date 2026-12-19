using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

/// <summary>Regolith wear and the fate of each tyre when a design changes.</summary>
public class WheelWearTests
{
    static PartCatalogue Catalogue => PartCatalogue.Main;
    static VehicleDesign Starter => Catalogue.Starter(PlayerFleet.SeatStarter);
    static bool IsWheel(string id) => Catalogue.Get(id).role == PartRole.Wheel;

    [Test]
    public void RollingAndSlippingAddToExistingWearUpToOne()
    {
        double distance = WheelWear.LifeDistance / 4;
        double work = WheelWear.LifeSlipWork / 8;
        Assert.AreEqual(0.5f, WheelWear.Add(0.125f, distance, work));
        Assert.AreEqual(1f, WheelWear.Add(0.75f, distance, work));
    }

    [Test]
    public void GripFallsLinearlyFromNewToWorn()
    {
        Assert.AreEqual(1f, WheelWear.Grip(0f));
        Assert.AreEqual((1f + WheelWear.WornGrip) / 2f, WheelWear.Grip(0.5f), 1e-6f);
        Assert.AreEqual(WheelWear.WornGrip, WheelWear.Grip(1f));
    }

    [Test]
    public void WheelsThatStayAreMatchedBeforeMovedAndNewWheels()
    {
        var from = Starter;
        int left = from.parts.FindIndex(p => p.cell == new Vector3Int(-6, 0, -10));
        int right = from.parts.FindIndex(p => p.cell == new Vector3Int(6, 0, -10));
        var wear = new float[from.parts.Count];
        wear[left] = 0.4f;
        wear[right] = 0.8f;
        string wheel = from.parts[right].part;

        // Put the moved wheel first so matching by order alone would swap the tyres.
        var to = from.Without(right).With(new PlacedPart(wheel, new(-6, 0, 0), from.parts[left].turns));
        to.parts.Insert(0, new PlacedPart(wheel, new(6, 0, 0)));
        var carried = WheelWear.Carry(from, wear, to, IsWheel, out var removed);

        Assert.AreEqual(to.parts.Count, carried.Length);
        Assert.AreEqual(wear[left], carried[to.parts.IndexOf(from.parts[left])]);
        Assert.AreEqual(wear[right], carried[0]);
        Assert.AreEqual(0f, carried[carried.Length - 1]);
        CollectionAssert.IsEmpty(removed);

        // A wheel the change adds takes the wear of the stock part fitted.
        carried = WheelWear.Carry(from, wear, to, IsWheel, out _, part => part == wheel ? 0.125f : 0f);
        Assert.AreEqual(wear[right], carried[0]);
        Assert.AreEqual(0.125f, carried[carried.Length - 1]);
    }

    [TestCase(0.8f, 1, 0)]
    [TestCase(WheelWear.ScrapAt, 1, 0)]
    [TestCase(WheelWear.ScrapAt - 0.01f, 0, 1)]
    [TestCase(0f, 0, 0)]
    public void OnlyRemovedWheelsAtOrAboveTheLimitAreScrapped(float removedWear, int scrapped, int used)
    {
        var from = Starter;
        int removed = from.parts.FindIndex(p => IsWheel(p.part));
        var wear = new float[from.parts.Count];
        wear[removed] = removedWear;
        var to = from.Without(removed);
        WheelWear.Carry(from, wear, to, IsWheel, out var off);

        CollectionAssert.AreEqual(new[] { (from.parts[removed].part, removedWear) }, off);
        RefitBill bill = RefitBill.Of(from, to, off);
        Assert.AreEqual(scrapped, bill.scrapped);
        Assert.AreEqual(used, bill.returnedUsed.Count);
        Assert.AreEqual(1 - scrapped - used, bill.returned.Count, "an unworn wheel goes back new");
        if (used > 0)
            Assert.AreEqual(removedWear, bill.returnedUsed[0].wear);
        Assert.AreEqual(1 - scrapped, bill.ReturnedCount(from.parts[removed].part));
    }

    [Test]
    public void RenewalTakesMatchingStockAndChargesForBothRemovalAndFitting()
    {
        var design = Starter;
        var wheels = new List<int>();
        for (int i = 0; i < design.parts.Count; i++)
            if (IsWheel(design.parts[i].part))
                wheels.Add(i);
        RefitBill bill = RefitBill.Renewal(design, wheels);
        CollectionAssert.AreEqual(new[] { ("wheel-mesh-400", 2), ("wheel-mesh-400-steer", 2) }, bill.needed);
        CollectionAssert.IsEmpty(bill.returned);
        Assert.AreEqual(4, bill.scrapped);
        double expected = 4 * (AssemblyLabour.Seconds(Catalogue.Get("wheel-mesh-400")) +
                               AssemblyLabour.Seconds(Catalogue.Get("wheel-mesh-400-steer")));
        Assert.AreEqual(expected, AssemblyLabour.RenewalSeconds(design, wheels, Catalogue), 1e-9);
    }

    [Test]
    public void StockVersionTwoKeepsTheRefitAndReadsTheFollowingGroupCount()
    {
        var root = new GameObject("Stock");
        try
        {
            var stock = root.AddComponent<PartStock>();
            using var buffer = new MemoryStream();
            using (var w = new SaveWriter(buffer))
            {
                w.Write(0); // ledger entries, without the used parts of version 4
                stock.Market.Write(w);
                w.Write(0); // crates
                w.Write(1); // last job number
                w.Write(1); // active jobs
                w.Write("assembly-1");
                w.Write(PlayerFleet.SeatId);
                AssemblyJob.WriteDesign(w, Starter);
                AssemblyJob.WriteDesign(w, Starter.With(new PlacedPart("deck-1000", new(0, 0, -15))));
                w.Write(10d);
                w.Write(500d);
                w.Write(0); // groups
            }
            SaveReader.Open(buffer.ToArray(), r =>
            {
                stock.ReadState(r);
                Assert.IsTrue(r.AtEnd);
            }, 2);
            Assert.AreEqual(1, stock.Jobs.Count);
            Assert.IsFalse(stock.Jobs[0].IsRenewal);
            Assert.AreEqual(500d, stock.Jobs[0].end);
            Assert.IsEmpty(stock.Groups);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }
}
