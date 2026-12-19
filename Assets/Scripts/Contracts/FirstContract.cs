using System.Collections;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// The tutorial (stage 3.6, generalised before stage 4.4): it decides which contracts open. So
/// far that is the first delivery, a crate standing between the two rovers at the base, to be
/// brought to a marked zone a short drive away. The <see cref="ContractBoard"/> opens and keeps
/// the contracts; the board is added to this object at run time.
///
/// The definition comes from Resources (Assets/Contracts) unless <see cref="definition"/> is
/// set. A save from before the first contract gets it after the load.
///
/// The zone markers are drawn by <see cref="BuildMarkers"/> here until they get a home of their
/// own: the board calls it for every contract.
/// </summary>
public class FirstContract : MonoBehaviour, IWorldPart
{
    /// <summary>The id of the first delivery's definition.</summary>
    public const string DefinitionId = "first-delivery";

    public PlayerFleet fleet;
    [Tooltip("The first delivery; empty for the one in Resources.")]
    public ContractDefinition definition;

    ContractBoard board;

    public WorldStage Stage => WorldStage.Tutorial;
    /// <summary>True once the first contract is open: the game can be saved and loaded.</summary>
    public bool Ready { get; private set; }
    public ContractBoard Board => board;
    /// <summary>The first delivery's terms; valid after <c>Awake</c>.</summary>
    public ContractDefinition Definition => definition;
    /// <summary>The first contract, once <see cref="Ready"/>.</summary>
    public DeliveryContract Contract => ContractBoard.Find(definition.contractId);

    void Awake()
    {
        if (definition == null)
            definition = ContractDefinition.Load(DefinitionId);
        if (!TryGetComponent(out board))
            board = gameObject.AddComponent<ContractBoard>();
        if (board.fleet == null)
            board.fleet = fleet;
        // Before the board adopts anything: a loaded contract maps to this definition too.
        if (definition != null)
            board.Define(definition);
        WorldBootstrap.Join(this);
    }

    void OnDestroy() => WorldBootstrap.Leave(this);

    IEnumerator Start()
    {
        yield return WorldBootstrap.WaitTurn(this);
        if (definition == null || !board.Ready)
        {
            Debug.LogError($"FirstContract needs the contract board and the '{DefinitionId}' definition in Resources/{ContractDefinition.ResourceFolder}.", this);
            enabled = false;
            yield break;
        }
        Adopt();
        Ready = true;
    }

    /// <summary>Open the first delivery if the game does not have it (a new game, or a save from before it).</summary>
    public void Adopt() => board.Open(definition);

    static Vector3D ToVector(double3 v) => new(v.x, v.y, v.z);

    /// <summary>
    /// Posts around a zone, a tall one to steer by, and the platform where the cargo ends up;
    /// <paramref name="deliveredCrate"/> (hidden) stands on it, a child of the markers' root.
    /// </summary>
    public static void BuildMarkers(MoonSurface surface, PlayerFleet fleet, double3 zone, Vector3D zoneCentre, float zoneRadius,
        Vector3 cargoSize, out GameObject deliveredCrate)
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
        Cargo.BuildLook(deliveredCrate.transform, cargoSize);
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
