using System.Collections;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The player's company and its first job (stage 3.6): a crate standing between the two rovers
/// at the base, to be brought to a marked zone a short drive away.
///
/// The company, the contract and the crate are saved entities; a save from before stage 3.6 has
/// none and gets new ones. The zone is not saved: like the base mast its place follows from the
/// ground, so it is the same in every game. It lies where the way from the base is gentle and
/// has a good radio link all along, so the unmanned rover can make the delivery too.
///
/// Delivered cargo leaves the vehicle by itself: it is taken off (after a load too, if the save
/// was made in between) and a crate stands on the zone's platform from then on.
/// </summary>
public class FirstContract : MonoBehaviour
{
    public const string CompanyKind = "company", ContractKind = "delivery-contract";
    public const string CompanyId = "player-company", ContractId = "first-contract", CargoId = "first-cargo";

    public PlayerFleet fleet;
    public string title = "First delivery";
    public string cargoName = "Supply crate";
    public long payment = 100000;
    [Tooltip("Kilograms.")] public float cargoMass = 100f;
    [Tooltip("Metres.")] public Vector3 cargoSize = new(0.7f, 0.5f, 0.7f);
    [Tooltip("Where the crate stands, metres east and north of the base's centre.")]
    public Vector2 cargoPlace = new(11.5f, 0f);

    [Header("Zone")]
    public float zoneRadius = 10f;
    [Tooltip("Distance from the base, metres.")]
    public float minDistance = 300f, maxDistance = 900f;
    [Tooltip("Steepest ground in the zone and on the way, degrees.")]
    public float maxZoneSlope = 5f, maxWaySlope = 10f;

    MoonSurface surface;
    Vector3D zoneCentre;
    GameObject deliveredCrate;

    public static FirstContract Instance { get; private set; }

    /// <summary>True once the zone stands: the game can be saved and loaded.</summary>
    public bool Ready { get; private set; }
    public Company Company { get; private set; }
    public DeliveryContract Contract { get; private set; }
    /// <summary>The zone's centre on the ground in body axes, valid once <see cref="Ready"/>.</summary>
    public Vector3D ZoneCentre => zoneCentre;
    /// <summary>Where the crate stands before it is taken, a direction in body axes; valid once <see cref="Ready"/>.</summary>
    public double3 PickupPoint => SurfaceSite.Offset(surface, fleet.Site, cargoPlace.x, cargoPlace.y);

    void Awake()
    {
        Instance = this;
        SaveRegistry.Register(CompanyKind, BuildCompany);
        SaveRegistry.Register(ContractKind, BuildContract);
        SaveRegistry.Register(StandingCargo.Kind, () => StandingCargo.BuildForLoad(MoonSurface.Of(fleet.bodyName).Body));
        SaveRegistry.Register(LooseCargo.Kind, () => LooseCargo.BuildForLoad(MoonSurface.Of(fleet.bodyName)));
        GameSave.Loaded += OnLoaded;
    }

    void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        SaveRegistry.Unregister(CompanyKind);
        SaveRegistry.Unregister(ContractKind);
        SaveRegistry.Unregister(StandingCargo.Kind);
        SaveRegistry.Unregister(LooseCargo.Kind);
        GameSave.Loaded -= OnLoaded;
    }

    IEnumerator Start()
    {
        while (fleet != null && !fleet.Ready)
            yield return null;
        if (fleet == null)
        {
            Debug.LogError("FirstContract needs the player's fleet.", this);
            enabled = false;
            yield break;
        }
        surface = MoonSurface.Of(fleet.bodyName);
        double3 zone = FindZone(fleet.Site);
        zoneCentre = ToVector(surface.Ground(zone));
        BuildMarkers(zone);
        Adopt();
        Ready = true;
    }

    void OnLoaded(SimulationLoop _)
    {
        // Loose cargo is managed like a vehicle, where the save put it.
        LooseCargo.AdoptAll();
        // Before the zone is there, Start adopts them.
        if (Ready)
            Adopt();
    }

    /// <summary>Take over the loaded company and contract, make what is missing, and tie them together.</summary>
    void Adopt()
    {
        Company = Own<Company>(CompanyId, BuildCompany, out _);
        Contract = Own<DeliveryContract>(ContractId, BuildContract, out bool isNew);
        Contract.body = surface.Body;
        Contract.zoneCentre = zoneCentre;
        Contract.zoneRadius = zoneRadius;
        Contract.cargoId = CargoId;
        Contract.title = title;
        Contract.payment = payment;
        Contract.company = Company;
        // Only with a new contract: cargo missing under an old one is gone for a reason.
        if (isNew)
            StandingCargo.Place(surface, Cargo.Item.Crate(CargoId, cargoName, cargoMass, cargoSize),
                SurfaceSite.Offset(surface, fleet.Site, cargoPlace.x, cargoPlace.y));
        HandOver();
    }

    static T Own<T>(string id, System.Func<GameObject> build, out bool isNew) where T : Component
    {
        SaveId entity = SaveId.Find(id);
        isNew = entity == null;
        if (isNew)
        {
            entity = build().GetComponent<SaveId>();
            entity.id = id;
            entity.Register();
        }
        return entity.GetComponent<T>();
    }

    static GameObject BuildCompany()
    {
        var go = new GameObject("Company");
        go.AddComponent<SaveId>().kind = CompanyKind;
        go.AddComponent<Company>();
        return go;
    }

    static GameObject BuildContract()
    {
        // Without a body it checks nothing until Adopt has tied it to the zone and the company.
        var go = new GameObject("First Contract");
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

    /// <summary>Bring the crates in line with the contract: delivered cargo is the customer's and stands on the platform.</summary>
    void HandOver()
    {
        bool delivered = Contract != null && Contract.Status == DeliveryContract.State.Delivered;
        Cargo cargo = delivered ? Cargo.Find(CargoId) : null;
        if (cargo != null)
        {
            CargoBay bay = cargo.GetComponentInParent<CargoBay>();
            if (bay != null)
                bay.Remove();
            else
                cargo.Remove();
        }
        if (deliveredCrate.activeSelf != delivered)
            deliveredCrate.SetActive(delivered);
    }

    /// <summary>
    /// The nearest gentle ground outside <see cref="minDistance"/> that a rover can reach in a
    /// straight line, with a good link all the way; the gentlest found if there is none.
    /// </summary>
    double3 FindZone(double3 from)
    {
        (double3 centre, bool reachable) = SurfaceSite.FindReachable(surface, from, minDistance, maxDistance, zoneRadius, maxZoneSlope, maxWaySlope);
        if (!reachable)
            Debug.LogWarning($"FirstContract: no zone with a clear way within {maxDistance} m of the base; taking the gentlest ground.", this);
        return centre;
    }

    static Vector3D ToVector(double3 v) => new(v.x, v.y, v.z);

    /// <summary>Posts around the zone, a tall one to steer by, and the platform where the cargo ends up.</summary>
    void BuildMarkers(double3 zone)
    {
        var root = new GameObject("Delivery Zone").transform;
        var anchor = root.gameObject.AddComponent<SurfaceAnchor>();
        anchor.body = surface.Body;
        anchor.bodyPosition = zoneCentre;
        anchor.bodyRotation = Quaternion.FromToRotation(Vector3.up, ToVector(zone).ToVector3());
        Quaternion toLocal = Quaternion.Inverse(anchor.bodyRotation);

        Material paint = PartCatalogue.Main.cargoMaterial;
        const int posts = 8;
        for (int k = 0; k < posts; k++)
        {
            float height = k == 0 ? 6f : 1.2f, width = k == 0 ? 0.15f : 0.08f;
            Vector3 foot = Foot(2 * math.PI * k / posts);
            Piece("Post", PrimitiveType.Cylinder, foot + 0.5f * height * Vector3.up, new Vector3(width, 0.5f * height, width), paint);
            if (k == 0)
                Piece("Top", PrimitiveType.Sphere, foot + height * Vector3.up, 0.6f * Vector3.one, paint);
        }

        const float platformHeight = 0.6f;
        Vector3 at = Foot(math.PI / posts);
        // Half of it is under the ground, which is not level.
        Piece("Platform", PrimitiveType.Cube, at, new Vector3(1.4f, 2 * platformHeight, 1.4f), fleet.structureMaterial);
        deliveredCrate = new GameObject("Delivered Cargo");
        deliveredCrate.transform.SetParent(root, false);
        deliveredCrate.transform.localPosition = at + (platformHeight + 0.5f * cargoSize.y) * Vector3.up;
        Cargo.BuildLook(deliveredCrate.transform, cargoSize);
        deliveredCrate.SetActive(false);
        anchor.Place();

        Vector3 Foot(double angle) =>
            toLocal * (ToVector(surface.Ground(SurfaceSite.Offset(surface, zone, zoneRadius * math.cos(angle), zoneRadius * math.sin(angle)))) - zoneCentre).ToVector3();

        void Piece(string part, PrimitiveType type, Vector3 position, Vector3 scale, Material material)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = part;
            go.transform.SetParent(root, false);
            go.transform.localPosition = position;
            go.transform.localScale = scale;
            if (material != null)
                go.GetComponent<Renderer>().sharedMaterial = material;
        }
    }
}
