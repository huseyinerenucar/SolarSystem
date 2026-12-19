using UnityEngine;

/// <summary>
/// Shock damage to cargo (stage 4.3). Cargo tolerates a specific force up to its
/// <see cref="Cargo.Item.fragility"/> (m/s²) without harm, like a packaging's design shock level;
/// beyond it, each step adds the velocity change it took above that level, and
/// <see cref="Cargo.Item.breakDeltaV"/> of such excess destroys it. A 20 ms step cannot resolve
/// a shock pulse, so a hard knock is spread over the step it lands in: the excess velocity
/// change is what the step can measure, not the peak. Pure C#, SI units.
/// </summary>
public static class CargoDamage
{
    /// <summary>Damage added by one step of specific force <paramref name="s"/>, as a fraction of the whole.</summary>
    public static float Step(float s, float fragility, float breakDeltaV, float dt)
    {
        if (fragility <= 0f || breakDeltaV <= 0f || s <= fragility)
            return 0f;
        return (s - fragility) * dt / breakDeltaV;
    }

    /// <summary>Damage after a step, clamped to [0, 1].</summary>
    public static float Add(float damage, float s, float fragility, float breakDeltaV, float dt) =>
        Mathf.Clamp01(damage + Step(s, fragility, breakDeltaV, dt));

    /// <summary>Damage as the player reads it.</summary>
    public static string Describe(float damage) =>
        damage <= 0f ? "intact" : damage >= 1f ? "destroyed" : $"{Mathf.Max(1, Mathf.RoundToInt(damage * 100f))}% damaged";
}
