using System.Collections;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The tutorial (stage 3.6, generalised before stage 4.4): it decides which contracts open. The
/// first delivery is a crate standing between the two rovers at the base, to be brought to a
/// marked zone a short drive away. Once it is delivered the second opens (stage 4.4, tutorial
/// steps 2–5): a relay antenna crate too wide for either starter, which needs the supplier's
/// cargo rack bought, brought home and fitted. Once that is delivered the third opens (the design
/// job): a 5 m girder that rests on several cargo spaces (<see cref="CargoPlacement"/>), which no
/// starter can carry until its cargo bed is lengthened in the garage. The
/// <see cref="ContractBoard"/> opens and keeps the contracts; the board is added to this object at
/// run time.
///
/// The definitions come from Resources (Assets/Contracts) unless <see cref="definition"/>,
/// <see cref="second"/> and <see cref="third"/> are set. A save from before a contract gets it
/// after the load, once the one before is delivered. Every cargo after the first is placed only on
/// free ground: while a vehicle or cargo stands within <see cref="pickupClearance"/> of its place
/// it waits, and the board says so.
///
/// The zone markers are drawn by <see cref="BuildMarkers"/> here until they get a home of their
/// own: the board calls it for every contract.
/// </summary>
public class FirstContract : MonoBehaviour, IWorldPart, PartTrade.IHold
{
    /// <summary>The id of the first delivery's definition.</summary>
    public const string DefinitionId = "first-delivery";
    /// <summary>The id of the second delivery's definition.</summary>
    public const string SecondDefinitionId = "antenna-delivery";
    /// <summary>The id of the third delivery's definition.</summary>
    public const string ThirdDefinitionId = "girder-delivery";

    public PlayerFleet fleet;
    [Tooltip("The first delivery; empty for the one in Resources.")]
    public ContractDefinition definition;
    [Tooltip("The second delivery; empty for the one in Resources.")]
    public ContractDefinition second;
    [Tooltip("The third delivery; empty for the one in Resources.")]
    public ContractDefinition third;
    [Tooltip("The second crate is placed once no vehicle or cargo is this close to its place, metres.")]
    public float pickupClearance = 4f;

    ContractBoard board;
    MoonSurface surface;

    public WorldStage Stage => WorldStage.Tutorial;
    /// <summary>True once the first contract is open: the game can be saved and loaded.</summary>
    public bool Ready { get; private set; }
    public ContractBoard Board => board;
    /// <summary>The first delivery's terms; valid after <c>Awake</c>.</summary>
    public ContractDefinition Definition => definition;
    /// <summary>The first contract, once <see cref="Ready"/>.</summary>
    public DeliveryContract Contract => ContractBoard.Find(definition.contractId);
    /// <summary>The second delivery's terms; valid after <c>Awake</c>.</summary>
    public ContractDefinition SecondDefinition => second;
    /// <summary>The second contract, once it is open; null before.</summary>
    public DeliveryContract SecondContract => second != null ? ContractBoard.Find(second.contractId) : null;
    /// <summary>The third delivery's terms; valid after <c>Awake</c>.</summary>
    public ContractDefinition ThirdDefinition => third;
    /// <summary>The third contract, once it is open; null before.</summary>
    public DeliveryContract ThirdContract => third != null ? ContractBoard.Find(third.contractId) : null;

    void Awake()
    {
        if (definition == null)
            definition = ContractDefinition.Load(DefinitionId);
        if (second == null)
            second = ContractDefinition.Load(SecondDefinitionId);
        if (third == null)
            third = ContractDefinition.Load(ThirdDefinitionId);
        if (!TryGetComponent(out board))
            board = gameObject.AddComponent<ContractBoard>();
        if (board.fleet == null)
            board.fleet = fleet;
        // Before the board adopts anything: a loaded contract maps to this definition too.
        if (definition != null)
            board.Define(definition);
        if (second != null)
            board.Define(second);
        if (third != null)
            board.Define(third);
        WorldBootstrap.Join(this);
    }

    void OnEnable() => PartTrade.AddHold(this);
    void OnDisable() => PartTrade.RemoveHold(this);
    void OnDestroy() => WorldBootstrap.Leave(this);

    /// <summary>
    /// Keeps the money for the part the second job needs (tutorial step 3): until the player has
    /// that part (in stock anywhere, on the way or fitted) or the job is done, no other purchase may
    /// leave less than its price, counting the first payment while that is still to come.
    /// </summary>
    public string Holds(PartTrade trade, PartOffer offer, int count)
    {
        if (second == null || string.IsNullOrEmpty(second.solution) || offer.part == second.solution)
            return null;
        DeliveryContract job = SecondContract;
        if (job != null && job.Status == DeliveryContract.State.Delivered)
            return null;
        PartOffer needed = trade.Market.Find(offer.seller, offer.site, second.solution);
        if (needed == null || needed.quantity == 0 || HasPart(trade, second.solution))
            return null;
        DeliveryContract first = Contract;
        long coming = first != null && first.Status != DeliveryContract.State.Delivered ? first.payment : 0;
        long left = trade.Player.Balance - offer.price * count;
        if (left + coming >= needed.price)
            return null;
        string name = PartCatalogue.Main.Get(second.solution).displayName;
        return $"Keep {PartTrade.Amount(needed.price)} for the {name}: the {second.title} job needs it";
    }

    /// <summary>Whether the player's company owns the part loose anywhere or has it fitted to a vehicle.</summary>
    static bool HasPart(PartTrade trade, string part)
    {
        foreach (var (key, count) in trade.Ledger.Entries)
            if (count > 0 && key.part == part && key.owner == trade.Player.AccountId)
                return true;
        IReadOnlyList<DriveStation> stations = DriveStation.All;
        for (int i = 0; i < stations.Count; i++)
            if (stations[i].TryGetComponent(out VehicleAssembly vehicle) && vehicle.Design != null)
                foreach (PlacedPart placed in vehicle.Design.parts)
                    if (placed.part == part)
                        return true;
        return false;
    }

    IEnumerator Start()
    {
        yield return WorldBootstrap.WaitTurn(this);
        if (definition == null || !board.Ready)
        {
            Debug.LogError($"FirstContract needs the contract board and the '{DefinitionId}' definition in Resources/{ContractDefinition.ResourceFolder}.", this);
            enabled = false;
            yield break;
        }
        if (second == null)
            Debug.LogWarning($"FirstContract: no '{SecondDefinitionId}' definition in Resources/{ContractDefinition.ResourceFolder}; the tutorial ends with the first delivery.", this);
        surface = MoonSurface.Of(fleet.bodyName);
        Adopt();
        Ready = true;
    }

    /// <summary>
    /// Open the first delivery if the game does not have it (a new game, or a save from before
    /// it), and each later one once the one before is delivered.
    /// </summary>
    public void Adopt()
    {
        board.Open(definition);
        OpenNext();
    }

    // Between steps: the cargo is placed here, not from a contract's step.
    void LateUpdate()
    {
        if (Ready)
            OpenNext();
    }

    void OpenNext()
    {
        string blocked = null;
        ContractDefinition next = Next();
        if (next != null)
        {
            blocked = Obstruction(next);
            if (blocked == null)
                board.Open(next);
        }
        board.Waiting = blocked != null ? $"The next job waits for free ground at the base: move {blocked}" : null;
    }

    /// <summary>The first contract of the tutorial that is not open while the one before it is delivered, or null.</summary>
    ContractDefinition Next()
    {
        ContractDefinition before = definition;
        foreach (ContractDefinition d in new[] { second, third })
        {
            if (d == null)
                return null;
            if (ContractBoard.Find(d.contractId) == null)
            {
                DeliveryContract done = ContractBoard.Find(before.contractId);
                return done != null && done.Status == DeliveryContract.State.Delivered ? d : null;
            }
            before = d;
        }
        return null;
    }

    /// <summary>What stands where <paramref name="next"/>'s cargo goes, or null if nothing does.</summary>
    string Obstruction(ContractDefinition next)
    {
        double3 g = surface.Ground(board.PickupFor(next));
        var place = new Vector3D(g.x, g.y, g.z);
        float reach = pickupClearance + 0.5f * Mathf.Max(next.cargoSize.x, next.cargoSize.z);
        IReadOnlyList<DriveStation> stations = DriveStation.All;
        for (int i = 0; i < stations.Count; i++)
            if (Near(stations[i].transform))
                return stations[i].displayName;
        IReadOnlyList<Cargo> cargo = Cargo.All;
        for (int i = 0; i < cargo.Count; i++)
        {
            Cargo c = cargo[i];
            if (c.Standing != null ? (c.Standing.Anchor.bodyPosition - place).magnitude < reach
                : c.Loose != null && (c.Loose.BodyPosition(out _) - place).magnitude < reach)
                return c.Data.displayName;
        }
        return null;

        // Each in its own scene's frame: a vehicle may be in an island.
        bool Near(Transform t) => (BodyAxes.FromScene(surface.Body, t.gameObject.scene, t.position) - place).magnitude < reach;
    }

    static Vector3D ToVector(double3 v) => new(v.x, v.y, v.z);

    /// <summary>
    /// Posts around a zone, a tall one to steer by, and the platform where the cargo ends up;
    /// <paramref name="deliveredCrate"/> (hidden) stands on it, a child of the markers' root.
    /// </summary>
    public static void BuildMarkers(MoonSurface surface, PlayerFleet fleet, double3 zone, Vector3D zoneCentre, float zoneRadius,
        Vector3 cargoSize, out GameObject deliveredCrate, string cargoLook = null)
    {
        var root = new GameObject("Delivery Zone").transform;
        var anchor = root.gameObject.AddComponent<SurfaceAnchor>();
        anchor.body = surface.Body;
        anchor.bodyPosition = zoneCentre;
        anchor.bodyRotation = Quaternion.FromToRotation(Vector3.up, ToVector(zone).ToVector3());
        Quaternion toLocal = Quaternion.Inverse(anchor.bodyRotation);

        // Rocks would stand in the way of the drop and hide the posts.
        RockClearing.Add(root.gameObject, surface.Body, zoneCentre, zoneRadius + 1);

        Material paint = PartCatalogue.Main.cargoMaterial;
        bool props = PropLibrary.Has("ZonePost") && PropLibrary.Has("ZoneBeacon") && PropLibrary.Has("DeliveryPlatform");
        const int posts = 8;
        for (int k = 0; k < posts; k++)
        {
            float height = k == 0 ? 6f : 1.2f, width = k == 0 ? 0.15f : 0.08f;
            Vector3 foot = Foot(2 * math.PI * k / posts);
            GameObject post = Piece("Post", PrimitiveType.Cylinder, foot + 0.5f * height * Vector3.up, new Vector3(width, 0.5f * height, width), paint);
            GameObject top = k == 0 ? Piece("Top", PrimitiveType.Sphere, foot + height * Vector3.up, 0.6f * Vector3.one, paint) : null;
            if (!props)
                continue;
            // The colliders stay; the baked post draws them.
            PropLibrary.Place(root, k == 0 ? "ZoneBeacon" : "ZonePost", foot, Quaternion.identity, Vector3.one);
            PropLibrary.Unrender(post);
            if (top)
                PropLibrary.Unrender(top);
        }

        const float platformHeight = 0.6f;
        Vector3 at = Foot(math.PI / posts);
        // Half of it is under the ground, which is not level.
        GameObject platform = Piece("Platform", PrimitiveType.Cube, at, new Vector3(1.4f, 2 * platformHeight, 1.4f), fleet.structureMaterial);
        if (props)
        {
            PropLibrary.Place(root, "DeliveryPlatform", at, Quaternion.identity, Vector3.one);
            PropLibrary.Unrender(platform);
        }
        deliveredCrate = new GameObject("Delivered Cargo");
        deliveredCrate.transform.SetParent(root, false);
        deliveredCrate.transform.localPosition = at + (platformHeight + 0.5f * cargoSize.y) * Vector3.up;
        Cargo.BuildLook(deliveredCrate.transform, cargoSize, cargoLook);
        deliveredCrate.SetActive(false);
        anchor.Place();

        Vector3 Foot(double angle) =>
            toLocal * (ToVector(surface.Ground(SurfaceSite.Offset(surface, zone, zoneRadius * math.cos(angle), zoneRadius * math.sin(angle)))) - zoneCentre).ToVector3();

        GameObject Piece(string part, PrimitiveType type, Vector3 position, Vector3 scale, Material material)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = part;
            go.transform.SetParent(root, false);
            go.transform.localPosition = position;
            go.transform.localScale = scale;
            if (material != null)
                go.GetComponent<Renderer>().sharedMaterial = material;
            return go;
        }
    }
}
