using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// The saved state of the part trade (stage 4.1): the <see cref="PartLedger"/> of loose parts,
/// the quantities left in the <see cref="PartMarket"/>'s offers and the count of crates packed.
/// A saved entity of kind <see cref="PartTrade.StockKind"/>; <see cref="PartTrade"/> builds it
/// with the game's offers already set up, so a load only fills in the numbers. Since state
/// version 2 it also holds the refits under way in the workshop and the groups of parts saved
/// in the garage (stage 4.2). Version 3 records the wheels selected for renewal. Version 4
/// adds the ledger's used parts with their ids and wear; older ledgers read as new parts only.
/// </summary>
public class PartStock : MonoBehaviour, ISaveable
{
    public PartLedger Ledger { get; } = new();
    public PartMarket Market { get; } = new();

    /// <summary>Groups of parts saved in the garage, to be placed again as one.</summary>
    public List<SubAssembly> Groups { get; } = new();

    /// <summary>Refits under way, in the order they started.</summary>
    public List<AssemblyJob> Jobs { get; } = new();

    int crates, jobs;

    /// <summary>A new id for a crate of parts.</summary>
    public string NextCrateId() => $"parts-crate-{++crates}";

    /// <summary>A new id for an assembly job.</summary>
    public string NextJobId() => $"assembly-{++jobs}";

    public int StateVersion => 4;

    public void WriteState(SaveWriter w)
    {
        Ledger.Write(w);
        Market.Write(w);
        w.Write(crates);
        w.Write(jobs);
        w.Write(Jobs.Count);
        foreach (AssemblyJob job in Jobs)
            job.Write(w);
        w.Write(Groups.Count);
        foreach (SubAssembly group in Groups)
            group.Write(w);
    }

    public void ReadState(SaveReader r)
    {
        Ledger.Read(r, withUsed: r.StateVersion >= 4);
        Market.Read(r);
        int read = r.ReadInt();
        if (read < 0)
            throw new InvalidDataException($"Part stock: {read} crates.");
        crates = read;
        Jobs.Clear();
        Groups.Clear();
        jobs = 0;
        // Saves from before stage 4.2 have no jobs.
        if (r.StateVersion < 2)
            return;
        jobs = r.ReadInt();
        int count = r.ReadInt();
        if (jobs < 0 || count < 0 || count > jobs)
            throw new InvalidDataException($"Part stock: {count} jobs of {jobs}.");
        for (int i = 0; i < count; i++)
            Jobs.Add(AssemblyJob.Read(r));
        int groups = r.ReadInt();
        if (groups < 0 || groups > 1 << 12)
            throw new InvalidDataException($"Part stock: {groups} groups.");
        for (int i = 0; i < groups; i++)
            Groups.Add(SubAssembly.Read(r));
    }
}
