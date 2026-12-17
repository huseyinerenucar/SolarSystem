using System;
using System.Collections.Generic;

/// <summary>
/// The parts a refit takes from the workshop's stock and gives back to it (stage 4.1): the new
/// design's parts that the vehicle does not have yet, and the old ones it no longer uses. Parts
/// of one kind are interchangeable, so a part that stays, even in another place, costs nothing.
/// </summary>
public readonly struct RefitBill
{
    /// <summary>Part id and count, by part id.</summary>
    public readonly List<(string part, int count)> needed, returned;

    RefitBill(List<(string, int)> needed, List<(string, int)> returned)
    {
        this.needed = needed;
        this.returned = returned;
    }

    public static RefitBill Of(VehicleDesign from, VehicleDesign to)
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
        foreach (var (part, n) in before)
        {
            int keeps = after.TryGetValue(part, out int k) ? k : 0;
            if (n > keeps)
                returned.Add((part, n - keeps));
        }
        return new RefitBill(needed, returned);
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

    /// <summary>Take the needed parts from the stock and put the returned ones in it. Check <see cref="Missing"/> first.</summary>
    public void Apply(PartLedger ledger, string owner, StockLocation workshop)
    {
        foreach (var (part, count) in needed)
            if (!ledger.Remove(part, owner, workshop, count))
                throw new InvalidOperationException($"The workshop has fewer than {count} '{part}'.");
        foreach (var (part, count) in returned)
            ledger.Add(part, owner, workshop, count);
    }
}
