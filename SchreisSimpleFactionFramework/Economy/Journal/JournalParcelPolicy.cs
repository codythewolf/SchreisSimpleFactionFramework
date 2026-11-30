using System;
using System.Collections.Immutable;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed partial class JournalParcelPolicy(JournalCurrencyPlanner planner, JournalParcelDomain domain, JournalInventoryProvider inventory,
    Action<Caller, LedgerDefinition, EconomyRight> ledgerRight, System.Func<string, IServerPlayer> online)
{
    internal static string Root(JournalReadView read, JournalRequest request)
    {
        if (request.Action is "parcel.refund-open" or "parcel.register-ledger") return JournalLedgerAdapter.Input<JournalParcelLink>(request).Root;
        return read.Transaction(request.TransactionId)?.Terms is { Kind: JournalTransactionKind.Refund } refund ? refund.OriginalTransactionId! : request.TransactionId;
    }
    internal static void Participant(Caller caller, JournalParcelOrder order)
    { if (!caller.HasPrivilege(Privilege.controlserver)) Require(caller.Player?.PlayerUID == order.Buyer, "Only the recorded buyer or an administrator may resume this payment."); }
    internal static string SellerLedger(JournalReadView read, Party seller)
        => JournalParcelPayments.IdFor(JournalPersistence.Hash(new { World = read.WorldId, Seller = seller })[..32].ToLowerInvariant(), "seller-ledger");
    internal static TransactionTerms RegistrationTerms(JournalParcelOrder order, string root, string ledger)
        => new(JournalTransactionKind.LedgerAdministration, new("parcel-ledger", ledger), order.Seller, order.Seller,
            ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal), null, null) { ContextJson = JournalLedgerAdapter.Json(new JournalParcelLink(root)) };
    internal void Authorize(Caller caller, JournalReadView read, JournalRequest request)
    {
        if (request.Action == "parcel.open")
        {
            var order = JournalLedgerAdapter.Input<JournalParcelOrder>(request); Id(request.Id); Id(order.Parcel); Id(order.Listing);
            if (order.Unowned && order.Amount == 0) Require(order.Currency == "" && order.Source == null, "A free offer has no currency source.");
            else { Currency(order.Currency); Amount(order.Amount); }
            Hash(order.Snapshot); Hash(order.Policy); Hash(order.Catalogue); Hash(order.Taxes);
            Require(request.Id == request.TransactionId && caller.Player?.PlayerUID == order.Buyer && request.Actor == order.Buyer, "Purchase opening requires its actual player caller.");
            if (read.Request(request.Id) != null) { JournalRequests.Match(request, read.Request(request.Id)!); return; }
            domain.ValidateLive(caller, order);
            if (order.Amount > 0) planner.RequireCurrency(read, order.Currency);
            if (order.Source != null) ledgerRight(caller, read.Ledger(order.Source) ?? throw new InvalidOperationException("Unknown source ledger."), EconomyRight.Pay);
            return;
        }
        string root = Root(read, request); var data = JournalParcelPayments.Order(read, root); Participant(caller, data);
        if (read.Request(request.Id) != null) { JournalRequests.Match(request, read.Request(request.Id)!); return; }
        var sale = read.Transaction(root)!; var transaction = read.Transaction(request.TransactionId);
        if (data.Unowned && AuthorizeAcquisition(read, request, sale)) return;
        Require(!data.Unowned || request.Action is "parcel.domain" or "parcel.cancel-intent" or "parcel.abort-proof", "Unsupported acquisition stage.");
        switch (request.Action)
        {
            case "inventory.prepare":
                var input = JournalLedgerAdapter.Input<JournalInventoryInput>(request);
                Require(!sale.NeedsReview && input.Player == data.Buyer && input.Currency == data.Currency && input.Amount == data.Amount, "Native intent differs from parcel payment.");
                if (request.TransactionId == root)
                    Require(data.Source == null && input.Kind == EvidenceKind.InventoryFunding && sale.Operation?.Outcome == OperationOutcome.Prepared
                        && sale.Currencies[data.Currency].Collected == 0 && request.Id == JournalParcelPayments.IdFor(root, "native-funding"), "Invalid purchase funding intent.");
                else Require(transaction?.Terms.Kind == JournalTransactionKind.Refund && transaction.Terms.OriginalTransactionId == root
                    && input.Kind == EvidenceKind.InventoryDelivery && transaction.Currencies[data.Currency].Collected == 0, "Invalid refund delivery intent.");
                break;
            case "parcel.native-fund":
                Require(request.TransactionId == root && data.Source == null, "Ledger purchase cannot claim native funding."); Plan(read, request, EvidenceKind.InventoryFunding); break;
            case "parcel.domain": Require(request.TransactionId == root && sale.Operation != null, "Missing purchase domain intent."); break;
            case "parcel.collect": Require(request.TransactionId == root && data.Source != null && sale.Reservation != null && sale.Operation?.Outcome == OperationOutcome.Completed, "Ownership receipt must precede reserved collection."); break;
            case "parcel.deliver":
                Require(request.TransactionId == root && sale.Operation?.Outcome == OperationOutcome.Completed && sale.Currencies[data.Currency].AvailableHeld == data.Amount, "Seller has no completed funded purchase.");
                domain.SellerAvailable(data.Seller, acceptedOwnership: true); break;
            case "parcel.cancel":
                Require(request.TransactionId == root && sale.Operation?.Outcome == OperationOutcome.NotCompleted && sale.Currencies[data.Currency].Collected == 0
                    && (sale.InventoryPlans == null || sale.InventoryPlans.Values.All(p => p.Cancelled)), "Purchase funding/domain outcome prevents cancellation."); break;
            case "parcel.refund-open":
                Require(data.Source == null && request.Id == request.TransactionId && request.Id == JournalParcelPayments.IdFor(root, "refund")
                    && sale.Operation?.Outcome == OperationOutcome.NotCompleted && sale.Currencies[data.Currency].AvailableHeld == data.Amount, "Refund requires existing funds and proven noncompletion."); break;
            case "parcel.refund-deliver":
                Require(transaction?.Terms.Kind == JournalTransactionKind.Refund && transaction.Terms.OriginalTransactionId == root && sale.Operation?.Outcome == OperationOutcome.NotCompleted, "Not a failed purchase refund.");
                Plan(read, request, EvidenceKind.InventoryDelivery); break;
            case "parcel.cancel-intent":
                var cancelled = Plan(read, request, null); var player = Player(cancelled.Input.Player);
                Require(inventory.CanCancel(cancelled.Id, player), "Native completion or uncertain images prevent cancellation."); break;
            case "parcel.abort-proof":
                var step = JournalLedgerAdapter.Input<JournalInventoryStep>(request);
                Require(transaction?.InventoryPlans?.GetValueOrDefault(step.Operation)?.Cancelled == true, "Native cancellation must precede its restoration proof."); break;
            case "parcel.register-ledger":
                Require(request.Id == request.TransactionId && request.Id == JournalParcelPayments.IdFor(root, "register-ledger") && read.Ledger(data.Seller) == null
                    && sale.Operation?.Outcome == OperationOutcome.Completed && sale.Currencies[data.Currency].Collected == data.Amount, "Seller ledger registration requires funded ownership evidence."); domain.SellerAvailable(data.Seller, acceptedOwnership: true); break;
            default: throw new UnauthorizedAccessException("Unknown parcel journal action.");
        }
    }
    private IServerPlayer Player(string uid)
        => online(uid);
    private static JournalInventoryIntent Plan(JournalReadView read, JournalRequest request, EvidenceKind? kind)
    {
        var step = JournalLedgerAdapter.Input<JournalInventoryStep>(request);
        var plan = read.Transaction(request.TransactionId)?.InventoryPlans?.GetValueOrDefault(step.Operation) ?? throw new InvalidOperationException("Unknown purchase inventory intent.");
        Require(!plan.Cancelled && (kind == null || plan.Input.Kind == kind), "Wrong or cancelled native intent."); return plan;
    }
    private static bool Same(object a, object b) => JournalPersistence.Hash(a) == JournalPersistence.Hash(b);
    internal void Commit(JournalReadView read, JournalCommit commit)
    {
        var request = commit.Request; var events = commit.Events;
        if (request.Action == "parcel.open")
        {
            var order = JournalLedgerAdapter.Input<JournalParcelOrder>(request);
            if (order.Unowned) { Require(Same(events.Select(e => e.Payload).ToImmutableArray(), AcquisitionOpening(read, request.Id, order)), "Acquisition differs from the accepted offer."); return; }
            var expected = order.Source == null ? ImmutableArray.Create<JournalPayload>(new TransactionOpened(JournalParcelPayments.Terms(read, order)), new ExternalPrepared(JournalParcelPayments.IdFor(request.Id, "domain")))
                : [new TransactionOpened(JournalParcelPayments.Terms(read, order)), new FundingReserved(planner.ParcelReservation(read, request.Id, order.Source, order.Currency, order.Amount)), new ExternalPrepared(JournalParcelPayments.IdFor(request.Id, "domain"))];
            Require(Same(events.Select(e => e.Payload).ToImmutableArray(), expected), "Purchase opening/reservation differs from its accepted quote."); return;
        }
        string root = Root(read, request); var data = JournalParcelPayments.Order(read, root); var sale = read.Transaction(root)!;
        if (data.Unowned && CommitAcquisition(read, commit, sale)) return;
        if (request.Action == "parcel.cancel")
        {
            Require(events[^1].Payload is TransactionCancelled && (sale.Reservation == null ? events.Length == 1 : events.Length == 2
                && events[0].Payload is ReservationReleased release && release.ReservationId == sale.Reservation.Id), "Invalid cancellation/release."); return;
        }
        if (request.Action == "parcel.register-ledger")
        {
            Require(events.Length == 2 && events[0].Payload is TransactionOpened open && Same(open.Terms, RegistrationTerms(data, root, SellerLedger(read, data.Seller)))
                && events[1].Payload is LedgerRegistered registered && registered.Ledger == new LedgerDefinition(SellerLedger(read, data.Seller), data.Seller, 0, false, false), "Invalid seller ledger registration."); return;
        }
        Require(events.Length == 1, "A purchase stage contains one action."); var payload = events[0].Payload;
        switch (request.Action)
        {
            case "inventory.prepare": Require(payload is InventoryIntentRecorded plan && plan.Input == JournalLedgerAdapter.Input<JournalInventoryInput>(request), "Native intent payload differs."); break;
            case "parcel.native-fund": Require(payload is FundingCommitted { HoldCredit: true, ReservationId: null }, "Invalid native funding payload."); break;
            case "parcel.domain": Require(payload is ExternalObserved observed && observed.Evidence.Id == sale.Operation!.Id, "Invalid ownership proof payload."); break;
            case "parcel.collect": Require(payload is FundingCommitted { HoldCredit: true } funding && funding.ReservationId == sale.Reservation!.Id, "Invalid reserved collection payload."); break;
            case "parcel.deliver": Require(payload is HeldDelivered, "Invalid seller delivery payload."); break;
            case "parcel.refund-open": Require(payload is TransactionOpened refund && Same(refund.Terms, JournalParcelPayments.RefundTerms(read, root)), "Refund terms differ from failed purchase."); break;
            case "parcel.refund-deliver": Require(payload is FundingCommitted { HoldCredit: false, ReservationId: null }, "Invalid refund settlement payload."); break;
            case "parcel.cancel-intent": Require(payload is InventoryIntentCancelled cancelled && cancelled.OperationId == JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation, "Invalid native cancellation payload."); break;
            case "parcel.abort-proof": Require(payload is EvidenceRecorded evidence && evidence.Evidence.Id == JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation && evidence.Evidence.Outcome == OperationOutcome.NotCompleted, "Invalid restoration evidence."); break;
            default: throw new UnauthorizedAccessException("Unknown parcel commit.");
        }
    }
    internal void Movement(JournalReadView read, JournalRequest request, MoneyMovement movement)
    {
        string root = Root(read, request); var order = JournalParcelPayments.Order(read, root); MoneyMovement expected;
        if (order.Unowned)
        {
            var acquisition = AcquisitionMovement(read, request, movement);
            Require(acquisition != null && Same(acquisition, movement), "Acquisition movement differs from the verified source.");
            return;
        }
        if (request.Action == "parcel.collect") expected = planner.CollectReservation(read, root);
        else if (request.Action == "parcel.deliver")
        {
            var target = read.Ledger(order.Seller) ?? throw new InvalidOperationException("Missing seller ledger."); expected = planner.ParcelDelivery(read, root, target.Id, order.Currency, order.Amount);
        }
        else
        {
            Require(request.Action is "parcel.native-fund" or "parcel.refund-deliver", "No currency adapter for this action."); var step = JournalLedgerAdapter.Input<JournalInventoryStep>(request);
            Require(movement.Evidence.Length == 1 && movement.Evidence[0].Id == step.Operation && movement.Evidence[0].Outcome == OperationOutcome.Completed
                && movement.Evidence[0].Kind == (request.Action == "parcel.native-fund" ? EvidenceKind.InventoryFunding : EvidenceKind.InventoryDelivery), "Native settlement lacks its completed receipt.");
            expected = JournalParcelPayments.InventoryMovement(read, root, order, movement.Evidence[0], request.Action == "parcel.refund-deliver");
        }
        Require(Same(expected, movement), "Parcel money movement differs from its verified currency plan.");
    }
    internal void Verify(OperationEvidence evidence)
    { if (evidence.Kind == EvidenceKind.DomainAction) domain.Verify(evidence); else inventory.VerifyEvidence(evidence); }
}
