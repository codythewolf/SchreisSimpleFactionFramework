using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public sealed record TaxCutoffProgress(long Day, double Through, bool Paused = false);

public sealed partial class EconomyWorldData
{
    public TaxCutoffProgress? TaxCutoff { get; set; }
}

public sealed partial class FactionService
{
    internal TaxCutoffProgress? PendingTaxCutoff => IsLoaded ? JournalTaxCutoff?.Invoke() ?? factionData.Economy.TaxCutoff : null;

    internal (long Revision, Dictionary<string, RecurringChargeState> Charges) ReadChargeStates(IReadOnlySet<string> ids)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy register unavailable.");
        var data = factionData.Economy;
        var result = new Dictionary<string, RecurringChargeState>(StringComparer.Ordinal);
        void Add(EconomyTransaction entry)
        {
            if (ids.Contains(entry.Id)) result.Add(entry.Id, new(entry.Operation, entry.ChargeHistory?.FirstOrDefault(), entry.ChargeHistory?.LastOrDefault()));
        }
        foreach (var entry in data.Transactions) Add(entry);
        foreach (var receipt in data.ArchivedTransactions) Add(receipt.Summary);
        return (data.Revision, result);
    }

    internal (string Id, RecurringChargeTerms Issued, RecurringChargeTerms Current)[] ReadFactionChargeTerms(long day)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy register unavailable.");
        var world = factionData;
        return world.MembershipTaxes.Cycles.Where(c => c.IssuanceOrder != null && c.DueDay <= day)
            .Select(c =>
            {
                var terms = new RecurringChargeTerms("membership", c.DueDay, "player", c.PlayerUid, c.FactionId, c.Currency, c.Amount);
                return (c.Id, terms, c.Clearance == null ? terms : terms with { Amount = 0 });
            }).Concat(world.Influence.Upkeep.Cycles.Where(c => c.Issued && c.DueDay <= day)
            .Select(c =>
            {
                var terms = new RecurringChargeTerms("upkeep", c.DueDay, "faction", c.FactionId, "server", c.Currency, c.Amount);
                return (c.Id, terms, c.Closure == null ? terms : terms with { Amount = 0 });
            })).ToArray();
    }
}

internal sealed record RecurringChargeState(string Operation, RecurringChargeTerms? First, RecurringChargeTerms? Last);

internal sealed partial class TransactionService
{
    internal void SaveTaxCutoff(TaxCutoffProgress? progress)
    {
        if (factions.PendingTaxCutoff == progress) return;
        var next = factions.EconomySnapshot();
        next.TaxCutoff = progress;
        SaveChargeMetadata(next);
    }

    internal void SynchronizeCharges(IEnumerable<(string Id, RecurringChargeTerms Issued, RecurringChargeTerms Current)> charges)
    {
        var requested = charges.ToArray();
        if (requested.Length == 0) return;
        var (revision, states) = factions.ReadChargeStates(requested.Select(c => c.Id).ToHashSet(StringComparer.Ordinal));
        var changes = new List<(string Id, RecurringChargeTerms Issued, RecurringChargeTerms Current)>();
        foreach (var charge in requested)
        {
            if (states.TryGetValue(charge.Id, out var state))
            {
                if (state.Operation == "tax-collected") continue;
                if (state.Operation != "tax-charge" || state.First != charge.Issued)
                    throw new RecoveryRequiredException("Tax charge disagrees with its original bill: " + charge.Id);
                if (state.Last == charge.Current) continue;
            }
            changes.Add(charge);
            states[charge.Id] = new("tax-charge", charge.Issued, charge.Current);
        }
        if (changes.Count == 0) return;

        // Only metadata changes below. Retain one detached candidate rather than a second
        // full before-image; no balance, coin group or funding leg is modified by this path.
        var next = factions.EconomySnapshot();
        if (next.Revision != revision) throw new InvalidOperationException("Economy changed while preparing tax charges. Retry synchronization.");
        var byId = next.Transactions.ToDictionary(t => t.Id);
        foreach (var charge in changes)
        {
            if (byId.TryGetValue(charge.Id, out var entry))
            {
                if (entry.Operation == "tax-collected") continue;
                if (entry.Operation != "tax-charge" || entry.ChargeHistory == null || entry.ChargeHistory[0] != charge.Issued)
                    throw new RecoveryRequiredException("Tax charge disagrees with its original bill: " + charge.Id);
                if (entry.ChargeHistory[^1] == charge.Current) continue;
                entry.ChargeHistory.Add(charge.Current);
            }
            else
            {
                entry = new EconomyTransaction
                {
                    Id = charge.Id, Actor = "server", Operation = "tax-charge",
                    Reason = $"Recurring {charge.Issued.Kind} charge due on day {charge.Issued.DueDay}.",
                    ChargeHistory = charge.Issued == charge.Current ? [charge.Issued] : [charge.Issued, charge.Current]
                };
                next.Transactions.Add(entry);
                byId.Add(charge.Id, entry);
            }
            entry.State = charge.Current.Amount == 0 ? TransactionState.Rejected : TransactionState.Pending;
            entry.Outcome = charge.Current.Amount == 0 ? "Outstanding charge cleared." : "Payment outstanding.";
        }
        SaveChargeMetadata(next);
    }

    private void SaveChargeMetadata(EconomyWorldData next)
    {
        if (next.Revision != factions.ReadEconomy().Revision)
            throw new InvalidOperationException("Economy changed while saving billing metadata. Retry synchronization.");
        next.Revision = checked(next.Revision + 1);
        EconomyService.Require(factions.CommitEconomy(next));
    }
}

public sealed partial class EconomyService
{
    internal TaxCutoffProgress? PendingCutoff => factions.PendingTaxCutoff;
    internal void SaveTaxCutoff(TaxCutoffProgress? progress) => transactions.SaveTaxCutoff(progress);

    internal void SynchronizeTaxCharges(ParcelService parcels, long day)
    {
        Ready();
        var charges = parcels.ReadTaxChargeTerms(day).Concat(factions.ReadFactionChargeTerms(day));
        transactions.SynchronizeCharges(charges);
    }
}

public sealed partial class ParcelService
{
    internal IEnumerable<(string Id, RecurringChargeTerms Issued, RecurringChargeTerms Current)> ReadTaxChargeTerms(long day)
    {
        RequireTaxCollectionRegister();
        var cycles = data.Taxes.Cycles.ToDictionary(c => c.Id);
        var parcels = data.Parcels.ToDictionary(p => p.Id);
        var resolved = ReadDissolvedTaxBills();
        foreach (var bill in data.Taxes.Obligations)
        {
            var cycle = cycles[bill.CycleId];
            if (cycle.DueDay > day) continue;
            var parcel = parcels.GetValueOrDefault(cycle.ParcelId);
            var owner = bill.OwnerAtIssue;
            if (owner == null && parcel != null)
            {
                var saved = parcel.OwnershipHistory.LastOrDefault(e => e.GameTotalDays < cycle.DueDay)
                    ?? parcel.OwnershipHistory.FirstOrDefault(e => e.OwnerId != null);
                if (saved?.OwnerId != null) owner = new(saved.OwnerKind, saved.OwnerId);
            }
            if (owner == null) continue; // No liable owner was saved for this historical synthetic bill.
            var issued = new RecurringChargeTerms(cycle.CreditorId == "server" ? "maintenance" : "parcel",
                cycle.DueDay, owner.Kind, owner.Id, cycle.CreditorId, cycle.Terms.Currency, bill.Amount);
            yield return (cycle.Id, issued, issued with
            {
                PayerKind = parcel?.OwnerId == null ? owner.Kind : parcel.OwnerKind,
                PayerId = parcel?.OwnerId ?? owner.Id,
                CreditorId = data.Taxes.CurrentCreditor(cycle, resolved),
                Amount = parcel?.OwnerId == null ? 0 : data.Taxes.OutstandingAmount(bill, resolved: resolved)
            });
        }
    }
}
