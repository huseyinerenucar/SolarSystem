using System;

/// <summary>How the person in a suit is doing for oxygen, from good to bad.</summary>
public enum SuitState
{
    Good,
    /// <summary>The main tank is below <see cref="SuitOxygen.LowFraction"/>.</summary>
    Low,
    /// <summary>The main tank is empty: breathing the emergency supply, minutes left.</summary>
    Reserve,
    /// <summary>Everything is empty. Final: later oxygen does not change it.</summary>
    Dead,
}

/// <summary>
/// The oxygen of a pressure suit (stage 3.4), after the Apollo 15–17 suit: a closed loop fed from
/// a main tank, and an emergency supply that blows oxygen through the suit and out of it once
/// the main tank is empty.
///
/// The main tank loses what the wearer's metabolism burns plus a constant leak; both are
/// linear, so one long step gives the same result as many short ones, across the change to the
/// emergency supply too. Carbon dioxide, cooling water and power, which ended Apollo's outings
/// before the oxygen did, are not modelled yet (stage 6.2). Pure C#, SI units.
/// </summary>
public sealed class SuitOxygen
{
    /// <summary>
    /// Main tank, kg: 378 in³ (Carson 1972, NTRS 19720019460, table 4.9) at the later suits'
    /// 1410 psia (NTRS 20230007781), 294 K and compressibility 0.96.
    /// </summary>
    public const double MainCapacity = 0.82;
    /// <summary>Flow of the emergency supply, kg/s: the Apollo Oxygen Purge System's 8 lb/h (NTRS 20230007781).</summary>
    public const double ReserveFlow = 8 * 0.45359237 / 3600;
    /// <summary>Emergency supply, kg: 30 minutes at that flow (NTRS 19720019460).</summary>
    public const double ReserveCapacity = ReserveFlow * 1800;
    /// <summary>
    /// Oxygen burnt per joule of metabolism, kg: 0.605 lb for 3670 Btu on Apollo 12
    /// (NTRS 19720019460, table 4.9).
    /// </summary>
    public const double OxygenPerJoule = 0.605 * 0.45359237 / (3670 * 1055.056);
    /// <summary>Suit leak, kg/s: 0.005 kg/h (BVAD Rev2, NTRS 20210024855).</summary>
    public const double Leak = 0.005 / 3600;

    /// <summary>Share of the main tank at which the low warning comes.</summary>
    public const double LowFraction = 0.25;
    /// <summary>Share at which a refill takes the warning back; above <see cref="LowFraction"/>, so it does not flicker.</summary>
    public const double LowClearFraction = 0.35;

    bool low, dead;

    /// <summary>Oxygen in the main tank, kg.</summary>
    public double Main { get; private set; } = MainCapacity;
    /// <summary>Oxygen in the emergency supply, kg.</summary>
    public double Reserve { get; private set; } = ReserveCapacity;
    public double MainFraction => Main / MainCapacity;

    public SuitState State =>
        dead ? SuitState.Dead :
        Main <= 0 ? SuitState.Reserve :
        low ? SuitState.Low : SuitState.Good;

    /// <summary>Use of the main tank at a metabolic rate, kg/s.</summary>
    public static double MainFlow(double watts) => Math.Max(0, watts) * OxygenPerJoule + Leak;

    /// <summary>Breathe from the suit for <paramref name="seconds"/> at a metabolic rate.</summary>
    public void Breathe(double watts, double seconds)
    {
        if (dead || !(seconds > 0))
            return;
        double flow = MainFlow(watts);
        double onMain = Math.Min(seconds, Main / flow);
        Main = onMain < seconds ? 0 : Math.Max(0, Main - flow * seconds);
        low |= Main <= LowFraction * MainCapacity;
        double onReserve = seconds - onMain;
        if (onReserve <= 0)
            return;
        Reserve = Math.Max(0, Reserve - ReserveFlow * onReserve);
        dead = Reserve <= 0;
    }

    /// <summary>Fill both tanks for <paramref name="seconds"/>, at a rate that fills empty ones in <paramref name="fullTime"/>.</summary>
    public void Refill(double seconds, double fullTime)
    {
        if (dead || !(seconds > 0))
            return;
        double share = fullTime > 0 ? Math.Min(1, seconds / fullTime) : 1;
        Main = Math.Min(MainCapacity, Main + share * MainCapacity);
        Reserve = Math.Min(ReserveCapacity, Reserve + share * ReserveCapacity);
        low &= Main < LowClearFraction * MainCapacity;
    }

    /// <summary>
    /// Seconds left in the supply being breathed at a metabolic rate: the main tank, or the
    /// emergency supply once that is empty.
    /// </summary>
    public double TimeLeft(double watts) =>
        dead ? 0 : Main > 0 ? Main / MainFlow(watts) : Reserve / ReserveFlow;

    public void Write(SaveWriter w)
    {
        w.Write(Main);
        w.Write(Reserve);
        w.Write(low);
        w.Write(dead);
    }

    public void Read(SaveReader r)
    {
        Main = Math.Clamp(r.ReadDouble(), 0, MainCapacity);
        Reserve = Math.Clamp(r.ReadDouble(), 0, ReserveCapacity);
        low = r.ReadBool();
        dead = r.ReadBool();
    }
}
