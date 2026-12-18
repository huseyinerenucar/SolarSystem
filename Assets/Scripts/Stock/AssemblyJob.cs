using System;
using System.Collections.Generic;
using System.IO;

/// <summary>
/// The work a refit takes (stage 4.2, game design §6): every part taken off and every part put
/// on, each a fixed time plus a time per kilogram. A part that stays where it is costs nothing;
/// one that moves or turns is taken off and put on again, though the stock does not change.
/// </summary>
public static class AssemblyLabour
{
    /// <summary>Handling one part, s: unbolting or bolting, carrying, checking.</summary>
    public const double PerPart = 300;
    /// <summary>Extra handling per kilogram of the part, s.</summary>
    public const double PerKilogram = 12;

    public static double Seconds(PartDefinition part) => PerPart + PerKilogram * part.Mass;

    /// <summary>Unbolt each worn wheel and fit its replacement, s.</summary>
    public static double RenewalSeconds(VehicleDesign design, IReadOnlyList<int> wheels, PartCatalogue catalogue)
    {
        double seconds = 0;
        foreach (int index in wheels)
            seconds += 2 * Seconds(catalogue.Get(design.parts[index].part));
        return seconds;
    }

    /// <summary>Time to change <paramref name="from"/> into <paramref name="to"/>, s.</summary>
    public static double Seconds(VehicleDesign from, VehicleDesign to, PartCatalogue catalogue)
    {
        var kept = new Dictionary<PlacedPart, int>();
        foreach (PlacedPart p in from.parts)
            kept[Key(p)] = kept.TryGetValue(Key(p), out int n) ? n + 1 : 1;
        double seconds = 0;
        foreach (PlacedPart p in to.parts)
        {
            if (kept.TryGetValue(Key(p), out int n) && n > 0)
                kept[Key(p)] = n - 1;
            else
                seconds += Seconds(catalogue.Get(p.part));
        }
        foreach (var (p, n) in kept)
            seconds += n * Seconds(catalogue.Get(p.part));
        return seconds;
    }

    // Two turns that give the same rotation are the same placement.
    static PlacedPart Key(PlacedPart p) => new(p.part, p.cell, CubeRotations.Canonical(p.turns));
}

/// <summary>
/// A refit under way in the workshop (stage 4.2): the vehicle keeps its old parts until the
/// work is done, then takes the new design at once. The parts it needs are taken from the
/// workshop's stock when the work starts (<see cref="Reserved"/>, a stock location of its own),
/// so another job cannot use them; the parts it gives back reach the stock when it ends.
/// </summary>
public sealed class AssemblyJob
{
    public string id;
    /// <summary>The vehicle's <see cref="SaveId"/>.</summary>
    public string vehicle;
    /// <summary>The design the work starts from: if the vehicle has another when it ends, the work is void.</summary>
    public VehicleDesign from;
    public VehicleDesign to;
    public double start, end;
    /// <summary>Part indices fixed when stock was reserved. Empty for a design change.</summary>
    public List<int> renew = new();
    public bool IsRenewal => renew.Count > 0;
    public string Work => IsRenewal ? "Wheel renewal" : "Refit";

    /// <summary>Where the parts taken for this job wait in the ledger.</summary>
    public StockLocation Reserved => StockLocation.Site(id);

    public void Write(SaveWriter w)
    {
        w.Write(id);
        w.Write(vehicle);
        WriteDesign(w, from);
        WriteDesign(w, to);
        w.Write(start);
        w.Write(end);
        w.Write(renew.Count);
        foreach (int index in renew)
            w.Write(index);
    }

    public static AssemblyJob Read(SaveReader r)
    {
        var job = new AssemblyJob
        {
            id = r.ReadString(),
            vehicle = r.ReadString(),
            from = ReadDesign(r),
            to = ReadDesign(r),
            start = r.ReadDouble(),
            end = r.ReadDouble(),
        };
        if (string.IsNullOrEmpty(job.id) || string.IsNullOrEmpty(job.vehicle))
            throw new InvalidDataException("Assembly job without an id or a vehicle.");
        if (!(job.end >= job.start) || double.IsInfinity(job.end))
            throw new InvalidDataException($"Assembly job {job.id}: bad times {job.start}–{job.end}.");
        if (r.StateVersion >= 3)
        {
            int count = r.ReadInt();
            if (count < 0 || count > job.from.parts.Count || (count > 0 && !job.from.SameParts(job.to)))
                throw new InvalidDataException($"Assembly job {job.id}: invalid wheel renewal.");
            int previous = -1;
            for (int i = 0; i < count; i++)
            {
                int index = r.ReadInt();
                if (index <= previous || index >= job.from.parts.Count ||
                    PartCatalogue.Main.Find(job.from.parts[index].part)?.role != PartRole.Wheel)
                    throw new InvalidDataException($"Assembly job {job.id}: invalid wheel index {index}.");
                job.renew.Add(index);
                previous = index;
            }
        }
        return job;
    }

    public static void WriteDesign(SaveWriter w, VehicleDesign d)
    {
        w.Write(d.id);
        w.Write(d.displayName);
        w.Write(d.parts.Count);
        foreach (PlacedPart p in d.parts)
        {
            w.Write(p.part);
            WriteCell(w, p.cell);
            WriteCell(w, p.turns);
        }
    }

    public static VehicleDesign ReadDesign(SaveReader r)
    {
        var d = new VehicleDesign { id = r.ReadString(), displayName = r.ReadString() };
        int count = r.ReadInt();
        if (count < 0 || count > 1 << 16)
            throw new InvalidDataException($"Bad part count {count}.");
        for (int i = 0; i < count; i++)
            d.parts.Add(new PlacedPart(r.ReadString(), ReadCell(r), ReadCell(r)));
        return d;
    }

    static void WriteCell(SaveWriter w, UnityEngine.Vector3Int v)
    {
        w.Write(v.x);
        w.Write(v.y);
        w.Write(v.z);
    }

    static UnityEngine.Vector3Int ReadCell(SaveReader r) => new(r.ReadInt(), r.ReadInt(), r.ReadInt());
}
