using System.Collections.Generic;
using UnityEngine;

/// <summary>What a company is to the player: their own company, a seller of parts, or a client giving work.</summary>
public enum CompanyRole { Player, Supplier, Client }

/// <summary>
/// The companies in the game (decision before stage 4.4). Every company is a saved entity of
/// kind <see cref="Kind"/>, found by its id; its role is given by the owner that makes or adopts
/// it (the contract board for the player's company, the part trade for the supplier) and is not
/// saved. The factory for loads is registered by the <see cref="ContractBoard"/>.
/// </summary>
public static class CompanyRegistry
{
    public const string Kind = "company";
    /// <summary>The player's company, which is paid for deliveries and buys the parts.</summary>
    public const string PlayerId = "player-company";

    static readonly Dictionary<string, CompanyRole> roles = new(System.StringComparer.Ordinal);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => roles.Clear();

    /// <summary>The company with save id <paramref name="id"/>, or null.</summary>
    public static Company Find(string id)
    {
        SaveId entity = string.IsNullOrEmpty(id) ? null : SaveId.Find(id);
        return entity != null ? entity.GetComponent<Company>() : null;
    }

    /// <summary>The player's company, or null before the contract board has made it.</summary>
    public static Company Player => Find(PlayerId);

    /// <summary>The role given to company <paramref name="id"/>, or null if no owner has claimed it.</summary>
    public static CompanyRole? RoleOf(string id) => roles.TryGetValue(id, out CompanyRole role) ? role : null;

    /// <summary>
    /// The company <paramref name="id"/>, loaded or new, named <paramref name="displayName"/> and
    /// with <paramref name="role"/>. A new company starts with no money.
    /// </summary>
    public static Company Own(string id, string displayName, CompanyRole role)
    {
        SaveId entity = SaveId.Find(id);
        if (entity == null)
        {
            entity = Build().GetComponent<SaveId>();
            entity.id = id;
            entity.Register();
        }
        entity.gameObject.name = displayName;
        roles[id] = role;
        return entity.GetComponent<Company>();
    }

    /// <summary>A bare company for a load to fill in, or for <see cref="Own"/>.</summary>
    public static GameObject Build()
    {
        var go = new GameObject("Company");
        go.AddComponent<SaveId>().kind = Kind;
        go.AddComponent<Company>();
        return go;
    }
}
