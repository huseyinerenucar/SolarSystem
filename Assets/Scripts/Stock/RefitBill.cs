using System;
using System.Collections.Generic;

/// <summary>
/// The parts a refit takes from the workshop's stock and gives back to it (stage 4.1): the new
/// design's parts that the vehicle does not have yet, and the old ones it no longer uses. Parts
/// of one kind are interchangeable, so a part that stays, even in another place, costs nothing.
/// A wheel taken off with some wear goes back as a used part that keeps it; one at or above
/// <see cref="WheelWear.ScrapAt"/> is scrapped.
/// </summary>
public readonly struct RefitBill
{
    /// <summary>Part id and count, by part id. <see cref="returned"/> holds the new (unworn) parts only.</summary>
    public readonly List<(string part, int count)> needed, returned;
    /// <summary>Worn wheels taken off that go back into stock as used parts, in design order.</summary>
    public readonly List<(string part, float wear)> returnedUsed;
    /// <summary>Worn wheels taken off that cannot go back into stock.</summary>
    public readonly int scrapped;

    RefitBill(List<(string, int)> needed, List<(string, int)> returned, List<(string, float)> returnedUsed, int scrapped)
    {
        this.needed = needed;
        this.returned = returned;
        this.returnedUsed = returnedUsed;
        this.scrapped = scrapped;
    }

    /// <summary>How many parts of this kind go back to the stock, new and used.</summary>
    public int ReturnedCount(string part)
    {
        int n = 0;
        foreach (var (id, count) in returned)
            if (id == part)
                n += count;
        foreach (var (id, _) in returnedUsed)
            if (id == part)
                n++;
        return n;
    }

    public static RefitBill Of(VehicleAssembly vehicle, VehicleDesign to)
    {
        vehicle.CarryWear(to, out var removed);
        return Of(vehicle.Design, to, removed);
    }

    /// <summary><paramref name="removed"/>: the wheels taken off with their wear, from <see cref="WheelWear.Carry"/>; null when none is worn.</summary>
    public static RefitBill Of(VehicleDesign from, VehicleDesign to, IReadOnlyList<(string part, float wear)> removed = null)
    {
        SortedDictionary<string, int> before = Tally(from), after = Tally(to);
        var needed = new List<(string, int)>();
        var returned = new List<(string, int)>();
        foreach (var (part, n) in after)
        {
            int had = before.TryGetValue(part, out int h) ? h : 0;
            if (n > had)
                needed.Add((part, n - had));
        }
        // Worn wheels taken off are scrapped or go back used; the rest of the removed parts go back new.
        var worn = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var used = new List<(string, float)>();
        int scrapped = 0;
        if (removed != null)
            foreach (var (part, wear) in removed)
            {
                if (wear <= 0f)
                    continue;
                worn[part] = (worn.TryGetValue(part, out int w) ? w : 0) + 1;
                if (WheelWear.Scrapped(wear))
                    scrapped++;
                else
                    used.Add((part, wear));
            }
        foreach (var (part, n) in before)
        {
            int keeps = after.TryGetValue(part, out int k) ? k : 0;
            int notNew = worn.TryGetValue(part, out int w) ? w : 0;
            if (n > keeps + notNew)
                returned.Add((part, n - keeps - notNew));
        }
        return new RefitBill(needed, returned, used, scrapped);
    }

    /// <summary>Each wheel selected for renewal takes a new one of the same kind.</summary>
    public static RefitBill Renewal(VehicleDesign design, IReadOnlyList<int> wheels)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (int index in wheels)
        {
            string part = design.parts[index].part;
            counts[part] = counts.TryGetValue(part, out int n) ? n + 1 : 1;
        }
        var needed = new List<(string, int)>();
        foreach (var (part, count) in counts)
            needed.Add((part, count));
        return new RefitBill(needed, new List<(string, int)>(), new List<(string, float)>(), wheels.Count);
    }

    static SortedDictionary<string, int> Tally(VehicleDesign design)
    {
        var tally = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (PlacedPart p in design.parts)
            tally[p.part] = (tally.TryGetValue(p.part, out int n) ? n : 0) + 1;
        return tally;
    }

    /// <summary>What the stock at <paramref name="workshop"/> lacks for this refit, for the player; empty if nothing.</summary>
    public List<string> Missing(PartLedger ledger, string owner, StockLocation workshop, Func<string, string> displayName)
    {
        var missing = new List<string>();
        foreach (var (part, count) in needed)
        {
            int have = ledger.Count(part, owner, workshop);
            if (have < count)
                missing.Add($"{count - have} × {displayName(part)} not in the workshop.");
        }
        return missing;
    }

    /// <summary>
    /// The wear of the part each fitted wheel comes with, by part id, for <see cref="VehicleAssembly.Refit"/>:
    /// the parts <see cref="Apply"/> will take from <paramref name="from"/>, in that order (new ones first,
    /// then the least worn). Check <see cref="Missing"/> first.
    /// </summary>
    public Func<string, float> Fitting(PartLedger ledger, string owner, StockLocation from)
    {
        var queues = new Dictionary<string, Queue<float>>(StringComparer.Ordinal);
        foreach (var (part, count) in needed)
            queues[part] = new Queue<float>(ledger.Peek(part, owner, from, count)
                                            ?? throw new InvalidOperationException($"Fewer than {count} '{part}' at {from}."));
        return part => queues.TryGetValue(part, out Queue<float> q) && q.Count > 0 ? q.Dequeue() : 0f;
    }

    /// <summary>Take the needed parts from the stock and put the returned ones in it. Check <see cref="Missing"/> first.</summary>
    public void Apply(PartLedger ledger, string owner, StockLocation workshop) => Apply(ledger, owner, workshop, workshop);

    /// <summary>Take the needed parts from <paramref name="from"/> and put the returned ones at <paramref name="to"/>.</summary>
    public void Apply(PartLedger ledger, string owner, StockLocation from, StockLocation to)
    {
        foreach (var (part, count) in needed)
            if (!ledger.Remove(part, owner, from, count))
                throw new InvalidOperationException($"{from} has fewer than {count} '{part}'.");
        foreach (var (part, count) in returned)
            ledger.Add(part, owner, to, count);
        foreach (var (part, wear) in returnedUsed)
            ledger.AddUsed(part, owner, to, wear);
    }
}
