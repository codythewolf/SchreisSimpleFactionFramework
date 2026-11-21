using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace FactionFramework;

public sealed record ParcelTaxCarry(string SourceCycleId, string OperationId, double GameDay,
    bool Subdivision, decimal? AssignedShare);

public sealed partial class ParcelTaxData
{
    internal string? ParcelWithOutstandingTaxes(HashSet<string> parcelIds, IReadOnlySet<string>? funded = null,
        IReadOnlyDictionary<string, TaxReceivableDisposition>? resolved = null)
    {
        var affectedCycles = Cycles.Where(c => parcelIds.Contains(c.ParcelId)).ToDictionary(c => c.Id, c => c.ParcelId);
        foreach (var obligation in Obligations)
            if (affectedCycles.TryGetValue(obligation.CycleId, out var parcelId) && OutstandingAmount(obligation, funded, resolved) > 0)
                return parcelId;
        return null;
    }

    internal IEnumerable<ParcelTaxCycle> RestructuringCycles(HashSet<string> parcelIds)
        => UnprocessedCycles().Where(cycle => parcelIds.Contains(cycle.ParcelId));

    private List<TerritoryRectangle> RemainingFootprint(ParcelTaxCycle cycle)
        => AdjustmentsFor(cycle.Id).LastOrDefault()?.RemainingFootprint ?? cycle.Footprint;

    internal long RemainingAssessment(ParcelTaxCycle cycle)
        => cycle.AssessRemaining(TerritoryGeometry.Area(RemainingFootprint(cycle)));

    private static long NewParcelShare(long amount, long totalArea, long movedArea)
        // A fixed charge can survive release of the entire opening footprint. It stays with the original parcel.
        => totalArea == 0 ? 0 : (long)((BigInteger)amount * movedArea / totalArea);

    internal void CarryCycle(ParcelTaxCycle source, ParcelWorldData candidate, IReadOnlyList<ParcelRecord> results,
        string operationId, double gameDay, bool subdivision)
    {
        var footprint = RemainingFootprint(source);
        long area = TerritoryGeometry.Area(footprint);
        var moved = subdivision ? TerritoryGeometry.Intersect(footprint, results[1].Subplots.Select(TerritoryRectangle.From)) : null;
        long amount = source.AssessRemaining(area);
        long movedShare = moved == null ? 0 : NewParcelShare(amount, area, TerritoryGeometry.Area(moved));
        ClosedCycles.Add(new(source.Id, ParcelTaxClosureReason.Restructured, gameDay));
        var carried = new List<ParcelTaxCycle>();
        for (int i = 0; i < results.Count; i++)
        {
            var parcel = results[i];
            var carry = new ParcelTaxCarry(source.Id, operationId, gameDay, subdivision,
                subdivision ? i == 0 ? amount - movedShare : movedShare : source.RemainingAssignedShare(area));
            var cycle = new ParcelTaxCycle(Guid.NewGuid().ToString("N"), parcel.Id, source.CreditorId,
                source.OpenedDay, source.DueDay, source.Terms, moved == null ? footprint : i == 0
                    ? TerritoryGeometry.Subtract(footprint, moved) : moved)
            {
                Carry = carry,
                ScheduledPolicy = source.ScheduledPolicy,
                OpeningEvidence = ParcelTaxEligibilityReader.CaptureCheckpoint(candidate, parcel)
            };
            Cycles.Add(cycle);
            carried.Add(cycle);
            var governor = ParcelAuthorityResolver.Resolve(candidate.Authority.Parcels[parcel.Id], candidate.Authority.Source, updateChoice: false);
            ObserveEligibility(parcel, governor.GovernorId, gameDay);
        }
        ParcelAuthorityEngine.Audit(candidate.Authority, "tax-cycle-carried", "server", source.Id, gameDay,
            ParcelTaxEligibilityReader.Hash(carried));
    }

    internal void ValidateCarryAudit(ParcelAuthorityWorldData authority)
    {
        var audit = authority.Events.Where(e => e.Action == "tax-cycle-carried").ToDictionary(e => e.ReferenceId!);
        foreach (var group in Cycles.Where(c => c.Carry != null).GroupBy(c => c.Carry!.SourceCycleId))
            if (!audit.Remove(group.Key, out var evidence) || evidence.GameDays != group.First().Carry!.GameDay
                || evidence.Details != JsonSerializer.Serialize(ParcelTaxEligibilityReader.Hash(group.ToArray())))
                throw new InvalidOperationException("Missing or invalid authority evidence for carried tax cycle.");
        if (audit.Count != 0) throw new InvalidOperationException("Authority evidence refers to missing carried tax cycles.");
    }

    private void ValidateCarriedCycles(Dictionary<string, ParcelTaxCycle> cycles)
    {
        var closures = ClosedCycles.Where(c => c.Reason == ParcelTaxClosureReason.Restructured).ToDictionary(c => c.CycleId);
        var order = Cycles.Select((cycle, index) => (cycle.Id, index)).ToDictionary(c => c.Id, c => c.index);
        foreach (var group in Cycles.Where(c => c.Carry != null).GroupBy(c => c.Carry!.SourceCycleId))
        {
            var entries = group.ToArray();
            var first = entries[0].Carry!;
            if (!cycles.TryGetValue(group.Key, out var source) || !closures.Remove(group.Key, out var closure)
                || closure.RecordedDay != first.GameDay || entries.Length != (first.Subdivision ? 2 : 1)
                || entries.Any(c => order[c.Id] <= order[source.Id] || c.Carry!.OperationId != first.OperationId
                    || c.Carry.GameDay != first.GameDay || c.Carry.GameDay < source.Carry?.GameDay
                    || c.Carry.Subdivision != first.Subdivision || c.Terms != source.Terms || c.CreditorId != source.CreditorId
                    || c.OpenedDay != source.OpenedDay || c.DueDay != source.DueDay))
                throw new InvalidOperationException("Invalid parcel tax cycle lineage.");

            var footprint = RemainingFootprint(source);
            long area = TerritoryGeometry.Area(footprint);
            if (first.Subdivision)
            {
                var original = entries.FirstOrDefault(c => c.ParcelId == source.ParcelId);
                var created = entries.FirstOrDefault(c => c.ParcelId != source.ParcelId);
                if (original == null || created == null || TerritoryGeometry.Intersect(original.Footprint, created.Footprint).Count != 0
                    || !TerritoryGeometry.Union(original.Footprint.Concat(created.Footprint)).SequenceEqual(footprint))
                    throw new InvalidOperationException("Invalid subdivision tax footprint.");
                long amount = source.AssessRemaining(area);
                long movedShare = NewParcelShare(amount, area, created.Area);
                if (original.Carry!.AssignedShare != amount - movedShare || created.Carry!.AssignedShare != movedShare)
                    throw new InvalidOperationException("Invalid subdivision tax allocation.");
            }
            else if (!entries[0].Footprint.SequenceEqual(footprint) || first.AssignedShare != source.RemainingAssignedShare(area))
                throw new InvalidOperationException("Invalid assembly tax carry.");
        }
        if (closures.Count != 0) throw new InvalidOperationException("Missing carried tax cycle evidence.");
    }
}

public sealed partial class ParcelService
{
    private void RequireTaxRestructuringReady(IReadOnlyList<ParcelRecord> parcels)
    {
        if (data.Taxes.Cycles.Count == 0) return;
        var ids = parcels.Select(parcel => parcel.Id).ToHashSet(StringComparer.Ordinal);
        string? debtor = data.Taxes.ParcelWithOutstandingTaxes(ids, ReadFundedTaxCycles(), ReadDissolvedTaxBills());
        if (debtor != null)
            throw new InvalidOperationException($"Parcel '{parcels.Single(p => p.Id == debtor).Name}' has unpaid taxes. All participating parcels must be in good standing.");

        double day = api.World.Calendar.TotalDays;
        var unfinished = data.Taxes.RestructuringCycles(ids).ToArray();
        if (unfinished.Length > 0 && data.Taxes.PendingClockChange != null)
            throw new RecoveryRequiredException("A saved tax clock change is pending administrator review.");
        if (unfinished.Any(c => c.DueDay <= day))
            throw new InvalidOperationException("A participating parcel has a tax cutoff awaiting processing. Request a new preview after it is processed.");
    }

    private void CarryTaxCycles(ParcelWorldData candidate, IReadOnlyList<string> sourceIds, IReadOnlyList<ParcelRecord> results,
        string operationId, double gameDay, bool subdivision)
    {
        if (candidate.Taxes.Cycles.Count == 0) return;
        var sources = sourceIds.ToHashSet(StringComparer.Ordinal);
        var cycles = candidate.Taxes.RestructuringCycles(sources).ToArray();
        if (cycles.Length == 0) return;
        var territory = factions?.InfluenceSnapshot().Territory
            ?? throw new RecoveryRequiredException("Tax cycle carry requires the faction territory register.");
        var reader = new ParcelTaxEligibilityReader(data, territory, gameDay);
        foreach (var cycle in cycles)
        {
            if (gameDay >= cycle.DueDay)
                throw new InvalidOperationException("A participating parcel has a tax cutoff awaiting processing.");
            switch (reader.VerifyBeforeRestructuring(cycle, gameDay))
            {
                case ParcelTaxEligibilityEvidence.Verified:
                    candidate.Taxes.CarryCycle(cycle, candidate, results, operationId, gameDay, subdivision);
                    break;
                case ParcelTaxEligibilityEvidence.Ineligible:
                    candidate.Taxes.ClosedCycles.Add(new(cycle.Id, ParcelTaxClosureReason.LostEligibility, gameDay));
                    break;
                default:
                    throw new RecoveryRequiredException("Tax cycle history must be verified before restructuring this parcel.");
            }
        }
    }
}
