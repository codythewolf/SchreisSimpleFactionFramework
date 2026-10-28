using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
        return $"ledger {source.Id} ({source.OwnerKind}:{source.OwnerId})";
    }

    internal void ReserveParcelPayment(Caller caller, string sourceId, CurrencyCost cost, string id, string parcelId, string kind, string recipientOwner = "unchanged")
    {
        ParcelPaymentSource(caller, sourceId, cost);
        var next = Data(); var source = next.Ledgers.Single(l => l.Id == sourceId);
        if (next.ParcelPayments.Any(p => p.Id == id)) throw new InvalidOperationException("Parcel payment already exists; it was not repeated.");
        var intent = new EconomyParcelPayment { Id = id, LedgerId = sourceId, Actor = Actor(caller), ParcelId = parcelId,
            Kind = kind, RecipientOwner = recipientOwner, Cost = Copy(cost), Before = Copy(source.Currencies) };
        TakeValue(source, cost.CurrencyId, cost.BaseUnits); next.ParcelPayments.Add(intent);
        Require(Commit(next, "parcel-payment-reserved", intent.Actor, new[] { sourceId }, JsonSerializer.Serialize(new { id, parcelId, kind, cost, recipientOwner })));
    }

    internal void ResolveParcelPayment(string id, ParcelService parcels)
    {
        Ready();
        if (!currency.Journal.IsAvailable) throw new RecoveryRequiredException("Currency journal unavailable; parcel payment remains reserved.");
        var next = Data(); var intent = next.ParcelPayments.Single(p => p.Id == id);
        if (intent.State != "pending") return;
        bool completed = parcels.HasCompletedPurchaseTransaction(id);
        var journal = currency.Journal.Transactions.SingleOrDefault(t => t.Id == id);
        if (journal != null && (journal.Kind != intent.Kind || journal.ActionId != id || journal.PayerUid != intent.Actor
            || journal.ReferenceId != intent.ParcelId || journal.PaymentLedgerId != intent.LedgerId || JsonSerializer.Serialize(journal.Cost) != JsonSerializer.Serialize(intent.Cost)))
            throw new RecoveryRequiredException("Parcel payment and journal disagree: " + id);
        if (completed && (journal == null || journal.State == "rolledback")
            || !completed && journal != null && journal.State != "rolledback")
            throw new RecoveryRequiredException("Parcel payment outcome needs reconciliation: " + id);
        var ledger = next.Ledgers.Single(l => l.Id == intent.LedgerId);
        if (!completed) ledger.Currencies = Copy(intent.Before);
        ValidateLoadedHoldings(next);
        intent.Before.Clear(); intent.State = completed ? "complete" : "cancelled";
        Require(Commit(next, "parcel-payment-" + intent.State, intent.Actor, new[] { ledger.Id }, $"Payment {id}; parcel {intent.ParcelId}."));
    }

    internal void CreditParcelSeller(CurrencyCredit credit, string payoutId)
    {
        Ready();
        if (HasCommitted(payoutId))
        {
            var prior = Data().Transactions.Single(t => t.Id == payoutId);
            if (prior.Operation != "parcel-sale-proceeds" || prior.Reason != credit.Id || prior.Actor != "server"
                || prior.LedgerIds.Count != 1 || !Data().Ledgers.Any(l => prior.LedgerIds.Contains(l.Id) && l.OwnerKind == credit.RecipientKind && l.OwnerId == credit.RecipientUid)
                || prior.Changes.Any(c => c.Currency != credit.CurrencyTag)
                || prior.Changes.Aggregate(0L, (sum, c) => checked(sum + checked(c.After * c.UnitValue) - checked(c.Before * c.BeforeUnitValue))) != credit.BaseUnits)
                throw new RecoveryRequiredException("Seller credit conflicts with an existing economy transaction.");
            return;
        }
        var next = Data();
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
        Require(Commit(next, "parcel-sale-proceeds", "server", new[] { target.Id }, credit.Id, payoutId));
    }
}

public sealed class ParcelPaymentService
{
    private readonly CurrencyService currency;
    private readonly ParcelService parcels;
    private readonly EconomyService? economy;
    private readonly HashSet<string> running = new();
    public ParcelPaymentService(CurrencyService currency, ParcelService parcels, EconomyService? economy = null)
    { this.currency = currency; this.parcels = parcels; this.economy = economy; }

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
    internal FactionOperationResult Execute(Caller caller, string? source, string id, string kind, string parcelId, CurrencyCost? cost,
        CurrencyInventoryPlan plan, Func<FactionOperationResult> transfer, CurrencyCredit? credit = null, string recipientOwner = "unchanged")
    {
        if (!running.Add(id)) return FactionOperationResult.Error("This parcel payment is already running.");
        try
        {
            if (source != null) economy!.ReserveParcelPayment(caller, source, cost!, id, parcelId, kind, recipientOwner);
            var result = currency.Journal.Execute(id, kind, id, caller.Player!, null, cost, plan, transfer, referenceId: parcelId, creditPlan: credit, paymentLedgerId: source);
            if (source != null)
            {
                try { economy!.ResolveParcelPayment(id, parcels); }
                catch (Exception ex)
                {
                    return result.Succeeded ? FactionOperationResult.Success(result.Message + "\nLedger payment reserved pending recovery: " + ex.Message)
                        : FactionOperationResult.RecoveryRequired(result.Message + "\nLedger reservation needs review: " + ex.Message);
                }
            }
            return result;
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
            foreach (var payment in economy.Data().ParcelPayments.Where(p => p.State == "pending" && !running.Contains(p.Id)))
                try { economy.ResolveParcelPayment(payment.Id, parcels); } catch (Exception ex) { errors.Add(payment.Id + ": " + ex.Message); }
            return errors.Count == 0 ? FactionOperationResult.Success("Parcel payment reservations reconciled.") : FactionOperationResult.RecoveryRequired(string.Join("\n", errors));
        }
        catch (Exception ex) { return FactionOperationResult.RecoveryRequired(ex.Message); }
    }
}
