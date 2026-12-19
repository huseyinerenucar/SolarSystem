using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>A named group of parts in design order. Cells are offsets from a common reference cell.</summary>
public sealed class SubAssembly
{
    const int MaxParts = 1 << 16;

    public string Name { get; }
    public IReadOnlyList<PlacedPart> Parts { get; }

    /// <summary>Copy the relative placements, reducing signed quarter turns to canonical rotations.</summary>
    public SubAssembly(string name, IEnumerable<PlacedPart> parts)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A subassembly needs a name.", nameof(name));
        var copy = new List<PlacedPart>();
        foreach (PlacedPart p in parts)
        {
            if (!PartDefinition.IsValidId(p.part))
                throw new ArgumentException("Invalid subassembly part id.", nameof(parts));
            copy.Add(new PlacedPart(p.part, p.cell, CubeRotations.Canonical(p.turns)));
        }
        if (copy.Count == 0 || copy.Count > MaxParts)
            throw new ArgumentException($"Bad subassembly part count {copy.Count}.", nameof(parts));
        Name = name;
        Parts = copy.AsReadOnly();
    }

    public void Write(SaveWriter w)
    {
        w.Write(Name);
        w.Write(Parts.Count);
        foreach (PlacedPart p in Parts)
        {
            w.Write(p.part);
            Write(w, p.cell);
            Write(w, p.turns);
        }
    }

    /// <summary>Read a group without loading a catalogue. A malformed record throws <see cref="InvalidDataException"/>.</summary>
    public static SubAssembly Read(SaveReader r)
    {
        try
        {
            return new SubAssembly(r.ReadString(), ReadParts(r));
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("Cannot read the subassembly.", e);
        }
    }

    static IEnumerable<PlacedPart> ReadParts(SaveReader r)
    {
        int count = r.ReadInt();
        if (count <= 0 || count > MaxParts)
            throw new InvalidDataException($"Bad subassembly part count {count}.");
        for (int i = 0; i < count; i++)
        {
            var p = new PlacedPart(r.ReadString(), ReadCell(r), ReadCell(r));
            if (p.turns != CubeRotations.Canonical(p.turns))
                throw new InvalidDataException($"Bad rotation for subassembly part {i}.");
            yield return p;
        }
    }

    static void Write(SaveWriter w, Vector3Int v)
    {
        w.Write(v.x);
        w.Write(v.y);
        w.Write(v.z);
    }

    static Vector3Int ReadCell(SaveReader r) => new(r.ReadInt(), r.ReadInt(), r.ReadInt());
}
