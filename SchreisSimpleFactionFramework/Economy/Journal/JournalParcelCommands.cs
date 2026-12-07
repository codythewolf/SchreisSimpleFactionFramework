using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed class JournalParcelCommands : IDisposable
{
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly JournalRuntime runtime;
    private readonly System.Func<string, FactionRecord?> findFaction;
    private readonly ParcelCurrencyAccess currency;
    internal readonly ParcelPurchaseService Offers;
    internal readonly ParcelWildernessService Wilderness;
    internal readonly ParcelBoundaryService Boundaries;

    internal JournalParcelCommands(ICoreServerAPI api, ParcelService parcels, JournalRuntime runtime,
        System.Func<string, FactionRecord?> findFaction, ParcelCurrencyAccess currency)
    {
        this.api = api;
        this.parcels = parcels;
        this.runtime = runtime;
        this.findFaction = findFaction;
        this.currency = currency;
        Offers = new(api, parcels, findFaction, currency);
        Wilderness = new(api, parcels, currency, Offers, this);
        Boundaries = new(api, parcels, currency, this);
    }

    internal void Start()
    {
        foreach (var result in new[] { Wilderness.Load(), Boundaries.Load() })
            if (!result.Succeeded) api.Logger.Warning("[FactionFramework] " + result.Message);
        Wilderness.StartCommandSessions();
        Boundaries.StartCommandSessions();
        api.Event.PlayerDisconnect += Disconnect;
        if (parcels.Authority is { } authority)
        {
            authority.AcquisitionSelection = Wilderness.ReadTerritorySelection;
            authority.ExpansionSelection = Boundaries.ReadTerritorySelection;
        }
    }

    internal bool ReferencesCurrency(string tag) => Wilderness.IsCurrencyReferenced(tag) || Boundaries.IsCurrencyReferenced(tag);
    internal ParcelWildernessConfig LandPolicy(JournalLandKind kind) => kind == JournalLandKind.Wilderness
        ? Wilderness.Snapshot() : Boundaries.Snapshot();

    internal FactionOperationResult List(Caller caller, string[] args)
    {
        runtime.Read();
        return ParcelSaleService.List(parcels, currency, caller, args);
    }

    private string? Source(Caller caller, string? reference, CurrencyCost? cost)
    {
        if (reference == null) return null;
        Require(cost != null, "There is no currency charge; omit the ledger option.");
        return (JournalLedgerReference.Find(runtime.Read(), api, caller, findFaction, reference)
            ?? throw new InvalidOperationException("The funding ledger has no stored balance.")).Id;
    }

    internal FactionOperationResult Buy(Caller caller, string[] args, DateTimeOffset now)
    {
        var player = caller.Player ?? throw new InvalidOperationException("Purchases require a player.");
        runtime.Read();
        if (args is ["confirm", var token])
            return Format(runtime.Parcels!.Confirm(caller, token, now, order => order.Land == null));
        if (args is ["confirm", var name, var code])
            return Format(runtime.Parcels!.ConfirmBuy(caller, name, code, now));

        var options = ParcelPaymentService.Options(args);
        var values = options.Arguments;
        Require(values is [_] or [_, "faction", _],
            "Use /parcel buy <parcel> [faction <faction>] [inventory | ledger <ledger>], then follow the printed confirmation.");
        var parcel = parcels.Find(caller, values[0]);
        Party recipient = values.Length == 1 ? new(PartyKind.Player, player.PlayerUID)
            : new(PartyKind.Faction, (findFaction(values[2]) ?? throw new InvalidOperationException("Unknown faction name or ID.")).Id);
        var source = Source(caller, options.Source, parcel.SaleOffer?.Price ?? parcel.PurchaseOffer?.Cost);
        var quote = runtime.Parcels!.Preview(caller, parcel.Id, recipient, source, now);
        string kind = JournalParcelDomain.Kind(recipient);
        var taxes = parcels.PreviewTaxTransfer(parcel.Id, kind, recipient.Id);
        return FactionOperationResult.Success($"Purchase preview: '{parcel.Name}' (ID={parcel.Id}) | Area: {parcel.Area} square blocks\n"
            + RecipientDescription(recipient) + "\n" + Payment(quote)
            + (quote.Order.Unowned ? "\nConsumed fees go to the server." : "\nThe seller receives payment in their ledger. Existing parcel rights are cleared.")
            + "\n" + parcels.DescribeTaxTransfer(taxes) + ParcelBuyConfirmation.Prompt(parcel.Name, quote.Id));
    }

    internal (string Id, FactionOperationResult Result) PreviewLand(Caller caller, JournalLandKind kind, TerritoryLandSelection selection,
        string name, string? source, CurrencyCost? cost, string? authorityDescription, DateTimeOffset now)
    {
        runtime.Read();
        var quote = runtime.Parcels!.PreviewLand(caller, kind, selection, name, Source(caller, source, cost), now);
        var order = quote.Order;
        long area = selection.Plots.Sum(p => p.Area);
        bool expansion = kind == JournalLandKind.Expansion;
        string subject = expansion ? $"Expansion preview: '{name}' (ID={order.Parcel}) | Additional area: {area} square blocks"
            : $"Acquisition preview: '{name}' (ID={order.Parcel}) | Area: {area} square blocks";
        string rights = expansion ? "Ownership and applied rights stay in effect." : RecipientDescription(order.Recipient);
        return (quote.Id, FactionOperationResult.Success(subject + "\n" + rights + "\n" + Payment(quote)
            + "\nConsumed fees go to the server." + (authorityDescription == null ? "" : "\n" + authorityDescription)
            + ParcelBoundarySelection.ConfirmationPrompt(expansion ? "expand" : "claim", quote.Id)));
    }

    private string RecipientDescription(Party recipient)
    {
        string kind = JournalParcelDomain.Kind(recipient);
        string name = parcels.OwnerDescription(new() { OwnerKind = kind, OwnerId = recipient.Id });
        string access = parcels.DefaultPolicy(kind, recipient.Id)?.Name ?? "owner only";
        return $"Recipient: {name} | Access on acquisition: {access}";
    }

    private string Payment(JournalParcelQuote quote)
    {
        var order = quote.Order;
        string Value(long amount) => currency.FormatAmount(order.Currency, amount);
        string total = order.Amount == 0 ? "no currency charge" : Value(order.Amount) + " (equivalent: "
            + currency.FormatEquivalent(order.Currency, order.Amount) + ")";
        string source = order.Source == null ? "carried inventory" : DescribeLedger(order.Source);
        string items = order.Requirements is { IsEmpty: false } requirements
            ? "\nCarried item requirements: " + string.Join(", ", requirements.Select(r => $"{r.Quantity} x {r.Code} ({(r.Consume ? "consumed" : "kept")})")) : "";
        string carried = quote.CarriedPayment is { } payment
            ? $"\nDeduct value: {Value(payment.Paid)} | Change: {Value(payment.Change)}" : "";
        return $"Payment source: {source} | Price: {total}" + carried + items;
    }

    private string DescribeLedger(string id)
    {
        var owner = runtime.Read().Ledger(id)!.Owner;
        string label = owner.Kind switch
        {
            PartyKind.Player => PlayerDisplayName.Resolve(api, owner.Id) + " (personal)",
            PartyKind.Faction => (findFaction(owner.Id)?.Name ?? owner.Id) + " (faction)",
            _ => "server"
        };
        return $"ledger {id} | Ledger owner: {label}";
    }

    internal FactionOperationResult ConfirmLand(Caller caller, JournalLandKind kind, string selection, string token, DateTimeOffset now)
    {
        runtime.Read();
        return Format(runtime.Parcels!.Confirm(caller, token, now, order => order.Land?.Kind == kind && order.Land.Selection == selection));
    }

    internal FactionOperationResult? RecordedLand(Caller caller, JournalLandKind kind, string token)
    {
        runtime.Read();
        return runtime.Parcels!.Recorded(caller, token, kind) is { } recorded ? Format(recorded) : null;
    }

    internal void ForgetPreview(string? token)
    {
        if (token != null) runtime.Parcels!.ForgetPreview(token);
    }

    private static FactionOperationResult Format(JournalParcelResult result)
    {
        string reference = $"\nAlias: {RecordAlias.Format(RecordAlias.Transaction, result.Id)}. Transaction: {result.Id}.";
        return result.Status switch
        {
            JournalParcelStatus.Completed => FactionOperationResult.Success("Parcel transaction completed." + reference),
            JournalParcelStatus.Cancelled => FactionOperationResult.Error("Parcel transaction cancelled." + reference),
            JournalParcelStatus.Refunded => FactionOperationResult.Error("Parcel transaction did not complete. Funds were returned." + reference),
            _ => FactionOperationResult.RecoveryRequired("Parcel transaction is awaiting settlement or recovery." + reference
                + (result.Detail == null ? "" : "\n" + result.Detail))
        };
    }

    private void Disconnect(IServerPlayer player) => runtime.Parcels!.ForgetPreviews(player.PlayerUID);

    public void Dispose()
    {
        api.Event.PlayerDisconnect -= Disconnect;
        Wilderness.Dispose();
        Boundaries.Dispose();
        if (parcels.Authority is { } authority)
        {
            if (authority.AcquisitionSelection == Wilderness.ReadTerritorySelection) authority.AcquisitionSelection = null;
            if (authority.ExpansionSelection == Boundaries.ReadTerritorySelection) authority.ExpansionSelection = null;
        }
    }
}
