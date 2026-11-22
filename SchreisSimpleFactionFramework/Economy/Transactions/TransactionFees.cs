using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

internal sealed partial class TransactionService
{
    internal void OpenFee(EconomyWorldData next, string id, string actor, ConditionalFee fee, string reason)
    {
        var previous = factions.EconomySnapshot();
        if (previous.Revision != next.Revision || previous.TransactionEvidence.Any(t => t.Id == id))
            throw new InvalidOperationException("Fee request changed or was already recorded.");
        var entry = new EconomyTransaction
        {
            Id = id, Actor = actor, Fee = fee, Operation = FeeOperation(fee), Reason = reason,
            State = TransactionState.Pending, LedgerIds = fee.LedgerId is { } ledger ? [ledger] : []
        };
        if (IsReservedParcelFee(fee))
        {
            CaptureLedgerChanges(previous, next, entry);
            entry.Legs.Add(new("escrow:" + id, fee.Costs[0].CurrencyId, fee.Costs[0].BaseUnits));
        }
        next.Transactions.Add(entry);
        EconomyService.Require(SaveTransition(next, previous));
    }

    internal FactionOperationResult ExecuteFee(EconomyWorldData next, string id, IPlayer player, ConditionalFee fee,
        string reason, CurrencyInventoryPlan plan, System.Func<FactionOperationResult> action,
        System.Func<ConditionalFee, string, bool> findOutcome, Action<EconomyWorldData> validateHoldings)
    {
        if (!active.Add(id)) return FactionOperationResult.Error("Fee transaction is already running.");
        try
        {
            inventory.EnsureReady(player);
            OpenFee(next, id, player.PlayerUID, fee, reason);
            bool influence = fee.Kind == "influence";
            var result = inventory.Execute(id, fee.Kind, id, player, null, influence ? null : fee.Costs.SingleOrDefault(),
                plan, action, referenceId: fee.ReferenceId, paymentLedgerId: fee.LedgerId,
                costs: influence ? fee.Costs : null, evidenceOnly: true);
            try { ReconcileFee(id, findOutcome, validateHoldings); }
            catch (Exception ex)
            {
                NoteFeeFailure(id, ex.Message);
                string message = result.Message + "\nFee transaction awaits reconciliation (" + id + "): " + ex.Message;
                return result.Succeeded ? FactionOperationResult.Success(message) : FactionOperationResult.RecoveryRequired(message);
            }
            return result;
        }
        finally { active.Remove(id); }
    }

    internal IReadOnlyList<string> RecoverFees(System.Func<ConditionalFee, string, bool> findOutcome, Action<EconomyWorldData> validateHoldings)
    {
        var pending = factions.EconomySnapshot().Transactions
            .Where(t => t.Fee != null && t.State == TransactionState.Pending && !active.Contains(t.Id)).Select(t => t.Id).ToArray();
        var errors = new List<string>();
        foreach (string id in pending)
            try { ReconcileFee(id, findOutcome, validateHoldings); }
            catch (Exception ex) { NoteFeeFailure(id, ex.Message); errors.Add(id + ": " + ex.Message); }
        return errors;
    }

    private void ReconcileFee(string id, System.Func<ConditionalFee, string, bool> findOutcome, Action<EconomyWorldData> validateHoldings)
    {
        var previous = factions.EconomySnapshot();
        var next = previous.Copy();
        var entry = next.Transactions.Single(t => t.Id == id && t.Fee != null);
        if (entry.State != TransactionState.Pending) return;
        var fee = entry.Fee!;
        if (!inventory.IsAvailable) throw new RecoveryRequiredException("Inventory receipts are unavailable.");
        var receipt = inventory.Transactions.SingleOrDefault(t => t.Id == id);
        if (receipt != null && (!receipt.EvidenceOnly || receipt.Kind != fee.Kind || receipt.ActionId != id
            || receipt.ReferenceId != fee.ReferenceId || receipt.PayerUid != entry.Actor || receipt.PaymentLedgerId != fee.LedgerId
            || !SameCosts(fee.Costs, ReceiptCosts(receipt))))
            throw new RecoveryRequiredException("Fee and inventory receipt disagree.");

        bool committed = receipt == null ? findOutcome(fee, id) : inventory.HasWorldEvidence(receipt);
        if (committed && (receipt == null || fee.Kind == "influence" && fee.LedgerId != null))
            throw new RecoveryRequiredException("Completed action lacks matching funding evidence.");
        if (!committed && receipt != null && receipt.State != "rolledback")
            throw new RecoveryRequiredException("Wait for inventory reconciliation or administrator review.");
        if (committed) inventory.ConfirmWorldCommit(id);

        if (IsReservedParcelFee(fee))
        {
            var reservation = next.ParcelPayments.Single(p => p.Id == id);
            var cost = fee.Costs[0];
            entry.Legs.Add(new("escrow:" + id, cost.CurrencyId, -cost.BaseUnits));
            if (committed) entry.Legs.Add(new("system:fee", cost.CurrencyId, cost.BaseUnits));
            else
            {
                next.Ledgers.Single(l => l.Id == reservation.LedgerId).Currencies = reservation.Before;
                CaptureLedgerChanges(previous, next, entry);
                validateHoldings(next);
            }
            reservation.Before = [];
            reservation.State = committed ? "complete" : "cancelled";
        }
        else if (committed)
            foreach (var cost in fee.Costs)
            {
                entry.Legs.Add(new("inventory:" + entry.Actor, cost.CurrencyId, -cost.BaseUnits));
                entry.Legs.Add(new("system:fee", cost.CurrencyId, cost.BaseUnits));
            }

        entry.State = committed ? TransactionState.Posted : TransactionState.Rejected;
        entry.Outcome = committed ? "Gameplay action and fee posted."
            : receipt?.Message is { Length: > 0 } message ? message : "Action did not commit.";
        EconomyService.Require(SaveTransition(next, previous));
    }

    internal static void PostInfluenceFee(EconomyWorldData previous, EconomyWorldData next,
        string id, string actor, string sourceId, string referenceId, IReadOnlyList<CurrencyCost> costs)
    {
        var entry = next.Transactions.Single(t => t.Id == id && t.State == TransactionState.Pending);
        var fee = entry.Fee;
        if (fee?.Kind != "influence" || fee.ReferenceId != referenceId || fee.LedgerId != sourceId
            || entry.Actor != actor || !SameCosts(fee.Costs, costs))
            throw new RecoveryRequiredException("SoI debit differs from the recorded fee.");
        CaptureLedgerChanges(previous, next, entry);
        foreach (var cost in costs) entry.Legs.Add(new("system:fee", cost.CurrencyId, cost.BaseUnits));
        entry.State = TransactionState.Posted;
        entry.Outcome = "SoI action and ledger fee posted together.";
        next.Revision = checked(previous.Revision + 1);
    }

    private void NoteFeeFailure(string id, string message)
    {
        try { RecordConditionalFailure(id, message); }
        catch (Exception ex) { api.Logger.Warning("[FactionFramework] Fee outcome update deferred: " + ex.Message); }
    }

    internal static void ValidateFee(EconomyTransaction entry, IReadOnlyList<EconomyParcelPayment> reservations)
    {
        var fee = entry.Fee!;
        if (fee.Kind is not ("parcelpurchase" or "wilderness" or "expansion" or "founding" or "influence")
            || fee.Kind == "founding" && fee.ReferenceId != entry.Id
            || !Guid.TryParseExact(fee.ReferenceId, "N", out _) || entry.Operation != FeeOperation(fee) || entry.ParcelSale != null
            || (fee.Kind == "influence" ? !Guid.TryParseExact(fee.FactionId, "N", out _) : fee.FactionId != null)
            || fee.Costs == null || fee.Costs.Count > (fee.Kind == "influence" ? 64 : 1)
            || fee.Costs.Any(c => c == null || !CurrencyCatalogue.IsId(c.CurrencyId) || c.BaseUnits is < 1 or > CurrencyMath.MaxValue)
            || fee.Costs.Select(c => c.CurrencyId).Distinct().Count() != fee.Costs.Count
            || fee.LedgerId != null && (fee.Kind == "founding" || fee.Costs.Count == 0 || !entry.LedgerIds.Contains(fee.LedgerId))
            || entry.State is not (TransactionState.Pending or TransactionState.Posted or TransactionState.Rejected))
            throw new InvalidOperationException("Invalid gameplay fee transaction.");

        var expected = new List<TransactionLeg>();
        string escrow = "escrow:" + entry.Id;
        string source = fee.LedgerId == null ? "inventory:" + entry.Actor : "ledger:" + fee.LedgerId;
        if (IsReservedParcelFee(fee))
        {
            var reservation = reservations.SingleOrDefault(r => r.Id == entry.Id);
            string state = entry.State == TransactionState.Pending ? "pending"
                : entry.State == TransactionState.Posted ? "complete" : "cancelled";
            var cost = fee.Costs[0];
            if (reservation == null || reservation.Kind != fee.Kind || reservation.ParcelId != fee.ReferenceId
                || reservation.Actor != entry.Actor || reservation.LedgerId != fee.LedgerId || reservation.State != state
                || !SameCosts([reservation.Cost], fee.Costs))
                throw new InvalidOperationException("Fee transaction is missing its matching reservation.");
            expected.Add(new(source, cost.CurrencyId, -cost.BaseUnits));
            expected.Add(new(escrow, cost.CurrencyId, cost.BaseUnits));
            if (entry.State != TransactionState.Pending)
            {
                expected.Add(new(escrow, cost.CurrencyId, -cost.BaseUnits));
                expected.Add(new(entry.State == TransactionState.Posted ? "system:fee" : source, cost.CurrencyId, cost.BaseUnits));
            }
        }
        else if (entry.State == TransactionState.Posted)
            foreach (var cost in fee.Costs)
            {
                expected.Add(new(source, cost.CurrencyId, -cost.BaseUnits));
                expected.Add(new("system:fee", cost.CurrencyId, cost.BaseUnits));
            }

        // Ledger changes are captured in ledger order. Bundle terms are in configured currency order.
        if (entry.Legs.Count != expected.Count || !entry.Legs.ToHashSet().SetEquals(expected))
            throw new InvalidOperationException("Fee postings do not match the recorded charges.");
    }

    private static bool IsReservedParcelFee(ConditionalFee fee) => fee.LedgerId != null && fee.Kind != "influence";
    private static string FeeOperation(ConditionalFee fee) => fee.Kind == "influence" && fee.LedgerId != null ? "influence-payment" : fee.Kind;

    private static IReadOnlyList<CurrencyCost> ReceiptCosts(CurrencyTransaction receipt)
        => receipt.Costs ?? (receipt.Cost == null ? [] : [receipt.Cost]);

    internal static bool SameCosts(IReadOnlyList<CurrencyCost> a, IReadOnlyList<CurrencyCost> b)
        => a.Count == b.Count && a.Zip(b).All(row => row.First.CurrencyId == row.Second.CurrencyId && row.First.BaseUnits == row.Second.BaseUnits);
}
