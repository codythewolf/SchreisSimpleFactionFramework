using System;
using System.Linq;

namespace FactionFramework;

internal sealed partial class TransactionService
{
    internal FactionOperationResult FundTax(EconomyWorldData next, EconomyTaxPayment payment, string actor, string description)
    {
        var previous = factions.EconomySnapshot();
        if (next.Revision != previous.Revision)
            return FactionOperationResult.Error("The economy changed. Recheck the bill.");
        StageTaxFunding(previous, next, payment, actor, description);
        return SaveTransition(next, previous, billingSettlement: true);
    }

    internal static void StageTaxFunding(EconomyWorldData previous, EconomyWorldData next, EconomyTaxPayment payment,
        string actor, string description)
    {
        var entry = next.Transactions.SingleOrDefault(t => t.Id == payment.FundingId);
        var charge = entry?.ChargeHistory?.LastOrDefault();
        if (entry?.Operation != "tax-charge" || entry.State != TransactionState.Pending || charge == null
            || charge.Amount != payment.Amount || charge.Currency != payment.Currency || charge.CreditorId != payment.CreditorId)
            throw new RecoveryRequiredException("Tax funding does not match an outstanding charge. Recheck the bill.");
        string escrow = TaxEscrow(payment);
        string source = payment.PayerLedgerId == null ? "inventory:" + payment.InventoryPayerUid : "ledger:" + payment.PayerLedgerId;
        entry.Operation = "tax-collected";
        entry.Actor = actor;
        entry.Utc = DateTimeOffset.UtcNow.ToString("O");
        entry.Reason = description;
        entry.Outcome = payment.Held ? "Debit posted. Creditor delivery pending." : "Creditor credited.";
        entry.State = payment.Held ? TransactionState.Held : TransactionState.Posted;
        entry.Tax = new(payment.CycleId, DeliveredUtc: payment.Held ? null : entry.Utc, WasHeld: payment.Held);
        entry.LedgerIds = new[] { payment.PayerLedgerId, payment.DestinationLedgerId }.OfType<string>().Distinct().ToList();
        CaptureLedgerChanges(previous, next, entry);
        entry.Legs =
        [
            new(source, payment.Currency, -payment.Amount),
            new(payment.Held ? escrow : "ledger:" + payment.DestinationLedgerId, payment.Currency, payment.Amount)
        ];
    }

    internal static void StageTaxDelivery(EconomyWorldData previous, EconomyWorldData next, EconomyTaxPayment payment, string destination)
    {
        var entry = TaxFunding(next, payment);
        var credit = new EconomyTransaction();
        CaptureLedgerChanges(previous, next, credit);
        if (!credit.Legs.SequenceEqual(new[] { new TransactionLeg("ledger:" + destination, payment.Currency, payment.Amount) }))
            throw new RecoveryRequiredException("Tax delivery does not match the held amount.");
        entry.Changes.AddRange(credit.Changes);
        if (!entry.LedgerIds.Contains(destination)) entry.LedgerIds.Add(destination);
        entry.Legs.Add(new(TaxEscrow(payment), payment.Currency, -payment.Amount));
        entry.Legs.Add(credit.Legs[0]);
        entry.State = TransactionState.Posted;
        entry.Tax = entry.Tax! with { DeliveredUtc = DateTimeOffset.UtcNow.ToString("O") };
        entry.Outcome = "Held funds credited to the creditor.";
    }

    internal FactionOperationResult ResolveTax(EconomyWorldData next, EconomyTaxPayment payment, string operation,
        string id, string actor, string reason, string? destination)
    {
        var previous = factions.EconomySnapshot();
        if (next.Revision != previous.Revision || previous.TransactionEvidence.Any(t => t.Id == id))
            return FactionOperationResult.Error("Tax resolution already recorded or the economy changed.");
        var funding = TaxFunding(next, payment);
        var entry = new EconomyTransaction { Id = id, Operation = operation, Actor = actor, Reason = reason,
            Tax = new(payment.CycleId, payment.FundingId) };
        CaptureLedgerChanges(previous, next, entry);
        if (destination != null)
        {
            if (destination.StartsWith("inventory:", StringComparison.Ordinal))
            {
                if (entry.Changes.Count != 0) return FactionOperationResult.Error("Inventory tax refund changed a ledger.");
                entry.Legs.Add(new(destination, payment.Currency, payment.Amount));
            }
            else if (!entry.Legs.SequenceEqual(new[] { new TransactionLeg(destination, payment.Currency, payment.Amount) }))
                return FactionOperationResult.Error("Tax resolution credit differs from the held amount.");
            entry.Legs.Insert(0, new(TaxEscrow(payment), payment.Currency, -payment.Amount));
            funding.State = TransactionState.Posted;
            funding.Outcome = "Held amount settled by transaction " + id;
        }
        else funding.Outcome = "Inventory refund approved. Funds held until claimed.";
        next.Transactions.Add(entry);
        return SaveTransition(next, previous);
    }

    private static EconomyTransaction TaxFunding(EconomyWorldData data, EconomyTaxPayment payment)
    {
        var entry = data.Transactions.Single(t => t.Id == payment.FundingId);
        if (entry.Operation != "tax-collected" || entry.State != TransactionState.Held || entry.Tax?.BillId != payment.CycleId)
            throw new RecoveryRequiredException("The bill has no matching held funds transaction.");
        return entry;
    }

    internal static void ValidateTaxFunding(EconomyTransaction entry, EconomyTaxPayment payment)
    {
        var link = entry.Tax!;
        bool delivered = payment.DeliveryTransactionId != null;
        var expected = new System.Collections.Generic.List<TransactionLeg>
        {
            new(payment.PayerLedgerId == null ? "inventory:" + payment.InventoryPayerUid : "ledger:" + payment.PayerLedgerId,
                payment.Currency, -payment.Amount),
            new(link.WasHeld ? TaxEscrow(payment) : "ledger:" + payment.DestinationLedgerId, payment.Currency, payment.Amount)
        };
        if (link.WasHeld && delivered)
        {
            expected.Add(new(TaxEscrow(payment), payment.Currency, -payment.Amount));
            expected.Add(new("ledger:" + payment.DestinationLedgerId, payment.Currency, payment.Amount));
        }
        if (link.BillId != payment.CycleId || link.FundingId != null
            || entry.State != (payment.HasUndisbursedFunds ? TransactionState.Held : TransactionState.Posted)
            || delivered != DateTimeOffset.TryParse(link.DeliveredUtc, out _)
            || delivered && (link.DeliveredUtc == null || payment.DeliveryTransactionId != entry.Id)
            || !delivered && (link.DeliveredUtc != null || !link.WasHeld)
            || !entry.Legs.SequenceEqual(expected))
            throw new InvalidOperationException("Tax debit, held funds and credit disagree.");
    }

    internal static void ValidateTaxResolutionLink(EconomyTransaction entry, EconomyTaxPayment payment, string? destination)
    {
        if (entry.Tax == null) return;
        TransactionLeg[] expected = destination == null ? [] :
            [new(TaxEscrow(payment), payment.Currency, -payment.Amount), new(destination, payment.Currency, payment.Amount)];
        if (entry.Tax.BillId != payment.CycleId || entry.Tax.FundingId != payment.FundingId
            || entry.State != TransactionState.Posted || !entry.Legs.SequenceEqual(expected))
            throw new InvalidOperationException("Tax resolution does not match the original transaction.");
    }

    private static string TaxEscrow(EconomyTaxPayment payment) => "escrow:" + payment.FundingId;
}
