using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>The order in which the world's owners build and adopt a load: lower stages first.</summary>
public enum WorldStage
{
    /// <summary>The player's base, its rovers and the recovery service.</summary>
    Fleet = 1,
    /// <summary>Companies, cargo and the contracts on the board.</summary>
    Contracts = 2,
    /// <summary>The tutorial, which decides which contracts open.</summary>
    Tutorial = 3,
    /// <summary>Part stock, the market and assembly jobs.</summary>
    Stock = 4,
    /// <summary>Rival rovers: nothing waits for them.</summary>
    Rivals = 5,
}

/// <summary>
/// An owner of part of the world (a fleet, the contract board, the part trade). It registers
/// its save factories in <c>Awake</c>, joins the <see cref="WorldBootstrap"/>, builds its part
/// once <see cref="WorldBootstrap.MayBuild"/> lets it, and takes loaded entities over in
/// <see cref="Adopt"/>.
/// </summary>
public interface IWorldPart
{
    WorldStage Stage { get; }
    /// <summary>True once built: the game can be saved and loaded as far as this part goes.</summary>
    bool Ready { get; }
    /// <summary>
    /// Take over what a load rebuilt and make what is missing. Called after every load, in stage
    /// order, only once <see cref="Ready"/>; it must be idempotent, because a failed load rolls
    /// back with another load.
    /// </summary>
    void Adopt();
}

/// <summary>
/// Puts the world's owners in order (decision before stage 4.4): factories are registered in
/// every owner's <c>Awake</c>; then the fleet, the companies, cargo and contracts, the tutorial,
/// the stock and its jobs build one stage after the other, and after a load
/// (<see cref="GameSave.Loaded"/>) they adopt the rebuilt entities in the same order. The
/// bootstrap only sequences: the work stays in the owners. Owners may join late (tests build
/// the world piece by piece); a part builds once every joined part of a lower stage is ready.
/// </summary>
public static class WorldBootstrap
{
    static readonly List<IWorldPart> parts = new();
    static bool subscribed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay()
    {
        parts.Clear();
        // GameSave clears its Loaded event on play as well.
        subscribed = false;
    }

    /// <summary>Take part in the build order and in adopting loads. Call from <c>Awake</c>.</summary>
    public static void Join(IWorldPart part)
    {
        if (!parts.Contains(part))
            parts.Add(part);
        if (!subscribed)
        {
            GameSave.Loaded += AdoptAll;
            subscribed = true;
        }
    }

    /// <summary>Leave the order. Call from <c>OnDestroy</c>.</summary>
    public static void Leave(IWorldPart part) => parts.Remove(part);

    /// <summary>The joined parts that still exist, in stage order (joining order within a stage).</summary>
    public static IEnumerable<IWorldPart> Parts => parts.Where(Alive).OrderBy(p => p.Stage);

    /// <summary>The first joined part of type <typeparamref name="T"/>, or null.</summary>
    public static T Find<T>() where T : class => Parts.OfType<T>().FirstOrDefault();

    /// <summary>True when every joined part of a lower stage than <paramref name="part"/> is ready.</summary>
    public static bool MayBuild(IWorldPart part) => Parts.All(p => p.Stage >= part.Stage || p.Ready);

    /// <summary>Wait until <paramref name="part"/> may build.</summary>
    public static IEnumerator WaitTurn(IWorldPart part)
    {
        while (!MayBuild(part))
            yield return null;
    }

    /// <summary>
    /// Why the world cannot be saved or loaded now, or null when it can: every Moon surface and
    /// every joined part must have finished building.
    /// </summary>
    public static string NotReadyReason()
    {
        foreach (MoonSurface surface in Object.FindObjectsByType<MoonSurface>(FindObjectsSortMode.None))
            if (!surface.Ready)
                return "terrain still loading";
        foreach (IWorldPart part in Parts)
            if (!part.Ready)
                return $"{Describe(part)} still starting";
        return null;
    }

    static string Describe(IWorldPart part) => part is Object o ? o.name : part.GetType().Name;

    static void AdoptAll(SimulationLoop _)
    {
        // A part that is not built yet adopts the loaded entities when it builds.
        foreach (IWorldPart part in Parts.ToArray())
            if (part.Ready)
                part.Adopt();
    }

    static bool Alive(IWorldPart part) => part is not Object o || o != null;
}
