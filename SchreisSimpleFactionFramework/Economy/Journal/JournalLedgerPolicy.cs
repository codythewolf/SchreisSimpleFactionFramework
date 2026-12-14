using System;
using System.Linq;
using System.Threading;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// Real ledger-only policy. External feature actions/evidence have no fallback.
internal sealed class JournalLedgerPolicy(ICoreServerAPI api, System.Func<string, FactionRecord?> factionLookup, JournalCurrencyPlanner planner, Action ensureWritable) : IJournalPolicy
{
    internal JournalInventoryPaymentPolicy? Inventory { get; set; }
    internal JournalCofferBackend? Coffers { get; set; }
    internal JournalParcelPolicy? Parcels { get; set; }
    internal JournalCatalogueAdapter? Catalogue { get; set; }
    internal JournalDissolutionAdapter? Dissolution { get; set; }
    internal JournalRecurringCharges? Billing { get; set; }
    internal JournalBillingInventory? BillingInventory { get; set; }
    internal JournalBillingResolution? BillingResolution { get; set; }
    internal JournalBillingCalendar? BillingCalendar { get; set; }
    internal JournalGameplayFees? GameplayFees { get; set; }
    private static bool ParcelRequest(JournalReadView read, JournalRequest request)
        => request.Action.StartsWith("parcel.", StringComparison.Ordinal) || request.Action == "inventory.prepare"
            && read.Transaction(request.TransactionId)?.Terms.Origin.Service is "parcelsale" or "parcelrefund" or "parcelpurchase";
    internal void RequireLedgerRight(Caller actual, LedgerDefinition ledger, EconomyRight right) => Right(actual, ledger, right);
    internal void RequireLedgerRecipient(Party recipient) => OwnerExists(recipient, true);
    private Caller? caller;
    private int thread;
    private JournalRequest? approved;
    private readonly object bindGate = new();

    // Notify after unbinding the caller, even when a later stage failed after a durable change.
    // Pure validation and idempotent replays do not advance the sequence.
    internal T RunTracked<T>(Caller actual, JournalCoordinator bank, Action changed, System.Func<T> action)
    {
        long before = bank.Read().Sequence;
        try { return Run(actual, action); }
        finally { if (bank.Read().Sequence != before) changed(); }
    }

    internal T Run<T>(Caller actual, System.Func<T> action)
    {
        lock (bindGate)
        {
            Require(caller == null, "Nested caller binding is not allowed."); ensureWritable();
            caller = actual ?? throw new ArgumentNullException(nameof(actual)); thread = Environment.CurrentManagedThreadId;
            try { return action(); } finally { caller = null; thread = 0; approved = null; }
        }
    }
    private Caller Caller(string actor)
    {
        ensureWritable();
        if (caller == null || thread != Environment.CurrentManagedThreadId || EconomyService.Actor(caller) != actor)
            throw new UnauthorizedAccessException("Ledger actor is not bound to the actual synchronous caller.");
        return caller;
    }
    private static string Kind(Party owner) => owner.Kind switch { PartyKind.Player => "player", PartyKind.Faction => "faction", PartyKind.Server => "server", _ => throw new InvalidOperationException("System endpoints cannot own ledgers.") };
    private void OwnerExists(Party owner, bool changing)
    {
        Party(owner);
        if (owner.Kind == PartyKind.Player) Require(api.PlayerData.GetPlayerDataByUid(owner.Id) != null, "Unknown player ledger owner.");
        else if (owner.Kind == PartyKind.Faction)
        {
            var faction = factionLookup(owner.Id) ?? throw new InvalidOperationException("Unknown faction ledger owner.");
            if (changing) FactionAuthorization.RequireAvailable(faction);
        }
        else Require(owner.Kind == PartyKind.Server, "Invalid ledger owner.");
    }
    private LedgerDefinition Ledger(JournalReadView state, string id)
        => state.Ledger(id) ?? throw new InvalidOperationException("Unknown ledger.");
    private void Right(Caller actual, LedgerDefinition ledger, EconomyRight right)
    {
        OwnerExists(ledger.Owner, right != EconomyRight.View);
        EconomyAuthorization.Require(actual, Kind(ledger.Owner), ledger.Owner.Id, right, factionLookup);
    }
    private static void Admin(Caller actual)
    { if (!actual.HasPrivilege(Privilege.controlserver)) throw new UnauthorizedAccessException("Administrator privilege required."); }

    private void RequireCorrection(Caller caller, JournalReadView state, JournalRequest request, string id, string reason)
    {
        Admin(caller);
        Reason(reason);
        if (state.Request(request.Id) != null) return; // The coordinator still checks the immutable request fingerprint.
        var ledger = Ledger(state, id);
        OwnerExists(ledger.Owner, true);
        Require(ledger.Frozen && !ledger.Closed && ledger.DissolutionApproval == null, "Freeze an open ledger before applying an explicit correction.");
        Require(!state.HasReservations(id), "Resolve reserved payments before correcting this ledger.");
        Require(!state.HasPendingInventory(ledger.Owner), "Resolve pending inventory transactions before correcting this ledger.");
    }
    public void AuthorizeRequest(JournalReadView state, JournalRequest request)
    {
        var actual = Caller(request.Actor);
        if (request.Action == "billing.resolve")
        {
            (BillingResolution ?? throw new UnauthorizedAccessException("Held bill resolution is unavailable.")).Authorize(actual, request);
            return;
        }
        if (JournalBillingInventory.Handles(state, request))
        {
            (BillingInventory ?? throw new UnauthorizedAccessException("Carried bill payments are unavailable.")).Authorize(actual, state, request);
            return;
        }
        if (request.Action.StartsWith("billing.", StringComparison.Ordinal))
        {
            (Billing ?? throw new UnauthorizedAccessException("Recurring billing adapter is unavailable.")).Authorize(actual, state, request);
            return;
        }
        if (request.Action.StartsWith("dissolution.", StringComparison.Ordinal))
        {
            (Dissolution ?? throw new UnauthorizedAccessException("Dissolution adapter is unavailable.")).Authorize(actual, state, request);
            return;
        }
        if (request.Action is "catalogue.startup" or "catalogue.edit" or "catalogue.reload")
        {
            (Catalogue ?? throw new UnauthorizedAccessException("Startup catalogue changes are disabled.")).Authorize(actual, state, request);
            return;
        }
        if (JournalGameplayFees.Handles(state, request))
        { (GameplayFees ?? throw new UnauthorizedAccessException("Gameplay fee adapter is not enabled.")).Authorize(actual, state, request); return; }
        if (ParcelRequest(state, request))
        { (Parcels ?? throw new UnauthorizedAccessException("Parcel payment adapter is not enabled.")).Authorize(actual, state, request); return; }
        if (request.Action.StartsWith("coffer.", StringComparison.Ordinal))
        { (Coffers ?? throw new UnauthorizedAccessException("Coffer adapter is not enabled.")).Authorize(actual, state, request); return; }
        if (request.Action.StartsWith("inventory.", StringComparison.Ordinal))
        { (Inventory ?? throw new UnauthorizedAccessException("Inventory payment adapter is not enabled.")).Authorize(actual, state, request); return; }
        switch (request.Action)
        {
            case "ledger.register":
                var registration = JournalLedgerAdapter.Input<JournalLedgerRegistration>(request);
                Id(registration.Ledger);
                var ledger = new LedgerDefinition(registration.Ledger, registration.Owner, 0, false, false);
                if (registration.PayingLedger == null)
                    Right(actual, ledger, registration.Right ?? EconomyRight.Deposit);
                else
                {
                    Require(registration.Right == null, "Recipient registration does not grant ledger access.");
                    var payer = Ledger(state, registration.PayingLedger);
                    Require(payer.Owner != registration.Owner && !payer.Closed && !payer.Frozen, "A separate, available paying ledger is required.");
                    Right(actual, payer, EconomyRight.Pay);
                    RequireLedgerRecipient(registration.Owner);
                }
                break;
            case "ledger.freeze":
                Admin(actual); Reason(JournalLedgerAdapter.Input<JournalLedgerFreeze>(request).Reason); break;
            case "ledger.issue":
                Admin(actual); var issue = JournalLedgerAdapter.Input<JournalLedgerIssue>(request);
                RequireCorrection(actual, state, request, issue.Ledger, issue.Reason); break;
            case "ledger.remove":
                Admin(actual); var remove = JournalLedgerAdapter.Input<JournalLedgerRemoval>(request);
                RequireCorrection(actual, state, request, remove.Ledger, remove.Reason); break;
            case "ledger.recover":
                Admin(actual);
                var recovery = JournalLedgerAdapter.Input<LedgerRecoveryRequested>(request);
                Id(recovery.Target); Reason(recovery.Reason);
                Require(request.Id == request.TransactionId && state.Transaction(recovery.Target) != null, "Unknown recovery target.");
                break;
            case "ledger.payment-open": case "ledger.payment-attempt":
                var payment = JournalLedgerAdapter.Input<JournalLedgerPayment>(request); Amount(payment.Amount); Currency(payment.Currency);
                var source = Ledger(state, payment.Source);
                Require(payment.Source != payment.Target, "Source and recipient must differ."); Right(actual, source, EconomyRight.Pay);
                if (state.Request(request.Id) == null) BillingCalendar?.RequireFundsAvailable(source.Owner, payment.Currency);
                OwnerExists(Ledger(state, payment.Target).Owner, true); break;
            default: throw new UnauthorizedAccessException("This request requires an implemented feature/recovery adapter.");
        }
    }
    public void AuthorizeCommit(JournalReadView state, JournalCommit commit)
    {
        AuthorizeRequest(state, commit.Request); var request = commit.Request; var events = commit.Events;
        if (BillingCalendar != null)
            foreach (var reservation in events.Select(e => e.Payload).OfType<FundingReserved>())
                foreach (var coin in reservation.Reservation.Coins)
                    BillingCalendar.RequireFundsAvailable(Ledger(state, coin.LedgerId).Owner, coin.Currency);
        if (request.Action == "billing.resolve")
        {
            BillingResolution!.VerifyCommit(state, commit); approved = request;
            return;
        }
        if (JournalBillingInventory.Handles(state, request))
        {
            BillingInventory!.VerifyCommit(commit); approved = request;
            return;
        }
        if (request.Action.StartsWith("billing.", StringComparison.Ordinal))
        {
            Billing!.VerifyCommit(state, commit); approved = request;
            return;
        }
        if (request.Action.StartsWith("dissolution.", StringComparison.Ordinal))
        {
            Dissolution!.VerifyCommit(state, commit); approved = request;
            return;
        }
        if (request.Action is "catalogue.startup" or "catalogue.edit" or "catalogue.reload")
        {
            Catalogue!.VerifyCommit(state, commit); approved = request;
            return;
        }
        if (JournalGameplayFees.Handles(state, request))
        { GameplayFees!.ValidateCommit(state, commit); approved = request; return; }
        if (ParcelRequest(state, request))
        { Parcels!.Commit(state, commit); approved = request; return; }
        if (request.Action.StartsWith("coffer.", StringComparison.Ordinal))
        { Coffers!.ValidateCommit(state, commit); approved = request; return; }
        if (request.Action.StartsWith("inventory.", StringComparison.Ordinal))
        { Inventory!.Commit(Caller(request.Actor), state, commit); approved = request; return; }
        var existing = state.Transaction(request.TransactionId);
        TransactionTerms Expected(JournalTransactionKind kind, string origin, Party payer, Party payee, string? tag = null, long amount = 0)
            => JournalLedgerAdapter.Terms(kind, origin, payer, payee, tag, amount);
        void Open(TransactionTerms terms)
        { Require(events[0].Payload is TransactionOpened opened && JournalPersistence.Hash(opened.Terms) == JournalPersistence.Hash(terms), "Ledger request terms differ from the accepted business input."); }
        switch (request.Action)
        {
            case "ledger.register":
                var reg = JournalLedgerAdapter.Input<JournalLedgerRegistration>(request); Require(events.Length == 2 && events[1].Payload is LedgerRegistered r
                    && r.Ledger == new LedgerDefinition(reg.Ledger, reg.Owner, 0, false, false), "Invalid ledger registration payload.");
                Open(Expected(JournalTransactionKind.LedgerAdministration, reg.Ledger, reg.Owner, reg.Owner)); break;
            case "ledger.freeze":
                var freeze = JournalLedgerAdapter.Input<JournalLedgerFreeze>(request); var old = Ledger(state, freeze.Ledger); Text(freeze.Reason);
                Require(events.Length == 2 && events[1].Payload is LedgerStatusChanged s && s == new LedgerStatusChanged(old.Id, old.Revision, freeze.Frozen, old.Closed, freeze.Reason), "Invalid freeze payload.");
                Open(Expected(JournalTransactionKind.LedgerAdministration, old.Id, old.Owner, old.Owner)); break;
            case "ledger.issue":
                var issue = JournalLedgerAdapter.Input<JournalLedgerIssue>(request); var target = Ledger(state, issue.Ledger); OwnerExists(target.Owner, true); Text(issue.Reason);
                Require(events.Length == 2 && events[1].Payload is AdjustmentCommitted a && a.Reason == issue.Reason, "Invalid correction payload.");
                Open(Expected(JournalTransactionKind.Adjustment, target.Id, new(PartyKind.System, "adjustment"), target.Owner, issue.Currency, checked(issue.Quantity * planner.UnitValue(state, issue.Currency, issue.Entry)))); break;
            case "ledger.remove":
                var remove = JournalLedgerAdapter.Input<JournalLedgerRemoval>(request);
                var corrected = Ledger(state, remove.Ledger);
                long value = checked(remove.Quantity * planner.CorrectionCoin(state, corrected.Id, remove.Currency, remove.Group).UnitValue);
                Require(events.Length == 2 && events[1].Payload is AdjustmentCommitted reduction && reduction.Reason == remove.Reason, "Invalid correction payload.");
                Open(Expected(JournalTransactionKind.Adjustment, corrected.Id, corrected.Owner, new(PartyKind.System, "adjustment"), remove.Currency, value));
                break;
            case "ledger.recover":
                var recovery = JournalLedgerAdapter.Input<LedgerRecoveryRequested>(request);
                Require(events.Length == 2 && events[1].Payload is LedgerRecoveryRequested logged && logged == recovery, "Invalid recovery audit payload.");
                Open(JournalLedgerAdapter.RecoveryTerms(state.Transaction(recovery.Target)!));
                break;
            default:
                var pay = JournalLedgerAdapter.Input<JournalLedgerPayment>(request);
                var expected = Expected(JournalTransactionKind.Transfer, request.TransactionId, Ledger(state, pay.Source).Owner, Ledger(state, pay.Target).Owner, pay.Currency, pay.Amount);
                Require(events.Length == 1, "A ledger payment stage contains exactly one action.");
                if (request.Action == "ledger.payment-open") Open(expected);
                else
                {
                    Require(existing != null && JournalPersistence.Hash(existing.Terms) == JournalPersistence.Hash(expected), "Payment attempt differs from its original terms.");
                    Require(events[0].Payload is FundingCommitted { HoldCredit: false, ReservationId: null } or AttemptRejected, "Unsupported payment attempt payload.");
                }
                break;
        }
        approved = request;
    }
    public void ValidateMovement(JournalReadView state, JournalEvent entry, MoneyMovement movement)
    {
        _ = Caller(entry.Actor);
        Require(approved != null && approved.Id == entry.RequestId && approved.TransactionId == entry.TransactionId, "Movement has no verified business request.");
        if (approved.Action == "billing.resolve") { BillingResolution!.VerifyMovement(state, approved, movement); return; }
        if (JournalBillingInventory.Handles(state, approved)) { BillingInventory!.VerifyMovement(state, approved, movement); return; }
        if (approved.Action.StartsWith("billing.", StringComparison.Ordinal)) { Billing!.VerifyMovement(state, approved, movement); return; }
        if (BillingCalendar != null && approved.Action is not ("catalogue.startup" or "catalogue.edit" or "catalogue.reload" or "ledger.issue"))
            foreach (var debit in movement.Postings.Where(p => p.Delta < 0 && p.Endpoint.Kind == EndpointKind.Ledger))
                BillingCalendar.RequireFundsAvailable(Ledger(state, debit.Endpoint.Id).Owner, debit.Currency);
        if (approved.Action == "dissolution.post") { Dissolution!.VerifyMovement(state, approved, movement); return; }
        if (approved.Action is "catalogue.startup" or "catalogue.edit" or "catalogue.reload") { Catalogue!.VerifyMovement(state, approved, movement); return; }
        if (JournalGameplayFees.Handles(state, approved)) { GameplayFees!.ValidateMovement(state, approved, movement); return; }
        if (approved.Action.StartsWith("parcel.", StringComparison.Ordinal)) { Parcels!.Movement(state, approved, movement); return; }
        if (approved.Action.StartsWith("inventory.", StringComparison.Ordinal)) { Inventory!.Movement(state, approved, movement); return; }
        MoneyMovement expected;
        if (entry.Payload is FundingCommitted)
        {
            Require(approved.Action == "ledger.payment-attempt", "External funding provider is unavailable.");
            var pay = JournalLedgerAdapter.Input<JournalLedgerPayment>(approved);
            expected = planner.Transfer(state, entry.RequestId, pay.Source, pay.Target, pay.Currency, pay.Amount);
        }
        else if (entry.Payload is AdjustmentCommitted && approved.Action == "ledger.issue")
        {
            var issue = JournalLedgerAdapter.Input<JournalLedgerIssue>(approved);
            expected = planner.Issue(state, entry.RequestId, issue.Ledger, issue.Currency, issue.Entry, issue.Quantity);
        }
        else if (entry.Payload is AdjustmentCommitted && approved.Action == "ledger.remove")
        {
            var remove = JournalLedgerAdapter.Input<JournalLedgerRemoval>(approved);
            expected = planner.Remove(state, remove.Ledger, remove.Currency, remove.Group, remove.Quantity);
        }
        else throw new UnauthorizedAccessException("No movement adapter is registered for this action.");
        Require(JournalPersistence.Hash(expected) == JournalPersistence.Hash(movement), "Currency movement differs from the shared native planner.");
    }
    internal JournalInventoryProvider? InventoryProvider { get; set; }
    public void VerifyEvidence(JournalReadView state, JournalEvent entry, OperationEvidence evidence)
    {
        if (InventoryProvider == null) throw new UnauthorizedAccessException("No external evidence provider is registered for this ledger-only adapter.");
        _ = Caller(entry.Actor);
        Require(approved?.Id == entry.RequestId && approved.TransactionId == entry.TransactionId, "Evidence has no verified business request.");
        if (JournalBillingInventory.Handles(state, approved)) { InventoryProvider.VerifyEvidence(evidence); return; }
        if (JournalGameplayFees.Handles(state, approved)) { GameplayFees!.Verify(evidence); return; }
        if (approved.Action.StartsWith("parcel.", StringComparison.Ordinal)) { Parcels!.Verify(evidence); return; }
        if (approved.Action == JournalInventoryPayments.WalletCompletionAction)
        { InventoryProvider.VerifyWalletCompletionEvidence(approved.Id, evidence); return; }
        if (InventoryProvider != null && approved.Action.StartsWith("inventory.", StringComparison.Ordinal) && evidence.Kind is EvidenceKind.InventoryFunding or EvidenceKind.InventoryDelivery)
        { InventoryProvider.VerifyEvidence(evidence); return; }
        throw new UnauthorizedAccessException("No external evidence provider is registered for this action.");
    }
    public void AuthorizeMaintenance(JournalReadView state, string actor, string action)
    { Admin(Caller(actor)); Require(action is "archive" or "retire", "Unknown maintenance action."); }
    public bool CanArchive(JournalReadView state, TransactionSummary transaction)
        => transaction.Terms.Origin.Service is "ledger" or "ledger-recovery" && transaction.Operation == null && transaction.Evidence.IsEmpty
            && transaction.Terms.Kind is JournalTransactionKind.Transfer or JournalTransactionKind.Adjustment or JournalTransactionKind.LedgerAdministration;
}
