using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Every part that can be built with, by id, and the starter vehicles (stage 3.5). Saves and
/// designs name parts by id: an id keeps its meaning for good, and a part that goes out of use
/// stays here. The asset is written by Tools > Vehicles > Build Part Catalogue.
/// </summary>
[CreateAssetMenu(menuName = "Solar System/Parts/Catalogue", fileName = "Part Catalogue")]
public class PartCatalogue : ScriptableObject
{
    const string ResourcePath = "Part Catalogue";

    public PartDefinition[] parts = Array.Empty<PartDefinition>();
    public VehicleDesign[] starters = Array.Empty<VehicleDesign>();

    [Header("Cargo")]
    [Tooltip("Crates and the posts of a delivery zone.")] public Material cargoMaterial;
    [Tooltip("The straps around a crate.")] public Material strapMaterial;

    static PartCatalogue main;
    Dictionary<string, PartDefinition> byId;

    /// <summary>The game's catalogue (a Resources asset).</summary>
    public static PartCatalogue Main
    {
        get
        {
            if (main == null)
                main = Resources.Load<PartCatalogue>(ResourcePath);
            return main != null ? main : throw new InvalidOperationException($"No '{ResourcePath}' in Resources: run Tools > Vehicles > Build Part Catalogue.");
        }
    }

    void OnEnable() => Reindex();
    void OnValidate() => Reindex();

    /// <summary>Forget the index by id; call after changing <see cref="parts"/> from code.</summary>
    public void Reindex() => byId = null;

    /// <summary>The part, or null if there is none with this id.</summary>
    public PartDefinition Find(string id)
    {
        if (byId == null)
        {
            byId = new Dictionary<string, PartDefinition>(StringComparer.Ordinal);
            foreach (PartDefinition p in parts)
                if (p != null && !string.IsNullOrEmpty(p.id))
                    byId[p.id] = p;
        }
        return id != null && byId.TryGetValue(id, out PartDefinition part) ? part : null;
    }

    public PartDefinition Get(string id)
    {
        PartDefinition part = Find(id);
        return part != null ? part : throw new KeyNotFoundException($"No part '{id}' in the catalogue.");
    }

    /// <summary>A starter vehicle's design; do not edit it, it is the asset's.</summary>
    public VehicleDesign Starter(string id) =>
        Array.Find(starters, s => s.id == id) ?? throw new KeyNotFoundException($"No starter vehicle '{id}' in the catalogue.");

    /// <summary>Problems with the parts and the starters; empty when all are valid.</summary>
    public List<string> Validate()
    {
        List<string> errors = PartDefinition.ValidateCatalogue(parts);
        foreach (VehicleDesign s in starters)
            foreach (string e in s.Validate(this))
                errors.Add($"Starter '{s.id}': {e}");
        return errors;
    }
}
