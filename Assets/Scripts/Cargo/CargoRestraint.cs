using UnityEngine;

/// <summary>
/// Whether secured cargo stays put on a vehicle (stage 4.3). The deck and the lashings must give
/// the cargo the force that makes it follow the vehicle: its mass times its specific force
/// <c>s = a − g</c> (what an accelerometer on the cargo would read). In the deck's axes (y up):
///
/// - the deck pushes up with the normal part, <c>N = m s_y</c>; below zero the cargo would lift
///   off, which only the lashings can stop;
/// - friction holds sideways up to <c>μ N</c>, the lashings add their direct capacity on top;
/// - the cargo tips about its lower edge when the sideways force times the height of its centre
///   of mass outweighs the normal force times the centre's distance to that edge plus the
///   lashings over the top (their capacity times the base width).
///
/// Pretension is not modelled: a lashing's rated direct capacity is what it adds, which is
/// conservative for over-the-top lashings (UNECE CTU Code, annex 7). Pure C#, SI units.
///
/// Long cargo across several supports (stage 4.4, <see cref="CargoPlacement"/>) gives its
/// footprint along z and one lashing per support: it tips about the footprint's real edge, and
/// each lashing holds with its own distance from that edge, so the lashings of one support near
/// the pivot hold little.
/// </summary>
public static class CargoRestraint
{
    public enum Outcome
    {
        Held,
        Slides,
        Tips,
        Lifts,
    }

    /// <summary>The cargo as the restraint sees it.</summary>
    public struct Load
    {
        /// <summary>kg</summary>
        public float mass;
        /// <summary>Full size of the box, m, deck axes.</summary>
        public Vector3 size;
        /// <summary>Centre of mass from the box's centre, m, deck axes.</summary>
        public Vector3 centreOfMass;
        /// <summary>Friction coefficient between the cargo and the deck.</summary>
        public float friction;
        /// <summary>Direct capacity of the lashings, N (0: friction alone).</summary>
        public float tieDown;
        /// <summary>Long cargo: the supports' footprint along z from the box's centre, m.</summary>
        public float footMin, footMax;
        /// <summary>Long cargo: one per support; null for cargo on one cargo space.</summary>
        public Lashing[] lashings;
    }

    /// <summary>The straps of one support of long cargo: over the top across the cargo at <see cref="z"/>.</summary>
    public struct Lashing
    {
        /// <summary>From the box's centre, m, deck axes.</summary>
        public float z;
        /// <summary>Direct capacity, N.</summary>
        public float capacity;
    }

    public struct Result
    {
        public Outcome outcome;
        /// <summary>Largest of the three demands over what holds against it: above 1 the cargo moves.</summary>
        public float usage;
        /// <summary>Sideways force the deck and lashings could not give, N, deck axes (zero unless sliding).</summary>
        public Vector3 excess;
    }

    /// <summary>
    /// Check <paramref name="load"/> under the specific force <paramref name="s"/> (m/s², deck
    /// axes): the acceleration of the cargo's centre of mass minus gravity.
    /// </summary>
    public static Result Check(in Load load, Vector3 s)
    {
        float m = load.mass;
        float normal = m * s.y;
        var sideways = new Vector3(s.x, 0f, s.z) * m;
        float side = sideways.magnitude;
        float lash = Mathf.Max(0f, load.tieDown);
        var result = new Result { outcome = Outcome.Held };

        // Lifting off: the lashings alone hold the cargo down.
        float lift = normal < 0f ? -normal / Mathf.Max(lash, 1e-6f) : 0f;

        // Sliding: friction on what presses the cargo down, and the lashings.
        float grip = load.friction * Mathf.Max(normal, 0f) + lash;
        float slide = side / Mathf.Max(grip, 1e-6f);

        // Tipping about the lower edge on the side the cargo lags toward.
        float tip = 0f;
        if (side > 1e-6f && load.lashings != null)
            tip = LongTip(load, sideways, normal);
        else if (side > 1e-6f)
        {
            Vector3 d = sideways / side;
            Vector3 half = 0.5f * load.size;
            float height = half.y + load.centreOfMass.y;
            float edge = Mathf.Abs(d.x) * half.x + Mathf.Abs(d.z) * half.z;
            float arm = edge + d.x * load.centreOfMass.x + d.z * load.centreOfMass.z;
            float holding = Mathf.Max(normal, 0f) * Mathf.Max(arm, 0f) + lash * 2f * edge;
            tip = side * height / Mathf.Max(holding, 1e-6f);
            if (side * height > 0f && holding <= 0f)
                tip = float.PositiveInfinity;
        }

        result.usage = Mathf.Max(lift, Mathf.Max(slide, tip));
        if (lift > 1f)
            result.outcome = Outcome.Lifts;
        else if (slide > 1f && slide >= tip)
        {
            result.outcome = Outcome.Slides;
            result.excess = sideways / side * (side - grip);
        }
        else if (tip > 1f)
            result.outcome = Outcome.Tips;
        return result;
    }

    /// <summary>
    /// Tipping of long cargo, checked about each edge of its footprint on its own: across about the
    /// side edge, along about the end of the outermost support. Lashings hold with their distance
    /// from that edge. A diagonal push tips the cargo if either part does.
    /// </summary>
    static float LongTip(in Load load, Vector3 sideways, float normal)
    {
        Vector3 half = 0.5f * load.size;
        float height = half.y + load.centreOfMass.y;
        float press = Mathf.Max(normal, 0f);
        float lash = Mathf.Max(0f, load.tieDown);
        float tip = 0f;
        if (Mathf.Abs(sideways.x) > 1e-6f)
        {
            float dx = Mathf.Sign(sideways.x);
            float holding = press * Mathf.Max(half.x + dx * load.centreOfMass.x, 0f) + lash * 2f * half.x;
            tip = Mathf.Max(tip, Ratio(Mathf.Abs(sideways.x) * height, holding));
        }
        if (Mathf.Abs(sideways.z) > 1e-6f)
        {
            float dz = Mathf.Sign(sideways.z);
            // Distance along dz from the pivot, the end of the footprint against dz.
            float back = dz > 0f ? -load.footMin : load.footMax;
            float holding = press * Mathf.Max(back + dz * load.centreOfMass.z, 0f);
            foreach (Lashing l in load.lashings)
                holding += Mathf.Max(0f, l.capacity) * Mathf.Max(0f, dz * l.z + back);
            tip = Mathf.Max(tip, Ratio(Mathf.Abs(sideways.z) * height, holding));
        }
        return tip;
    }

    static float Ratio(float moment, float holding) =>
        moment > 0f && holding <= 0f ? float.PositiveInfinity : moment / Mathf.Max(holding, 1e-6f);

    /// <summary>
    /// The largest sideways acceleration, m/s², that <paramref name="load"/> stands on a level deck
    /// under surface gravity <paramref name="gravity"/>, in the weakest direction: for the player.
    /// </summary>
    public static float SidewaysLimit(in Load load, float gravity)
    {
        float lo = 0f, hi = 1000f;
        foreach (Vector3 d in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
        {
            if (Check(load, d * hi + Vector3.up * gravity).outcome == Outcome.Held)
                continue;
            float a = lo, b = hi;
            for (int i = 0; i < 40; i++)
            {
                float mid = 0.5f * (a + b);
                if (Check(load, d * mid + Vector3.up * gravity).outcome == Outcome.Held)
                    a = mid;
                else
                    b = mid;
            }
            hi = a;
        }
        return hi;
    }
}
