using System;
using System.Collections.Immutable;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed partial class JournalParcelPolicy
{
    internal CurrencyInventoryPlan AcquisitionPlan(JournalReadView read, JournalParcelOrder order)
        => AcquisitionPlan(read, order, out _);

    internal CurrencyInventoryPlan AcquisitionPlan(JournalReadView read, JournalParcelOrder order, out CurrencySelection? payment)
        => planner.PrepareConditionalInventory(read, online(order.Buyer), order.Requirements!.Value, order.Currency,
            order.Source == null ? order.Amount : 0, out payment);

    internal ImmutableArray<JournalPayload> AcquisitionOpening(JournalReadView read, string root, JournalParcelOrder order)
    {
        var plan = AcquisitionPlan(read, order);
        Require(planner.ConditionalInventoryValues(read, plan).SequenceEqual(order.InventoryAmounts!), "The currency value of the required items changed after preview.");
        var events = ImmutableArray.CreateBuilder<JournalPayload>();
        events.Add(new TransactionOpened(JournalParcelPayments.AcquisitionTerms(read, root, order)));
        if (order.Source is { } source)
            events.Add(new FundingReserved(planner.ParcelReservation(read, root, source, order.Currency, order.Amount)));
        events.Add(new ExternalPrepared(JournalParcelPayments.IdFor(root, "domain")));
        return events.ToImmutable();
    }

    internal CurrencyInventoryPlan AcquisitionReturn(JournalReadView read, TransactionSummary sale, ConditionalDebit debit)
    {
        var posted = sale.DebitStates?.GetValueOrDefault(debit.Id)?.Posted ?? throw new InvalidOperationException("No posted inventory debit to return.");
        var record = inventory.Find(posted.Id) ?? throw new RecoveryRequiredException("Missing original inventory debit receipt.");
        return planner.PrepareConditionalReturn(read, online(debit.Source.Id), debit, record.Operation);
    }

    private bool AuthorizeAcquisition(JournalReadView read, JournalRequest request, TransactionSummary sale)
    {
        switch (request.Action)
        {
            case "inventory.prepare":
                var input = JournalLedgerAdapter.Input<JournalInventoryInput>(request);
                Require(input.DebitId != null, "Missing declared inventory debit.");
                JournalConditionalDebits.MatchIntent(sale, input);
                var debit = JournalConditionalDebits.Debit(sale, input.DebitId);
                Require(!sale.NeedsReview && !sale.Cancelled && !(sale.InventoryPlans?.Values.Any(p => !p.Cancelled
                    && p.Input.DebitId == debit.Id && p.Input.Kind == input.Kind) ?? false), "An attempt for this debit is already active.");
                CurrencyInventoryPlan plan;
                if (input.Kind == EvidenceKind.InventoryFunding)
                {
                    Require(sale.Operation?.Outcome == OperationOutcome.Prepared && !JournalConditionalDebits.Posted(sale, debit),
                        "No pending acquisition inventory debit.");
                    plan = AcquisitionPlan(read, JournalParcelPayments.Order(read, sale.Id));
                }
                else
                {
                    Require(input.Kind == EvidenceKind.InventoryDelivery && sale.Operation?.Outcome == OperationOutcome.NotCompleted
                        && sale.DebitStates?.GetValueOrDefault(debit.Id) is { Returned: null }, "No refundable acquisition inventory debit.");
                    plan = AcquisitionReturn(read, sale, debit);
                }
                Require(input.SlotsHash == JournalPersistence.Hash(JournalConditionalInventory.Slots(plan)), "Inventory intent differs from the authorized acquisition plan.");
                return true;
            case "parcel.acquisition-native":
                Plan(read, request, null);
                return true;
            case "parcel.acquisition-collect":
                Require(sale.Operation?.Outcome == OperationOutcome.Completed && sale.Reservation != null, "Ownership must complete before collecting the ledger debit.");
                return true;
            case "parcel.acquisition-deliver":
                Require(sale.Operation?.Outcome == OperationOutcome.Completed && sale.Terms.Debits!.Value.All(d => JournalConditionalDebits.Posted(sale, d))
                    && sale.Currencies.Values.Any(p => p.AvailableHeld > 0), "No complete acquisition fee to deliver.");
                return true;
            case "parcel.acquisition-release":
            case "parcel.acquisition-cancel":
                Require(sale.Operation?.Outcome == OperationOutcome.NotCompleted, "Ownership must be fenced before releasing funds.");
                return true;
            default: return false;
        }
    }

    private static bool CommitAcquisition(JournalReadView read, JournalCommit commit, TransactionSummary sale)
    {
        var request = commit.Request;
        if (request.Action is not ("parcel.acquisition-native" or "parcel.acquisition-collect" or "parcel.acquisition-deliver"
            or "parcel.acquisition-release" or "parcel.acquisition-cancel")) return false;
        Require(commit.Events.Length == 1, "An acquisition stage contains one action.");
        var payload = commit.Events[0].Payload;
        bool valid = request.Action switch
        {
            "parcel.acquisition-native" => NativePayload(read, request, payload),
            "parcel.acquisition-collect" => payload is ConditionalDebitPosted { Proof: null } posted
                && posted.DebitId == JournalConditionalDebits.Ledger(sale.Terms)?.Id,
            "parcel.acquisition-deliver" => payload is HeldDelivered,
            "parcel.acquisition-release" => payload is ReservationReleased released && released.ReservationId == sale.Reservation?.Id,
            _ => payload is TransactionCancelled && sale.Reservation == null
                && (sale.InventoryPlans == null || sale.InventoryPlans.Values.All(p => p.Cancelled))
        };
        Require(valid, "Invalid acquisition stage payload.");
        return true;
    }

    private static bool NativePayload(JournalReadView read, JournalRequest request, JournalPayload payload)
    {
        var plan = Plan(read, request, null);
        return plan.Input.Kind == EvidenceKind.InventoryFunding
            ? payload is ConditionalDebitPosted { Proof: { } proof } posted && posted.DebitId == plan.Input.DebitId && proof.Id == plan.Id
                && (posted.Movement == null) == (JournalConditionalDebits.Debit(read.Transaction(request.TransactionId)!, posted.DebitId).Amounts.Count == 0)
            : payload is ConditionalDebitReturned returned && returned.DebitId == plan.Input.DebitId && returned.Proof.Id == plan.Id
                && (returned.Movement == null) == (JournalConditionalDebits.Debit(read.Transaction(request.TransactionId)!, returned.DebitId).Amounts.Count == 0);
    }

    private MoneyMovement? AcquisitionMovement(JournalReadView read, JournalRequest request, MoneyMovement movement)
    {
        var sale = read.Transaction(request.TransactionId)!;
        if (request.Action == "parcel.acquisition-collect") return planner.CollectReservation(read, sale.Id);
        if (request.Action == "parcel.acquisition-deliver") return JournalConditionalDebits.FeeDelivery(read, sale);
        Require(request.Action == "parcel.acquisition-native", "Unknown acquisition movement.");
        var plan = Plan(read, request, null);
        var proof = movement.Evidence.Single();
        Require(proof.Id == plan.Id && proof.Kind == plan.Input.Kind, "Movement has the wrong inventory receipt.");
        return JournalConditionalDebits.InventoryMovement(read, sale.Id, JournalConditionalDebits.Debit(sale, plan.Input.DebitId!), proof);
    }
}
