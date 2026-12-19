using System;
using UnityEngine;

/// <summary>
/// What a wheel rolls on. Loose ground (lunar regolith) follows terramechanics: Bekker's
/// pressure–sinkage law gives the sinkage and the compaction resistance, Mohr–Coulomb
/// (c + σ tan φ over the contact patch) the most the ground can push back on a tyre. Hard
/// ground (rock, a landing pad) is plain Coulomb friction with a rolling resistance fraction.
/// SI units. Stage 3.2 in docs/yol-haritasi.md.
/// </summary>
[Serializable]
public struct Soil
{
    public enum Kind
    {
        Loose,
        Hard,
    }

    public Kind kind;

    [Header("Loose (Bekker, Mohr–Coulomb)")]
    [Tooltip("Sinkage exponent n")] public float n;
    [Tooltip("Cohesive modulus k_c, N/m^(n+1)")] public float kc;
    [Tooltip("Frictional modulus k_φ, N/m^(n+2)")] public float kPhi;
    [Tooltip("Cohesion c, Pa")] public float cohesion;
    [Tooltip("Peak internal friction angle φ, degrees")] public float frictionAngle;
    [Tooltip("Friction angle once the soil under the tyre is sheared (sliding), degrees")]
    public float residualFrictionAngle;

    [Header("Hard")]
    public float staticFriction;
    public float kineticFriction;
    [Tooltip("Rolling resistance as a fraction of the load")] public float rollingResistance;

    /// <summary>
    /// Lunar regolith as used for the Apollo LRV (Costes et al. 1972; Lunar Sourcebook §9):
    /// n = 1, k_c = 1.4 kN/m², k_φ = 820 kN/m³, c = 0.17 kPa, φ = 35°. The residual angle
    /// (30°) is an estimate for sheared loose soil.
    /// </summary>
    public static Soil LunarRegolith => new()
    {
        kind = Kind.Loose,
        n = 1f,
        kc = 1400f,
        kPhi = 820000f,
        cohesion = 170f,
        frictionAngle = 35f,
        residualFrictionAngle = 30f,
    };

    public static Soil Hard(float staticFriction, float kineticFriction, float rollingResistance = 0.02f) => new()
    {
        kind = Kind.Hard,
        staticFriction = staticFriction,
        kineticFriction = kineticFriction,
        rollingResistance = rollingResistance,
    };

    /// <summary>
    /// Sinkage of a wheel, m; zero on hard ground. A rigid wheel sinks by Bekker,
    /// z = (3W / ((3 − n)(k_c + b k_φ)√D))^(2/(2n+1)). A flexible tyre whose ground pressure
    /// <paramref name="tyrePressure"/> (Pa, 0 for rigid) is below what the rigid wheel would put
    /// on the soil flattens instead and sinks z = (p / (k_c/b + k_φ))^(1/n) (Wong, flexible
    /// tyre in the elastic mode).
    /// </summary>
    public float Sinkage(float load, float width, float diameter, float tyrePressure = 0f)
    {
        Contact(load, width, diameter, false, tyrePressure, out float sinkage, out _, out _);
        return sinkage;
    }

    /// <summary>
    /// Compaction resistance of a wheel, N: R_c = b (k_c/b + k_φ) z^(n+1) / (n+1) on loose
    /// ground, the rolling resistance fraction of the load on hard ground.
    /// </summary>
    public float RollingResistance(float load, float width, float diameter, float tyrePressure = 0f)
    {
        Contact(load, width, diameter, false, tyrePressure, out _, out _, out float resistance);
        return resistance;
    }

    /// <summary>
    /// The most the ground can push on a tyre along the surface (gross thrust), N:
    /// c A + W tan φ on loose ground (φ residual while sliding), over the contact patch
    /// A = b √(D z) of a rigid wheel or W / p of a flattened tyre; μ W on hard ground.
    /// </summary>
    public float TractionLimit(float load, float width, float diameter, bool sliding, float tyrePressure = 0f)
    {
        Contact(load, width, diameter, sliding, tyrePressure, out _, out float traction, out _);
        return traction;
    }

    /// <summary>Sinkage, traction limit and compaction resistance of a wheel in one pass (see each above).</summary>
    public void Contact(float load, float width, float diameter, bool sliding, float tyrePressure,
        out float sinkage, out float tractionLimit, out float resistance)
    {
        if (load <= 0f)
        {
            sinkage = tractionLimit = resistance = 0f;
            return;
        }
        if (kind == Kind.Hard)
        {
            sinkage = 0f;
            tractionLimit = (sliding ? kineticFriction : staticFriction) * load;
            resistance = rollingResistance * load;
            return;
        }
        float modulus = kc / width + kPhi;
        float k = (3f - n) * (kc + width * kPhi) * Mathf.Sqrt(diameter);
        float z = Mathf.Pow(3f * load / k, 2f / (2f * n + 1f));
        if (tyrePressure > 0f)
        {
            float ratio = tyrePressure / modulus;
            z = Mathf.Min(z, n == 1f ? ratio : Mathf.Pow(ratio, 1f / n));
        }
        sinkage = z;
        resistance = width * modulus * (n == 1f ? z * z : Mathf.Pow(z, n + 1f)) / (n + 1f);
        float area = width * Mathf.Sqrt(diameter * z);
        if (tyrePressure > 0f)
            area = Mathf.Max(area, load / tyrePressure);
        float angle = sliding ? residualFrictionAngle : frictionAngle;
        tractionLimit = cohesion * area + load * Mathf.Tan(angle * Mathf.Deg2Rad);
    }
}
