using System;
using System.Collections.Immutable;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalRecurringBill(RecurringChargeTerms Issued, RecurringChargeTerms Current, string ChangeReason);
internal sealed record JournalManualCharge(string Ledger, string Basis);
internal sealed record JournalForgivenessOrder(ParcelTaxCollectionBill Bill, string Reason);

// The corresponding feature owns eligibility and the bill calculation. This
// boundary resolves current terms by ID so submitted deltas cannot supply them.
internal sealed record JournalBillingEnvironment(System.Func<string, JournalRecurringBill?> Bill,
    System.Func<Party, bool> CreditorAvailable, Action<Caller, string, RecurringChargeTerms, LedgerDefinition>? ManualCollection = null,
    Action<Caller, string, RecurringChargeTerms>? InventoryCollection = null,
    System.Func<Caller, string, ParcelTaxCollectionBill>? Forgiveness = null, System.Func<double>? GameDay = null);

internal sealed class JournalRecurringCharges(JournalCoordinator bank, JournalLedgerPolicy policy, JournalCurrencyPlanner planner,
    JournalLedgerAdapter ledgers, JournalBillingEnvironment environment, Action<int> capacity, Action changed)
{
    internal long FinancialSequence { get; private set; } = bank.Read().RecurringCharges
        .Where(t => t.Currencies.Values.Any(p => p.Collected > 0)).Select(t => t.LastSequence).DefaultIfEmpty().Max();
    private static Caller Console() => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private static string SyncId(string bill, long revision) => JournalInventoryPayments.IdFor(bill, "billing-sync-" + revision.ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal TransactionSummary? Read(string bill) => bank.Read().Transaction(bill);
    internal string FormatAmount(string tag, long value) => planner.FormatAmount(bank.Read(), tag, value);
    internal bool InventoryPending(string bill) => bank.Read().PendingBillDebits.Contains(bill);

    internal ParcelTaxForgiveness? RecordedForgiveness(Caller caller, string token, out string? billId)
    {
        var read = bank.Read();
        billId = read.Request(token)?.TransactionId;
        if (billId == null) return null;
        var forgiveness = read.Transaction(billId)?.Forgiveness;
        Require(forgiveness?.Id == token && forgiveness.Actor == EconomyService.Actor(caller), "This confirmation does not belong to your tax forgiveness request.");
        return forgiveness;
    }

    internal void RequireForgivable(string id) => RequireForgivable(bank.Read(), id);

    private static void RequireForgivable(JournalReadView read, string id)
    {
        if (read.Transaction(id) is not { } charge) return;
        _ = Existing(read, id);
        if (HasPendingInventory(charge) || charge.NeedsReview || charge.Reservation != null)
            throw new RecoveryRequiredException("Resolve the bill's pending funding before forgiving it.");
        Require(!charge.Cancelled && charge.Currencies.Values.All(p => p.Collected == 0), "Only an unpaid, unfunded bill can be forgiven.");
    }

    internal ParcelTaxForgiveness Forgive(Caller caller, string token, ParcelTaxCollectionBill bill, string reason, DateTimeOffset utc)
        => Run(caller, () =>
        {
            var read = bank.Read();
            var request = new JournalRequest(token, bill.CycleId, EconomyService.Actor(caller), "billing.forgive",
                JournalLedgerAdapter.Json(new JournalForgivenessOrder(bill, reason)));
            Authorize(caller, read, request);
            Submit(read, request, ForgivenessEvents(read, request), utc);
            return bank.Read().Transaction(bill.CycleId)!.Forgiveness!;
        });

    private ImmutableArray<JournalPayload> ForgivenessEvents(JournalReadView read, JournalRequest request)
    {
        var order = JournalLedgerAdapter.Input<JournalForgivenessOrder>(request);
        RequireForgivable(read, request.TransactionId);
        var changes = Changes(read, request.TransactionId);
        var proposed = changes.OfType<ChargeRevised>().SingleOrDefault()?.Terms ?? changes.OfType<TransactionOpened>().SingleOrDefault()?.Terms
            ?? Existing(read, request.TransactionId).Terms;
        Require(!changes.Any(e => e is ChargeWaived) && proposed.Amounts.Count == 1 && proposed.Amounts.GetValueOrDefault(order.Bill.Currency) == order.Bill.Amount,
            "The bill's assessment changed. Request a fresh preview.");
        double day = (environment.GameDay ?? throw new InvalidOperationException("Tax forgiveness requires the server calendar."))();
        return changes.Add(new ChargeWaived(order.Reason)
            { Forgiveness = new ParcelTaxForgiveness(request.Id, request.Actor, order.Reason, order.Bill.Amount, day) });
    }
    internal static bool HasPendingInventory(TransactionSummary charge) => charge.Terms.Origin.Service == "billing"
        && charge.Currencies.Values.All(p => p.Collected == 0)
        && charge.InventoryPlans?.Values.Any(p => !p.Cancelled
            || !charge.Evidence.Any(e => e.Id == p.Id && e.Outcome == OperationOutcome.NotCompleted)) == true;
    internal void RecordFinancialSequence(long sequence) => FinancialSequence = Math.Max(sequence, FinancialSequence);
    internal void AuthorizeInventoryCollection(Caller caller, JournalReadView read, string billId, string basis)
    {
        var authorize = environment.InventoryCollection ?? throw new UnauthorizedAccessException("Carried bill payment is unavailable.");
        var charge = Existing(read, billId);
        Require(caller.Player != null && !charge.Cancelled && !charge.NeedsReview && !HasPendingInventory(charge)
            && charge.Currencies.Values.All(p => p.Collected == 0) && basis == QuoteBasis(read, charge)
            && Changes(read, charge.Id).IsEmpty, "Bill terms, currency or funding changed. Request a new quote.");
        var terms = System.Text.Json.JsonSerializer.Deserialize<RecurringChargeTerms>(charge.Terms.ContextJson!, JournalLedgerAdapter.InputOptions)!;
        authorize(caller, charge.Id, terms);
    }
    internal bool NeedsSynchronization(string bill) => !Changes(bank.Read(), bill).IsEmpty;
    internal string QuoteBasis(string bill)
    {
        var read = bank.Read();
        return QuoteBasis(read, Existing(read, bill));
    }
    private static string QuoteBasis(JournalReadView read, TransactionSummary bill)
        => JournalPersistence.Hash(new { bill.Terms, read.CatalogueHash });

    internal TransactionSummary Synchronize(string bill, DateTimeOffset utc)
        => Run(() =>
        {
            var read = bank.Read();
            var current = read.Transaction(bill);
            var expected = Changes(read, bill);
            if (expected.IsEmpty) return current!;
            long revision = current?.Revision ?? 0;
            Submit(read, Request(SyncId(bill, revision), bill, "billing.synchronize"), expected, utc);
            return bank.Read().Transaction(bill)!;
        });

    internal TransactionSummary Collect(string bill, string attempt, DateTimeOffset utc)
    {
        Synchronize(bill, utc);
        return Attempt(Console(), Request(attempt, bill, "billing.collect"), utc);
    }

    internal TransactionSummary CollectFromLedger(Caller caller, string bill, string attempt, string ledger, string quotedBasis, DateTimeOffset utc)
        => Attempt(caller, ManualRequest(caller, bill, attempt, ledger, quotedBasis), utc);

    internal string PreviewLedger(Caller caller, string bill, string token, string ledger, DateTimeOffset utc)
    {
        Synchronize(bill, utc);
        var read = bank.Read();
        string basis = QuoteBasis(read, Existing(read, bill));
        var request = ManualRequest(caller, bill, token, ledger, basis);
        Authorize(caller, read, request);
        if (Posting(read, request) is AttemptRejected rejected) throw new InvalidOperationException(rejected.Reason);
        return basis;
    }

    private static JournalRequest ManualRequest(Caller caller, string bill, string token, string ledger, string basis)
        => new(token, bill, EconomyService.Actor(caller), "billing.collect-manual", JournalLedgerAdapter.Json(new JournalManualCharge(ledger, basis)));

    internal TransactionSummary Deliver(string bill, string attempt, DateTimeOffset utc)
    {
        var read = bank.Read();
        var transaction = Existing(read, bill);
        if (!transaction.Currencies.Values.Any(p => p.AvailableHeld > 0)) return transaction;
        var creditor = transaction.Terms.Payee;
        if (environment.CreditorAvailable(creditor)) EnsureCreditLedger(Console(), creditor, utc);
        return Attempt(Console(), Request(attempt, bill, "billing.deliver"), utc);
    }

    internal void EnsureCreditLedger(Caller caller, Party creditor, DateTimeOffset utc)
    {
        if (bank.Read().Ledger(creditor) != null) return;
        string ledger = JournalInventoryPayments.IdFor(creditor.Id, "billing-ledger-" + creditor.Kind);
        string request = JournalInventoryPayments.IdFor(ledger, "billing-register");
        ledgers.Register(caller, request, request, ledger, creditor, utc);
    }

    private TransactionSummary Attempt(Caller caller, JournalRequest request, DateTimeOffset utc)
        => Run(caller, () =>
        {
            var read = bank.Read();
            var transaction = Existing(read, request.TransactionId);
            if (read.Request(request.Id) is { } previous)
            {
                _ = JournalRequests.Match(request, previous);
                return transaction;
            }
            var progress = transaction.Currencies.Values.Single();
            if (request.Action == "billing.deliver" ? progress.AvailableHeld == 0 : transaction.Cancelled || progress.Collected != 0 || HasPendingInventory(transaction))
            {
                Require(request.Action != "billing.collect-manual", "This bill is no longer payable.");
                return transaction;
            }
            policy.AuthorizeRequest(read, request);
            Submit(read, request, [Posting(read, request)], utc);
            return bank.Read().Transaction(request.TransactionId)!;
        });

    private void Submit(JournalReadView read, JournalRequest request, ImmutableArray<JournalPayload> events, DateTimeOffset utc)
    {
        capacity(1);
        var receipt = bank.Submit(request, read.Transaction(request.TransactionId)?.Revision ?? 0, events, utc,
            events[0] is AttemptRejected ? RequestOutcome.Rejected : RequestOutcome.Accepted);
        if (events[0] is FundingCommitted or HeldDelivered) RecordFinancialSequence(receipt.LastSequence);
    }

    private T Run<T>(System.Func<T> action) => Run(Console(), action);

    private T Run<T>(Caller caller, System.Func<T> action)
    {
        long sequence = bank.Read().Sequence;
        try { return policy.Run(caller, action); }
        finally { if (sequence != bank.Read().Sequence) changed(); }
    }

    private static JournalRequest Request(string id, string bill, string action) => new(id, bill, EconomyService.Actor(Console()), action, "{}");
    private static TransactionSummary Existing(JournalReadView read, string bill)
    {
        var transaction = read.Transaction(bill);
        Require(transaction is { Terms.Kind: JournalTransactionKind.Charge } && transaction.Terms.Origin == new FeatureReference("billing", bill),
            "Unknown recurring charge.");
        return transaction!;
    }

    private ImmutableArray<JournalPayload> Changes(JournalReadView read, string bill)
    {
        var existing = read.Transaction(bill);
        if (existing != null)
        {
            _ = Existing(read, bill);
            if (existing.Cancelled || existing.Currencies.Values.Single().Collected > 0) return [];
        }
        var input = environment.Bill(bill) ?? throw new InvalidOperationException("Recurring bill is unavailable.");
        var issued = Terms(bill, input.Issued);
        var proposed = input.Current;
        bool treasuryAssignment = input.Issued.Kind == "parcel" && proposed.CreditorId == "server";
        Require(proposed.Kind == input.Issued.Kind && proposed.DueDay == input.Issued.DueDay
            && proposed.Currency == input.Issued.Currency && (proposed.CreditorId == input.Issued.CreditorId || treasuryAssignment)
            && proposed.Amount >= 0 && proposed.Amount <= input.Issued.Amount, "Bill changes may only reduce the amount or reassign its payer.");
        Require(input.Issued.Kind is "parcel" or "maintenance"
            || proposed.PayerKind == input.Issued.PayerKind && proposed.PayerId == input.Issued.PayerId,
            "Only parcel obligations can be reassigned.");
        if (existing == null) planner.RequireKnownCurrency(read, input.Issued.Currency);
        else
        {
            Require(JournalPersistence.Hash(existing.OriginalTerms) == JournalPersistence.Hash(issued), "Original recurring bill has changed.");
            Require(proposed.Amount <= existing.Currencies.Values.Single().Assessed, "A revised recurring charge cannot increase.");
        }
        var next = ImmutableArray.CreateBuilder<JournalPayload>(2);
        if (existing == null) next.Add(new TransactionOpened(issued));
        if (proposed.Amount == 0)
        {
            Text(input.ChangeReason);
            next.Add(new ChargeWaived(input.ChangeReason));
        }
        else
        {
            var terms = Terms(bill, proposed);
            if (JournalPersistence.Hash(existing?.Terms ?? issued) != JournalPersistence.Hash(terms))
            {
                Text(input.ChangeReason);
                next.Add(new ChargeRevised(terms, input.ChangeReason));
            }
        }
        if (existing != null && next.Count != 0 && HasPendingInventory(existing))
            throw new RecoveryRequiredException("Resolve the bill's carried payment before changing its terms.");
        return next.ToImmutable();
    }

    private static TransactionTerms Terms(string bill, RecurringChargeTerms terms)
    {
        Require(terms.Kind is "membership" or "parcel" or "maintenance" or "upkeep" && terms.DueDay >= 0, "Invalid recurring bill type or due date.");
        Party payer = terms.PayerKind switch
        {
            "player" => new(PartyKind.Player, terms.PayerId),
            "faction" => new(PartyKind.Faction, terms.PayerId),
            _ => throw new InvalidOperationException("Unknown recurring bill payer.")
        };
        Party creditor = terms.CreditorId == "server" ? new(PartyKind.Server, "server") : new(PartyKind.Faction, terms.CreditorId);
        Require((terms.Kind == "parcel" || (terms.Kind is "maintenance" or "upkeep") == (creditor.Kind == PartyKind.Server))
            && (terms.Kind != "membership" || payer.Kind == PartyKind.Player)
            && (terms.Kind != "upkeep" || payer.Kind == PartyKind.Faction), "Payer or creditor does not match the recurring bill type.");
        var origin = JournalLedgerAdapter.Terms(JournalTransactionKind.Charge, bill, payer, creditor, terms.Currency, terms.Amount);
        return origin with { Origin = new("billing", bill), ContextJson = JournalLedgerAdapter.Json(terms) };
    }

    private JournalPayload Posting(JournalReadView read, JournalRequest request)
    {
        var bill = Existing(read, request.TransactionId);
        var amount = bill.Currencies.Single();
        if (request.Action is "billing.collect" or "billing.collect-manual")
        {
            Require(!bill.Cancelled && amount.Value.Collected == 0 && !HasPendingInventory(bill) && Changes(read, bill.Id).IsEmpty,
                "Recurring bill was already collected or its terms must be synchronized.");
            try
            {
                var source = request.Action == "billing.collect-manual" ? read.Ledger(JournalLedgerAdapter.Input<JournalManualCharge>(request).Ledger)
                    : read.Ledger(bill.Terms.Payer);
                if (source == null) throw new InvalidOperationException("Payer ledger does not exist.");
                var movement = planner.Debit(read, request.Id, source.Id, new(EndpointKind.Held, bill.Id), amount.Key, amount.Value.Assessed);
                return new FundingCommitted(movement, true, null);
            }
            catch (Exception error) when (error is InvalidOperationException or System.IO.InvalidDataException)
            { return new AttemptRejected("billing-debit", error.Message); }
        }
        long held = amount.Value.AvailableHeld;
        Require(held > 0, "Recurring bill has no funds awaiting delivery.");
        try
        {
            Require(environment.CreditorAvailable(bill.Terms.Payee), "Creditor is unavailable.");
            var target = read.Ledger(bill.Terms.Payee) ?? throw new InvalidOperationException("Creditor ledger does not exist.");
            return new HeldDelivered(planner.CreditHeld(read, request.Id, bill.Id, target.Id, amount.Key, held));
        }
        catch (Exception error) when (error is InvalidOperationException or System.IO.InvalidDataException)
        { return new AttemptRejected("billing-credit", error.Message); }
    }

    internal void Authorize(Caller caller, JournalReadView read, JournalRequest request)
    {
        if (request.Action == "billing.forgive")
        {
            var authorize = environment.Forgiveness ?? throw new UnauthorizedAccessException("Tax forgiveness is unavailable.");
            var input = JournalLedgerAdapter.Input<JournalForgivenessOrder>(request);
            Require(input.Bill != null && request.TransactionId == input.Bill.CycleId && ParcelTaxData.ValidForgivenessReason(input.Reason), "Invalid tax forgiveness request.");
            Require(authorize(caller, request.TransactionId) == input.Bill, "The tax bill's balance or payer changed. Request a fresh preview.");
            RequireForgivable(read, request.TransactionId);
            return;
        }
        if (request.Action == "billing.collect-manual")
        {
            var authorize = environment.ManualCollection ?? throw new UnauthorizedAccessException("Manual bill payment is unavailable.");
            var input = JournalLedgerAdapter.Input<JournalManualCharge>(request);
            var transaction = Existing(read, request.TransactionId);
            Require(QuoteBasis(read, transaction) == input.Basis && Changes(read, transaction.Id).IsEmpty,
                "Bill terms or currency changed after preview. Request a new quote.");
            var ledger = read.Ledger(input.Ledger) ?? throw new InvalidOperationException("Unknown funding ledger.");
            policy.RequireLedgerRight(caller, ledger, EconomyRight.Pay);
            var terms = System.Text.Json.JsonSerializer.Deserialize<RecurringChargeTerms>(transaction.Terms.ContextJson!, JournalLedgerAdapter.InputOptions)!;
            authorize(caller, transaction.Id, terms, ledger);
            return;
        }
        Require(caller.Type == EnumCallerType.Console && caller.HasPrivilege(Privilege.controlserver)
            && request.PayloadJson == "{}" && request.Action is "billing.synchronize" or "billing.collect" or "billing.deliver",
            "Recurring billing requests require the server billing adapter.");
    }

    internal void VerifyCommit(JournalReadView read, JournalCommit commit)
    {
        var request = commit.Request;
        if (request.Action == "billing.forgive")
        {
            Require(commit.Receipt.Outcome == RequestOutcome.Accepted && JournalPersistence.Hash(ForgivenessEvents(read, request))
                == JournalPersistence.Hash(commit.Events.Select(e => e.Payload).ToImmutableArray()), "Tax forgiveness differs from the verified bill or reason.");
            return;
        }
        bool synchronization = request.Action == "billing.synchronize";
        if (synchronization)
            Require(request.Id == SyncId(request.TransactionId, read.Transaction(request.TransactionId)?.Revision ?? 0), "Wrong recurring bill revision.");
        else if (commit.Receipt.Outcome == RequestOutcome.Accepted)
        {
            Require(commit.Events.Length == 1 && (request.Action == "billing.deliver"
                ? commit.Events[0].Payload is HeldDelivered
                : commit.Events[0].Payload is FundingCommitted { HoldCredit: true, ReservationId: null }),
                "Recurring bill posting does not match its requested stage.");
            // The movement callback independently verifies the actual posting.
            return;
        }
        ImmutableArray<JournalPayload> expected = synchronization ? Changes(read, request.TransactionId) : [Posting(read, request)];
        Require(!expected.IsEmpty && expected.Length == commit.Events.Length
            && JournalPersistence.Hash(expected) == JournalPersistence.Hash(commit.Events.Select(e => e.Payload).ToImmutableArray())
            && commit.Receipt.Outcome == (expected[0] is AttemptRejected ? RequestOutcome.Rejected : RequestOutcome.Accepted),
            "Recurring bill journal entries differ from verified terms or funding.");
    }

    internal void VerifyMovement(JournalReadView read, JournalRequest request, MoneyMovement movement)
    {
        var expected = Posting(read, request) switch
        {
            FundingCommitted debit => debit.Movement,
            HeldDelivered credit => credit.Movement,
            _ => throw new InvalidOperationException("Recurring bill funding is unavailable.")
        };
        Require(JournalPersistence.Hash(expected) == JournalPersistence.Hash(movement), "Recurring bill movement differs from the shared currency planner.");
    }
}
