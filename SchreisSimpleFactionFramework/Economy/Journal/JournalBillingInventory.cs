using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalBillInventoryQuote(string Id, string Actor, string Bill, string Basis, string SlotsHash,
    long Deducted, long Change, DateTimeOffset Expires);

internal sealed class JournalBillingInventory(JournalCoordinator bank, JournalLedgerPolicy policy, JournalRecurringCharges charges,
    JournalCurrencyPlanner planner, JournalInventoryProvider provider, JournalInventoryPaymentPolicy inventory, Action<int> capacity, Action changed)
{
    private readonly PreviewStore<JournalBillInventoryQuote> quotes = new(q => q.Expires, q => q.Id, q => q.Actor);
    private static Caller Server => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private static string Player(Caller caller) => caller.Player?.PlayerUID ?? throw new UnauthorizedAccessException("A carried payment requires a player.");

    internal static bool Handles(JournalReadView read, JournalRequest request) => request.Action.StartsWith("billing.inventory-", StringComparison.Ordinal)
        || request.Action == "inventory.prepare" && read.Transaction(request.TransactionId)?.Terms.Origin.Service is "billing" or "billing-refund";

    internal void Load()
    {
        var read = bank.Read();
        foreach (var bill in read.RecurringCharges.Concat(read.RecurringRefunds))
        {
            foreach (var intent in bill.InventoryPlans?.Values.ToArray() ?? [])
            {
                var record = provider.Find(intent.Id) ?? throw new RecoveryRequiredException("A carried bill payment is missing its inventory receipt.");
                Require(record.Operation.Request.TransactionId == bill.Id && record.Operation.Input == intent.Input
                    && (bill.Terms.Kind == JournalTransactionKind.Refund
                        ? intent.Input.Kind == EvidenceKind.InventoryDelivery && intent.Input.BillingBasis == null
                        : intent.Input.Kind == EvidenceKind.InventoryFunding && intent.Input.BillingBasis != null),
                    "Carried bill payment receipt differs from the journal.");
            }
            foreach (var evidence in bill.Evidence) provider.VerifyEvidence(evidence);
        }
    }

    internal JournalBillInventoryQuote Preview(Caller caller, string bill, DateTimeOffset utc)
    {
        var player = inventory.Online(Player(caller));
        provider.RequireReadyForNew(player);
        charges.Synchronize(bill, utc);
        var read = bank.Read();
        string basis = charges.QuoteBasis(bill);
        charges.AuthorizeInventoryCollection(caller, read, bill, basis);
        var amount = read.Transaction(bill)!.Terms.Amounts.Single();
        var plan = planner.Wallet(read, player, amount.Key, amount.Value, out var selection);
        quotes.Prune(utc);
        var quote = new JournalBillInventoryQuote(PreviewConfirmation.NewToken(), player.PlayerUID, bill, basis,
            JournalPersistence.Hash(JournalConditionalInventory.Slots(plan)), selection.Paid, selection.Change, utc.AddSeconds(60));
        quotes[player.PlayerUID] = quote;
        return quote;
    }

    internal TransactionSummary Confirm(Caller caller, string token, DateTimeOffset utc)
    {
        var player = inventory.Online(Player(caller));
        var read = bank.Read();
        if (read.Request(token) is { } previous)
        {
            var accepted = read.Transaction(previous.TransactionId);
            Require(accepted != null && accepted.Terms.Origin.Service == "billing"
                && accepted.InventoryPlans?.GetValueOrDefault(token) is { } plan && plan.Actor == player.PlayerUID,
                "Unknown carried payment confirmation.");
            RecoverPlayer(player, utc);
            return Deliver(previous.TransactionId, token, utc);
        }
        Require(quotes.TryMatch(player.PlayerUID, token, player.PlayerUID, utc, out var quote), "Carried payment quote expired or belongs to another player.");
        charges.AuthorizeInventoryCollection(caller, read, quote.Bill, quote.Basis);
        var amount = read.Transaction(quote.Bill)!.Terms.Amounts.Single();
        var payment = planner.Wallet(read, player, amount.Key, amount.Value);
        Require(JournalPersistence.Hash(JournalConditionalInventory.Slots(payment)) == quote.SlotsHash, "Carried coins changed after the quote.");
        provider.RequireReadyForNew(player);
        capacity(2);
        var input = new JournalInventoryInput(player.PlayerUID, amount.Key, amount.Value, EvidenceKind.InventoryFunding, quote.SlotsHash)
            { BillingBasis = quote.Basis };
        var intent = new JournalRequest(token, quote.Bill, player.PlayerUID, "inventory.prepare", JournalInventoryCodec.Input(input));
        Run(caller, () =>
        {
            Submit(intent, new InventoryIntentRecorded(input), utc);
            quotes.Remove(player.PlayerUID);
            provider.Prepare(caller, intent, player, payment);
            var proof = provider.Apply(caller, token, player);
            Settle(caller, proof, utc);
        });
        return Deliver(quote.Bill, token, utc);
    }

    internal TransactionSummary ClaimRefund(Caller caller, string refund, DateTimeOffset utc)
    {
        var player = inventory.Online(Player(caller));
        var root = bank.Read().Transaction(refund);
        Require(root is { Terms.Kind: JournalTransactionKind.Refund } && root.Terms.Origin.Service == "billing-refund"
            && root.Terms.Payee == new Party(PartyKind.Player, player.PlayerUID), "No such carried refund belongs to you.");
        RecoverPlayer(player, utc);
        var read = bank.Read();
        root = read.Transaction(refund)!;
        if (root.FinalizedUtc != null) return root;
        Require(!root.NeedsReview, "This refund requires inventory review.");
        provider.RequireReadyForNew(player);
        var value = root.Terms.Amounts.Single();
        var plan = planner.InventoryCredit(read, player, value.Key, value.Value);
        string attempt = PreviewConfirmation.NewToken();
        var request = JournalInventoryPayments.Intent(attempt, refund, player.PlayerUID, player, value.Key, value.Value, EvidenceKind.InventoryDelivery, plan);
        Run(caller, () =>
        {
            capacity(2);
            Submit(request, new InventoryIntentRecorded(JournalLedgerAdapter.Input<JournalInventoryInput>(request)), utc);
            provider.Prepare(caller, request, player, plan);
            Settle(caller, provider.Apply(caller, attempt, player), utc);
        });
        return bank.Read().Transaction(refund)!;
    }

    private TransactionSummary Deliver(string bill, string trigger, DateTimeOffset utc)
    {
        var charge = bank.Read().Transaction(bill)!;
        if (!charge.Currencies.Values.Any(p => p.AvailableHeld > 0)) return charge;
        try { return charges.Deliver(bill, JournalInventoryPayments.IdFor(trigger, "billing-carry-delivery"), utc); }
        catch (Exception error) when (error is InvalidOperationException or System.IO.InvalidDataException)
        { return bank.Read().Transaction(bill)!; }
    }

    internal void RecoverPlayer(IServerPlayer player, DateTimeOffset utc)
    {
        foreach (var record in provider.Operations(player.PlayerUID))
        {
            var request = record.Operation.Request;
            var bill = bank.Read().Transaction(request.TransactionId);
            if (bill?.Terms.Origin.Service is not ("billing" or "billing-refund")) continue;
            RecoverIntent(bill, request.Id, player, utc);
            if (bill.Terms.Kind == JournalTransactionKind.Charge) Deliver(bill.Id, request.Id, utc);
        }
    }

    internal void RecoverForAdministrator(Caller caller, TransactionSummary bill, DateTimeOffset utc)
    {
        JournalRuntime.RequireAdministrator(caller);
        foreach (var intent in bill.InventoryPlans?.Values.ToArray() ?? [])
        {
            IServerPlayer player;
            try { player = inventory.Online(intent.Input.Player); }
            catch (InvalidOperationException) when (bill.Evidence.SingleOrDefault(e => e.Id == intent.Id) is { } proof)
            {
                // The native leg already settled. A verified receipt permits delivery of held funds while the payer is offline.
                provider.VerifyEvidence(proof);
                continue;
            }
            RecoverIntent(bank.Read().Transaction(bill.Id)!, intent.Id, player, utc);
        }
    }

    private void RecoverIntent(TransactionSummary bill, string id, IServerPlayer player, DateTimeOffset utc)
    {
        var server = Server;
        Run(server, () =>
        {
            var intent = bill.InventoryPlans![id];
            if (bill.Evidence.Any(e => e.Id == intent.Id))
            {
                provider.Reconcile(server, intent.Id, player);
                return;
            }
            if (!intent.Cancelled)
            {
                var observation = provider.Observe(server, intent.Id, player);
                if (observation.Outcome == OperationOutcome.Completed)
                {
                    Settle(server, observation, utc);
                    return;
                }
                if (!provider.CanCancel(intent.Id, player))
                    throw new RecoveryRequiredException("Carried bill payment requires inventory review.");
                capacity(2);
                Submit(Step(server, bill.Id, intent.Id, "billing.inventory-cancel"),
                    new InventoryIntentCancelled(intent.Id, "Carried payment was restored before financial settlement."), utc);
            }
            var proof = provider.Reconcile(server, intent.Id, player);
            Submit(Step(server, bill.Id, intent.Id, "billing.inventory-restored"), new EvidenceRecorded(proof), utc);
        });
    }

    private void Settle(Caller caller, OperationEvidence proof, DateTimeOffset utc)
    {
        var read = bank.Read();
        var bill = read.Transaction(proof.TransactionId)!;
        var intent = bill.InventoryPlans![proof.Id];
        var receipt = Submit(Step(caller, bill.Id, proof.Id, "billing.inventory-fund"),
            new FundingCommitted(Funding(read, bill, intent.Input, proof), bill.Terms.Kind == JournalTransactionKind.Charge, null), utc);
        charges.RecordFinancialSequence(receipt.LastSequence);
    }

    private static MoneyMovement Funding(JournalReadView read, TransactionSummary bill, JournalInventoryInput input, OperationEvidence proof)
    {
        var inventory = new Endpoint(EndpointKind.Inventory, input.Player);
        var held = new Endpoint(EndpointKind.Held, bill.Terms.OriginalTransactionId ?? bill.Id);
        bool debit = bill.Terms.Kind == JournalTransactionKind.Charge;
        return new([new(debit ? inventory : held, input.Currency, -input.Amount), new(debit ? held : inventory, input.Currency, input.Amount)],
            [], [proof], [], read.CatalogueHash);
    }

    private void Run(Caller caller, Action action)
    {
        long before = bank.Read().Sequence;
        try { policy.Run(caller, () => { action(); return true; }); }
        finally { if (bank.Read().Sequence != before) changed(); }
    }

    private RequestReceipt Submit(JournalRequest request, JournalPayload payload, DateTimeOffset utc)
    {
        if (bank.Read().Request(request.Id) == null) capacity(1);
        return bank.Submit(request, bank.Read().Transaction(request.TransactionId)!.Revision, [payload], utc);
    }

    private static JournalRequest Step(Caller caller, string bill, string intent, string action)
        => new(JournalInventoryPayments.IdFor(intent, action), bill, EconomyService.Actor(caller), action, JournalLedgerAdapter.Json(new JournalInventoryStep(intent)));

    internal void Authorize(Caller caller, JournalReadView read, JournalRequest request)
    {
        var bill = read.Transaction(request.TransactionId);
        Require(bill?.Terms.Origin.Service is "billing" or "billing-refund" && !bill.Cancelled && !bill.NeedsReview, "Carried bill payment is unavailable.");
        if (request.Action == "inventory.prepare")
        {
            var input = JournalLedgerAdapter.Input<JournalInventoryInput>(request);
            Require(input.Player == Player(caller) && input.DebitId == null && bill.Terms.Amounts.GetValueOrDefault(input.Currency) == input.Amount,
                "Carried bill payment intent differs from the charge.");
            if (bill.Terms.Kind == JournalTransactionKind.Refund)
            {
                Require(bill.Terms.Payee == new Party(PartyKind.Player, input.Player) && input.BillingBasis == null
                    && input.Kind == EvidenceKind.InventoryDelivery && bill.FinalizedUtc == null
                    && bill.InventoryPlans?.Values.Any(p => !p.Cancelled) != true, "Carried refund is no longer claimable.");
                return;
            }
            Require(input.BillingBasis != null && input.Kind == EvidenceKind.InventoryFunding, "Carried charge requires its approved quote.");
            charges.AuthorizeInventoryCollection(caller, read, bill.Id, input.BillingBasis);
            return;
        }
        var inputStep = JournalLedgerAdapter.Input<JournalInventoryStep>(request);
        var intent = bill.InventoryPlans?.GetValueOrDefault(inputStep.Operation);
        Require(intent != null && request.Id == JournalInventoryPayments.IdFor(intent.Id, request.Action)
            && (caller.Player?.PlayerUID == intent.Input.Player || caller.Type == EnumCallerType.Console && caller.HasPrivilege(Privilege.controlserver)),
            "Unknown carried bill attempt or unauthorized recovery caller.");
        Require(request.Action switch
        {
            "billing.inventory-fund" => !intent.Cancelled && bill.Currencies[intent.Input.Currency].Collected == 0,
            "billing.inventory-cancel" => !intent.Cancelled && caller.Type == EnumCallerType.Console
                && provider.CanCancel(intent.Id, inventory.Online(intent.Input.Player)),
            "billing.inventory-restored" => intent.Cancelled,
            _ => false
        }, "Invalid carried payment recovery action.");
    }

    internal void VerifyCommit(JournalCommit commit)
    {
        var request = commit.Request;
        Require(commit.Events.Length == 1 && commit.Receipt.Outcome == RequestOutcome.Accepted, "Carried payment stage must contain one action.");
        var payload = commit.Events[0].Payload;
        Require(request.Action switch
        {
            "inventory.prepare" => payload is InventoryIntentRecorded plan && plan.Input == JournalLedgerAdapter.Input<JournalInventoryInput>(request),
            "billing.inventory-fund" => payload is FundingCommitted { ReservationId: null } funding
                && funding.HoldCredit == (commit.Events[0].Kind == JournalTransactionKind.Charge),
            "billing.inventory-cancel" => payload is InventoryIntentCancelled cancelled && cancelled.OperationId == JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation,
            "billing.inventory-restored" => payload is EvidenceRecorded { Evidence.Outcome: OperationOutcome.NotCompleted } restored
                && restored.Evidence.Id == JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation,
            _ => false
        }, "Carried payment posting does not match its authorized stage.");
    }

    internal void VerifyMovement(JournalReadView read, JournalRequest request, MoneyMovement movement)
    {
        var bill = read.Transaction(request.TransactionId)!;
        var intent = bill.InventoryPlans![JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation];
        Require(request.Action == "billing.inventory-fund" && movement.Evidence is [var proof] && proof.Id == intent.Id
            && proof.Kind == intent.Input.Kind && proof.Outcome == OperationOutcome.Completed
            && JournalPersistence.Hash(movement) == JournalPersistence.Hash(Funding(read, bill, intent.Input, proof)),
            "Carried bill debit differs from the verified native outcome.");
    }
}
