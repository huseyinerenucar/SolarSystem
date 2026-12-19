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
/// holds them. New parts of one kind are interchangeable and only counted. A used part (a
/// wheel taken off with some wear) is a <see cref="UsedPart"/> with its own id, which keeps its
/// state through moves, reservations and saves. Taking parts takes new ones first, then the
/// least worn.
/// </summary>
public class PartLedger
{
    /// <summary>One used part: its persistent id and its wear (0–1, above zero).</summary>
    public readonly struct UsedPart : IEquatable<UsedPart>
    {
        public readonly string id;
        public readonly float wear;

        public UsedPart(string id, float wear)
        {
            this.id = id;
            this.wear = wear;
        }

        public bool Equals(UsedPart o) => id == o.id && wear.Equals(o.wear);
        public override bool Equals(object o) => o is UsedPart u && Equals(u);
        public override int GetHashCode() => HashCode.Combine(id, wear);
        public override string ToString() => $"{id} ({wear:P1} worn)";

        // Least worn first; the id breaks ties so the order is fixed.
        internal int CompareTo(UsedPart o)
        {
            int c = wear.CompareTo(o.wear);
            return c != 0 ? c : string.CompareOrdinal(id, o.id);
        }
    }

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

    sealed class Pile
    {
        public int fresh;
        public readonly List<UsedPart> used = new();
        public int Count => fresh + used.Count;

        public void Insert(UsedPart part)
        {
            int i = 0;
            while (i < used.Count && used[i].CompareTo(part) < 0)
                i++;
            used.Insert(i, part);
        }
    }

    readonly SortedDictionary<Key, Pile> piles = new();
    int serial;

    /// <summary>Every entry with parts, new and used together, in a fixed order (place, owner, part).</summary>
    public IEnumerable<KeyValuePair<Key, int>> Entries
    {
        get
        {
            foreach (var (key, pile) in piles)
                yield return new KeyValuePair<Key, int>(key, pile.Count);
        }
    }

    /// <summary>New and used parts of this kind.</summary>
    public int Count(string part, string owner, StockLocation location) =>
        piles.TryGetValue(new Key(part, owner, location), out Pile p) ? p.Count : 0;

    /// <summary>The used parts of this kind, least worn first.</summary>
    public IReadOnlyList<UsedPart> Used(string part, string owner, StockLocation location) =>
        piles.TryGetValue(new Key(part, owner, location), out Pile p) ? p.used : Array.Empty<UsedPart>();

    /// <summary>How many parts of <paramref name="owner"/> are at <paramref name="location"/>, of any kind.</summary>
    public int CountAt(StockLocation location, string owner)
    {
        int n = 0;
        foreach (var (key, pile) in piles)
            if (key.location.Equals(location) && key.owner == owner)
                n += pile.Count;
        return n;
    }

    /// <summary>The parts of <paramref name="owner"/> at <paramref name="location"/>: part id and count, by part id.</summary>
    public List<(string part, int count)> At(StockLocation location, string owner)
    {
        var list = new List<(string, int)>();
        foreach (var (key, pile) in piles)
            if (key.location.Equals(location) && key.owner == owner)
                list.Add((key.part, pile.Count));
        return list;
    }

    /// <summary>The places where <paramref name="owner"/> has parts, in a fixed order.</summary>
    public List<StockLocation> Places(string owner)
    {
        var list = new List<StockLocation>();
        foreach (Key key in piles.Keys)
            if (key.owner == owner && (list.Count == 0 || !list[^1].Equals(key.location)))
                list.Add(key.location);
        return list;
    }

    Pile PileOf(Key key)
    {
        if (!piles.TryGetValue(key, out Pile pile))
            piles.Add(key, pile = new Pile());
        return pile;
    }

    /// <summary>Add new parts.</summary>
    public void Add(string part, string owner, StockLocation location, int count = 1)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0)
            return;
        PileOf(new Key(part, owner, location)).fresh += count;
    }

    /// <summary>Add one used part with a new id; returns it.</summary>
    public UsedPart AddUsed(string part, string owner, StockLocation location, float wear)
    {
        if (!(wear > 0f && wear <= 1f))
            throw new ArgumentOutOfRangeException(nameof(wear), wear, "A used part has wear above zero, at most one.");
        var used = new UsedPart($"part-{++serial}", wear);
        PileOf(new Key(part, owner, location)).Insert(used);
        return used;
    }

    /// <summary>
    /// The wear of the parts <see cref="Remove"/> would take, in that order (zero for a new part):
    /// new ones first, then the least worn. Null if there are fewer.
    /// </summary>
    public List<float> Peek(string part, string owner, StockLocation location, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        piles.TryGetValue(new Key(part, owner, location), out Pile pile);
        if ((pile?.Count ?? 0) < count)
            return null;
        var wear = new List<float>(count);
        for (int i = 0; i < count; i++)
            wear.Add(i < pile.fresh ? 0f : pile.used[i - pile.fresh].wear);
        return wear;
    }

    /// <summary>Take parts away, new ones first. False, and nothing changes, if there are fewer.</summary>
    public bool Remove(string part, string owner, StockLocation location, int count = 1) =>
        Take(new Key(part, owner, location), count, null);

    bool Take(Key key, int count, List<UsedPart> taken)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        piles.TryGetValue(key, out Pile pile);
        if ((pile?.Count ?? 0) < count)
            return false;
        if (count == 0)
            return true;
        int fresh = Math.Min(count, pile.fresh);
        pile.fresh -= fresh;
        int used = count - fresh;
        taken?.AddRange(pile.used.GetRange(0, used));
        pile.used.RemoveRange(0, used);
        if (pile.Count == 0)
            piles.Remove(key);
        return true;
    }

    /// <summary>Carry parts from one place to another, used ones with their ids. False, and nothing changes, if there are fewer.</summary>
    public bool Move(string part, string owner, StockLocation from, StockLocation to, int count = 1)
    {
        var taken = new List<UsedPart>();
        var key = new Key(part, owner, from);
        int fresh = piles.TryGetValue(key, out Pile p) ? Math.Min(count, p.fresh) : 0;
        if (!Take(key, count, taken))
            return false;
        if (count == 0)
            return true;
        Pile pile = PileOf(new Key(part, owner, to));
        pile.fresh += fresh;
        foreach (UsedPart used in taken)
            pile.Insert(used);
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

    public void Clear()
    {
        piles.Clear();
        serial = 0;
    }

    static void WriteKey(SaveWriter w, Key key)
    {
        w.Write(key.part);
        w.Write(key.owner);
        w.Write((int)key.location.kind);
        w.Write(key.location.id);
    }

    static Key ReadKey(SaveReader r, string what)
    {
        string part = r.ReadString(), owner = r.ReadString();
        int kind = r.ReadInt();
        string id = r.ReadString();
        if (string.IsNullOrEmpty(part) || string.IsNullOrEmpty(owner) || string.IsNullOrEmpty(id)
            || kind < 0 || kind > (int)StockLocation.Kind.Cargo)
            throw new InvalidDataException($"Part ledger: bad {what}.");
        var location = kind == (int)StockLocation.Kind.Site ? StockLocation.Site(id) : StockLocation.InCargo(id);
        return new Key(part, owner, location);
    }

    /// <summary>New parts by entry, then the used parts with their ids and wear.</summary>
    public void Write(SaveWriter w)
    {
        int entries = 0, used = 0;
        foreach (Pile pile in piles.Values)
        {
            entries += pile.fresh > 0 ? 1 : 0;
            used += pile.used.Count;
        }
        w.Write(entries);
        foreach (var (key, pile) in piles)
            if (pile.fresh > 0)
            {
                WriteKey(w, key);
                w.Write(pile.fresh);
            }
        w.Write(serial);
        w.Write(used);
        foreach (var (key, pile) in piles)
            foreach (UsedPart part in pile.used)
            {
                WriteKey(w, key);
                w.Write(part.id);
                w.Write(part.wear);
            }
    }

    /// <summary>
    /// Replace the contents with a saved ledger; a malformed one throws <see cref="InvalidDataException"/>
    /// before anything changes. <paramref name="withUsed"/> is false for saves from before used parts
    /// (<see cref="PartStock"/> state version 3 and older), which hold only counts.
    /// </summary>
    public void Read(SaveReader r, bool withUsed = true)
    {
        var read = new SortedDictionary<Key, Pile>();
        int entries = r.ReadInt();
        if (entries < 0)
            throw new InvalidDataException($"Part ledger: {entries} entries.");
        for (int i = 0; i < entries; i++)
        {
            Key key = ReadKey(r, $"entry {i}");
            int count = r.ReadInt();
            if (count <= 0)
                throw new InvalidDataException($"Part ledger: bad entry {i}.");
            if (!read.TryAdd(key, new Pile { fresh = count }))
                throw new InvalidDataException($"Part ledger: entry {i} repeats '{key.part}' of '{key.owner}' at {key.location}.");
        }
        int lastSerial = 0;
        if (withUsed)
        {
            lastSerial = r.ReadInt();
            int used = r.ReadInt();
            if (lastSerial < 0 || used < 0 || used > lastSerial)
                throw new InvalidDataException($"Part ledger: {used} used parts of {lastSerial}.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < used; i++)
            {
                Key key = ReadKey(r, $"used part {i}");
                string id = r.ReadString();
                float wear = r.ReadFloat();
                // An id past the counter would be handed out again by AddUsed.
                if (string.IsNullOrEmpty(id) || !ids.Add(id) || !(wear > 0f && wear <= 1f)
                    || !id.StartsWith("part-", StringComparison.Ordinal)
                    || !int.TryParse(id.AsSpan(5), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number)
                    || number < 1 || number > lastSerial)
                    throw new InvalidDataException($"Part ledger: bad used part {i}.");
                if (!read.TryGetValue(key, out Pile pile))
                    read.Add(key, pile = new Pile());
                pile.Insert(new UsedPart(id, wear));
            }
        }
        piles.Clear();
        foreach (var (key, pile) in read)
            piles.Add(key, pile);
        serial = lastSerial;
    }
}
