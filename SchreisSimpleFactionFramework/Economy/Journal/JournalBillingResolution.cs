using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalHeldTaxResolution(string Bill, long Revision, TaxPaymentDisposition Disposition, string Reason);
internal sealed record JournalHeldTaxQuote(string Id, string Actor, JournalHeldTaxResolution Order, DateTimeOffset Expires);

internal sealed class JournalBillingResolution(JournalCoordinator bank, JournalLedgerPolicy policy, JournalCurrencyPlanner planner,
    JournalRecurringCharges charges, Action<int> capacity, Action changed)
{
    private static Party Treasury => new(PartyKind.Server, "server");
    private readonly PreviewStore<JournalHeldTaxQuote> quotes = new(q => q.Expires, q => q.Id, q => q.Actor);

    internal JournalHeldTaxQuote Preview(Caller caller, string bill, TaxPaymentDisposition disposition, string reason, DateTimeOffset utc)
    {
        Require(caller.HasPrivilege(Privilege.controlserver), "Administrator privilege required.");
        var original = HeldBill(bank.Read(), bill);
        var order = new JournalHeldTaxResolution(bill, original.Revision, disposition, reason);
        ValidateOrder(order);
        quotes.Prune(utc);
        string actor = EconomyService.Actor(caller);
        return quotes[actor] = new(PreviewConfirmation.NewToken(), actor, order, utc.AddSeconds(60));
    }

    internal string ConfirmCode(Caller caller, string[] args, DateTimeOffset utc)
    {
        string actor = EconomyService.Actor(caller);
        if (!quotes.TryGetValue(actor, out var quote) || PreviewConfirmation.IsExpired(quote.Expires, utc)
            || !BillReference.MatchesResolution(args, quote.Id, quote.Order.Bill, quote.Order.Disposition))
            throw new InvalidOperationException("Confirmation must match the held bill, disposition and current quote. Request a fresh preview.");
        return quote.Id;
    }

    internal RequestReceipt Confirm(Caller caller, string token, DateTimeOffset utc)
    {
        Require(caller.HasPrivilege(Privilege.controlserver), "Administrator privilege required.");
        string actor = EconomyService.Actor(caller);
        var read = bank.Read();
        if (read.Request(token) is { } previous)
        {
            var transaction = read.Transaction(previous.TransactionId);
            Require(previous.Actor == actor && (transaction?.Terms.Origin.Service == "billing-refund" && transaction.Id == token
                || transaction?.Terms.Origin.Service == "billing" && transaction.TreasuryResolutionReason != null
                    && read.Request(token)?.FirstSequence == transaction.LastSequence), "Unknown held-payment resolution.");
            return previous;
        }
        Require(quotes.TryMatch(actor, token, actor, utc, out var quote), "Held-payment resolution quote expired or belongs to another administrator.");
        var order = quote.Order;
        CheckHeld(read, order);
        if (order.Disposition == TaxPaymentDisposition.Treasury) charges.EnsureCreditLedger(caller, Treasury, utc);
        var request = new JournalRequest(token, order.Disposition == TaxPaymentDisposition.Treasury ? order.Bill : token,
            actor, "billing.resolve", JournalLedgerAdapter.Json(order));
        long sequence = bank.Read().Sequence;
        try
        {
            var receipt = policy.Run(caller, () =>
            {
                capacity(1);
                var current = bank.Read();
                return bank.Submit(request, current.Transaction(request.TransactionId)?.Revision ?? 0, Plan(current, request), utc);
            });
            quotes.Remove(actor);
            charges.RecordFinancialSequence(receipt.LastSequence);
            return receipt;
        }
        finally { if (bank.Read().Sequence != sequence) changed(); }
    }

    internal void Authorize(Caller caller, JournalRequest request)
    {
        Require(caller.HasPrivilege(Privilege.controlserver), "Administrator privilege required.");
        var order = JournalLedgerAdapter.Input<JournalHeldTaxResolution>(request);
        ValidateOrder(order);
        Require(request.TransactionId == (order.Disposition == TaxPaymentDisposition.Treasury ? order.Bill : request.Id),
            "Resolution transaction does not match its held charge.");
    }

    internal void VerifyCommit(JournalReadView read, JournalCommit commit)
        => Require(commit.Receipt.Outcome == RequestOutcome.Accepted
            && JournalPersistence.Hash(commit.Events.Select(e => e.Payload).ToImmutableArray()) == JournalPersistence.Hash(Plan(read, commit.Request)),
            "Held-payment resolution differs from its approved source and destination.");

    internal void VerifyMovement(JournalReadView read, JournalRequest request, MoneyMovement movement)
    {
        var order = JournalLedgerAdapter.Input<JournalHeldTaxResolution>(request);
        var original = read.Transaction(order.Bill)!;
        string destination = order.Disposition == TaxPaymentDisposition.Treasury
            ? read.Ledger(Treasury)!.Id : original.FundingSource!.Id;
        var value = order.Disposition == TaxPaymentDisposition.Treasury
            ? original.Currencies.Select(p => KeyValuePair.Create(p.Key, p.Value.AvailableHeld)).Single()
            : read.Transaction(request.TransactionId)!.Terms.Amounts.Single();
        var expected = planner.CreditHeld(read, request.Id, original.Id, destination, value.Key, value.Value);
        Require(JournalPersistence.Hash(expected) == JournalPersistence.Hash(movement), "Held-payment movement differs from the approved disposition.");
    }

    private ImmutableArray<JournalPayload> Plan(JournalReadView read, JournalRequest request)
    {
        var order = JournalLedgerAdapter.Input<JournalHeldTaxResolution>(request);
        var original = CheckHeld(read, order);
        var value = original.Currencies.Single();
        long amount = value.Value.AvailableHeld;
        if (order.Disposition == TaxPaymentDisposition.Treasury)
        {
            string target = (read.Ledger(Treasury) ?? throw new InvalidOperationException("Server treasury is missing.")).Id;
            return [new BillingTreasuryResolved(planner.CreditHeld(read, request.Id, original.Id, target, value.Key, amount), order.Reason)];
        }
        var funding = original.FundingSource!;
        var owner = funding.Kind == EndpointKind.Inventory ? new Party(PartyKind.Player, funding.Id) : read.Ledger(funding.Id)!.Owner;
        var terms = new TransactionTerms(JournalTransactionKind.Refund, new("billing-refund", original.Id), original.Terms.Payee, owner,
            original.Terms.Amounts.SetItem(value.Key, amount), original.Id, RefundSource.HeldFunds)
            { ContextJson = JournalLedgerAdapter.Json(order) };
        return funding.Kind == EndpointKind.Inventory ? [new TransactionOpened(terms)]
            : [new TransactionOpened(terms), new FundingCommitted(planner.CreditHeld(read, request.Id, original.Id, funding.Id, value.Key, amount), false, null)];
    }

    private static TransactionSummary HeldBill(JournalReadView read, string id)
    {
        var bill = read.Transaction(id);
        Require(bill?.Terms.Origin == new FeatureReference("billing", id) && !bill.NeedsReview
            && bill.FundingSource?.Kind is EndpointKind.Ledger or EndpointKind.Inventory
            && bill.Currencies.Values.Single().AvailableHeld > 0, "This bill has no verified funds awaiting delivery.");
        return bill;
    }

    private static TransactionSummary CheckHeld(JournalReadView read, JournalHeldTaxResolution order)
    {
        var original = HeldBill(read, order.Bill);
        Require(original.Revision == order.Revision, "Held payment changed after preview.");
        return original;
    }

    private static void ValidateOrder(JournalHeldTaxResolution order)
    {
        Id(order.Bill);
        Require(order.Revision >= 0 && Enum.IsDefined(order.Disposition) && !string.IsNullOrWhiteSpace(order.Reason)
            && order.Reason.Length <= 1000 && !order.Reason.Any(char.IsControl), "Invalid held-payment resolution reason or disposition.");
    }
}
