using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A structural material: what a profile part is made of. Values are SI (kg, m, Pa, J, W, K).
/// The same profile in another material differs in mass, stiffness, strength and cost
/// (game design §5). Thermal values feed the heat core (stage 6.1).
/// </summary>
[CreateAssetMenu(menuName = "Solar System/Parts/Material", fileName = "Material")]
public class MaterialDefinition : ScriptableObject
{
    [Tooltip("Stable id used by saves and catalogues, e.g. \"al-6061-t6\".")]
    public string id;
    public string displayName;

    [Header("Mechanical")]
    [Tooltip("kg/m³")] public double density = 2700;
    [Tooltip("Young's modulus, Pa")] public double youngsModulus = 68.9e9;
    [Tooltip("Yield strength, Pa")] public double yieldStrength = 276e6;

    [Header("Economy")]
    [Tooltip("Price of the raw material per kilogram")] public double costPerKg = 4;

    [Header("Thermal")]
    [Tooltip("Specific heat capacity, J/(kg·K)")] public double specificHeat = 896;
    [Tooltip("Thermal conductivity, W/(m·K)")] public double conductivity = 167;
    [Tooltip("Solar absorptivity of the bare surface, 0–1")] public double absorptivity = 0.3;
    [Tooltip("Infrared emissivity of the bare surface, 0–1")] public double emissivity = 0.1;

    /// <summary>Thermal diffusivity k / (ρ c), m²/s.</summary>
    public double Diffusivity => conductivity / (density * specificHeat);

    /// <summary>Problems that make the material unusable; empty when it is valid.</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        string name = string.IsNullOrEmpty(id) ? this.name : id;
        if (!PartDefinition.IsValidId(id))
            errors.Add($"Material '{name}': id must be non-empty lower-case letters, digits, '-', '_' or '.'.");
        Positive(errors, name, "density", density);
        Positive(errors, name, "Young's modulus", youngsModulus);
        Positive(errors, name, "yield strength", yieldStrength);
        Positive(errors, name, "specific heat", specificHeat);
        Positive(errors, name, "conductivity", conductivity);
        if (!(costPerKg >= 0) || double.IsInfinity(costPerKg))
            errors.Add($"Material '{name}': cost per kg must be zero or more.");
        if (!(absorptivity >= 0 && absorptivity <= 1))
            errors.Add($"Material '{name}': absorptivity must be between 0 and 1.");
        if (!(emissivity >= 0 && emissivity <= 1))
            errors.Add($"Material '{name}': emissivity must be between 0 and 1.");
        return errors;
    }

    static void Positive(List<string> errors, string name, string field, double value)
    {
        if (!(value > 0) || double.IsInfinity(value))
            errors.Add($"Material '{name}': {field} must be positive.");
    }
}
