using System;
using System.Linq;

namespace FactionFramework;

internal sealed partial class TransactionService
{
    internal static string BillingMessage(BillingProgress progress)
        => $"Billing day {progress.Day}: {progress.Phase}, {progress.Attempts} attempts completed"
            + (progress.Paused ? " (administrator paused)" : "") + ". This action is temporarily unavailable; retry after billing completes. Use /ledger billing status.";

    internal static void RequireBillingComplete(BillingProgress? progress)
    {
        if (progress != null) throw new InvalidOperationException(BillingMessage(progress));
    }

    private static void RequireBillingSpending(EconomyWorldData previous, EconomyWorldData next, bool permitted = false)
    {
        var billing = previous.Billing;
        // After a rejected first batch the cutoff/charges still exist even though its cursor
        // did not commit. Those issued payer/currency pairs must remain protected on retry.
        if (billing == null && previous.TaxCutoff is { } cutoff)
            billing = new() { Day = cutoff.Day, Scopes = previous.TransactionEvidence
                .Where(t => t.Operation == "tax-charge" && t.State == TransactionState.Pending)
                .Select(t => t.ChargeHistory?.LastOrDefault()).Where(c => c != null && c.DueDay <= cutoff.Day && c.Amount > 0)
                .Select(c => new BillingScope(c!.PayerKind, c.PayerId, c.Currency)).Distinct().ToList() };
        if (billing == null) return;
        foreach (var ledger in next.Ledgers)
        {
            var scopes = billing.Scopes.Where(s => s.Kind == ledger.OwnerKind && s.Owner == ledger.OwnerId);
            if (!scopes.Any()) continue;
            var before = previous.Ledgers.SingleOrDefault(l => l.Id == ledger.Id);
            foreach (var scope in scopes)
                if (!permitted && (ledger.Currencies.SingleOrDefault(c => c.Tag == scope.Currency)?.Value ?? 0)
                    < (before?.Currencies.SingleOrDefault(c => c.Tag == scope.Currency)?.Value ?? 0))
                    throw new InvalidOperationException(BillingMessage(billing));
        }
        NoteBillingCredits(previous, next);
    }

    internal static void NoteBillingCredits(EconomyWorldData previous, EconomyWorldData next)
    {
        if (next.Billing is not { } run) return;
        bool received = next.Ledgers.Where(l => !l.Frozen && !l.Closed).Any(l => run.Scopes.Where(s => s.Kind == l.OwnerKind && s.Owner == l.OwnerId)
            .Any(s => ((l.Currencies.SingleOrDefault(c => c.Tag == s.Currency)?.Value ?? 0)
                > (previous.Ledgers.SingleOrDefault(p => p.Id == l.Id)?.Currencies.SingleOrDefault(c => c.Tag == s.Currency)?.Value ?? 0)
                    || previous.Ledgers.SingleOrDefault(p => p.Id == l.Id)?.Frozen == true)
                && CanRetryBillingScope(next, run, s, l)));
        if (received) RestartBillingPass(run);
    }

    private static bool CanRetryBillingScope(EconomyWorldData data, BillingProgress run, BillingScope scope, EconomyLedger ledger)
    {
        var pending = run.Players.Concat(run.Factions).Concat(run.Upkeep)
            .Where(b => b.PayerKind == scope.Kind && b.PayerId == scope.Owner && b.Currency == scope.Currency
                && !data.TaxPayments.Any(p => p.CycleId == b.CycleId))
            .OrderBy(b => b.Upkeep).ThenByDescending(b => b.Membership).ThenBy(b => b.IssuanceOrder).FirstOrDefault();
        // Rewind only an actually failed group which can now progress. Unattempted candidates
        // see new funds naturally; small repeated deposits must not keep restarting the queue.
        return pending != null && run.Retries.Any(r => r.Cycle == pending.CycleId
                && r.Outcome is TaxRetryOutcome.InsufficientFunds or TaxRetryOutcome.PayerLedgerUnavailable or TaxRetryOutcome.PayerLedgerMissing)
            && (ledger.Currencies.SingleOrDefault(c => c.Tag == scope.Currency)?.Value ?? 0) >= pending.Amount;
    }

    internal static void RestartBillingPass(BillingProgress run)
    {
        run.Phase = BillingPhase.HeldCredits; run.Cursor = 0; run.PassProgressed = false;
        run.Blocked.Clear(); run.UpkeepBlocked.Clear();
    }

    // The caller staged each bill through StageTaxFunding/StageTaxDelivery. One authoritative
    // publication saves all individual evidence and the cursor; no externally visible half-batch.
    internal FactionOperationResult CommitBilling(EconomyWorldData next, EconomyWorldData previous)
    {
        if (previous.Revision != factions.ReadEconomy().Revision)
            return FactionOperationResult.Error("Economy changed while the billing batch was prepared. Retry the batch.");
        next.Revision = checked(previous.Revision + 1);
        return factions.CommitEconomy(next);
    }
}
