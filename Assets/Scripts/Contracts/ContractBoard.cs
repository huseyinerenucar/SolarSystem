using System.Collections;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The contracts in the game (decision before stage 4.4). The board opens a contract from a
/// <see cref="ContractDefinition"/>: it resolves the pickup point and the zone by the
/// definition's rules, saves them in the <see cref="DeliveryContract"/>, and places the cargo.
/// After a load it adopts the saved contracts, ties them to the body and the payee, and maps
/// states from before version 3 to their definition and to the sites the rules give (the same
/// in every game). It indexes contracts by id and by cargo, draws each zone's markers, and takes
/// delivered cargo out of the game between steps.
///
/// Which contracts open is not the board's decision: the tutorial (<see cref="FirstContract"/>)
/// asks for them. A crate missing from an open contract is never placed again; it is gone for a
/// reason.
///
/// It also registers the save factories for companies, contracts and cargo. The board is added
/// at run time to the tutorial's object, so the scene needs no new object.
/// </summary>
public class ContractBoard : MonoBehaviour, IWorldPart
{
    public const string ContractKind = "delivery-contract";

    public PlayerFleet fleet;
    public string playerCompanyName = "Player Company";

    class Markers
    {
        public Vector3D zone;
        public float radius;
        public GameObject root, delivered;
    }

    readonly Dictionary<string, ContractDefinition> defined = new(System.StringComparer.Ordinal);
    readonly Dictionary<string, (double3 direction, Vector3D ground)> zones = new(System.StringComparer.Ordinal);
    readonly List<(string id, DeliveryContract contract)> contracts = new();
    readonly Dictionary<string, Markers> markers = new(System.StringComparer.Ordinal);
    readonly HashSet<string> resolving = new(System.StringComparer.Ordinal);
    MoonSurface surface;

    public static ContractBoard Instance { get; private set; }

    public WorldStage Stage => WorldStage.Contracts;
    /// <summary>True once the board has adopted the contracts: the game can be saved and loaded.</summary>
    public bool Ready { get; private set; }

    MoonSurface Surface
    {
        get
        {
            if (surface != null)
                return surface;
            // The factories may run before Start: loads wait for Ready, but nothing else forbids them.
            if (fleet == null)
                fleet = WorldBootstrap.Find<PlayerFleet>();
            return fleet != null ? MoonSurface.Of(fleet.bodyName) : null;
        }
    }

    void Awake()
    {
        Instance = this;
        SaveRegistry.Register(CompanyRegistry.Kind, CompanyRegistry.Build);
        SaveRegistry.Register(ContractKind, BuildContract);
        SaveRegistry.Register(StandingCargo.Kind, () => StandingCargo.BuildForLoad(Surface.Body));
        SaveRegistry.Register(LooseCargo.Kind, () => LooseCargo.BuildForLoad(Surface));
        WorldBootstrap.Join(this);
    }

    void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        SaveRegistry.Unregister(CompanyRegistry.Kind);
        SaveRegistry.Unregister(ContractKind);
        SaveRegistry.Unregister(StandingCargo.Kind);
        SaveRegistry.Unregister(LooseCargo.Kind);
        WorldBootstrap.Leave(this);
        foreach (Markers m in markers.Values)
            if (m.root != null)
                Destroy(m.root);
    }

    IEnumerator Start()
    {
        if (fleet == null)
            fleet = WorldBootstrap.Find<PlayerFleet>();
        yield return WorldBootstrap.WaitTurn(this);
        if (fleet == null)
        {
            Debug.LogError("ContractBoard needs the player's fleet.", this);
            enabled = false;
            yield break;
        }
        surface = MoonSurface.Of(fleet.bodyName);
        Adopt();
        Ready = true;
    }

    /// <summary>Use <paramref name="definition"/> for its id instead of the asset in Resources (tests change distances).</summary>
    public void Define(ContractDefinition definition) => defined[definition.id] = definition;

    /// <summary>The definition with <paramref name="id"/>: one given to <see cref="Define"/>, else the asset; null if none.</summary>
    public ContractDefinition Definition(string id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        if (defined.TryGetValue(id, out ContractDefinition d) && d != null)
            return d;
        return ContractDefinition.Load(id);
    }

    ContractDefinition DefinitionForContract(string contractId)
    {
        foreach (ContractDefinition d in defined.Values)
            if (d != null && d.contractId == contractId)
                return d;
        return ContractDefinition.ForContract(contractId);
    }

    /// <summary>The contracts on the board, in id order; valid once <see cref="Ready"/>.</summary>
    public IEnumerable<DeliveryContract> Contracts
    {
        get
        {
            foreach (var (_, c) in contracts)
                if (c != null)
                    yield return c;
        }
    }

    /// <summary>The contract saved as <paramref name="contractId"/>, or null.</summary>
    public static DeliveryContract Find(string contractId)
    {
        SaveId entity = string.IsNullOrEmpty(contractId) ? null : SaveId.Find(contractId);
        return entity != null ? entity.GetComponent<DeliveryContract>() : null;
    }

    /// <summary>The open contract that delivers cargo <paramref name="cargoId"/>, or null.</summary>
    public DeliveryContract OpenForCargo(string cargoId)
    {
        foreach (DeliveryContract c in Contracts)
            if (c.cargoId == cargoId && c.Status == DeliveryContract.State.Open)
                return c;
        return null;
    }

    /// <summary>
    /// Why the next contract waits, for the panel under the one delivered last; null when nothing
    /// waits. The tutorial sets it.
    /// </summary>
    public string Waiting { get; set; }

    /// <summary>The contract to show the player: the first open one, else the one delivered last.</summary>
    public DeliveryContract Current
    {
        get
        {
            DeliveryContract last = null;
            foreach (DeliveryContract c in Contracts)
            {
                if (c.Status == DeliveryContract.State.Open)
                    return c;
                if (last == null || c.DeliveredAt > last.DeliveredAt)
                    last = c;
            }
            return last;
        }
    }

    /// <summary>
    /// The contract <paramref name="definition"/> opens: the one in the game if there is one,
    /// otherwise a new one with its cargo standing at the pickup point. Valid once <see cref="Ready"/>.
    /// </summary>
    public DeliveryContract Open(ContractDefinition definition)
    {
        DeliveryContract contract = Find(definition.contractId);
        if (contract != null)
            return contract;
        Define(definition);
        GameObject go = BuildContract();
        SaveId entity = go.GetComponent<SaveId>();
        entity.id = definition.contractId;
        entity.Register();
        contract = go.GetComponent<DeliveryContract>();
        ApplyTerms(contract, definition);
        StandingCargo.Place(surface, Cargo.Item.Crate(definition.cargoId, definition.cargoName, definition.cargoMass, definition.cargoSize),
            contract.PickupDirection);
        Tie(definition.contractId, contract);
        return contract;
    }

    /// <summary>
    /// The zone's centre on the ground, in body axes, that <paramref name="definition"/>'s rule
    /// gives: the same in every game, whether or not its contract is open.
    /// </summary>
    public Vector3D ZoneFor(ContractDefinition definition) => ResolveZone(definition).ground;

    /// <summary>Where <paramref name="definition"/>'s cargo stands before it is taken: a direction in body axes.</summary>
    public double3 PickupFor(ContractDefinition definition) =>
        // PickupRule.AtBase, the only rule so far.
        SurfaceSite.Offset(Surface, fleet.Site, definition.pickupOffset.x, definition.pickupOffset.y);

    (double3 direction, Vector3D ground) ResolveZone(ContractDefinition definition)
    {
        if (zones.TryGetValue(definition.id, out var known))
            return known;
        MoonSurface s = Surface;
        // The zones it keeps clear of, resolved first; a cycle of definitions is cut where it closes.
        resolving.Add(definition.id);
        var others = new List<Vector3D>();
        foreach (string other in definition.clearOf ?? new string[0])
        {
            ContractDefinition d = Definition(other);
            if (d == null || resolving.Contains(d.id))
                continue;
            // An open contract keeps the zone it was given, which an older game may have elsewhere.
            DeliveryContract open = Find(d.contractId);
            others.Add(open != null ? open.zoneCentre : ResolveZone(d).ground);
        }
        resolving.Remove(definition.id);
        // DestinationRule.ReachableFromBase, the only rule so far.
        (double3 centre, bool reachable) = SurfaceSite.FindReachable(s, fleet.Site, definition.minDistance, definition.maxDistance,
            definition.zoneRadius, definition.maxZoneSlope, definition.maxWaySlope, others.Count == 0 ? null : Clear);
        if (!reachable)
            Debug.LogWarning($"ContractBoard: no zone for '{definition.id}' with a clear way within {definition.maxDistance} m of the base; "
                + "taking the gentlest ground.", this);
        double3 ground = s.Ground(centre);
        var zone = (centre, new Vector3D(ground.x, ground.y, ground.z));
        // A zone that keeps clear of others depends on where theirs are, which a load can change.
        if (others.Count == 0)
            zones[definition.id] = zone;
        return zone;

        bool Clear(double3 direction)
        {
            double3 g = s.Ground(direction);
            var at = new Vector3D(g.x, g.y, g.z);
            foreach (Vector3D other in others)
                if ((at - other).magnitude <= definition.clearance)
                    return false;
            return true;
        }
    }

    void ApplyTerms(DeliveryContract contract, ContractDefinition definition)
    {
        contract.definitionId = definition.id;
        contract.title = definition.title;
        contract.cargoId = definition.cargoId;
        contract.payment = definition.payment;
        contract.payeeId = CompanyRegistry.PlayerId;
        double3 pickup = PickupFor(definition);
        contract.pickup = new Vector3D(pickup.x, pickup.y, pickup.z);
        contract.zoneCentre = ResolveZone(definition).ground;
        contract.zoneRadius = definition.zoneRadius;
        contract.name = definition.title;
    }

    /// <summary>Take over the loaded companies, cargo and contracts and tie them together. Idempotent.</summary>
    public void Adopt()
    {
        // Loose cargo is managed like a vehicle, where the save put it.
        LooseCargo.AdoptAll();
        CompanyRegistry.Own(CompanyRegistry.PlayerId, playerCompanyName, CompanyRole.Player);
        contracts.Clear();
        var saved = new List<SaveId>();
        foreach (SaveId e in SaveId.All)
            if (e != null && e.kind == ContractKind && e.GetComponent<DeliveryContract>() != null)
                saved.Add(e);
        saved.Sort((a, b) => string.CompareOrdinal(a.id, b.id));
        foreach (SaveId e in saved)
            Tie(e.id, e.GetComponent<DeliveryContract>());
        // Markers of contracts a load took away.
        foreach (string id in new List<string>(markers.Keys))
            if (contracts.FindIndex(c => c.id == id) < 0)
                DropMarkers(id);
        HandOver();
    }

    void Tie(string id, DeliveryContract contract)
    {
        ContractDefinition definition = Definition(contract.definitionId);
        // Kept, so that the panel finds it every frame without searching Resources.
        if (definition != null)
            defined.TryAdd(definition.id, definition);
        if (contract.LegacyTerms)
        {
            // A state from before version 3: the first delivery, with the sites it had then.
            definition ??= DefinitionForContract(id);
            if (definition != null)
                ApplyTerms(contract, definition);
            else
                Debug.LogWarning($"ContractBoard: no definition opens the old contract '{id}'; it keeps the terms it has.", this);
            contract.LegacyTerms = false;
        }
        contract.body = surface.Body;
        contract.company = CompanyRegistry.Find(contract.payeeId);
        if (contracts.FindIndex(c => c.id == id) < 0)
            contracts.Add((id, contract));
        BuildMarkers(id, contract, definition);
    }

    void BuildMarkers(string id, DeliveryContract contract, ContractDefinition definition)
    {
        if (markers.TryGetValue(id, out Markers m) && m.root != null && m.zone == contract.zoneCentre && m.radius == contract.zoneRadius)
            return;
        DropMarkers(id);
        Vector3D centre = contract.zoneCentre;
        double3 zone = math.normalize(new double3(centre.x, centre.y, centre.z));
        Vector3 cargoSize = definition != null ? definition.cargoSize : new Vector3(0.7f, 0.5f, 0.7f);
        FirstContract.BuildMarkers(surface, fleet, zone, centre, contract.zoneRadius, cargoSize, out GameObject delivered);
        markers[id] = new Markers { zone = centre, radius = contract.zoneRadius, root = delivered.transform.parent.gameObject, delivered = delivered };
    }

    void DropMarkers(string id)
    {
        if (markers.TryGetValue(id, out Markers m) && m.root != null)
            Destroy(m.root);
        markers.Remove(id);
    }

    static GameObject BuildContract()
    {
        // Without a body it checks nothing until the board has tied it to the zone and the payee.
        var go = new GameObject("Contract");
        go.AddComponent<SaveId>().kind = ContractKind;
        go.AddComponent<DeliveryContract>();
        return go;
    }

    // Cargo is handled between steps, so not from the contract's step callback.
    void LateUpdate()
    {
        if (Ready)
            HandOver();
    }

    /// <summary>Bring the crates in line with the contracts: delivered cargo is the customer's and stands on the platform.</summary>
    void HandOver()
    {
        foreach (var (id, contract) in contracts)
        {
            if (contract == null)
                continue;
            bool delivered = contract.Status == DeliveryContract.State.Delivered;
            Cargo cargo = delivered ? Cargo.Find(contract.cargoId) : null;
            if (cargo != null)
            {
                CargoBay bay = cargo.GetComponentInParent<CargoBay>();
                if (bay != null)
                    bay.Remove();
                else
                    cargo.Remove();
            }
            if (markers.TryGetValue(id, out Markers m) && m.delivered != null && m.delivered.activeSelf != delivered)
                m.delivered.SetActive(delivered);
        }
    }
}
