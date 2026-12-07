using System;
using System.Linq;
using System.Collections.Immutable;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed partial class JournalParcelAdapter
{
    private JournalParcelQuote PreviewAcquisition(Caller caller, ParcelRecord parcel, Party recipient, string? source, DateTimeOffset utc)
    {
        domain.Recipient(caller, recipient, unowned: true);
        var offer = parcel.PurchaseOffer;
        Require(offer is { Enabled: true, PriceConfigured: true }, "Parcel has no enabled unowned offer.");
        var read = bank.Read();
        string kind = JournalParcelDomain.Kind(recipient);
        var buyer = Online(caller.Player!.PlayerUID);
        var taxes = parcels.PreviewTaxTransfer(parcel.Id, kind, recipient.Id);
        var order = new JournalParcelOrder(buyer.PlayerUID, parcel.Id, parcel.Id, JournalPersistence.Hash(ParcelService.Fingerprint(parcel)),
            recipient, parcels.ResolveOwnerAccess(kind, recipient.Id)!, JournalPersistence.Hash(parcels.DefaultPolicyFingerprint(kind, recipient.Id)),
            taxes.Stamp, read.CatalogueHash, offer.Cost?.CurrencyId ?? "", offer.Cost?.BaseUnits ?? 0, source, new(PartyKind.System, "fee"), utc.AddSeconds(60))
        {
            Requirements = offer.Requirements.Select(r => new JournalItemRequirement(r.ItemCode, r.Quantity, r.Consume)).ToImmutableArray()
        };
        return StoreAcquisitionQuote(caller, order, utc, parcel.Name);
    }

    internal JournalParcelQuote PreviewLand(Caller caller, JournalLandKind kind, TerritoryLandSelection selection, string name,
        string? source, DateTimeOffset utc)
        => Run(caller, () =>
        {
            Require(caller.Player != null && utc.Offset == TimeSpan.Zero, "Land acquisition requires a player and a UTC preview time.");
            return StoreAcquisitionQuote(caller, domain.LandOffer(caller, kind, selection, name, source, utc), utc, null);
        });

    private JournalParcelQuote StoreAcquisitionQuote(Caller caller, JournalParcelOrder order, DateTimeOffset utc, string? parcelName)
    {
        var read = bank.Read();
        var buyer = Online(order.Buyer);
        string id = parcelName == null ? PreviewConfirmation.NewToken() : parcels.NewAliasedId(RecordAlias.ParcelBuy);
        policy.AuthorizeRequest(read, JournalParcelPayments.Opening(id, order));
        var plan = rules.AcquisitionPlan(read, order, out var payment);
        order = order with { InventoryAmounts = planner.ConditionalInventoryValues(read, plan) };
        if (plan.Records().Count != 0) inventory.RequireReadyForNew(buyer);
        if (order.Source is { } source) _ = planner.ParcelReservation(read, id, source, order.Currency, order.Amount);
        return RememberQuote(id, order, payment, utc, parcelName);
    }

    private JournalParcelResult ConfirmAcquisition(Caller caller, JournalParcelQuote quote, JournalRequest opening, DateTimeOffset utc)
    {
        var order = quote.Order;
        string id = quote.Id;
        var read = bank.Read();
        var events = rules.AcquisitionOpening(read, id, order);
        var plan = rules.AcquisitionPlan(read, order, out var payment);
        if (order.Land == null) ParcelBuyConfirmation.RequireSameTender(quote.CarriedPayment, payment);
        var buyer = Online(order.Buyer);
        if (plan.Records().Count != 0) inventory.RequireReadyForNew(buyer);
        capacity(7);
        bank.Submit(opening, 0, events, utc);
        Track(id);
        try
        {
            var debit = JournalConditionalDebits.Inventory(bank.Read().Transaction(id)!.Terms);
            if (debit != null)
                ApplyAcquisitionInventory(caller, id, debit, plan, EvidenceKind.InventoryFunding, utc);
            Stage?.Invoke("before-domain");
            var proof = domain.Apply(caller, id);
            Stage?.Invoke("domain-receipt");
            ObserveDomain(caller, id, proof, utc);
            return FinishAcquisition(caller, id, utc);
        }
        catch (Exception error) { Track(id); return Result(id, error.Message); }
    }

    private void ApplyAcquisitionInventory(Caller caller, string root, ConditionalDebit debit, CurrencyInventoryPlan plan,
        EvidenceKind direction, DateTimeOffset utc)
    {
        var buyer = Online(debit.Source.Id);
        plan.ValidateUnchanged();
        capacity(2);
        string id = Guid.NewGuid().ToString("N");
        var input = new JournalInventoryInput(buyer.PlayerUID, "", 0, direction, JournalPersistence.Hash(JournalConditionalInventory.Slots(plan)))
            { DebitId = debit.Id };
        var request = new JournalRequest(id, root, EconomyService.Actor(caller), "inventory.prepare", JournalInventoryCodec.Input(input));
        Submit(request, utc, new InventoryIntentRecorded(input));
        inventory.Prepare(caller, request, buyer, plan);
        var proof = inventory.Apply(caller, id, buyer);
        RecordAcquisitionInventory(caller, root, debit, proof, utc);
    }

    private void RecordAcquisitionInventory(Caller caller, string root, ConditionalDebit debit, OperationEvidence proof, DateTimeOffset utc)
    {
        bool returning = proof.Kind == EvidenceKind.InventoryDelivery;
        var movement = JournalConditionalDebits.InventoryMovement(bank.Read(), root, debit, proof);
        JournalPayload payload = returning ? new ConditionalDebitReturned(debit.Id, movement, proof) : new ConditionalDebitPosted(debit.Id, movement, proof);
        Submit(Step(caller, root, "parcel.acquisition-native", proof.Id), utc, payload);
    }

    private JournalParcelResult RecoverAcquisition(Caller caller, string root, DateTimeOffset utc)
    {
        try
        {
            var sale = bank.Read().Transaction(root)!;
            foreach (var plan in sale.InventoryPlans?.Values.ToArray() ?? [])
            {
                bool settled = sale.Evidence.Any(e => e.Id == plan.Id && e.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted);
                IServerPlayer player;
                try { player = Online(plan.Input.Player); }
                catch (InvalidOperationException) when (settled) { continue; }
                if (settled || plan.Cancelled)
                {
                    var proof = inventory.Reconcile(caller, plan.Id, player);
                    if (!settled)
                        Submit(Step(caller, root, "parcel.abort-proof", plan.Id), utc, new EvidenceRecorded(proof));
                    continue;
                }
                var observed = inventory.Observe(caller, plan.Id, player);
                if (observed.Outcome == OperationOutcome.Completed)
                    RecordAcquisitionInventory(caller, root, JournalConditionalDebits.Debit(sale, plan.Input.DebitId!), observed, utc);
                else if (inventory.CanCancel(plan.Id, player)) CancelNative(caller, root, plan.Id, player, utc);
                else throw new RecoveryRequiredException("Acquisition inventory needs review.");
            }
            if (bank.Read().Transaction(root)!.Operation?.Outcome == OperationOutcome.Prepared)
                ObserveDomain(caller, root, domain.Observe(root, cancelMissing: true), utc);
            return FinishAcquisition(caller, root, utc);
        }
        catch (Exception error) { Track(root); return Result(root, error.Message); }
    }

    private JournalParcelResult FinishAcquisition(Caller caller, string root, DateTimeOffset utc)
    {
        var sale = bank.Read().Transaction(root)!;
        if (sale.Operation?.Outcome == OperationOutcome.Completed)
        {
            if (sale.Reservation is { } reservation)
            {
                var debit = JournalConditionalDebits.Ledger(sale.Terms)!;
                Submit(Step(caller, root, "parcel.acquisition-collect", root), utc,
                    new ConditionalDebitPosted(debit.Id, planner.CollectReservation(bank.Read(), root), null));
            }
            sale = bank.Read().Transaction(root)!;
            if (sale.Currencies.Values.Any(p => p.AvailableHeld > 0))
                Submit(Step(caller, root, "parcel.acquisition-deliver", root), utc,
                    new HeldDelivered(JournalConditionalDebits.FeeDelivery(bank.Read(), sale)));
        }
        else if (!sale.Cancelled && sale.Operation?.Outcome == OperationOutcome.NotCompleted)
        {
            if (sale.Reservation is { } reservation)
                Submit(Step(caller, root, "parcel.acquisition-release", root), utc, new ReservationReleased(reservation.Id, "Ownership did not commit."));
            var debit = JournalConditionalDebits.Inventory(sale.Terms);
            if (debit != null && sale.DebitStates?.GetValueOrDefault(debit.Id) is { Returned: null })
            {
                var plan = rules.AcquisitionReturn(bank.Read(), sale, debit);
                inventory.RequireReadyForNew(Online(debit.Source.Id));
                ApplyAcquisitionInventory(caller, root, debit, plan, EvidenceKind.InventoryDelivery, utc);
            }
            else if (sale.DebitStates?.Count is null or 0)
                Submit(Step(caller, root, "parcel.acquisition-cancel", root), utc, new TransactionCancelled("Ownership did not commit."));
        }
        Track(root);
        return Result(root);
    }

    private static JournalParcelResult AcquisitionResult(TransactionSummary sale, string? detail)
    {
        var status = JournalParcelStatus.Review;
        if (!sale.NeedsReview)
        {
            if (sale.Cancelled) status = JournalParcelStatus.Cancelled;
            else if (sale.FinalizedUtc != null && sale.Operation?.Outcome == OperationOutcome.Completed) status = JournalParcelStatus.Completed;
            else if (sale.FinalizedUtc != null && sale.DebitStates?.Values.Any(s => s.Returned != null) == true) status = JournalParcelStatus.Refunded;
            else if (sale.Reservation != null) status = JournalParcelStatus.Reserved;
            else if (sale.DebitStates?.Count > 0) status = JournalParcelStatus.Held;
        }
        return new(sale.Id, status, detail);
    }
}
