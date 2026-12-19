using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The terms of a kind of delivery (decision before stage 4.4): the cargo, where it is picked
/// up, where it goes, the payment and who issues it. The rules that turn these into places on
/// the ground are C# code in <see cref="ContractBoard"/>; the definition only holds their
/// parameters. A contract saves the terms resolved when it opened, so changing a definition
/// changes new contracts only.
///
/// Definitions are assets in a <c>Resources/Contracts</c> folder (Assets/Contracts), found by
/// <see cref="id"/>. A contract keeps its definition's id; a save from before the definitions
/// maps its contract by <see cref="contractId"/>.
/// </summary>
[CreateAssetMenu(menuName = "Solar System/Contract Definition", fileName = "Contract")]
public class ContractDefinition : ScriptableObject
{
    public enum PickupRule
    {
        /// <summary>Standing at the player's base, <see cref="pickupOffset"/> from its centre.</summary>
        AtBase,
    }

    public enum DestinationRule
    {
        /// <summary>
        /// The nearest gentle ground between the distances that a rover can reach from the base in
        /// a straight line, with a good radio link all the way (the gentlest found if none is).
        /// </summary>
        ReachableFromBase,
    }

    public const string ResourceFolder = "Contracts";

    [Tooltip("Stable id that saved contracts keep.")]
    public string id = "first-delivery";
    [Tooltip("Save id of the contract it opens. A repeatable kind of job will need generated ids.")]
    public string contractId = "first-contract";
    public string title = "First delivery";
    [Tooltip("Who gives the work, as the player sees it; empty for none.")]
    public string issuer = "";
    [Tooltip("Paid to the player's company on delivery, whole currency units.")]
    public long payment = 100000;
    [Tooltip("A part that lets a vehicle carry the cargo, by id: the contract panel leads the player to it while no vehicle of theirs can. Empty for none.")]
    public string solution = "";

    [Header("Cargo")]
    public string cargoId = "first-cargo";
    public string cargoName = "Supply crate";
    [Tooltip("Kilograms.")] public float cargoMass = 100f;
    [Tooltip("Metres.")] public Vector3 cargoSize = new(0.7f, 0.5f, 0.7f);
    [Tooltip("0 for cargo that stands on one cargo space; for long cargo, lying along z across several, the share of its length that may reach past the supports at each end.")]
    [Range(0f, 0.45f)] public float cargoOverhang;
    [Tooltip("The prop the cargo is drawn with, sliced to its size; empty for a crate.")]
    public string cargoLook = "";
    [Tooltip("What the contract panel tells the player while no vehicle of theirs can carry the cargo and there is no solution part; empty for nothing.")]
    public string advice = "";

    /// <summary>The cargo as it is placed at the pickup point, intact.</summary>
    public Cargo.Item CargoItem()
    {
        var item = Cargo.Item.Crate(cargoId, cargoName, cargoMass, cargoSize);
        item.overhang = cargoOverhang;
        item.look = cargoLook;
        return item;
    }

    [Header("Pickup")]
    public PickupRule pickup = PickupRule.AtBase;
    [Tooltip("Where the cargo stands, metres east and north of the base's centre.")]
    public Vector2 pickupOffset = new(11.5f, 0f);

    [Header("Destination")]
    public DestinationRule destination = DestinationRule.ReachableFromBase;
    [Tooltip("Metres, along the ground.")]
    public float zoneRadius = 10f;
    [Tooltip("Distance from the base, metres.")]
    public float minDistance = 300f, maxDistance = 900f;
    [Tooltip("Steepest ground in the zone and on the way, degrees.")]
    public float maxZoneSlope = 5f, maxWaySlope = 10f;
    [Tooltip("Definitions whose zones this zone keeps clear of, by id.")]
    public string[] clearOf = { };
    [Tooltip("Least distance between this zone's centre and theirs, metres.")]
    public float clearance = 300f;

    /// <summary>The definition with <paramref name="definitionId"/> in Resources, or null.</summary>
    public static ContractDefinition Load(string definitionId)
    {
        foreach (ContractDefinition d in Resources.LoadAll<ContractDefinition>(ResourceFolder))
            if (d.id == definitionId)
                return d;
        return null;
    }

    /// <summary>The definition in Resources that opens the contract saved as <paramref name="contract"/>, or null.</summary>
    public static ContractDefinition ForContract(string contract)
    {
        foreach (ContractDefinition d in Resources.LoadAll<ContractDefinition>(ResourceFolder))
            if (d.contractId == contract)
                return d;
        return null;
    }

    /// <summary>What is wrong with the definition; empty when nothing is.</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(id))
            errors.Add("no id");
        if (string.IsNullOrEmpty(contractId))
            errors.Add("no contract id");
        if (string.IsNullOrEmpty(cargoId))
            errors.Add("no cargo id");
        if (payment < 0)
            errors.Add("negative payment");
        if (cargoMass <= 0 || cargoSize.x <= 0 || cargoSize.y <= 0 || cargoSize.z <= 0)
            errors.Add("cargo without mass or size");
        if (cargoOverhang < 0 || cargoOverhang >= 0.5f)
            errors.Add("overhang outside 0 to 0.5");
        if (zoneRadius <= 0)
            errors.Add("zone without radius");
        if (minDistance < 0 || maxDistance < minDistance)
            errors.Add("distances out of order");
        if (clearOf != null && System.Array.IndexOf(clearOf, id) >= 0)
            errors.Add("its zone keeps clear of itself");
        return errors;
    }
}
