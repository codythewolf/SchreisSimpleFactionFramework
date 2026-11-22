using System;
using System.Linq;

namespace FactionFramework;

internal sealed partial class TransactionService
{
    internal FactionOperationResult OpenSale(EconomyWorldData next, CurrencyCredit credit, EconomyParcelPayment? reservation)
    {
        var previous = factions.EconomySnapshot();
        if (previous.Revision != next.Revision || previous.TransactionEvidence.Any(t => t.Id == credit.Id))
            return FactionOperationResult.Error("Sale request changed or was already recorded.");
        var sale = new EconomyTransaction
        {
            Id = credit.Id, Actor = credit.BuyerUid, Operation = "parcelsale",
            Reason = $"Parcel {credit.ParcelId}; listing {credit.ListingId}.",
            State = TransactionState.Pending, ParcelSale = credit
        };
        if (reservation != null)
        {
            CaptureLedgerChanges(previous, next, sale);
            sale.Legs.Add(new("escrow:" + sale.Id, credit.CurrencyTag, credit.BaseUnits));
        }
        next.Transactions.Add(sale);
        return SaveTransition(next, previous);
    }

    internal void ReconcileSale(string id, ParcelService parcels, Action<EconomyWorldData> validateHoldings)
    {
        var previous = factions.EconomySnapshot();
        var known = previous.TransactionEvidence.Single(t => t.Id == id && t.ParcelSale != null);
        if (known.State is not (TransactionState.Pending or TransactionState.Held)) return;
        var next = previous.Copy();
        var sale = next.Transactions.Single(t => t.Id == id && t.ParcelSale != null);
        var credit = sale.ParcelSale!;
        if (!inventory.IsAvailable)
            throw new RecoveryRequiredException("Inventory receipts unavailable. Sale funding remains reserved.");
        var reservation = next.ParcelPayments.SingleOrDefault(p => p.Id == id);
        var receipt = inventory.Transactions.SingleOrDefault(t => t.Id == id);
        if (receipt != null && (!receipt.EvidenceOnly || receipt.Kind != "parcelsale" || receipt.ActionId != id
            || receipt.ReferenceId != credit.ParcelId || receipt.PayerUid != credit.BuyerUid
            || receipt.PaymentLedgerId != reservation?.LedgerId || receipt.Cost?.CurrencyId != credit.CurrencyTag
            || receipt.Cost.BaseUnits != credit.BaseUnits || !MatchesSale(credit, receipt.CreditPlan)))
            throw new RecoveryRequiredException("Sale and funding receipt disagree: " + id);

        if (parcels.HasCompletedSale(id, credit.ParcelId))
        {
            if (receipt == null || !MatchesSale(credit, parcels.Credits().SingleOrDefault(c => c.Id == id)))
                throw new RecoveryRequiredException("Parcel ownership evidence and sale funding disagree: " + id);
            inventory.ConfirmWorldCommit(id);
            if (sale.State == TransactionState.Held) return;
            if (reservation == null)
            {
                sale.Legs.Add(new("inventory:" + sale.Actor, credit.CurrencyTag, -credit.BaseUnits));
                sale.Legs.Add(new("escrow:" + id, credit.CurrencyTag, credit.BaseUnits));
            }
            sale.State = TransactionState.Held;
            sale.Outcome = "Ownership transferred. Seller proceeds pending.";
            if (reservation != null) { reservation.Before.Clear(); reservation.State = "complete"; }
        }
        else
        {
            if (sale.State == TransactionState.Held)
                throw new RecoveryRequiredException("Held proceeds are missing their parcel ownership receipt: " + id);
            if (receipt != null && receipt.State != "rolledback")
                throw new RecoveryRequiredException("Sale outcome requires recovery before funds can be returned: " + id);
            if (reservation != null)
            {
                next.Ledgers.Single(l => l.Id == reservation.LedgerId).Currencies = reservation.Before;
                reservation.Before = [];
                reservation.State = "cancelled";
                CaptureLedgerChanges(previous, next, sale);
                sale.Legs.Add(new("escrow:" + id, credit.CurrencyTag, -credit.BaseUnits));
                validateHoldings(next);
            }
            sale.State = TransactionState.Rejected;
            sale.Outcome = receipt?.Message is { Length: > 0 } message ? message : "Ownership transfer did not commit.";
        }
        EconomyService.Require(SaveTransition(next, previous));
    }

    internal void DeliverSale(CurrencyCredit credit, Func<EconomyWorldData, EconomyLedger> creditLedger)
    {
        var previous = factions.EconomySnapshot();
        var known = previous.TransactionEvidence.Single(t => t.Id == credit.Id && t.ParcelSale != null);
        if (!MatchesSale(credit, known.ParcelSale))
            throw new RecoveryRequiredException("Seller receipt and transaction disagree: " + credit.Id);
        if (known.State == TransactionState.Posted) return;
        if (known.State != TransactionState.Held)
            throw new RecoveryRequiredException("Ownership and funding must be verified before seller delivery.");

        var next = previous.Copy();
        var sale = next.Transactions.Single(t => t.Id == credit.Id && t.ParcelSale != null);

        var target = creditLedger(next);
        int before = sale.Legs.Count;
        CaptureLedgerChanges(previous, next, sale);
        if (!sale.Legs.Skip(before).SequenceEqual(new[] { new TransactionLeg("ledger:" + target.Id, credit.CurrencyTag, credit.BaseUnits) }))
            throw new RecoveryRequiredException("Seller credit differs from the held proceeds.");
        sale.Legs.Add(new("escrow:" + sale.Id, credit.CurrencyTag, -credit.BaseUnits));
        sale.State = TransactionState.Posted;
        sale.Outcome = "Seller ledger credited.";
        EconomyService.Require(SaveTransition(next, previous));
    }

    private static bool MatchesSale(CurrencyCredit a, CurrencyCredit? b)
        => b != null && a.Id == b.Id && a.ListingId == b.ListingId && a.ParcelId == b.ParcelId
            && a.BuyerUid == b.BuyerUid && a.RecipientKind == b.RecipientKind && a.RecipientUid == b.RecipientUid
            && a.CurrencyTag == b.CurrencyTag && a.BaseUnits == b.BaseUnits && a.Delivery == b.Delivery
            && a.CurrencySnapshot == b.CurrencySnapshot;
}
