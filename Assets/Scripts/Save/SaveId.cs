using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Something a save keeps: written with its persistent id, and its rigidbody and
/// <see cref="ISaveable"/> components' state.
///
/// Objects placed in the scene keep an empty <see cref="kind"/>; a load finds them by id.
/// Objects made at run time (vehicles, cargo) have a kind; a load removes them all and
/// builds them again from <see cref="SaveRegistry"/> in id order, so the physics scene is
/// rebuilt in the same order every time.
///
/// Other objects refer to an entity by its id, not by a reference, because a load replaces
/// spawned objects.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-200)]
public class SaveId : MonoBehaviour
{
    [Tooltip("Persistent id, unique in the save.")]
    public string id;
    [Tooltip("Factory name in SaveRegistry for objects made at run time; empty for objects placed in the scene.")]
    public string kind;

    static readonly Dictionary<string, SaveId> live = new(StringComparer.Ordinal);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => live.Clear();

    public bool Spawned => !string.IsNullOrEmpty(kind);

    /// <summary>Enabled entities.</summary>
    public static IEnumerable<SaveId> All => live.Values;

    public static SaveId Find(string id) => id != null && live.TryGetValue(id, out SaveId e) && e != null ? e : null;

    void OnEnable() => Register();

    void OnDisable()
    {
        if (id != null && live.TryGetValue(id, out SaveId e) && e == this)
            live.Remove(id);
    }

    /// <summary>Register under <see cref="id"/>; call after setting the id of an enabled object.</summary>
    public void Register()
    {
        if (string.IsNullOrEmpty(id) || !isActiveAndEnabled)
            return;
        if (live.TryGetValue(id, out SaveId other) && other != null && other != this)
            Debug.LogError($"Save id '{id}' is used by both {other.name} and {name}.", this);
        live[id] = this;
    }
}

/// <summary>
/// A component that keeps state across a save. Each writes and reads its own block, keyed by
/// its type's full name and its index among components of that type in the entity, so
/// renaming the type or reordering two of the same type loses or swaps their state.
/// </summary>
public interface ISaveable
{
    /// <summary>
    /// Version of the block <see cref="WriteState"/> writes, from 1. Raise it when the block
    /// changes, and have <see cref="ReadState"/> read the older blocks by
    /// <see cref="SaveReader.StateVersion"/>. A save with a newer version than this is not
    /// applied to the component.
    /// </summary>
    int StateVersion { get; }
    void WriteState(SaveWriter w);
    /// <summary>Read a block that <see cref="WriteState"/> wrote at <see cref="SaveReader.StateVersion"/>.</summary>
    void ReadState(SaveReader r);
}

/// <summary>Builds spawned entities by kind when a save is loaded.</summary>
public static class SaveRegistry
{
    static readonly Dictionary<string, Func<GameObject>> factories = new(StringComparer.Ordinal);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => factories.Clear();

    /// <summary>
    /// Checks of saved component state that run before a load changes anything, by component
    /// type name. A check reads the state and throws if this build cannot restore it.
    /// </summary>
    static readonly Dictionary<string, Action<SaveReader>> checks = new(StringComparer.Ordinal)
    {
        [nameof(VehicleAssembly)] = VehicleAssembly.CheckState,
    };

    public static bool TryGetCheck(string component, out Action<SaveReader> check) => checks.TryGetValue(component, out check);

    /// <summary>
    /// <paramref name="build"/> returns a new, complete object of this kind (its pose and
    /// state are then set from the save) with a <see cref="SaveId"/> on its root.
    /// </summary>
    public static void Register(string kind, Func<GameObject> build) => factories[kind] = build;

    public static void Unregister(string kind) => factories.Remove(kind);

    public static bool Has(string kind) => kind != null && factories.ContainsKey(kind);

    public static GameObject Build(string kind) =>
        factories.TryGetValue(kind, out Func<GameObject> build)
            ? build()
            : throw new InvalidOperationException($"No factory registered for saved kind '{kind}'.");
}
