using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public sealed record TaxCutoffProgress(long Day, double Through);

public sealed partial class EconomyWorldData
{
    public TaxCutoffProgress? TaxCutoff { get; set; }
}

public sealed partial class FactionService
{
    internal TaxCutoffProgress? PendingTaxCutoff => IsLoaded ? factionData.Economy.TaxCutoff : null;
}

internal sealed partial class TransactionService
{
    internal void SaveTaxCutoff(TaxCutoffProgress? progress)
    {
        if (factions.PendingTaxCutoff == progress) return;
        var previous = factions.EconomySnapshot();
        var next = previous.Copy();
        next.TaxCutoff = progress;
        EconomyService.Require(SaveTransition(next, previous));
    }

    internal void SynchronizeCharges(IEnumerable<(string Id, RecurringChargeTerms Issued, RecurringChargeTerms Current)> charges)
    {
        var previous = factions.EconomySnapshot();
        var next = previous.Copy();
        var byId = next.TransactionEvidence.ToDictionary(t => t.Id);
        bool changed = false;
        foreach (var charge in charges)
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
            changed = true;
        }
        if (changed) EconomyService.Require(SaveTransition(next, previous));
    }
}

public sealed partial class EconomyService
{
    internal TaxCutoffProgress? PendingCutoff => factions.PendingTaxCutoff;
    internal void SaveTaxCutoff(TaxCutoffProgress? progress) => transactions.SaveTaxCutoff(progress);

    internal void SynchronizeTaxCharges(ParcelService parcels, long day)
    {
        Ready();
        var world = factions.InfluenceSnapshot();
        var charges = parcels.ReadTaxChargeTerms(day).Concat(world.MembershipTaxes.Cycles
            .Where(c => c.IssuanceOrder != null && c.DueDay <= day)
            .Select(c =>
            {
                var terms = new RecurringChargeTerms("membership", c.DueDay, "player", c.PlayerUid, c.FactionId, c.Currency, c.Amount);
                return (c.Id, terms, c.Clearance == null ? terms : terms with { Amount = 0 });
            })).Concat(world.Influence.Upkeep.Cycles.Where(c => c.Issued && c.DueDay <= day)
            .Select(c =>
            {
                var terms = new RecurringChargeTerms("upkeep", c.DueDay, "faction", c.FactionId, "server", c.Currency, c.Amount);
                return (c.Id, terms, c.Closure == null ? terms : terms with { Amount = 0 });
            }));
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
