using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public sealed partial class FactionService
{
    internal Func<string, bool>? JournalBillFunded { get; set; }
    internal Func<string, ParcelTaxForgiveness?>? JournalBillForgiveness { get; set; }
    internal bool JournalBillSettled(string id) => JournalBillFunded?.Invoke(id) == true || JournalBillForgiveness?.Invoke(id) != null;
    internal Func<IReadOnlySet<string>>? JournalPendingBills { get; set; }
    internal Func<BillingProgress?>? JournalBillingProgress { get; set; }
    internal Func<TaxCutoffProgress?>? JournalTaxCutoff { get; set; }
    internal bool HasLegacyFinancialRecords => factionData.Economy.TaxPayments.Count != 0
        || factionData.Economy.Ledgers.Count != 0 || factionData.Economy.TransactionEvidence.Any() || factionData.Economy.TaxReceivableResolutions.Count != 0;

    // Before the first cursor publication, assessment may still be incomplete. Keep sensitive
    // record changes blocked until its target cohort is known; recovery/inspection stays available.
    internal BillingProgress? BillingRestrictions => PendingBilling ?? (PendingTaxCutoff is { } cutoff
        ? new() { Day = cutoff.Day, EffectiveDay = cutoff.Day, Paused = cutoff.Paused,
            FactionIds = factionData.Factions.Select(f => f.Id).ToList() } : null);

    internal List<string> BillingFactionIds(IEnumerable<ParcelTaxCollectionBill> bills)
    {
        var ids = bills.SelectMany(b => b.PayerKind == "faction" ? new[] { b.PayerId, b.CreditorId } : new[] { b.CreditorId }).ToHashSet();
        // Hierarchy/affiliation edits can change effective membership or territorial authority.
        bool changed;
        do
        {
            changed = false;
            foreach (var f in factionData.Factions)
                if (ids.Contains(f.Id) || f.ParentResidenceId != null && ids.Contains(f.ParentResidenceId)
                    || f.AffiliatedResidenceIds.Any(ids.Contains))
                {
                    changed |= ids.Add(f.Id);
                    if (f.ParentResidenceId != null) changed |= ids.Add(f.ParentResidenceId);
                    foreach (var id in f.AffiliatedResidenceIds) changed |= ids.Add(id);
                }
        } while (changed);
        ids.Remove("server");
        return ids.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    private bool BillingFactionChanges(FactionWorldData candidate)
    {
        if (BillingRestrictions is not { } run) return false;
        string Terms(FactionRecord f) => JsonSerializer.Serialize(new
        {
            f.TypeId, f.ParentResidenceId, f.AffiliatedResidenceIds, f.LeaderUid, f.RemovalPending,
            f.MemberUids, f.RankData, f.ChildLeaderMinimumRankId
        });
        foreach (var old in factionData.Factions.Where(f => run.FactionIds.Contains(f.Id)))
        {
            var next = candidate.Factions.SingleOrDefault(f => f.Id == old.Id);
            if (next == null || Terms(old) != Terms(next)) return true;
        }
        return candidate.Factions.Where(f => factionData.Factions.All(old => old.Id != f.Id))
            .Any(f => f.ParentResidenceId != null && run.FactionIds.Contains(f.ParentResidenceId)
                || f.AffiliatedResidenceIds.Any(run.FactionIds.Contains));
    }
}

public sealed partial class ParcelService
{
    internal List<string> BillingParcelIds(IEnumerable<string> cycles)
    {
        var ids = cycles.ToHashSet();
        return data.Taxes.Cycles.Where(c => ids.Contains(c.Id)).Select(c => c.ParcelId).Distinct().ToList();
    }

    private void RequireBillingParcelChanges(ParcelWorldData candidate)
    {
        if (factions?.BillingRestrictions is not { } run) return;
        foreach (var old in data.Parcels.Where(p => factions.PendingBilling == null || run.ParcelIds.Contains(p.Id)))
        {
            var next = candidate.Parcels.SingleOrDefault(p => p.Id == old.Id);
            if (next == null || next.OwnerKind != old.OwnerKind || next.OwnerId != old.OwnerId
                || next.DimensionId != old.DimensionId || !next.Subplots.Select(Geometry).SequenceEqual(old.Subplots.Select(Geometry)))
                throw new InvalidOperationException(TransactionService.BillingMessage(run));
        }

        static (string, int, int, int, int) Geometry(ParcelSubplot plot) => (plot.Id, plot.MinX, plot.MinZ, plot.MaxX, plot.MaxZ);
    }
}
