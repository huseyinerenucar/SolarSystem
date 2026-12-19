using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The parts panel (stage 4.1), shown with P: the depot's offers with a buy button each (usable in
/// UI mode), the balance, and where the company's loose parts are: at the depot, in a crate on the
/// way, or in the workshop. An offer that none of the company's vehicles could carry home is
/// marked, and the way to the depot and to the workshop is given as a distance and a turn.
/// </summary>
public class PartsView
{
    readonly VisualElement panel, offerList;
    readonly Label title, holdings, hint;
    readonly List<(PartOffer offer, Label label, Button buy)> rows = new();
    // The offers no vehicle can carry, worked out again when the vehicles' designs change.
    readonly List<bool> tooLarge = new();
    readonly List<VehicleDesign> designs = new(), measured = new();
    PartTrade shownTrade;
    PartMarket shownMarket;

    public bool Shown { get; set; }

    public PartsView(VisualElement root)
    {
        panel = Find<VisualElement>(root, "Parts_Panel");
        offerList = Find<VisualElement>(root, "PartsOffers_List");
        title = Find<Label>(root, "PartsTitle_Label");
        holdings = Find<Label>(root, "PartsHoldings_Label");
        hint = Find<Label>(root, "PartsHint_Label");
        panel.style.display = DisplayStyle.None;
    }

    static T Find<T>(VisualElement root, string name) where T : VisualElement =>
        root.Q<T>(name) ?? throw new InvalidOperationException($"UI document has no {typeof(T).Name} '{name}'.");

    /// <summary>Show the trade's state, or nothing; call every frame.</summary>
    public void Refresh(PartTrade trade, bool uiMode)
    {
        bool shown = Shown && trade != null && trade.Ready;
        panel.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
        if (!shown)
            return;
        // A load makes a new stock with new offers: rows of the old ones could not buy.
        if (trade != shownTrade || trade.Market != shownMarket)
            Build(trade);

        PartCatalogue catalogue = PartCatalogue.Main;
        Set(title, $"{trade.supplierName} depot · Balance {PartTrade.Amount(trade.Player.Balance)}");
        Measure(catalogue);
        for (int i = 0; i < rows.Count; i++)
        {
            var (offer, label, buy) = rows[i];
            Set(label, $"{catalogue.Get(offer.part).displayName} · {PartTrade.Amount(offer.price)} · {(offer.quantity > 0 ? $"{offer.quantity} left" : "sold out")}{(tooLarge[i] ? TooLargeNote : "")}");
            string refused = trade.Market.CheckBuy(trade.Player, offer, 1);
            buy.SetEnabled(uiMode && refused == null);
            buy.tooltip = refused ?? "";
        }
        DriveStation station = PlayerDriver.Instance != null ? PlayerDriver.Instance.Station : null;
        Camera view = station == null ? Camera.main : null;
        Set(holdings, $"{Directions(trade, station != null ? station.transform : view != null ? view.transform : null)}{Holdings(trade)}");
        Set(hint, uiMode ? "P closes · Buy pays now; parts wait at the depot until carried" : "Esc for the mouse to buy · P closes");
    }

    /// <summary>Added to an offer that would wait at the depot: the player may still buy it for a larger vehicle.</summary>
    public const string TooLargeNote = " · too large for your vehicles";

    /// <summary>Mark the offers that fit the empty cargo space of none of the company's vehicles.</summary>
    void Measure(PartCatalogue catalogue)
    {
        designs.Clear();
        IReadOnlyList<DriveStation> stations = DriveStation.All;
        for (int i = 0; i < stations.Count; i++)
            if (stations[i].TryGetComponent(out VehicleAssembly vehicle) && vehicle.Design != null)
                designs.Add(vehicle.Design);
        bool same = tooLarge.Count == rows.Count && designs.Count == measured.Count;
        for (int i = 0; same && i < designs.Count; i++)
            same = ReferenceEquals(designs[i], measured[i]);
        if (same)
            return;
        measured.Clear();
        measured.AddRange(designs);
        tooLarge.Clear();
        foreach (var (offer, _, _) in rows)
            tooLarge.Add(PartCarrying.TooLarge(catalogue.Get(offer.part), measured, catalogue));
    }

    /// <summary>
    /// "Depot · 2.2 km · 35° left" and the same for the workshop, a line each, seen from the
    /// vehicle the player operates or else from the camera; empty without either.
    /// </summary>
    public static string Directions(PartTrade trade, Transform from)
    {
        if (from == null)
            return "";
        return $"Depot{Where(trade.Body, trade.DepotCentre, from)}\nWorkshop{Where(trade.Body, trade.WorkshopCentre, from)}\n";
    }

    /// <summary>" · 340 m · 35° left": the distance and the turn towards a point in body axes, as the contract panel gives them.</summary>
    static string Where(CelestialBody body, Vector3D point, Transform from)
    {
        Vector3D here = BodyAxes.FromScene(body, from.gameObject.scene, from.position);
        double distance = (point - here).magnitude;
        string text = distance < 1000 ? $" · {distance:F0} m" : distance < 100000 ? $" · {distance / 1000:F1} km" : $" · {distance / 1000:F0} km";
        // From far away left and right mean nothing.
        if (distance > 50000)
            return text;

        Quaternion toScene = BodyAxes.ToSceneRotation(body, from.gameObject.scene);
        Vector3 up = toScene * here.normalized.ToVector3();
        Vector3 to = Vector3.ProjectOnPlane(toScene * (point - here).ToVector3(), up);
        Vector3 ahead = Vector3.ProjectOnPlane(from.forward, up);
        if (to.sqrMagnitude < 1e-4f || ahead.sqrMagnitude < 1e-4f)
            return text;
        int turn = Mathf.RoundToInt(Vector3.SignedAngle(ahead, to, up));
        return text + (Mathf.Abs(turn) < 3 ? " · ahead" : turn > 0 ? $" · {turn}° right" : $" · {-turn}° left");
    }

    void Build(PartTrade trade)
    {
        shownTrade = trade;
        shownMarket = trade.Market;
        offerList.Clear();
        rows.Clear();
        tooLarge.Clear();
        foreach (PartOffer offer in trade.Market.Offers)
        {
            if (offer.seller != trade.Supplier.AccountId)
                continue;
            var row = new VisualElement();
            row.AddToClassList("parts-row");
            var label = new Label { pickingMode = PickingMode.Ignore };
            label.AddToClassList("time-status");
            label.AddToClassList("drive-status");
            label.AddToClassList("parts-offer");
            var buy = new Button { text = "Buy", focusable = false };
            buy.AddToClassList("parts-buy");
            PartOffer bought = offer;
            buy.clicked += () => PartTrade.Notify(trade.Buy(bought));
            row.Add(label);
            row.Add(buy);
            offerList.Add(row);
            rows.Add((offer, label, buy));
        }
    }

    /// <summary>"At the depot: 2 × Wheel" and so on, one line per place; the installed parts are not listed.</summary>
    public static string Holdings(PartTrade trade)
    {
        PartCatalogue catalogue = PartCatalogue.Main;
        string owner = trade.Player.AccountId;
        var text = new StringBuilder();
        foreach (StockLocation place in trade.Ledger.Places(owner))
        {
            var names = new List<string>();
            foreach (var (part, count) in trade.Ledger.At(place, owner))
            {
                string name = catalogue.Find(part)?.displayName ?? part;
                IReadOnlyList<PartLedger.UsedPart> used = trade.Ledger.Used(part, owner, place);
                string worn = "";
                if (used.Count > 0)
                {
                    var wear = new List<string>();
                    foreach (PartLedger.UsedPart u in used)
                        wear.Add($"{Mathf.FloorToInt(u.wear * 100)}%");
                    worn = $" (used: {string.Join(", ", wear)} worn)";
                }
                names.Add((count == 1 ? name : $"{count} × {name}") + worn);
            }
            if (text.Length > 0)
                text.Append('\n');
            text.Append(PlaceName(trade, place)).Append(": ").Append(string.Join(", ", names));
        }
        return text.Length > 0 ? text.ToString() : "No loose parts";
    }

    static string PlaceName(PartTrade trade, StockLocation place)
    {
        if (place.kind == StockLocation.Kind.Cargo)
            return "In a crate on the way";
        return place.id == PartTrade.WorkshopSite ? "In the workshop" : place.id == PartTrade.DepotSite ? "At the depot" : place.id;
    }

    static void Set(Label label, string text)
    {
        if (label.text != text)
            label.text = text;
    }
}
