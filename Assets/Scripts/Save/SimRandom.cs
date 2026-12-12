/// <summary>
/// The simulation's random numbers: PCG32 (O'Neill 2014), whose whole state is two 64-bit
/// words, so a save stores it and a load continues the same sequence. Use it, not
/// UnityEngine.Random or System.Random, for anything that changes the simulation.
/// </summary>
public sealed class SimRandom
{
    const ulong Multiplier = 6364136223846793005UL;

    ulong state;
    ulong increment;

    public SimRandom(ulong seed, ulong stream = 54)
    {
        increment = (stream << 1) | 1UL;
        state = 0;
        NextUInt();
        state += seed;
        NextUInt();
    }

    /// <summary>The generator's state, for a save.</summary>
    public (ulong state, ulong increment) State
    {
        get => (state, increment);
        set
        {
            state = value.state;
            increment = value.increment | 1UL;
        }
    }

    public uint NextUInt()
    {
        ulong old = state;
        state = unchecked(old * Multiplier + increment);
        uint xorShifted = (uint)(((old >> 18) ^ old) >> 27);
        int rotation = (int)(old >> 59);
        return (xorShifted >> rotation) | (xorShifted << (-rotation & 31));
    }

    /// <summary>Uniform in [0, 1).</summary>
    public double NextDouble() => NextUInt() * (1.0 / 4294967296.0);

    /// <summary>Uniform in [min, max).</summary>
    public double Range(double min, double max) => min + (max - min) * NextDouble();

    public void Write(SaveWriter w)
    {
        w.Write(state);
        w.Write(increment);
    }

    public void Read(SaveReader r) => State = (r.ReadULong(), r.ReadULong());
}
