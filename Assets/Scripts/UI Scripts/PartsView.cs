using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The parts panel (stage 4.1), shown with P: the depot's offers with a buy button each (usable in
/// UI mode), the balance, and where the company's loose parts are: at the depot, in a crate on the
/// way, or in the workshop.
/// </summary>
public class PartsView
{
    readonly VisualElement panel, offerList;
    readonly Label title, holdings, hint;
    readonly List<(PartOffer offer, Label label, Button buy)> rows = new();
    PartTrade shownTrade;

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
        if (trade != shownTrade)
            Build(trade);

        PartCatalogue catalogue = PartCatalogue.Main;
        Set(title, $"{trade.supplierName} depot · Balance {PartTrade.Amount(trade.Player.Balance)}");
        foreach (var (offer, label, buy) in rows)
        {
            Set(label, $"{catalogue.Get(offer.part).displayName} · {PartTrade.Amount(offer.price)} · {(offer.quantity > 0 ? $"{offer.quantity} left" : "sold out")}");
            string refused = trade.Market.CheckBuy(trade.Player, offer, 1);
            buy.SetEnabled(uiMode && refused == null);
            buy.tooltip = refused ?? "";
        }
        Set(holdings, Holdings(trade));
        Set(hint, uiMode ? "P closes · Buy pays now; parts wait at the depot until carried" : "Esc for the mouse to buy · P closes");
    }

    void Build(PartTrade trade)
    {
        shownTrade = trade;
        offerList.Clear();
        rows.Clear();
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
                names.Add(count == 1 ? name : $"{count} × {name}");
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
