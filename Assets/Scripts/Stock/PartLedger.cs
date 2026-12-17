using System;
using System.Collections.Generic;
using System.IO;

/// <summary>Where loose parts are: at a site (a base, a depot, a workshop) or packed in a piece of cargo.</summary>
public readonly struct StockLocation : IEquatable<StockLocation>, IComparable<StockLocation>
{
    public enum Kind : byte { Site, Cargo }

    public readonly Kind kind;
    /// <summary>The site's id, or the cargo's.</summary>
    public readonly string id;

    StockLocation(Kind kind, string id)
    {
        if (string.IsNullOrEmpty(id))
            throw new ArgumentException("A stock location needs an id.", nameof(id));
        this.kind = kind;
        this.id = id;
    }

    public static StockLocation Site(string id) => new(Kind.Site, id);
    public static StockLocation InCargo(string id) => new(Kind.Cargo, id);

    public bool Equals(StockLocation o) => kind == o.kind && string.Equals(id, o.id, StringComparison.Ordinal);
    public override bool Equals(object o) => o is StockLocation l && Equals(l);
    public override int GetHashCode() => HashCode.Combine(kind, id);
    public int CompareTo(StockLocation o) => kind != o.kind ? kind.CompareTo(o.kind) : string.CompareOrdinal(id, o.id);
    public override string ToString() => $"{kind} {id}";
}

/// <summary>
/// Loose parts by part, owner and place (stage 4.1): what is bought, who owns it and where it is
/// are kept apart. A part bought from a supplier is the buyer's but stays at the supplier's depot
/// until somebody carries it away. Parts built into a vehicle are not here: the vehicle's design
/// holds them. Parts of one kind are interchangeable for now; wear and defects of single parts
/// come with stages 4.3 and 10.
/// </summary>
public class PartLedger
{
    public readonly struct Key : IEquatable<Key>, IComparable<Key>
    {
        public readonly string part, owner;
        public readonly StockLocation location;

        public Key(string part, string owner, StockLocation location)
        {
            if (string.IsNullOrEmpty(part) || string.IsNullOrEmpty(owner))
                throw new ArgumentException("A ledger entry needs a part and an owner.");
            this.part = part;
            this.owner = owner;
            this.location = location;
        }

        public bool Equals(Key o) => part == o.part && owner == o.owner && location.Equals(o.location);
        public override bool Equals(object o) => o is Key k && Equals(k);
        public override int GetHashCode() => HashCode.Combine(part, owner, location);

        public int CompareTo(Key o)
        {
            int c = location.CompareTo(o.location);
            if (c == 0)
                c = string.CompareOrdinal(owner, o.owner);
            return c != 0 ? c : string.CompareOrdinal(part, o.part);
        }
    }

    readonly SortedDictionary<Key, int> counts = new();

    /// <summary>Every entry with a count above zero, in a fixed order (place, owner, part).</summary>
    public IEnumerable<KeyValuePair<Key, int>> Entries => counts;

    public int Count(string part, string owner, StockLocation location) =>
        counts.TryGetValue(new Key(part, owner, location), out int n) ? n : 0;

    /// <summary>How many parts of <paramref name="owner"/> are at <paramref name="location"/>, of any kind.</summary>
    public int CountAt(StockLocation location, string owner)
    {
        int n = 0;
        foreach (var (key, count) in counts)
            if (key.location.Equals(location) && key.owner == owner)
                n += count;
        return n;
    }

    /// <summary>The parts of <paramref name="owner"/> at <paramref name="location"/>: part id and count, by part id.</summary>
    public List<(string part, int count)> At(StockLocation location, string owner)
    {
        var list = new List<(string, int)>();
        foreach (var (key, count) in counts)
            if (key.location.Equals(location) && key.owner == owner)
                list.Add((key.part, count));
        return list;
    }

    /// <summary>The places where <paramref name="owner"/> has parts, in a fixed order.</summary>
    public List<StockLocation> Places(string owner)
    {
        var list = new List<StockLocation>();
        foreach (Key key in counts.Keys)
            if (key.owner == owner && (list.Count == 0 || !list[^1].Equals(key.location)))
                list.Add(key.location);
        return list;
    }

    public void Add(string part, string owner, StockLocation location, int count = 1)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0)
            return;
        var key = new Key(part, owner, location);
        counts[key] = (counts.TryGetValue(key, out int n) ? n : 0) + count;
    }

    /// <summary>Take parts away. False, and nothing changes, if there are fewer.</summary>
    public bool Remove(string part, string owner, StockLocation location, int count = 1)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        var key = new Key(part, owner, location);
        int n = counts.TryGetValue(key, out int have) ? have : 0;
        if (n < count)
            return false;
        if (n == count)
            counts.Remove(key);
        else
            counts[key] = n - count;
        return true;
    }

    /// <summary>Carry parts from one place to another. False, and nothing changes, if there are fewer.</summary>
    public bool Move(string part, string owner, StockLocation from, StockLocation to, int count = 1)
    {
        if (!Remove(part, owner, from, count))
            return false;
        Add(part, owner, to, count);
        return true;
    }

    /// <summary>Move everything <paramref name="owner"/> has at <paramref name="from"/> to <paramref name="to"/>; returns how many parts.</summary>
    public int MoveAll(string owner, StockLocation from, StockLocation to)
    {
        int moved = 0;
        foreach (var (part, count) in At(from, owner))
        {
            Move(part, owner, from, to, count);
            moved += count;
        }
        return moved;
    }

    public void Clear() => counts.Clear();

    public void Write(SaveWriter w)
    {
        w.Write(counts.Count);
        foreach (var (key, count) in counts)
        {
            w.Write(key.part);
            w.Write(key.owner);
            w.Write((int)key.location.kind);
            w.Write(key.location.id);
            w.Write(count);
        }
    }

    /// <summary>Replace the contents with a saved ledger; a malformed one throws <see cref="InvalidDataException"/> before anything changes.</summary>
    public void Read(SaveReader r)
    {
        var read = new SortedDictionary<Key, int>();
        int entries = r.ReadInt();
        if (entries < 0)
            throw new InvalidDataException($"Part ledger: {entries} entries.");
        for (int i = 0; i < entries; i++)
        {
            string part = r.ReadString(), owner = r.ReadString();
            int kind = r.ReadInt();
            string id = r.ReadString();
            int count = r.ReadInt();
            if (string.IsNullOrEmpty(part) || string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(id)
                || kind < 0 || kind > (int)StockLocation.Kind.Cargo || count <= 0)
                throw new InvalidDataException($"Part ledger: bad entry {i}.");
            var location = kind == (int)StockLocation.Kind.Site ? StockLocation.Site(id) : StockLocation.InCargo(id);
            if (!read.TryAdd(new Key(part, owner, location), count))
                throw new InvalidDataException($"Part ledger: entry {i} repeats '{part}' of '{owner}' at {location}.");
        }
        counts.Clear();
        foreach (var (key, count) in read)
            counts.Add(key, count);
    }
}
