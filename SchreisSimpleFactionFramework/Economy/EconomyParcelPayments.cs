using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

// Funds are reserved before the independently persisted parcel action. Its completion marker
// decides whether the reservation is finalized or returned; uncertain evidence keeps it locked.
public sealed class EconomyParcelPayment
{
    [System.Text.Json.Serialization.JsonRequired] public string Id { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string LedgerId { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string Actor { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string ParcelId { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string Kind { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string RecipientOwner { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public CurrencyCost Cost { get; set; } = new();
    [System.Text.Json.Serialization.JsonRequired] public string State { get; set; } = "pending";
    [System.Text.Json.Serialization.JsonRequired] public List<EconomyCurrency> Before { get; set; } = new();
}

public sealed partial class EconomyService
{
    internal string ParcelPaymentSource(Caller caller, string reference, CurrencyCost? cost)
    {
        var source = Resolve(caller, reference, EconomyRight.Pay);
        if (cost == null) throw new InvalidOperationException("This operation has no currency charge; omit the ledger payment option.");
        var trial = Copy(source); TakeValue(trial, cost.CurrencyId, cost.BaseUnits);
        return source.Id;
    }

    internal string ParcelSourceDescription(Caller caller, string id)
    {
        var source = Resolve(caller, id, EconomyRight.Pay);
        string owner = source.OwnerKind == "faction" ? "faction: " + Faction(source.OwnerId).Name
            : PlayerDisplayName.OwnerLabel(api, source.OwnerKind, source.OwnerId);
        return $"ledger {source.Id} ({owner})";
    }

    internal EconomyWorldData PrepareParcelFee(Caller caller, ConditionalFee fee, string id, string recipientOwner)
    {
        if (fee.LedgerId is { } source) ParcelPaymentSource(caller, source, fee.Costs.Single());
        var next = Data();
        if (fee.LedgerId is { } ledger)
            StageParcelReservation(next, caller, ledger, fee.Costs.Single(), id, fee.ReferenceId, fee.Kind, recipientOwner);
        return next;
    }

    private EconomyParcelPayment StageParcelReservation(EconomyWorldData next, Caller caller, string sourceId, CurrencyCost cost,
        string id, string parcelId, string kind, string recipientOwner)
    {
        var source = next.Ledgers.Single(l => l.Id == sourceId);
        if (next.ParcelPayments.Any(p => p.Id == id)) throw new InvalidOperationException("Parcel payment already exists; it was not repeated.");
        var intent = new EconomyParcelPayment { Id = id, LedgerId = sourceId, Actor = Actor(caller), ParcelId = parcelId,
            Kind = kind, RecipientOwner = recipientOwner, Cost = Copy(cost), Before = Copy(source.Currencies) };
        TakeValue(source, cost.CurrencyId, cost.BaseUnits); next.ParcelPayments.Add(intent);
        return intent;
    }

    internal void OpenSale(Caller caller, CurrencyCredit credit, string? source, string parcelRecipient)
    {
        Ready();
        if (source != null) ParcelPaymentSource(caller, source, new CurrencyCost { CurrencyId = credit.CurrencyTag, BaseUnits = credit.BaseUnits });
        var next = Data();
        var reservation = source == null ? null : StageParcelReservation(next, caller, source,
            new CurrencyCost { CurrencyId = credit.CurrencyTag, BaseUnits = credit.BaseUnits }, credit.Id, credit.ParcelId, "parcelsale", parcelRecipient);
        Require(transactions.OpenSale(next, credit, reservation));
    }

    internal EconomyTransaction? FindSale(string id)
        => factions.TransactionEvidenceSnapshot(id) is { ParcelSale: not null } sale ? sale : null;

    internal void RecoverSale(string id, ParcelService parcels)
    {
        Ready();
        try { transactions.ReconcileSale(id, parcels, ValidateLoadedHoldings); }
        catch (Exception ex)
        {
            RecordSaleFailure(id, ex.Message);
            throw;
        }
    }

    internal void RecordSaleFailure(string id, string message)
    {
        try { transactions.RecordConditionalFailure(id, message); }
        catch (Exception ex) { api.Logger.Warning("[FactionFramework] Sale outcome update pending: " + ex.Message); }
    }

    internal void CreditParcelSeller(CurrencyCredit credit)
    {
        Ready();
        transactions.DeliverSale(credit, next => ApplyParcelSellerCredit(next, credit));
    }

    private EconomyLedger ApplyParcelSellerCredit(EconomyWorldData next, CurrencyCredit credit)
    {
        EconomyLedger target;
        if (credit.RecipientKind == "player") target = Personal(next, credit.RecipientUid);
        else
        {
            var faction = Faction(credit.RecipientUid);
            if (faction.RemovalPending || faction.OwnershipTransition != null) throw new RecoveryRequiredException("Seller faction is unavailable for proceeds.");
            target = next.Ledgers.FirstOrDefault(l => l.OwnerKind == "faction" && l.OwnerId == faction.Id) ?? new EconomyLedger { OwnerKind = "faction", OwnerId = faction.Id };
            if (!next.Ledgers.Any(l => l.Id == target.Id)) next.Ledgers.Add(target);
            Movable(target);
        }
        GiveValue(target, credit.CurrencyTag, credit.BaseUnits);
        return target;
    }
}

public sealed class ParcelPaymentService
{
    internal PreviewStore<LegacyParcelPurchaseQuote> BuyPreviews { get; } = new(q => q.Expires, q => q.Id, q => q.Buyer);
    private readonly CurrencyService currency;
    private readonly ParcelService parcels;
    private readonly EconomyService? economy;
    private readonly HashSet<string> running = new();
    public ParcelPaymentService(CurrencyService currency, ParcelService parcels, EconomyService? economy = null)
    { this.currency = currency; this.parcels = parcels; this.economy = economy ?? currency.TransactionEconomy; }

    // Trailing options keep recipient ownership separate from the source of payment.
    internal static (string[] Arguments, string? Source) Options(string[] args)
    {
        if (args.Length >= 2 && args[^2] == "ledger") return (args[..^2], args[^1]);
        if (args.Length >= 2 && args[^1] == "inventory") return (args[..^1], null);
        return (args, null);
    }
    internal string? Source(Caller caller, string? reference, CurrencyCost? cost)
        => reference == null ? null : (economy ?? throw new InvalidOperationException("Ledger payment service unavailable.")).ParcelPaymentSource(caller, reference, cost);
    internal string Describe(Caller caller, string? source) => source == null ? "carried inventory" : economy!.ParcelSourceDescription(caller, source);
    internal FactionOperationResult? RecordedFee(string id, string actor, string kind) => economy?.RecordedFee(id, actor, kind);
    internal FactionOperationResult? RecordedSale(string id, string buyer)
    {
        if (economy == null) return null;
        var sale = economy.FindSale(id);
        if (sale?.Actor != buyer) return null;
        return sale.State switch
        {
            TransactionState.Posted => FactionOperationResult.Success("Seller ledger credited. Transaction: " + id),
            TransactionState.Held => FactionOperationResult.Success("Ownership transferred. Seller proceeds held for delivery. Transaction: " + id),
            TransactionState.Rejected => FactionOperationResult.Error(sale.Outcome + " Transaction: " + id),
            _ => FactionOperationResult.RecoveryRequired("Sale pending reconciliation. Transaction: " + id)
        };
    }
    internal FactionOperationResult Execute(Caller caller, string? source, string id, string kind, string parcelId, CurrencyCost? cost,
        CurrencyInventoryPlan plan, Func<FactionOperationResult> transfer, CurrencyCredit? credit = null, string recipientOwner = "unchanged")
    {
        if (!running.Add(id)) return FactionOperationResult.Error("This parcel payment is already running.");
        try
        {
            if (kind == "parcelsale")
            {
                if (economy == null) return FactionOperationResult.RecoveryRequired("Sale transaction service unavailable.");
                string buyer = caller.Player!.PlayerUID;
                if (credit == null || credit.Id != id || credit.ParcelId != parcelId || credit.BuyerUid != buyer
                    || credit.CurrencyTag != cost?.CurrencyId || credit.BaseUnits != cost.BaseUnits)
                    return FactionOperationResult.Error("Sale terms and payment request disagree.");
                var prior = RecordedSale(id, buyer);
                if (prior != null) return prior;
                currency.Journal.EnsureReady(caller.Player!);
                economy.OpenSale(caller, credit, source, recipientOwner);
                var sale = currency.Journal.Execute(id, kind, id, caller.Player!, null, cost, plan, transfer,
                    referenceId: parcelId, creditPlan: credit, paymentLedgerId: source, evidenceOnly: true);
                try { economy.RecoverSale(id, parcels); }
                catch (Exception ex)
                {
                    return sale.Succeeded ? FactionOperationResult.Success(sale.Message + "\nSale settlement awaits recovery: " + ex.Message)
                        : FactionOperationResult.RecoveryRequired(sale.Message + "\nSale funds await recovery: " + ex.Message);
                }
                return sale;
            }
            if (kind is "parcelpurchase" or "wilderness" or "expansion")
            {
                if (economy == null) return FactionOperationResult.RecoveryRequired("Fee transaction service unavailable.");
                var fee = new ConditionalFee(kind, parcelId, cost == null ? [] : [cost], source);
                var prior = economy.RecordedFee(id, caller.Player!.PlayerUID, kind, parcelId);
                if (prior != null) return prior;
                var prepared = economy.PrepareParcelFee(caller, fee, id, recipientOwner);
                return economy.ExecuteFee(caller.Player!, id, fee, $"Parcel {parcelId}; recipient {recipientOwner}.",
                    plan, transfer, prepared, parcels);
            }
            return FactionOperationResult.Error("Unknown parcel payment operation.");
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message); }
        finally { running.Remove(id); }
    }
    public FactionOperationResult Recover()
    {
        try
        {
            if (economy == null || !currency.Journal.IsAvailable) throw new RecoveryRequiredException("Payment recovery is unavailable.");
            var errors = new List<string>();
            var data = economy.Data();
            var sales = data.TransactionEvidence.Where(t => t.ParcelSale != null).ToDictionary(t => t.Id);
            foreach (var sale in sales.Values.Where(t => t.State == TransactionState.Pending && !running.Contains(t.Id)))
                try { economy.RecoverSale(sale.Id, parcels); } catch (Exception ex) { errors.Add(sale.Id + ": " + ex.Message); }
            errors.AddRange(economy.RecoverFees(parcels));
            return errors.Count == 0 ? FactionOperationResult.Success("Parcel payment reservations reconciled.") : FactionOperationResult.RecoveryRequired(string.Join("\n", errors));
        }
        catch (Exception ex) { return FactionOperationResult.RecoveryRequired(ex.Message); }
    }
}
