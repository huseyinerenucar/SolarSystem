using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Buying and carrying parts (stage 4.1). A neutral supplier sells parts at its depot a drive
/// away from the player's base; bought parts are the player's at once but wait at the depot
/// (design §6) until a vehicle collects them. Collecting packs what fits into one crate, which is
/// solid cargo like any other (<see cref="CargoBay"/>); a crate that stands inside the workshop
/// at the base is unpacked into the workshop's stock. Only parts in the workshop go into a refit
/// (<see cref="Refit"/>), and the parts a refit removes go back to it unless worn out.
///
/// The supplier and the stock are saved entities; a save from before stage 4.1 has neither and
/// gets new ones, with the starting stock. The sites, the depot's buildings, the offers and the
/// prices are not saved: they follow from the ground and the catalogue, like the base.
/// </summary>
public class PartTrade : MonoBehaviour, IWorldPart
{
    public const string StockKind = "part-stock", StockId = "part-stock", SupplierId = "supplier-company";
    public const string WorkshopSite = "player-workshop", DepotSite = "supplier-depot";

    [Serializable]
    public struct Lot
    {
        public string part;
        public int count;
        public Lot(string part, int count) { this.part = part; this.count = count; }
    }

    public string supplierName = "Mare Supply Co.";
    [Tooltip("Price of a part at the depot as a multiple of its cost on Earth, rounded to 100.")]
    public double markup = 8;
    public Lot[] offers =
    {
        new("wheel-mesh-400", 6), new("wheel-mesh-400-steer", 4), new("camera", 2), new("receiver", 2),
        new("seat", 1), new("deck-1000", 2), new("battery-1000", 1), new("beam-box-250-1000-al", 4),
    };
    [Tooltip("Parts no starter is built with, sold for later jobs (the cargo rack for wide loads).")]
    public Lot[] upgradeOffers = { new("cargo-rack", 2) };
    [Tooltip("Loose parts in the workshop at the start of a game.")]
    public Lot[] startingStock = { new("beam-box-250-1000-al", 2), new("deck-1000", 1) };

    [Header("Sites")]
    [Tooltip("Metres from the base's centre that count as the workshop.")]
    public float workshopRadius = 25f;
    public float depotRadius = 15f;
    [Tooltip("Distance of the depot from the base, metres.")]
    public float minDistance = 1000f, maxDistance = 2500f;
    [Tooltip("Least distance of the depot from the zone of this contract definition, metres.")]
    public float zoneClearance = 300f;
    [Tooltip("The contract definition whose zone the depot keeps away from. Its zone, not the open contracts', so the depot stands in the same place in every game.")]
    public string clearOfDefinition = FirstContract.DefinitionId;
    [Tooltip("Steepest ground at the depot and on the way, degrees.")]
    public float maxSiteSlope = 5f, maxWaySlope = 10f;

    MoonSurface surface;
    Vector3D workshopCentre, depotCentre;
    PlayerFleet fleet;

    public static PartTrade Instance { get; private set; }

    /// <summary>
    /// A rule outside the market that can hold back a purchase, such as the tutorial keeping the
    /// money for a part its job needs. Returns why the purchase waits, or null.
    /// </summary>
    public interface IHold
    {
        string Holds(PartTrade trade, PartOffer offer, int count);
    }

    static readonly List<IHold> holds = new();

    public static void AddHold(IHold hold)
    {
        if (!holds.Contains(hold))
            holds.Add(hold);
    }

    public static void RemoveHold(IHold hold) => holds.Remove(hold);

    /// <summary>True once the depot stands: the game can be saved and loaded.</summary>
    public bool Ready { get; private set; }
    public WorldStage Stage => WorldStage.Stock;
    public PartStock Stock { get; private set; }
    public Company Player { get; private set; }
    public Company Supplier { get; private set; }
    /// <summary>Site centres on the ground, in body axes; valid once <see cref="Ready"/>.</summary>
    public Vector3D WorkshopCentre => workshopCentre;
    public Vector3D DepotCentre => depotCentre;
    public StockLocation Workshop => StockLocation.Site(WorkshopSite);
    public StockLocation Depot => StockLocation.Site(DepotSite);
    public PartLedger Ledger => Stock.Ledger;
    public PartMarket Market => Stock.Market;
    /// <summary>The body the sites are on; valid once <see cref="Ready"/>.</summary>
    public CelestialBody Body => surface.Body;

    void Awake()
    {
        Instance = this;
        SaveRegistry.Register(StockKind, BuildStock);
        WorldBootstrap.Join(this);
    }

    void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        SaveRegistry.Unregister(StockKind);
        WorldBootstrap.Leave(this);
    }

    IEnumerator Start()
    {
        yield return WorldBootstrap.WaitTurn(this);
        fleet = WorldBootstrap.Find<PlayerFleet>();
        ContractBoard board = WorldBootstrap.Find<ContractBoard>();
        ContractDefinition clearOf = board != null ? board.Definition(clearOfDefinition) : null;
        if (fleet == null || clearOf == null)
        {
            Debug.LogError($"PartTrade needs the player's fleet and the contract board with '{clearOfDefinition}'.", this);
            enabled = false;
            yield break;
        }
        surface = MoonSurface.Of(fleet.bodyName);
        workshopCentre = ToVector(surface.Ground(fleet.Site));
        Vector3D zone = board.ZoneFor(clearOf);
        (double3 depot, bool reachable) = SurfaceSite.FindReachable(surface, fleet.Site, minDistance, maxDistance, depotRadius,
            maxSiteSlope, maxWaySlope, d => (ToVector(surface.Ground(d)) - zone).magnitude > zoneClearance);
        if (!reachable)
            Debug.LogWarning($"PartTrade: no depot site with a clear way within {maxDistance} m of the base; taking the gentlest ground.", this);
        depotCentre = ToVector(surface.Ground(depot));
        BuildDepot(depot);
        Adopt();
        Ready = true;
    }

    /// <summary>Take over the loaded supplier and stock, make what is missing (also after a load, <see cref="WorldBootstrap"/>).</summary>
    public void Adopt()
    {
        Player = CompanyRegistry.Player;
        if (Player == null)
            throw new InvalidOperationException("PartTrade: the player's company is missing; the contract board adopts it first.");
        Supplier = CompanyRegistry.Own(SupplierId, supplierName, CompanyRole.Supplier);
        Stock = Own(StockId, BuildStock, out bool isNew).GetComponent<PartStock>();
        if (isNew)
            foreach (Lot lot in startingStock)
                Ledger.Add(lot.part, Player.AccountId, Workshop, lot.count);
        foreach (var (key, _) in Ledger.Entries)
            if (key.location.kind == StockLocation.Kind.Cargo && Cargo.Find(key.location.id) == null)
                Debug.LogWarning($"PartTrade: parts are listed in crate '{key.location.id}', which is not in the game.", this);
        AdoptJobs();
    }

    /// <summary>Lock the vehicles that loaded jobs work on; a job whose vehicle is gone gives its parts back.</summary>
    void AdoptJobs()
    {
        foreach (AssemblyJob job in Stock.Jobs.ToArray())
        {
            VehicleAssembly vehicle = VehicleOf(job);
            if (vehicle == null)
            {
                Debug.LogWarning($"PartTrade: assembly job {job.id} works on '{job.vehicle}', which is not in the game; its parts go back.", this);
                CancelAssembly(job);
                continue;
            }
            vehicle.Busy = BusyText(job);
            // The clock's save holds the job's event; a save without it gets a new one, unless the
            // event has fired already (a save between it and the LateUpdate that ends the work).
            if (Event(job) == null && SimulationLoop.Instance != null && !SimulationLoop.Instance.Clock.IsDue(job.end))
                SimulationLoop.Instance.Clock.Schedule(EventName(job), job.end);
        }
    }

    static SaveId Own(string id, Func<GameObject> build, out bool isNew)
    {
        SaveId entity = SaveId.Find(id);
        isNew = entity == null;
        if (isNew)
        {
            entity = build().GetComponent<SaveId>();
            entity.id = id;
            entity.Register();
        }
        return entity;
    }

    /// <summary>An empty stock with the game's offers, for a new game or for a load to fill in.</summary>
    GameObject BuildStock()
    {
        var go = new GameObject("Part Stock");
        go.AddComponent<SaveId>().kind = StockKind;
        PartMarket market = go.AddComponent<PartStock>().Market;
        PartCatalogue catalogue = PartCatalogue.Main;
        foreach (Lot lot in offers.Concat(upgradeOffers))
            market.AddOffer(new PartOffer { seller = SupplierId, site = DepotSite, part = lot.part, price = Price(catalogue.Get(lot.part)), quantity = lot.count });
        market.SetRelation(SupplierId, CompanyRegistry.PlayerId, Relation.Neutral);
        return go;
    }

    /// <summary>A part's price at the depot: its cost times the markup, to the nearest 100.</summary>
    public long Price(PartDefinition part) => Math.Max(100, (long)Math.Round(part.Cost * markup / 100) * 100);

    public static string Amount(long money) => DeliveryContract.Amount(money);

    /// <summary>Why the player's company cannot buy <paramref name="count"/> of the offer now: the market's rules, then the holds. Null if it can.</summary>
    public string CheckBuy(PartOffer offer, int count = 1)
    {
        string refused = Market.CheckBuy(Player, offer, count);
        for (int i = 0; refused == null && i < holds.Count; i++)
            refused = holds[i].Holds(this, offer, count);
        return refused;
    }

    /// <summary>Buy parts from the depot for the player's company. Returns what happened, for the player.</summary>
    public string Buy(PartOffer offer, int count = 1)
    {
        double time = SimulationLoop.Instance != null ? SimulationLoop.Instance.Clock.Time : 0;
        string refused = CheckBuy(offer, count) ?? Market.Buy(Player, Supplier, offer, count, Ledger, time);
        string name = PartCatalogue.Main.Get(offer.part).displayName;
        return refused ?? $"Bought {(count == 1 ? name : $"{count} × {name}")} for {Amount(offer.price * count)}; it waits at the depot";
    }

    /// <summary>The site the vehicle stands in, or null.</summary>
    public string SiteOf(Component vehicle)
    {
        Vector3D at = BodyAxes.FromScene(surface.Body, vehicle.gameObject.scene, vehicle.transform.position);
        return SiteAt(at);
    }

    string SiteAt(Vector3D bodyPoint)
    {
        if ((bodyPoint - workshopCentre).magnitude <= workshopRadius)
            return WorkshopSite;
        if ((bodyPoint - depotCentre).magnitude <= depotRadius)
            return DepotSite;
        return null;
    }

    /// <summary>
    /// Whether the player has parts waiting where this vehicle stands, to <see cref="Collect"/>.
    /// Parts in the workshop are fitted there and are not packed again.
    /// </summary>
    public bool HasWaiting(CargoBay bay)
    {
        string site = Ready ? SiteOf(bay) : null;
        return site != null && site != WorkshopSite && Ledger.CountAt(StockLocation.Site(site), Player.AccountId) > 0;
    }

    /// <summary>
    /// Pack the player's parts waiting where the vehicle stands into one crate and load it: as many
    /// as fit aboard. Returns what happened, for the player.
    /// </summary>
    public string Collect(CargoBay bay)
    {
        string site = SiteOf(bay);
        if (site == null)
            return "Not at the depot";
        if (site == WorkshopSite)
            return "Parts in the workshop are fitted there";
        if (bay.Cargo != null)
            return "The vehicle already carries cargo";
        StockLocation from = StockLocation.Site(site);
        PartCatalogue catalogue = PartCatalogue.Main;
        var waiting = new List<(PartDefinition, int)>();
        foreach (var (part, count) in Ledger.At(from, Player.AccountId))
            waiting.Add((catalogue.Get(part), count));
        if (waiting.Count == 0)
            return "No parts of ours wait here";
        List<(PartDefinition part, int count)> chosen = PartPacking.Choose(waiting, bay.Fits);
        if (chosen.Count == 0)
            return "Nothing waiting here fits on this vehicle";
        (Vector3 size, float mass) = PartPacking.Crate(chosen);
        string id = Stock.NextCrateId();
        var item = Cargo.Item.Crate(id, $"Parts ({PartPacking.Describe(chosen)})", mass, size);
        string refused = bay.Take(item);
        if (refused != null)
            return refused;
        int left = Ledger.CountAt(from, Player.AccountId);
        foreach (var (part, count) in chosen)
        {
            Ledger.Move(part.id, Player.AccountId, from, StockLocation.InCargo(id), count);
            left -= count;
        }
        return left > 0 ? $"{item.displayName} secured; {left} more wait here" : $"{item.displayName} secured";
    }

    /// <summary>
    /// Refit a vehicle standing in the workshop with parts from its stock: the parts the new
    /// design adds must be there, and serviceable parts it no longer uses go back. Returns why it was
    /// refused (nothing changes then); empty when done.
    /// </summary>
    public List<string> Refit(VehicleAssembly vehicle, VehicleDesign next)
    {
        var errors = new List<string>();
        if (!Ready)
        {
            errors.Add("The part trade is still starting.");
            return errors;
        }
        if (SiteOf(vehicle) != WorkshopSite)
            errors.Add("The vehicle must stand in the workshop at the base.");
        RefitBill bill = RefitBill.Of(vehicle, next);
        errors.AddRange(bill.Missing(Ledger, Player.AccountId, Workshop, id => PartCatalogue.Main.Find(id)?.displayName ?? id));
        if (errors.Count > 0)
            return errors;
        errors = vehicle.Refit(next, bill.Fitting(Ledger, Player.AccountId, Workshop));
        if (errors.Count == 0)
        {
            bill.Apply(Ledger, Player.AccountId, Workshop);
            if (bill.scrapped > 0)
                Notify($"{vehicle.name}: {ScrapText(bill.scrapped)}");
        }
        return errors;
    }

    /// <summary>The refit under way on this vehicle, or null.</summary>
    public AssemblyJob JobOf(Component vehicle)
    {
        if (!Ready || !vehicle.TryGetComponent(out SaveId id))
            return null;
        return Stock.Jobs.Find(j => j.vehicle == id.id);
    }

    /// <summary>
    /// Start refitting a vehicle standing in the workshop (stage 4.2). The vehicle keeps its parts
    /// and is locked (no driving, no cargo) until the work is done, after
    /// <see cref="AssemblyLabour.Seconds(VehicleDesign, VehicleDesign, PartCatalogue)"/>; the parts
    /// the new design adds leave the workshop's stock now. Returns why it was refused (nothing
    /// changes then); empty when the work has started.
    /// </summary>
    public List<string> StartAssembly(VehicleAssembly vehicle, VehicleDesign next, out AssemblyJob job) =>
        StartJob(vehicle, next, false, out job);

    /// <summary>Reserve matching replacements for all worn wheels, leaving the design alone.</summary>
    public List<string> StartRenewal(VehicleAssembly vehicle) =>
        StartJob(vehicle, vehicle.Design, true, out _);

    List<string> StartJob(VehicleAssembly vehicle, VehicleDesign next, bool renewal, out AssemblyJob job)
    {
        job = null;
        var errors = new List<string>();
        if (!Ready)
        {
            errors.Add("The part trade is still starting.");
            return errors;
        }
        if (!vehicle.TryGetComponent(out SaveId id) || string.IsNullOrEmpty(id.id))
        {
            errors.Add("Only the company's own vehicles are refitted here.");
            return errors;
        }
        if (SiteOf(vehicle) != WorkshopSite)
            errors.Add("The vehicle must stand in the workshop at the base.");
        errors.AddRange(vehicle.CheckRefit(next, driverLeaves: true));
        PartCatalogue catalogue = PartCatalogue.Main;
        List<int> wheels = renewal ? vehicle.WornWheels() : new List<int>();
        double seconds = renewal ? AssemblyLabour.RenewalSeconds(vehicle.Design, wheels, catalogue)
                                 : AssemblyLabour.Seconds(vehicle.Design, next, catalogue);
        if (seconds == 0)
            errors.Add(renewal ? "No wheels need renewal." : "The design is the same as the vehicle's.");
        RefitBill bill = renewal ? RefitBill.Renewal(vehicle.Design, wheels) : RefitBill.Of(vehicle.Design, next);
        errors.AddRange(bill.Missing(Ledger, Player.AccountId, Workshop, p => catalogue.Find(p)?.displayName ?? p));
        if (errors.Count > 0)
            return errors;

        double now = SimulationLoop.Instance != null ? SimulationLoop.Instance.Clock.Time : 0;
        job = new AssemblyJob
        {
            id = Stock.NextJobId(), vehicle = id.id, from = vehicle.Design, to = next,
            start = now, end = now + seconds, renew = wheels,
        };
        foreach (var (part, count) in bill.needed)
            Ledger.Move(part, Player.AccountId, Workshop, job.Reserved, count);
        Stock.Jobs.Add(job);
        vehicle.Busy = BusyText(job);
        if (vehicle.TryGetComponent(out DriveStation station) && station.Operated)
            station.Release();
        SimulationLoop.Instance?.Clock.Schedule(EventName(job), job.end);
        return errors;
    }

    /// <summary>Stop the work: the vehicle keeps its old parts and the parts taken for it go back to the workshop.</summary>
    public void CancelAssembly(AssemblyJob job)
    {
        if (!Stock.Jobs.Remove(job))
            return;
        waiting.Remove(job.id);
        Ledger.MoveAll(Player.AccountId, job.Reserved, Workshop);
        if (Event(job) is ClockEvent e)
            SimulationLoop.Instance.Clock.Cancel(e);
        VehicleAssembly vehicle = VehicleOf(job);
        if (vehicle != null)
            vehicle.Busy = null;
    }

    static string EventName(AssemblyJob job) => $"{job.Work} done ({job.id})";

    static string BusyText(AssemblyJob job) =>
        $"{job.Work} under way until {NBodySimulation.FormatTime(job.end)}";

    static string ScrapText(int count) => $"{count} worn wheel{(count == 1 ? "" : "s")} scrapped";

    static ClockEvent Event(AssemblyJob job)
    {
        if (SimulationLoop.Instance == null)
            return null;
        string name = EventName(job);
        foreach (ClockEvent e in SimulationLoop.Instance.Clock.Scheduled)
            if (e.Name == name)
                return e;
        return null;
    }

    static VehicleAssembly VehicleOf(AssemblyJob job)
    {
        SaveId entity = SaveId.Find(job.vehicle);
        return entity != null ? entity.GetComponent<VehicleAssembly>() : null;
    }

    // Cargo and refits are handled between steps, so not from a step callback.
    void LateUpdate()
    {
        if (!Ready)
            return;
        Unpack();
        FinishAssemblies();
    }

    /// <summary>Jobs whose time has come change their vehicles and give back the parts taken off.</summary>
    void FinishAssemblies()
    {
        SimulationLoop loop = SimulationLoop.Instance;
        // No copy of the list on the frames without work.
        if (loop == null || loop.Stepping || Stock.Jobs.Count == 0)
            return;
        foreach (AssemblyJob job in Stock.Jobs.ToArray())
        {
            // As the job's clock event: it stops fast-forward, and the work must be done by then.
            if (!loop.Clock.IsDue(job.end))
                continue;
            VehicleAssembly vehicle = VehicleOf(job);
            if (vehicle == null || !vehicle.Design.SameParts(job.from))
            {
                CancelAssembly(job);
                Notify($"{job.Work} stopped: the vehicle is gone or changed; its parts are back in the workshop");
                continue;
            }
            vehicle.Busy = null;
            // Count scrap at removal, before the refit rebuilds the wheels.
            RefitBill bill = job.IsRenewal ? RefitBill.Renewal(job.from, job.renew) : RefitBill.Of(vehicle, job.to);
            if (bill.Missing(Ledger, Player.AccountId, job.Reserved, p => p).Count > 0)
            {
                CancelAssembly(job);
                Notify($"{vehicle.name}: {job.Work} stopped: the parts taken for it are not all there");
                continue;
            }
            // The wheels fitted are the parts reserved for the job, used ones with their wear.
            Func<string, float> fit = bill.Fitting(Ledger, Player.AccountId, job.Reserved);
            List<string> errors = job.IsRenewal ? vehicle.RenewWheels(job.renew, fit) : vehicle.Refit(job.to, fit);
            if (errors.Count > 0)
            {
                // A vehicle pushed out of place waits; the parts stay taken.
                vehicle.Busy = BusyText(job);
                if (!waiting.Contains(job.id))
                {
                    waiting.Add(job.id);
                    Notify($"{vehicle.name}: {job.Work} waits: {string.Join(" ", errors)}");
                }
                continue;
            }
            waiting.Remove(job.id);
            Stock.Jobs.Remove(job);
            bill.Apply(Ledger, Player.AccountId, job.Reserved, Workshop);
            if (!job.IsRenewal && vehicle.TryGetComponent(out Rigidbody body))
                surface.Director.SetRadius(body, PlayerFleet.TrackRadius(vehicle));
            string scrap = bill.scrapped > 0 ? $" · {ScrapText(bill.scrapped)}" : "";
            Notify($"{vehicle.name}: {job.Work} done{scrap}");
        }
    }

    readonly HashSet<string> waiting = new();

    /// <summary>Crates of parts standing in the workshop go into its stock.</summary>
    void Unpack()
    {
        List<Cargo> unpacked = null;
        foreach (Cargo cargo in Cargo.All)
        {
            if (cargo.Standing == null || cargo.Standing.Anchor.body != surface.Body)
                continue;
            if (SiteAt(cargo.Standing.Anchor.bodyPosition) != WorkshopSite)
                continue;
            StockLocation crate = StockLocation.InCargo(cargo.Data.id);
            if (Ledger.Places(Player.AccountId).Contains(crate))
                (unpacked ??= new List<Cargo>()).Add(cargo);
        }
        if (unpacked == null)
            return;
        foreach (Cargo cargo in unpacked)
        {
            int parts = Ledger.MoveAll(Player.AccountId, StockLocation.InCargo(cargo.Data.id), Workshop);
            cargo.Remove();
            Notify($"{parts} part{(parts == 1 ? "" : "s")} unpacked into the workshop");
        }
    }

    /// <summary>Whether this cargo is a crate holding the player's parts.</summary>
    public bool IsPartsCrate(string cargoId) =>
        Ready && Ledger.Places(Player.AccountId).Contains(StockLocation.InCargo(cargoId));

    /// <summary>
    /// A crate of the player's parts brought back by a recovery: its parts wait at the supplier's
    /// depot again, still the player's, used ones with their wear. The caller takes the crate out
    /// of the game. False if the cargo holds none of the player's parts.
    /// </summary>
    public bool ReturnCrate(string cargoId)
    {
        if (!IsPartsCrate(cargoId))
            return false;
        StockLocation crate = StockLocation.InCargo(cargoId);
        int parts = Ledger.MoveAll(Player.AccountId, crate, Depot);
        Notify($"{parts} part{(parts == 1 ? "" : "s")} back at the supplier's depot");
        return true;
    }

    /// <summary>Tell the player through the time panel.</summary>
    public static void Notify(string text)
    {
        var ui = FindAnyObjectByType<UIToolkitProcessor>();
        if (ui != null)
            ui.TimeControl?.Notify(text);
    }

    static Vector3D ToVector(double3 v) => new(v.x, v.y, v.z);

    /// <summary>
    /// A sintered pad, a store and a tall sign post at the depot, drawn with baked props where
    /// the library has them. Only the store collides; no rock lies on the pad.
    /// </summary>
    void BuildDepot(double3 depot)
    {
        var root = new GameObject("Supplier Depot").transform;
        var anchor = root.gameObject.AddComponent<SurfaceAnchor>();
        anchor.body = surface.Body;
        anchor.bodyPosition = depotCentre;
        anchor.bodyRotation = Quaternion.FromToRotation(Vector3.up, ToVector(depot).ToVector3());
        Quaternion toLocal = Quaternion.Inverse(anchor.bodyRotation);
        // The pad's corners, as far as its lamps, and the store's footprint stay clear.
        RockClearing.Add(root.gameObject, surface.Body, depotCentre, depotRadius - 1);

        Material structure = fleet.structureMaterial, paint = PartCatalogue.Main.cargoMaterial;
        Vector3 centre = Foot(0, 0), shed = Foot(-depotRadius + 4, 0), sign = Foot(0, depotRadius - 2);
        // The store's door (+x) and the sign's faces (z) turn to the pad.
        Quaternion shedTurn = Facing(centre - shed) * Quaternion.Euler(0, -90, 0), signTurn = Facing(centre - sign);
        // The ground is not level: the pad and the store reach well below it.
        Vector3 pad = centre - 0.45f * Vector3.up, store = shed + 1f * Vector3.up;
        GameObject storeBox = Piece("Shed", store, shedTurn, new Vector3(4, 4, 6), structure, PrimitiveType.Cube, true);
        if (PropLibrary.Has("DepotShed") && PropLibrary.Has("DepotPad") && PropLibrary.Has("DepotSign"))
        {
            PropLibrary.Place(root, "DepotPad", pad, shedTurn, Vector3.one);
            PropLibrary.Place(root, "DepotShed", store, shedTurn, Vector3.one);
            PropLibrary.Place(root, "DepotSign", sign, signTurn, Vector3.one);
            PropLibrary.Unrender(storeBox);
        }
        else
        {
            Piece("Pad", pad, Quaternion.identity, new Vector3(10, 1, 10), structure, PrimitiveType.Cube, false);
            Piece("Roof Stripe", shed + 3.02f * Vector3.up, shedTurn, new Vector3(4.05f, 0.1f, 6.05f), paint, PrimitiveType.Cube, false);
            Piece("Sign Post", sign + 4f * Vector3.up, signTurn, new Vector3(0.15f, 4f, 0.15f), paint, PrimitiveType.Cylinder, false);
            Piece("Sign", sign + 7.5f * Vector3.up, signTurn, new Vector3(1.6f, 0.8f, 0.08f), paint, PrimitiveType.Cube, false);
        }
        anchor.Place();

        Vector3 Foot(double east, double north) =>
            toLocal * (ToVector(surface.Ground(SurfaceSite.Offset(surface, depot, east, north))) - depotCentre).ToVector3();

        static Quaternion Facing(Vector3 direction) =>
            Quaternion.LookRotation(Vector3.ProjectOnPlane(direction, Vector3.up), Vector3.up);

        GameObject Piece(string part, Vector3 position, Quaternion rotation, Vector3 scale, Material material, PrimitiveType type, bool solid)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = part;
            if (!solid)
                DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(root, false);
            go.transform.SetLocalPositionAndRotation(position, rotation);
            go.transform.localScale = scale;
            if (material != null)
                go.GetComponent<Renderer>().sharedMaterial = material;
            return go;
        }
    }
}

/// <summary>
/// Whether a loose part can be carried home (stage 4.1): crated on its own, it must stand in a
/// cargo space of the vehicle, as <see cref="VehicleAssembly.TryPlaceCargo(Vector3, out Vector3)"/>
/// places cargo on an empty vehicle. Pure C#, from the design alone.
/// </summary>
public static class PartCarrying
{
    /// <summary>Whether cargo of this size can be secured on an empty vehicle of this design.</summary>
    public static bool Fits(Vector3 size, VehicleDesign design, PartCatalogue catalogue)
    {
        foreach (PlacedPart p in design.parts)
        {
            PartDefinition d = catalogue.Find(p.part);
            if (d == null || d.cargoSpace.size == Vector3.zero)
                continue;
            Bounds space = p.ToVehicle(d.cargoSpace);
            var box = new Bounds(new Vector3(space.center.x, space.min.y + 0.5f * size.y, space.center.z), size);
            if (Vector3.Min(space.size, size) == size && IsFree(box, p, design, catalogue))
                return true;
        }
        return false;
    }

    /// <summary>Whether one of this part, in its crate, can be secured on an empty vehicle of this design.</summary>
    public static bool Fits(PartDefinition part, VehicleDesign design, PartCatalogue catalogue) =>
        Fits(PartPacking.Crate(new[] { (part, 1) }).size, design, catalogue);

    /// <summary>True if there are vehicles and none of them can carry the part: it would wait at the depot.</summary>
    public static bool TooLarge(PartDefinition part, IReadOnlyList<VehicleDesign> designs, PartCatalogue catalogue)
    {
        for (int i = 0; i < designs.Count; i++)
            if (Fits(part, designs[i], catalogue))
                return false;
        return designs.Count > 0;
    }

    static bool IsFree(Bounds box, PlacedPart under, VehicleDesign design, PartCatalogue catalogue)
    {
        foreach (PlacedPart p in design.parts)
        {
            if (p.Equals(under))
                continue;
            PartDefinition d = catalogue.Find(p.part);
            if (d == null)
                continue;
            if (d.clearance.size != Vector3.zero && Overlaps(p.ToVehicle(d.clearance)))
                return false;
            foreach (PartShape s in d.Shapes)
                if (s.collider && Overlaps(p.ToVehicle(s.Bounds)))
                    return false;
        }
        return true;

        bool Overlaps(Bounds other)
        {
            Vector3 depth = Vector3.Min(box.max, other.max) - Vector3.Max(box.min, other.min);
            return Mathf.Min(depth.x, depth.y, depth.z) > 1e-3f;
        }
    }
}
