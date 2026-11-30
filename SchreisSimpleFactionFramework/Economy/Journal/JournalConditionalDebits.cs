using System;
using System.Collections.Immutable;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record ConditionalDebit(string Id, Endpoint Source, Party Owner, ImmutableSortedDictionary<string, long> Amounts);
internal sealed record ConditionalDebitState(OperationEvidence? Posted, OperationEvidence? Returned);
internal sealed record ConditionalDebitPosted(string DebitId, MoneyMovement? Movement, OperationEvidence? Proof) : JournalPayload;
internal sealed record ConditionalDebitReturned(string DebitId, MoneyMovement? Movement, OperationEvidence Proof) : JournalPayload;

internal static class JournalConditionalDebits
{
    internal static ConditionalDebit? Inventory(TransactionTerms terms)
        => terms.Debits?.SingleOrDefault(d => d.Source.Kind == EndpointKind.Inventory);
    internal static ConditionalDebit? Ledger(TransactionTerms terms)
        => terms.Debits?.SingleOrDefault(d => d.Source.Kind == EndpointKind.Ledger);

    internal static void Terms(TransactionTerms terms)
    {
        if (terms.Debits is not { } debits) return;
        Require(terms.Kind == JournalTransactionKind.ConditionalPayment && !debits.IsDefault && debits.Length <= 2,
            "Multiple sources are supported for conditional payments.");
        Require(debits.Select(d => d.Source.Kind).Distinct().Count() == debits.Length
            && debits.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count() == debits.Length, "Duplicate conditional debit or source type.");
        foreach (var debit in debits)
        {
            Id(debit.Id); Endpoint(debit.Source); Party(debit.Owner);
            Require(debit.Amounts != null, "Missing conditional debit values.");
            foreach (var pair in debit.Amounts) { Currency(pair.Key); Amount(pair.Value); }
            if (debit.Source.Kind == EndpointKind.Inventory)
                Require(debit.Owner == new Party(PartyKind.Player, debit.Source.Id), "Inventory debit belongs to another party.");
            else Require(debit.Source.Kind == EndpointKind.Ledger && debit.Amounts.Count > 0, "Invalid ledger debit.");
        }
        var totals = debits.SelectMany(d => d.Amounts).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Sum(p => p.Value));
        Require(totals.Count == terms.Amounts.Count && totals.All(p => terms.Amounts.GetValueOrDefault(p.Key) == p.Value),
            "Conditional debit values differ from the assessment.");
    }

    internal static void InventoryInput(JournalInventoryInput input)
    {
        if (input.BillingBasis != null) Hash(input.BillingBasis);
        if (input.DebitId == null) { Currency(input.Currency); Amount(input.Amount); }
        else { Id(input.DebitId); Require(input.Currency == "" && input.Amount == 0, "Conditional inventory amounts come from the declared debit."); }
    }

    internal static ConditionalDebit Debit(TransactionSummary transaction, string id)
        => transaction.Terms.Debits?.SingleOrDefault(d => d.Id == id) ?? throw new System.IO.InvalidDataException("Unknown conditional debit.");

    internal static void MatchIntent(TransactionSummary transaction, JournalInventoryInput input)
    {
        var debit = Debit(transaction, input.DebitId!);
        Require(debit.Source == new Endpoint(EndpointKind.Inventory, input.Player), "Inventory intent differs from its declared source.");
    }

    internal static bool Posted(TransactionSummary transaction, ConditionalDebit debit)
        => transaction.DebitStates?.ContainsKey(debit.Id) == true;

    internal static MoneyMovement? InventoryMovement(JournalReadView read, string transaction, ConditionalDebit debit, OperationEvidence proof)
    {
        if (debit.Amounts.Count == 0) return null;
        bool returning = proof.Kind == EvidenceKind.InventoryDelivery;
        var held = new Endpoint(EndpointKind.Held, transaction);
        var postings = debit.Amounts.SelectMany(pair => new MoneyPosting[]
        {
            new(returning ? held : debit.Source, pair.Key, -pair.Value),
            new(returning ? debit.Source : held, pair.Key, pair.Value)
        });
        return new(postings.ToImmutableArray(), [], [proof], [], read.CatalogueHash);
    }

    internal static MoneyMovement FeeDelivery(JournalReadView read, TransactionSummary transaction)
        => new(transaction.Currencies.Where(pair => pair.Value.AvailableHeld > 0).SelectMany(pair => new MoneyPosting[]
        {
            new(new(EndpointKind.Held, transaction.Id), pair.Key, -pair.Value.AvailableHeld),
            new(new(EndpointKind.System, "fee"), pair.Key, pair.Value.AvailableHeld)
        }).ToImmutableArray(), [], [], [], read.CatalogueHash);

    internal static bool Terminal(TransactionSummary transaction)
    {
        if (transaction.Terms.Debits is not { } debits) return false;
        if (transaction.Operation?.Outcome == OperationOutcome.NotCompleted)
            return transaction.DebitStates?.Values.All(s => s.Returned != null) != false;
        return transaction.Operation?.Outcome == OperationOutcome.Completed
            && debits.All(d => Posted(transaction, d)) && transaction.Currencies.Values.All(p => p.Delivered == p.Assessed);
    }

    internal static void ValidateSummary(TransactionSummary summary)
    {
        if (summary.Terms.Debits is not { } debits)
        { Require(summary.DebitStates == null, "Unexpected conditional debit state."); return; }
        var states = summary.DebitStates;
        Require(summary.FundingSource == null, "Conditional debits retain their individual sources.");
        if (summary.Currencies.Values.Any(p => p.Delivered > 0))
            Require(debits.All(d => Posted(summary, d)), "Delivery requires every declared debit.");
        foreach (var pair in states ?? ImmutableSortedDictionary<string, ConditionalDebitState>.Empty)
        {
            var debit = Debit(summary, pair.Key);
            if (debit.Source.Kind == EndpointKind.Ledger)
                Require(pair.Value.Posted == null && pair.Value.Returned == null && summary.Operation?.Outcome == OperationOutcome.Completed,
                    "Ledger debit requires committed ownership.");
            else
            {
                CheckProof(summary, debit.Id, pair.Value.Posted, EvidenceKind.InventoryFunding);
                if (pair.Value.Returned != null)
                {
                    Require(summary.Operation?.Outcome == OperationOutcome.NotCompleted, "Return requires failed ownership.");
                    CheckProof(summary, debit.Id, pair.Value.Returned, EvidenceKind.InventoryDelivery);
                }
            }
        }
        foreach (var pair in summary.Currencies)
        {
            long collected = debits.Where(d => Posted(summary, d)).Sum(d => d.Amounts.GetValueOrDefault(pair.Key));
            long refunded = debits.Where(d => states?.GetValueOrDefault(d.Id)?.Returned != null).Sum(d => d.Amounts.GetValueOrDefault(pair.Key));
            Require(pair.Value.Collected == collected && pair.Value.Refunded == refunded && pair.Value.RefundedFromHeld == refunded
                && pair.Value.PendingHeldRefunds == 0 && pair.Value.PendingRecipientRefunds == 0, "Debit progress differs from recorded sources.");
        }
    }

    internal static void CheckProof(TransactionSummary transaction, string debitId, OperationEvidence? proof, EvidenceKind direction)
    {
        Require(proof != null && proof.Outcome == OperationOutcome.Completed && proof.Kind == direction
            && transaction.InventoryPlans?.GetValueOrDefault(proof.Id) is { Cancelled: false } plan
            && plan.Input.DebitId == debitId && plan.Input.Kind == direction && transaction.Evidence.Contains(proof),
            "Conditional inventory work lacks matching completed evidence.");
    }
}
