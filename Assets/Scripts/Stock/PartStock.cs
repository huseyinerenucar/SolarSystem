using System.IO;
using UnityEngine;

/// <summary>
/// The saved state of the part trade (stage 4.1): the <see cref="PartLedger"/> of loose parts,
/// the quantities left in the <see cref="PartMarket"/>'s offers and the count of crates packed.
/// A saved entity of kind <see cref="PartTrade.StockKind"/>; <see cref="PartTrade"/> builds it
/// with the game's offers already set up, so a load only fills in the numbers.
/// </summary>
public class PartStock : MonoBehaviour, ISaveable
{
    public PartLedger Ledger { get; } = new();
    public PartMarket Market { get; } = new();

    int crates;

    /// <summary>A new id for a crate of parts.</summary>
    public string NextCrateId() => $"parts-crate-{++crates}";

    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        Ledger.Write(w);
        Market.Write(w);
        w.Write(crates);
    }

    public void ReadState(SaveReader r)
    {
        Ledger.Read(r);
        Market.Read(r);
        int read = r.ReadInt();
        if (read < 0)
            throw new InvalidDataException($"Part stock: {read} crates.");
        crates = read;
    }
}
