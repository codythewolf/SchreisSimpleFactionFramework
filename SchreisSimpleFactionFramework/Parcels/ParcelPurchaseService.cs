using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class ParcelPurchaseService
{
    private readonly ParcelPaymentService? payments;
    internal ParcelPaymentService Payments => payments ?? throw new InvalidOperationException("Legacy parcel payments are unavailable.");
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly System.Func<string, FactionRecord?> findFaction;
    private readonly CurrencyService? legacyCurrency;
    private CurrencyService LegacyCurrency => legacyCurrency ?? throw new InvalidOperationException("Legacy parcel payments are unavailable.");
    private readonly ParcelCurrencyAccess currency;
    private readonly ParcelTransferService transfers;
    private readonly Func<DateTimeOffset> now;
    public ParcelPurchaseService(ICoreServerAPI api, ParcelService parcels, FactionService factions, CurrencyService currency, Func<DateTimeOffset>? now = null, ParcelPaymentService? payments = null)
        : this(api, parcels, reference => factions.ReadEconomy().FactionSnapshot(reference), ParcelCurrencyAccess.From(currency), now)
    { legacyCurrency = currency; this.payments = payments ?? new(currency, parcels); }

    internal ParcelPurchaseService(ICoreServerAPI api, ParcelService parcels, System.Func<string, FactionRecord?> findFaction,
        ParcelCurrencyAccess currency, Func<DateTimeOffset>? now = null)
    {
        this.api = api; this.parcels = parcels; this.findFaction = findFaction; this.currency = currency;
        transfers = new(parcels); this.now = now ?? (() => DateTimeOffset.UtcNow);
    }
    private static long Number(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number > 0 && number <= CurrencyMath.MaxValue
        ? number : throw new InvalidOperationException("Use a positive whole-number amount.");
    private void ValidateOfferAssets(ParcelPurchaseOffer offer)
    {
        offer.Validate();
        if (offer.Cost != null) currency.RequireEnabled(offer.Cost.CurrencyId);
        foreach (var item in offer.Requirements)
            if (api.World.GetItem(new AssetLocation(item.ItemCode)) == null) throw new InvalidOperationException("Unknown requirement item: " + item.ItemCode);
    }
    public string DescribeOffer(ParcelRecord parcel)
    {
        var offer = parcel.PurchaseOffer;
        if (offer == null) return "No purchase offer configured.";
        string cost;
        try { cost = !offer.PriceConfigured ? "unset" : offer.Cost == null ? "no currency fee" : currency.FormatAmount(offer.Cost.CurrencyId, offer.Cost.BaseUnits)
            + " (equivalent: " + currency.FormatEquivalent(offer.Cost.CurrencyId, offer.Cost.BaseUnits) + ")"; }
        catch (Exception ex) { cost = "unavailable: " + ex.Message; }
        return $"Offer: {(offer.Enabled ? "enabled" : "disabled")} | Currency cost: {cost}\nItem requirements: "
            + (offer.Requirements.Count == 0 ? "none" : string.Join(", ", offer.Requirements.Select(r => $"{r.Quantity} x {r.ItemCode} ({(r.Consume ? "consumed" : "kept")})")))
            + "\nConsumed currency/items are server acquisition fees; no treasury or recipient account is credited.";
    }
    public FactionOperationResult Offer(Caller caller, string reference, string[] p)
    {
        try
        {
            var parcel = parcels.Find(caller, reference);
            if (p.Length == 1 && p[0] == "info") return FactionOperationResult.Success(DescribeOffer(parcel));
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only server administrators can configure unowned-parcel offers.");
            FactionOperationResult result = parcels.EditPurchaseOffer(parcel.Id, offer =>
            {
                switch (p.Length > 0 ? p[0] : "")
                {
                    case "price" when p.Length == 3:
                        currency.RequireEnabled(p[1]); offer.Cost = new() { CurrencyId = p[1], BaseUnits = Number(p[2]) }; offer.PriceConfigured = true; break;
                    case "free" when p.Length == 1: offer.Cost = null; offer.PriceConfigured = true; break;
                    case "enable" when p.Length == 2:
                        offer.Enabled = bool.Parse(p[1]); if (offer.Enabled) ValidateOfferAssets(offer); break;
                    case "requirement" when p.Length == 4:
                        if (p[3] is not ("consume" or "keep")) throw new InvalidOperationException("Requirement mode must be consume or keep.");
                        if (api.World.GetItem(new AssetLocation(p[1])) == null) throw new InvalidOperationException("Unknown item code.");
                        offer.Requirements.RemoveAll(r => r.ItemCode == p[1]);
                        offer.Requirements.Add(new() { ItemCode = p[1], Quantity = checked((int)Number(p[2])), Consume = p[3] == "consume" }); break;
                    case "removerequirement" when p.Length == 2:
                        if (offer.Requirements.RemoveAll(r => r.ItemCode == p[1]) == 0) throw new InvalidOperationException("No matching requirement."); break;
                    case "clear" when p.Length == 1: break;
                    default: throw new InvalidOperationException("Use /parcel offer <parcel> info; price <currencyTag> <baseUnits>; free; requirement <itemCode> <quantity> consume|keep; removerequirement <itemCode>; enable true|false; clear.");
                }
            }, p.Length == 1 && p[0] == "clear");
            if (result.Succeeded)
            {
                parcels.LogCommittedChange($"Parcel offer configured: parcel={parcel.Id}; actor={caller.Player?.PlayerUID ?? "server"}; operation={string.Join(" ", p)}.");
                return FactionOperationResult.Success(result.Message + "\n" + DescribeOffer(parcels.Find(parcel.Id)));
            }
            return result;
        }
        catch (Exception ex) { return FactionOperationResult.Error("Parcel offer unchanged: " + ex.Message); }
    }
    internal (string Kind, string Id, string Access) Recipient(Caller caller, string kind, string id)
    {
        var player = caller.Player ?? throw new InvalidOperationException("Purchases require a player inventory.");
        if (kind == "player")
        {
            if (id != player.PlayerUID) throw new InvalidOperationException("Personal purchases must be for yourself.");
            return (kind, id, id);
        }
        var faction = findFaction(id)
            ?? throw new InvalidOperationException("Unknown faction name or ID.");
        FactionAuthorization.RequireAvailable(faction);
        if (faction.LeaderUid != player.PlayerUID && !caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only the faction Leader or a server administrator can purchase for that faction.");
        return ("faction", faction.Id, faction.LeaderUid);
    }
    private (CurrencyInventoryPlan Plan, CurrencySelection? Selection) Prepare(IPlayer player, ParcelRecord parcel, bool ledger = false)
    {
        parcels.EnsurePurchaseReady();
        if (!LegacyCurrency.IsLoaded) throw new InvalidOperationException("Currency configuration unavailable.");
        if (parcel.OwnerKind != "unowned" || parcel.IsDraft || parcel.PurchaseOffer?.Enabled != true) throw new InvalidOperationException("This parcel has no enabled unowned-parcel purchase offer.");
        if (parcels.ProtectionStatus(parcel.Id).StartsWith("blocked:", StringComparison.Ordinal)) throw new InvalidOperationException("Native parcel protection requires administrator review.");
        ValidateOfferAssets(parcel.PurchaseOffer); LegacyCurrency.Journal.EnsureReady(player);
        var plan = new CurrencyInventoryPlan(api.World); plan.Include(player);
        foreach (var requirement in parcel.PurchaseOffer.Requirements)
        {
            bool Matches(ItemStack stack) => stack.Item?.Code.ToString() == requirement.ItemCode;
            if (requirement.Consume) plan.Deduct(player, Matches, requirement.Quantity);
            else plan.Reserve(player, Matches, requirement.Quantity);
        }
        var selection = ledger || parcel.PurchaseOffer.Cost == null ? null : LegacyCurrency.Prepare(plan, player, parcel.PurchaseOffer.Cost);
        return (plan, selection);
    }
    public FactionOperationResult Buy(Caller caller, string[] p)
    {
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Purchases require a player inventory.");
            var quotes = Payments.BuyPreviews;
            var utc = now();
            quotes.Prune(utc);
            if (p is ["confirm", _] or ["confirm", _, _])
            {
                var active = p.Length == 3 ? quotes.Find(q => q.Buyer == player.PlayerUID && !q.ListedSale) : null;
                string id = p.Length == 2 ? p[1] : ParcelBuyConfirmation.Match(p[1], p[2], active?.Name, active?.Id);
                if (!quotes.TryGetValue(id, out var quote) || quote.ListedSale)
                    return Payments.RecordedFee(id, player.PlayerUID, "parcelpurchase") ?? FactionOperationResult.Error("Purchase preview missing or expired.");
                if (!quotes.TryMatch(id, id, player.PlayerUID, utc, out quote)) throw new InvalidOperationException("Purchase preview belongs to another player.");
                quotes.Remove(id);
                var parcel = parcels.Find(quote.Parcel); var recipient = Recipient(caller, quote.Kind, quote.OwnerId);
                if (ParcelService.Fingerprint(parcel) != quote.Snapshot || LegacyCurrency.Fingerprint != quote.Catalogue
                    || recipient.Access != quote.Access || parcels.DefaultPolicyFingerprint(recipient.Kind, recipient.Id) != quote.Policy)
                    throw new InvalidOperationException("Offer, parcel, currency or recipient changed after preview. Request a new preview.");
                parcels.RequireTaxTransferDisclosure(parcel.Id, recipient.Kind, recipient.Id, quote.TaxStamp);
                Payments.Source(caller, quote.Source, parcel.PurchaseOffer!.Cost);
                var prepared = Prepare(player, parcel, quote.Source != null);
                ParcelBuyConfirmation.RequireSameTender(quote.Tender, prepared.Selection);
                var result = Payments.Execute(caller, quote.Source, id, "parcelpurchase", parcel.Id, parcel.PurchaseOffer!.Cost, prepared.Plan,
                    () => transfers.Execute(parcel.Id, quote.Snapshot, recipient.Kind, recipient.Id, recipient.Access, player.PlayerUID, quote.TaxStamp, id), recipientOwner: recipient.Kind+":"+recipient.Id);
                if (!result.Succeeded) return result;
                string fee = parcel.PurchaseOffer.Cost == null ? "no currency charge" : currency.FormatAmount(parcel.PurchaseOffer.Cost.CurrencyId, parcel.PurchaseOffer.Cost.BaseUnits);
                return FactionOperationResult.Success(result.Message + "\nServer acquisition fee: " + fee + ". Item requirements consumed/kept as previewed.\nTransaction: " + id);
            }
            var options = ParcelPaymentService.Options(p); p = options.Arguments;
            if (p.Length != 1 && !(p.Length == 3 && p[1] == "faction")) throw new InvalidOperationException("Use /parcel buy <parcel> [faction <factionNameOrId>] [inventory | ledger <ledger>], then follow the printed confirmation.");
            var target = p.Length == 1 ? Recipient(caller, "player", player.PlayerUID) : Recipient(caller, "faction", p[2]);
            var record = parcels.Find(caller, p[0]); var source = Payments.Source(caller, options.Source, record.PurchaseOffer?.Cost); var preview = Prepare(player, record, source != null);
            var taxes = parcels.PreviewTaxTransfer(record.Id, target.Kind, target.Id);
            quotes.RemoveWhere(q => q.Buyer == player.PlayerUID);
            string token = parcels.NewAliasedId(RecordAlias.ParcelBuy);
            quotes[token] = new(token, player.PlayerUID, false, record.Id, record.Name, ParcelService.Fingerprint(record), target.Kind, target.Id, target.Access,
                parcels.DefaultPolicyFingerprint(target.Kind, target.Id), LegacyCurrency.Fingerprint, taxes.Stamp, now().AddSeconds(60), source, preview.Selection);
            string payment = preview.Selection == null ? "" : "\nDeduct currency value: " + currency.FormatAmount(record.PurchaseOffer!.Cost!.CurrencyId, preview.Selection.Paid)
                + "; return change value: " + currency.FormatAmount(record.PurchaseOffer.Cost.CurrencyId, preview.Selection.Change) + ".";
            var defaultPolicy = parcels.DefaultPolicy(target.Kind, target.Id);
            string recipientName = parcels.OwnerDescription(new ParcelRecord { OwnerKind = target.Kind, OwnerId = target.Id });
            string access = defaultPolicy == null ? "owner only" : defaultPolicy.Name + " (ID=" + defaultPolicy.Id + ")";
            return FactionOperationResult.Success($"Purchase preview: '{record.Name}' (ID={record.Id})\nRecipient: {recipientName}\n"
                + "Payment source: " + Payments.Describe(caller, source) + "\n" + DescribeOffer(record) + payment + "\nAccess on acquisition: " + access + "."
                + "\n" + parcels.DescribeTaxTransfer(taxes)
                + ParcelBuyConfirmation.Prompt(record.Name, token));
        }
        catch (Exception ex) { return FactionOperationResult.Error("Parcel purchase rejected: " + ex.Message); }
    }
    public void Forget(string uid)
    { payments?.BuyPreviews.RemoveWhere(q => q.Buyer == uid && !q.ListedSale); }
}
