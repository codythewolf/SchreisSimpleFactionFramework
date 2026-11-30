using System;
using System.Collections.Generic;
using System.Text;

namespace FactionFramework;

// Detached copies of persisted economy fields. Keep transient archive evidence unset, as the
// former JSON round trip did. Model-graph tests compare this path with that serialization contract.
internal static class EconomyCopies
{
    internal static EconomyWorldData World(EconomyWorldData v) => new()
    {
        SchemaVersion = v.SchemaVersion, Catalogue = Text(v.Catalogue), Revision = v.Revision,
        CatalogueIntent = Maybe(v.CatalogueIntent, Intent), ParcelPayments = List(v.ParcelPayments, ParcelPayment),
        Ledgers = List(v.Ledgers, Ledger), Coffers = List(v.Coffers, Coffer), Transactions = List(v.Transactions, Transaction),
        ArchiveBatches = List(v.ArchiveBatches, Batch), ArchivedTransactions = List(v.ArchivedTransactions, Receipt),
        TaxPayments = List(v.TaxPayments, TaxPayment), LastTaxCollectionDay = v.LastTaxCollectionDay,
        TaxCollectionThroughOrder = v.TaxCollectionThroughOrder, MembershipTaxCollectionThroughOrder = v.MembershipTaxCollectionThroughOrder,
        TaxReceivableResolutions = Map(v.TaxReceivableResolutions, Text, Receivable),
        TaxRetries = List(v.TaxRetries, Retry), TaxCutoff = Maybe(v.TaxCutoff, Cutoff), Billing = v.Billing?.Copy()
    };

    private static EconomyLedger Ledger(EconomyLedger v) => v == null ? null! : new()
    {
        Id = Text(v.Id), OwnerKind = Text(v.OwnerKind), OwnerId = Text(v.OwnerId), Frozen = v.Frozen,
        FreezeReason = Text(v.FreezeReason), Closed = v.Closed, Disposal = v.Disposal,
        Shares = Map(v.Shares, n => n, n => n), Currencies = List(v.Currencies, Currency), Dissolution = Maybe(v.Dissolution, Dissolution)
    };
    private static EconomyCurrency Currency(EconomyCurrency v)
    {
        if (v == null) return null!;
        // JSON serialized this computed property; retain its checked-value failure on invalid input.
        _ = v.Value;
        return new() { Tag = Text(v.Tag), Coins = List(v.Coins, Coin) };
    }
    private static EconomyCoin Coin(EconomyCoin v) => v == null ? null! : new()
    { Id = Text(v.Id), EntryId = Text(v.EntryId), Template = Text(v.Template), Quantity = v.Quantity, UnitValue = v.UnitValue };
    private static EconomyDissolution Dissolution(EconomyDissolution v) => new()
    {
        TaxDisposition = v.TaxDisposition, Basis = Text(v.Basis), LeaderUid = Text(v.LeaderUid), ApprovedBy = Text(v.ApprovedBy),
        AcceptedUtc = Text(v.AcceptedUtc), Allocations = List(v.Allocations, Allocation)
    };
    private static EconomyAllocation Allocation(EconomyAllocation v) => v == null ? null! : new()
    { PlayerUid = Text(v.PlayerUid), Currency = Text(v.Currency), Amount = v.Amount };
    private static EconomyCoffer Coffer(EconomyCoffer v) => v == null ? null! : new()
    { Id = Text(v.Id), LedgerId = Text(v.LedgerId), Currency = Text(v.Currency), Invalidated = v.Invalidated, X = v.X, Y = v.Y, Z = v.Z, Dimension = v.Dimension };
    private static EconomyCatalogueIntent Intent(EconomyCatalogueIntent v) => new()
    { TransactionId = Text(v.TransactionId), Before = Text(v.Before), After = Text(v.After), Actor = Text(v.Actor) };
    private static EconomyParcelPayment ParcelPayment(EconomyParcelPayment v) => v == null ? null! : new()
    {
        Id = Text(v.Id), LedgerId = Text(v.LedgerId), Actor = Text(v.Actor), ParcelId = Text(v.ParcelId), Kind = Text(v.Kind),
        RecipientOwner = Text(v.RecipientOwner), Cost = Cost(v.Cost), State = Text(v.State), Before = List(v.Before, Currency)
    };
    private static CurrencyCost Cost(CurrencyCost v) => v == null ? null! : new() { CurrencyId = Text(v.CurrencyId), BaseUnits = v.BaseUnits };

    private static EconomyTransaction Transaction(EconomyTransaction v) => v == null ? null! : new()
    {
        Id = Text(v.Id), Utc = Text(v.Utc), Actor = Text(v.Actor), Operation = Text(v.Operation), Reason = Text(v.Reason),
        LedgerIds = List(v.LedgerIds, Text), Changes = List(v.Changes, Change), State = v.State, Outcome = Text(v.Outcome),
        InventoryPlayerUid = OptionalText(v.InventoryPlayerUid), Request = OptionalText(v.Request), Legs = List(v.Legs, Leg),
        ParcelSale = Maybe(v.ParcelSale, Credit), Fee = Maybe(v.Fee, Fee), Tax = Maybe(v.Tax, TaxLink),
        ChargeHistory = List(v.ChargeHistory, Charge), WalletPayment = Maybe(v.WalletPayment, Wallet), FinalizedUtc = OptionalText(v.FinalizedUtc)
    };
    private static EconomyChange Change(EconomyChange v) => v == null ? null! : new()
    {
        BeforeEntryId = OptionalText(v.BeforeEntryId), LedgerId = Text(v.LedgerId), Currency = Text(v.Currency), GroupId = Text(v.GroupId),
        EntryId = Text(v.EntryId), Template = Text(v.Template), Before = v.Before, After = v.After, UnitValue = v.UnitValue,
        BeforeUnitValue = v.BeforeUnitValue, BeforeTemplate = OptionalText(v.BeforeTemplate)
    };
    private static TransactionLeg Leg(TransactionLeg v) => v == null ? null! : new(Text(v.Endpoint), Text(v.Currency), v.Delta);
    private static WalletPaymentTerms Wallet(WalletPaymentTerms v) => new(Text(v.RecipientUid), Text(v.Currency), v.Amount);
    private static TaxTransactionLink TaxLink(TaxTransactionLink v) => new(Text(v.BillId), OptionalText(v.FundingId), OptionalText(v.DeliveredUtc), v.WasHeld);
    private static RecurringChargeTerms Charge(RecurringChargeTerms v) => v == null ? null! : new(Text(v.Kind), v.DueDay, Text(v.PayerKind), Text(v.PayerId), Text(v.CreditorId), Text(v.Currency), v.Amount);
    private static ConditionalFee Fee(ConditionalFee v) => new(Text(v.Kind), Text(v.ReferenceId), List(v.Costs, Cost), OptionalText(v.LedgerId), OptionalText(v.FactionId));
    private static CurrencyCredit Credit(CurrencyCredit v) => new()
    {
        Id = Text(v.Id), ParcelId = Text(v.ParcelId), ListingId = Text(v.ListingId), BuyerUid = Text(v.BuyerUid), RecipientUid = Text(v.RecipientUid),
        RecipientKind = Text(v.RecipientKind), CurrencyTag = Text(v.CurrencyTag), BaseUnits = v.BaseUnits, CurrencySnapshot = Text(v.CurrencySnapshot),
        CreatedUtc = Text(v.CreatedUtc), PayoutState = Text(v.PayoutState), Delivery = Text(v.Delivery), PayoutId = OptionalText(v.PayoutId),
        PaidUtc = OptionalText(v.PaidUtc), LastMessage = Text(v.LastMessage)
    };

    private static EconomyArchiveBatch Batch(EconomyArchiveBatch v) => v == null ? null! : new()
    {
        Id = Text(v.Id), WorldId = Text(v.WorldId), CreatedUtc = Text(v.CreatedUtc), CutoffUtc = Text(v.CutoffUtc),
        Checksum = Text(v.Checksum), HoldingsHash = Text(v.HoldingsHash), SourceRevision = v.SourceRevision, Count = v.Count, Bytes = v.Bytes
    };
    private static EconomyArchiveReceipt Receipt(EconomyArchiveReceipt v)
    {
        var result = ReceiptFields(v);
        if (v != null) v.CopyProofTo(result);
        return result;
    }
    // The private proof witness needs a detached payload without copying another witness into it.
    internal static EconomyArchiveReceipt ReceiptFields(EconomyArchiveReceipt v) => v == null ? null! : new()
    { BatchId = Text(v.BatchId), RecordHash = Text(v.RecordHash), ProofHash = Text(v.ProofHash), Summary = Transaction(v.Summary), LedgerDeltas = List(v.LedgerDeltas, Delta) };
    private static ArchivedLedgerDelta Delta(ArchivedLedgerDelta v) => v == null ? null! : new(Text(v.LedgerId), Text(v.Currency), v.Amount);
    private static EconomyTaxPayment TaxPayment(EconomyTaxPayment v) => v == null ? null! : new(Text(v.CycleId), OptionalText(v.PayerLedgerId), Text(v.CreditorId), Text(v.Currency), v.Amount,
        OptionalText(v.DestinationLedgerId), OptionalText(v.DeliveryTransactionId))
    {
        Membership = v.Membership, Upkeep = v.Upkeep, InventoryPayerUid = OptionalText(v.InventoryPayerUid),
        FundingTransactionId = OptionalText(v.FundingTransactionId), ChargeTransactionId = OptionalText(v.ChargeTransactionId), Resolution = Maybe(v.Resolution, Resolution)
    };
    private static TaxPaymentResolution Resolution(TaxPaymentResolution v) => new(v.Disposition, Text(v.TransactionId), Text(v.Reason), OptionalText(v.LedgerId), OptionalText(v.RefundTransactionId));
    private static EconomyTaxRetry Retry(EconomyTaxRetry v) => v == null ? null! : new(Text(v.CycleId), Text(v.CreditorId), v.Outcome, v.FirstDay, v.LastDay, v.Attempts);
    private static TaxReceivableResolution Receivable(TaxReceivableResolution v) => v == null ? null! : new(Text(v.CreditorId), Text(v.Actor), v.Disposition, Array(v.Bills, Bill), Finite(v.GameDay));
    private static TaxDissolutionBill Bill(TaxDissolutionBill v) => v == null ? null! : new(Text(v.CycleId), Text(v.ParcelId), v.IssuanceOrder, Text(v.Currency), v.Amount, v.DueDay, Text(v.PayerKind), Text(v.PayerId));
    private static TaxCutoffProgress Cutoff(TaxCutoffProgress v) => new(v.Day, Finite(v.Through), v.Paused);

    internal static BillingProgress Billing(BillingProgress v) => new()
    {
        Day = v.Day, EffectiveDay = Finite(v.EffectiveDay), StartedUtc = Text(v.StartedUtc), Paused = v.Paused, DeliveryOnly = v.DeliveryOnly,
        Phase = v.Phase, Cursor = v.Cursor, Attempts = v.Attempts, PassProgressed = v.PassProgressed,
        ParcelIssuance = v.ParcelIssuance, MembershipIssuance = v.MembershipIssuance,
        Held = List(v.Held, Text), Players = List(v.Players, BillingBill), Factions = List(v.Factions, BillingBill), Upkeep = List(v.Upkeep, BillingBill),
        Scopes = List(v.Scopes, BillingScopeCopy), Blocked = List(v.Blocked, BillingScopeCopy), UpkeepBlocked = List(v.UpkeepBlocked, Text),
        Retries = List(v.Retries, BillingRetryCopy), ParcelIds = List(v.ParcelIds, Text), FactionIds = List(v.FactionIds, Text)
    };
    private static ParcelTaxCollectionBill BillingBill(ParcelTaxCollectionBill v) => v == null ? null! : v with
    { CycleId = Text(v.CycleId), PayerKind = Text(v.PayerKind), PayerId = Text(v.PayerId), CreditorId = Text(v.CreditorId), Currency = Text(v.Currency) };
    private static BillingScope BillingScopeCopy(BillingScope v) => v == null ? null! : new(Text(v.Kind), Text(v.Owner), Text(v.Currency));
    private static BillingRetry BillingRetryCopy(BillingRetry v) => v == null ? null! : new(Text(v.Cycle), Text(v.Creditor), v.Outcome);

    private static T? Maybe<T>(T? value, Func<T, T> copy) where T : class => value == null ? null : copy(value);
    private static List<T> List<T>(List<T>? value, Func<T, T> copy)
    {
        if (value == null) return null!;
        var result = new List<T>(value.Count);
        foreach (var item in value) result.Add(copy(item));
        return result;
    }
    private static T[] Array<T>(T[]? value, Func<T, T> copy)
    {
        if (value == null) return null!;
        var result = new T[value.Length];
        for (int i = 0; i < value.Length; i++) result[i] = copy(value[i]);
        return result;
    }
    private static Dictionary<TKey, TValue> Map<TKey, TValue>(Dictionary<TKey, TValue>? value, Func<TKey, TKey> key, Func<TValue, TValue> copy) where TKey : notnull
    {
        if (value == null) return null!;
        var result = new Dictionary<TKey, TValue>(value.Count);
        foreach (var entry in value) result[key(entry.Key)] = copy(entry.Value);
        return result;
    }
    private static double Finite(double value) => double.IsFinite(value) ? value : throw new ArgumentException("Non-finite values cannot be copied to the economy register.");
    private static string? OptionalText(string? value) => value == null ? null : Text(value);
    private static string Text(string value)
    {
        if (value == null) return null!;
        int first = value.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF');
        if (first < 0) return value;
        StringBuilder? normalized = null;
        for (int i = first; i < value.Length; i++)
        {
            if (!char.IsSurrogate(value[i])) continue;
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) { i++; continue; }
            // Match the JSON serializer's replacement of malformed UTF-16, without touching valid text.
            normalized ??= new StringBuilder(value);
            normalized[i] = '\uFFFD';
        }
        return normalized?.ToString() ?? value;
    }
}
