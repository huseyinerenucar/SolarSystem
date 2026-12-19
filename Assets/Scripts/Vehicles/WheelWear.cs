using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Regolith wear of a wheel (stage 4.3, game design §5: dust wears wheels, joints and seals).
/// Wear grows with the distance a tyre rolls on loose ground and faster with the work it does
/// slipping in it (traction times slip speed, along and across the tyre). A worn wheel grips
/// less: its traction limit falls linearly to <see cref="WornGrip"/> of a new one's.
///
/// No measured lunar abrasion rate exists for these tyres: Apollo 17's LRV drove 35.7 km and
/// Lunokhod 2 about 39 km on their wheels, and NASA's mesh-wheel endurance tests show wires
/// breaking progressively (NASA CR-163206, 1980). The life values below are game tuning, set so
/// that a wheel lasts a few hundred kilometres of normal driving. Pure C#, SI units.
/// </summary>
public static class WheelWear
{
    /// <summary>Distance rolled on loose ground that wears a wheel out, m.</summary>
    public const double LifeDistance = 200_000;
    /// <summary>Slip work in loose ground that wears a wheel out, J (an hour at 1 kW).</summary>
    public const double LifeSlipWork = 3_600_000;
    /// <summary>Grip of a fully worn wheel, as a fraction of a new one's.</summary>
    public const float WornGrip = 0.6f;
    /// <summary>Wheels at least this worn are scrapped when taken off, not put back in stock.</summary>
    public const float ScrapAt = 0.25f;

    /// <summary>Wear after a step that rolled <paramref name="distance"/> m and did <paramref name="slipWork"/> J of slip work on loose ground.</summary>
    public static float Add(float wear, double distance, double slipWork) =>
        Mathf.Clamp01((float)(wear + distance / LifeDistance + slipWork / LifeSlipWork));

    /// <summary>Traction limit factor of a wheel this worn.</summary>
    public static float Grip(float wear) => 1f - (1f - WornGrip) * Mathf.Clamp01(wear);

    /// <summary>Whether a wheel this worn is scrapped when taken off.</summary>
    public static bool Scrapped(float wear) => wear >= ScrapAt;

    /// <summary>
    /// Carry the wear of a vehicle's wheels through a design change. <paramref name="wear"/> is
    /// one value per part of <paramref name="from"/> (ignored for parts that are not wheels); the
    /// result has one per part of <paramref name="to"/>. A wheel that stays where it is keeps its
    /// wear; wheels of a kind that move are matched in design order, so moving a wheel does not
    /// renew it; wheels the change adds come from the stock, in design order, with the wear
    /// <paramref name="fit"/> gives for their part id (new when it is null). <paramref name="removed"/>
    /// lists the wheels taken off with their wear, in design order; those at or above
    /// <see cref="ScrapAt"/> are scrapped (<see cref="Scrapped"/>).
    /// </summary>
    public static float[] Carry(VehicleDesign from, IReadOnlyList<float> wear, VehicleDesign to, System.Func<string, bool> isWheel,
        out List<(string part, float wear)> removed, System.Func<string, float> fit = null)
    {
        var result = new float[to.parts.Count];
        var taken = new bool[from.parts.Count];
        var placed = new bool[to.parts.Count];
        // Wheels that stay in place.
        for (int j = 0; j < to.parts.Count; j++)
        {
            if (!isWheel(to.parts[j].part))
                continue;
            for (int i = 0; i < from.parts.Count; i++)
                if (!taken[i] && Same(from.parts[i], to.parts[j]))
                {
                    taken[i] = placed[j] = true;
                    result[j] = Of(wear, i);
                    break;
                }
        }
        // Wheels that moved, in design order.
        for (int j = 0; j < to.parts.Count; j++)
        {
            if (placed[j] || !isWheel(to.parts[j].part))
                continue;
            for (int i = 0; i < from.parts.Count; i++)
                if (!taken[i] && from.parts[i].part == to.parts[j].part)
                {
                    taken[i] = placed[j] = true;
                    result[j] = Of(wear, i);
                    break;
                }
        }
        // Wheels the change adds, from the stock.
        if (fit != null)
            for (int j = 0; j < to.parts.Count; j++)
                if (!placed[j] && isWheel(to.parts[j].part))
                    result[j] = fit(to.parts[j].part);
        removed = new List<(string, float)>();
        for (int i = 0; i < from.parts.Count; i++)
            if (!taken[i] && isWheel(from.parts[i].part))
                removed.Add((from.parts[i].part, Of(wear, i)));
        return result;

        static float Of(IReadOnlyList<float> w, int i) => w != null && i < w.Count ? w[i] : 0f;
    }

    static bool Same(PlacedPart a, PlacedPart b) =>
        a.part == b.part && a.cell == b.cell && CubeRotations.Canonical(a.turns) == CubeRotations.Canonical(b.turns);
}
