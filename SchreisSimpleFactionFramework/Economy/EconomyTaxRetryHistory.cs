using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public enum TaxRetryOutcome
{
    PayerLedgerMissing,
    InsufficientFunds,
    PayerLedgerUnavailable,
    InventoryRecoveryPending,
    CreditorLedgerUnavailable
}

public sealed record EconomyTaxRetry(string CycleId, string CreditorId, TaxRetryOutcome Outcome,
    long FirstDay, long LastDay, long Attempts);

public sealed partial class EconomyWorldData
{
    public List<EconomyTaxRetry> TaxRetries { get; set; } = new();

    internal void RecordTaxRetries(IEnumerable<(string Cycle, string Creditor, TaxRetryOutcome Outcome)> attempts, long day)
    {
        foreach (var attempt in attempts)
        {
            int index = TaxRetries.FindIndex(r => r.CycleId == attempt.Cycle && r.Outcome == attempt.Outcome);
            if (index < 0)
            {
                TaxRetries.Add(new(attempt.Cycle, attempt.Creditor, attempt.Outcome, day, day, 1));
                continue;
            }
            var previous = TaxRetries[index];
            TaxRetries[index] = previous with { FirstDay = Math.Min(day, previous.FirstDay), LastDay = Math.Max(day, previous.LastDay),
                Attempts = checked(previous.Attempts + 1) };
        }
    }

    private void ValidateTaxRetries()
    {
        var keys = new HashSet<(string, TaxRetryOutcome)>();
        if (TaxRetries == null || TaxRetries.Any(r => r == null || !ParcelTaxData.IsId(r.CycleId) || r.CreditorId != "server" && !ParcelTaxData.IsId(r.CreditorId)
            || !Enum.IsDefined(r.Outcome) || r.FirstDay < 0 || r.LastDay < r.FirstDay || r.Attempts < 1 || !keys.Add((r.CycleId, r.Outcome))))
            throw new InvalidOperationException("Invalid saved tax retry history.");
    }
}
