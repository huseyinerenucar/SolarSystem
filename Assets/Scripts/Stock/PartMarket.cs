using System;
using System.Collections.Generic;
using System.IO;

/// <summary>A company's money as the market sees it. <see cref="Company"/> is one.</summary>
public interface IAccount
{
    /// <summary>The company's entity id.</summary>
    string AccountId { get; }
    long Balance { get; }
    /// <summary>Pay out <paramref name="amount"/> for <paramref name="reference"/>. False, and nothing changes, if the balance is short or the reference was used.</summary>
    bool Spend(string reference, long amount, double time);
    /// <summary>Take in <paramref name="amount"/> for <paramref name="reference"/>. False, and nothing changes, if the reference was used.</summary>
    bool Pay(string reference, long amount, double time);
}

/// <summary>How a seller stands to a buyer. A hostile company does not sell (design §4, §6).</summary>
public enum Relation { Friendly, Neutral, Hostile }

/// <summary>Parts a company sells at one of its sites, at a unit price, while it has them.</summary>
[Serializable]
public class PartOffer
{
    public string seller, site, part;
    /// <summary>Whole currency units for one part.</summary>
    public long price;
    public int quantity;
}

/// <summary>
/// Buying parts (stage 4.1). An order can be placed from anywhere, over the network; the parts
/// become the buyer's at once and wait at the seller's site until somebody collects them.
/// Offers and relations are set up by the game; the quantities left and the order count are saved.
/// </summary>
public class PartMarket
{
    readonly List<PartOffer> offers = new();
    readonly Dictionary<(string, string), Relation> relations = new();
    int orders;

    public IReadOnlyList<PartOffer> Offers => offers;
    /// <summary>Orders placed so far; each order's payments carry its number.</summary>
    public int Orders => orders;

    public void AddOffer(PartOffer offer)
    {
        if (offer == null || string.IsNullOrEmpty(offer.seller) || string.IsNullOrEmpty(offer.site) || string.IsNullOrEmpty(offer.part))
            throw new ArgumentException("An offer needs a seller, a site and a part.");
        if (offer.price < 0 || offer.quantity < 0)
            throw new ArgumentException("An offer's price and quantity cannot be negative.");
        if (Find(offer.seller, offer.site, offer.part) != null)
            throw new ArgumentException($"'{offer.seller}' already offers '{offer.part}' at '{offer.site}'.");
        offers.Add(offer);
    }

    public PartOffer Find(string seller, string site, string part) =>
        offers.Find(o => o.seller == seller && o.site == site && o.part == part);

    /// <summary>Set how <paramref name="seller"/> stands to <paramref name="buyer"/>; neutral when never set.</summary>
    public void SetRelation(string seller, string buyer, Relation relation) => relations[(seller, buyer)] = relation;

    public Relation RelationOf(string seller, string buyer) =>
        relations.TryGetValue((seller, buyer), out Relation r) ? r : Relation.Neutral;

    /// <summary>Why <paramref name="buyer"/> cannot buy <paramref name="count"/> of the offer now; null if it can.</summary>
    public string CheckBuy(IAccount buyer, PartOffer offer, int count)
    {
        if (offer == null || !offers.Contains(offer))
            return "No such offer";
        if (count <= 0)
            return "Nothing to buy";
        if (buyer.AccountId == offer.seller)
            return "A company does not buy from itself";
        if (RelationOf(offer.seller, buyer.AccountId) == Relation.Hostile)
            return "The seller does not deal with this company";
        if (offer.quantity < count)
            return offer.quantity == 0 ? "Sold out" : $"Only {offer.quantity} left";
        if (Total(offer, count) > buyer.Balance)
            return "Not enough money";
        return null;
    }

    static long Total(PartOffer offer, int count) => checked(offer.price * count);

    /// <summary>
    /// Buy <paramref name="count"/> parts: the buyer pays, the seller is paid, and the parts are the
    /// buyer's at the seller's site in <paramref name="ledger"/>. Returns why it was refused (nothing
    /// changes then), or null when done.
    /// </summary>
    public string Buy(IAccount buyer, IAccount seller, PartOffer offer, int count, PartLedger ledger, double time)
    {
        string refused = CheckBuy(buyer, offer, count);
        if (refused != null)
            return refused;
        if (seller == null || seller.AccountId != offer.seller)
            throw new ArgumentException($"The seller's account must be '{offer.seller}'.", nameof(seller));
        string reference = $"order-{orders + 1}:{offer.part}x{count}";
        long total = Total(offer, count);
        if (!buyer.Spend(reference, total, time))
            return "The payment was refused";
        orders++;
        seller.Pay(reference, total, time);
        offer.quantity -= count;
        ledger.Add(offer.part, buyer.AccountId, StockLocation.Site(offer.site), count);
        return null;
    }

    /// <summary>The quantities left and the order count. The offers themselves are the game's and are not saved.</summary>
    public void Write(SaveWriter w)
    {
        w.Write(orders);
        w.Write(offers.Count);
        foreach (PartOffer o in offers)
        {
            w.Write(o.seller);
            w.Write(o.site);
            w.Write(o.part);
            w.Write(o.quantity);
        }
    }

    /// <summary>
    /// Read saved quantities into the offers set up now. An offer that is no longer made is
    /// skipped; a new one keeps its full quantity. Malformed data throws before anything changes.
    /// </summary>
    public void Read(SaveReader r)
    {
        int savedOrders = r.ReadInt();
        int count = r.ReadInt();
        if (savedOrders < 0 || count < 0)
            throw new InvalidDataException("Part market: negative counts.");
        var quantities = new List<(PartOffer, int)>();
        for (int i = 0; i < count; i++)
        {
            string seller = r.ReadString(), site = r.ReadString(), part = r.ReadString();
            int quantity = r.ReadInt();
            if (quantity < 0)
                throw new InvalidDataException($"Part market: offer {i} has {quantity} left.");
            PartOffer offer = seller != null && site != null && part != null ? Find(seller, site, part) : null;
            if (offer != null)
                quantities.Add((offer, quantity));
        }
        orders = savedOrders;
        foreach (var (offer, quantity) in quantities)
            offer.quantity = quantity;
    }
}
