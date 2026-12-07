using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Server;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalTaxLogEntry(string Bill, string Text, DateTimeOffset? ReceivedUtc = null);

internal static class JournalTaxLog
{
    internal static IReadOnlyList<JournalTaxLogEntry> Read(JournalRuntime runtime, string creditor, IReadOnlySet<string> bills, bool incomingOnly,
        Func<string, long, string> formatAmount, ICoreServerAPI api)
    {
        var read = runtime.Read();
        var ids = bills.Where(id => read.Transaction(id) != null).ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0) return [];
        if (!incomingOnly)
            ids.UnionWith(read.RecurringRefunds.Where(refund => bills.Contains(refund.Terms.Origin.RecordId)).Select(refund => refund.Id));

        // Resolve each event against the creditor in effect when it posted. A
        // receivable can be reassigned before funding, and old attempts stay with its former creditor.
        return runtime.ReadAudit(history => Project(history.OrderBy(commit => commit.Receipt.FirstSequence), creditor, incomingOnly, formatAmount, api),
            transactions: ids);
    }

    private static List<JournalTaxLogEntry> Project(IEnumerable<JournalCommit> history, string creditor, bool incomingOnly,
        Func<string, long, string> formatAmount, ICoreServerAPI api)
    {
        var terms = new Dictionary<string, TransactionTerms>(StringComparer.Ordinal);
        var entries = new List<JournalTaxLogEntry>();
        var attempts = new Dictionary<(string Bill, string Code, string Reason), (int Count, DateTimeOffset Latest)>();
        foreach (var commit in history)
            foreach (var entry in commit.Events)
            {
                if (entry.Payload is TransactionOpened opened) terms.Add(entry.TransactionId, opened.Terms);
                if (entry.Payload is ChargeRevised revised) terms[entry.TransactionId] = revised.Terms;
                var current = terms[entry.TransactionId];
                bool refund = current.Origin.Service == "billing-refund";
                if ((refund ? current.Payer : current.Payee).Id != creditor) continue;
                string bill = current.Origin.RecordId;
                var (currency, units) = current.Amounts.Single();
                string utc = entry.Utc.UtcDateTime.ToString("u", CultureInfo.InvariantCulture);
                switch (entry.Payload)
                {
                    case HeldDelivered when !refund:
                    case FundingCommitted { HoldCredit: false } when !refund:
                        entries.Add(new(bill, $"Payment received | {formatAmount(currency, units)} | {utc} | Transaction ID={bill} | Receipt ID={entry.RequestId}", entry.Utc));
                        break;
                    case FundingCommitted { HoldCredit: true } when !incomingOnly && !refund:
                        entries.Add(new(bill, $"Funds held for delivery | {formatAmount(currency, units)} | {utc} | Funding ID={entry.RequestId}"));
                        break;
                    case BillingTreasuryResolved resolved when !incomingOnly:
                        entries.Add(new(bill, $"Transferred to server treasury | {formatAmount(currency, units)} | {utc} | Reason: {resolved.Reason} | Resolution ID={entry.RequestId}"));
                        break;
                    case ChargeWaived { Forgiveness: { } forgiveness } when !incomingOnly:
                        entries.Add(new(bill, $"Bill forgiven | {formatAmount(currency, forgiveness.Amount)} | Day {forgiveness.GameDay:0.##}"
                            + $" | Actor: {PlayerDisplayName.Actor(api, forgiveness.Actor)} | Reason: {forgiveness.Reason} | Forgiveness ID={forgiveness.Id}"));
                        break;
                    case TransactionOpened when refund && !incomingOnly && !commit.Events.Any(e => e.Payload is FundingCommitted):
                        entries.Add(new(bill, $"Refund approved, awaiting claim | {formatAmount(currency, units)} | {utc} | Resolution ID={entry.RequestId}"));
                        break;
                    case FundingCommitted when refund && !incomingOnly:
                        string outcome = entry.RequestId == entry.TransactionId ? "Returned to original funding source" : "Inventory refund claimed";
                        entries.Add(new(bill, $"{outcome} | {formatAmount(currency, units)} | {utc} | Transaction ID={entry.TransactionId}"));
                        break;
                    case AttemptRejected attempt when !incomingOnly && attempt.Code is "billing-debit" or "billing-credit":
                        var key = (bill, attempt.Code, attempt.Reason);
                        attempts[key] = (attempts.GetValueOrDefault(key).Count + 1, entry.Utc);
                        break;
                }
            }
        foreach (var (key, attempt) in attempts)
        {
            string label = key.Code == "billing-debit" ? "Collection deferred" : "Delivery deferred";
            entries.Add(new(key.Bill, $"{label}: {key.Reason} | {attempt.Count} attempt(s) | Latest: {attempt.Latest.UtcDateTime.ToString("u", CultureInfo.InvariantCulture)}"));
        }
        return entries;
    }
}
