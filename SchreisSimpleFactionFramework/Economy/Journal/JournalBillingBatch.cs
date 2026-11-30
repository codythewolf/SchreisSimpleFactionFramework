using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalBillingBatchResult(BillingProgress Progress, long ThroughSequence);

// Writes financial effects first. A domain caller can persist this detached
// cursor when the journal publishes ThroughSequence. If it loses the cursor,
// rerunning the same input reaches the same attempt IDs and never repeats money.
internal sealed class JournalBillingBatch(JournalRecurringCharges charges, System.Func<JournalReadView> read)
{
    internal JournalBillingBatchResult Advance(string runId, BillingProgress saved, int maximumAttempts, DateTimeOffset utc,
        System.Func<long, IReadOnlyList<string>> unpaidFactionDebtors)
    {
        _ = read();
        Id(runId);
        saved.Validate();
        Require(maximumAttempts is >= 1 and <= 1024, "Invalid billing attempt budget.");
        var run = saved.Copy();
        long through = 0;
        if (run.Paused) return new(run, through);

        bool Funded(string id)
        {
            var transaction = charges.Read(id);
            through = Math.Max(through, transaction?.LastSequence ?? 0);
            return transaction?.Currencies.Values.Any(p => p.Collected > 0) == true;
        }

        bool AdvancePhase() => run.AdvancePhase(Funded, () => unpaidFactionDebtors(run.Day).Distinct(StringComparer.Ordinal).ToList());

        int used = 0;
        while (used < maximumAttempts && run.Phase != BillingPhase.FinancialState)
        {
            if (AdvancePhase()) continue;
            used++;
            run.Attempts = checked(run.Attempts + 1);
            if (run.Phase == BillingPhase.HeldCredits)
            {
                string id = run.Held[run.Cursor++];
                var payment = charges.Deliver(id, AttemptId(runId, run, id, "held"), utc);
                through = Math.Max(through, payment.LastSequence);
                if (payment.Currencies.Values.Any(p => p.AvailableHeld > 0))
                    Retry(run, id, payment.Terms.Payee.Id, TaxRetryOutcome.CreditorLedgerUnavailable);
                continue;
            }

            var bill = run.CurrentBills[run.Cursor++];
            string debitId = AttemptId(runId, run, bill.CycleId, "debit");
            var receipt = read().Request(debitId);
            if (receipt == null && Funded(bill.CycleId)) continue;
            var scope = new BillingScope(bill.PayerKind, bill.PayerId, bill.Currency);
            if (run.Blocked.Contains(scope) || bill.Upkeep && run.UpkeepBlocked.Contains(bill.PayerId)) continue;
            if (receipt == null)
            {
                var paymentState = charges.Synchronize(bill.CycleId, utc);
                Require(!paymentState.Cancelled && Matches(paymentState, bill, run.Day),
                    "A queued bill changed during billing. Restart or review the saved cohort.");
            }
            var posted = charges.Collect(bill.CycleId, debitId, utc);
            through = Math.Max(through, posted.LastSequence);
            if (read().Request(debitId)?.Outcome == RequestOutcome.Accepted)
            {
                var credit = charges.Deliver(bill.CycleId, AttemptId(runId, run, bill.CycleId, "credit"), utc);
                through = Math.Max(through, credit.LastSequence);
                run.PassProgressed = true;
                if (credit.Currencies.Values.Any(p => p.AvailableHeld > 0))
                    Retry(run, bill.CycleId, bill.CreditorId, TaxRetryOutcome.CreditorLedgerUnavailable);
                continue;
            }

            var source = read().Ledger(posted.Terms.Payer);
            var outcome = charges.InventoryPending(bill.CycleId) ? TaxRetryOutcome.InventoryRecoveryPending : source == null ? TaxRetryOutcome.PayerLedgerMissing
                : read().Balance(source.Id, bill.Currency) < bill.Amount ? TaxRetryOutcome.InsufficientFunds
                : TaxRetryOutcome.PayerLedgerUnavailable;
            run.Blocked.Add(scope);
            if (bill.Upkeep) run.UpkeepBlocked.Add(bill.PayerId);
            Retry(run, bill.CycleId, bill.CreditorId, outcome);
        }
        while (run.Phase != BillingPhase.FinancialState && AdvancePhase()) { }
        return new(run, through);
    }

    private static void Retry(BillingProgress run, string cycle, string creditor, TaxRetryOutcome outcome)
    {
        run.Retries.RemoveAll(r => r.Cycle == cycle);
        run.Retries.Add(new(cycle, creditor, outcome));
    }

    private static string AttemptId(string runId, BillingProgress run, string bill, string stage)
        => JournalInventoryPayments.IdFor(bill, FormattableString.Invariant($"billing-{runId}-{run.Attempts}-{stage}"));

    private static bool Matches(TransactionSummary charge, ParcelTaxCollectionBill bill, long day)
    {
        var terms = JsonSerializer.Deserialize<RecurringChargeTerms>(charge.Terms.ContextJson!, JournalLedgerAdapter.InputOptions)!;
        return terms.DueDay <= day && terms.PayerKind == bill.PayerKind && terms.PayerId == bill.PayerId
            && terms.CreditorId == bill.CreditorId && terms.Currency == bill.Currency && terms.Amount == bill.Amount
            && (terms.Kind == "upkeep") == bill.Upkeep && (terms.Kind == "membership") == bill.Membership;
    }
}
