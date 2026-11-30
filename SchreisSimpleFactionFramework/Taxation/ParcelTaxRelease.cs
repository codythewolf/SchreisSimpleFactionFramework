using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed record ParcelTaxReleaseAdjustment(string CycleId, long Before, long After,
    List<TerritoryRectangle>? RemainingFootprint);

public sealed record ParcelTaxRelease(string OperationId, string ParcelId, string Actor, double GameDay,
    List<ParcelTaxReleaseAdjustment> Adjustments, List<string> CancelledCycles);

internal sealed record ParcelTaxReleasePreview(List<ParcelTaxReleaseAdjustment> Adjustments,
    List<string> CancelledCycles, List<string> IssuedCycles)
{
    internal string Stamp => ParcelTaxEligibilityReader.Hash(this);

    internal string Describe(ParcelTaxData taxes)
    {
        var lines = Adjustments.Select(a =>
        {
            var cycle = taxes.Cycles.Single(c => c.Id == a.CycleId);
            string kind = IssuedCycles.Contains(a.CycleId) ? "Unpaid bill" : "Open cycle estimate if still eligible";
            return $"{kind} (due day {cycle.DueDay}): {a.Before} -> {a.After} base units of {cycle.Terms.Currency}.";
        }).ToList();
        if (CancelledCycles.Count > 0) lines.Add($"Open tax cycles to cancel: {CancelledCycles.Count}.");
        return lines.Count == 0 ? "No parcel tax adjustments." : string.Join("\n", lines);
    }
}

public sealed partial class ParcelTaxData
{
    public List<ParcelTaxRelease> Releases { get; set; } = new();

    private IEnumerable<ParcelTaxReleaseAdjustment> AdjustmentsFor(string cycleId)
        => Releases.SelectMany(r => r.Adjustments).Where(a => a.CycleId == cycleId);

    // The obligation preserves the issued amount. Release adjustments reduce what is still owed.
    internal long OutstandingAmount(ParcelTaxObligation obligation, IReadOnlySet<string>? funded = null,
        IReadOnlyDictionary<string, TaxReceivableDisposition>? resolved = null)
        => (funded ?? SettledCycles)?.Contains(obligation.CycleId) == true || ClearedByUnassignment(obligation.CycleId)
            || Forgiveness.ContainsKey(obligation.CycleId)
            || (resolved ?? DissolvedBills)?.GetValueOrDefault(obligation.CycleId) == TaxReceivableDisposition.Forgive
            ? 0 : AmountAfterReleases(obligation);

    private long AmountAfterReleases(ParcelTaxObligation obligation)
        => AdjustmentsFor(obligation.CycleId).LastOrDefault()?.After ?? obligation.Amount;

    internal ParcelTaxReleasePreview PreviewRelease(string parcelId, TerritoryRectangle? released, IReadOnlySet<string>? funded = null,
        IReadOnlyDictionary<string, TaxReceivableDisposition>? resolved = null)
    {
        var open = UnprocessedCycles().Where(c => c.ParcelId == parcelId).Select(c => c.Id).ToHashSet();
        var cycles = Cycles.Where(c => c.ParcelId == parcelId).ToArray();
        var ids = cycles.Select(c => c.Id).ToHashSet();
        var unpaid = Obligations.Where(o => ids.Contains(o.CycleId) && OutstandingAmount(o, funded, resolved) > 0).Select(o => o.CycleId).ToHashSet();
        var adjustments = new List<ParcelTaxReleaseAdjustment>();
        var cancelled = new List<string>();
        foreach (var cycle in cycles)
        {
            bool issued = unpaid.Contains(cycle.Id);
            if (!issued && !open.Contains(cycle.Id)) continue;
            var latest = AdjustmentsFor(cycle.Id).LastOrDefault();
            long before = latest?.After ?? cycle.Amount;
            if (released == null)
            {
                if (issued) adjustments.Add(new(cycle.Id, before, 0, null));
                else cancelled.Add(cycle.Id);
                continue;
            }
            var footprint = latest?.RemainingFootprint ?? cycle.Footprint;
            var remaining = TerritoryGeometry.Subtract(footprint, [released.Value]);
            if (!remaining.SequenceEqual(footprint))
                adjustments.Add(new(cycle.Id, before, cycle.AssessRemaining(TerritoryGeometry.Area(remaining)), remaining));
        }
        return new(adjustments, cancelled, adjustments.Where(a => unpaid.Contains(a.CycleId)).Select(a => a.CycleId).ToList());
    }

    internal void RecordRelease(string parcelId, string operationId, string actor, double gameDay, ParcelTaxReleasePreview preview)
    {
        if (preview.Adjustments.Count == 0 && preview.CancelledCycles.Count == 0) return;
        Releases.Add(new(operationId, parcelId, actor, gameDay, preview.Adjustments, preview.CancelledCycles));
        foreach (string cycle in preview.CancelledCycles)
            ClosedCycles.Add(new(cycle, ParcelTaxClosureReason.ParcelReleased, gameDay));
    }

    private void ValidateReleases(Dictionary<string, ParcelTaxCycle> cycles)
    {
        var operations = new HashSet<string>();
        var cancelled = new HashSet<string>();
        var latest = new Dictionary<string, ParcelTaxReleaseAdjustment>();
        foreach (var release in Releases)
        {
            if (release == null || !IsId(release.OperationId) || !operations.Add(release.OperationId)
                || !IsId(release.ParcelId) || string.IsNullOrWhiteSpace(release.Actor) || release.Actor.Any(char.IsControl)
                || release.Adjustments == null || release.CancelledCycles == null
                || release.Adjustments.Count + release.CancelledCycles.Count == 0)
                throw new InvalidOperationException("Invalid parcel tax release evidence.");
            CheckDay(release.GameDay);
            var affected = new HashSet<string>();
            foreach (var adjustment in release.Adjustments)
            {
                if (adjustment == null || !IsId(adjustment.CycleId) || !affected.Add(adjustment.CycleId)
                    || !cycles.TryGetValue(adjustment.CycleId, out var cycle) || cycle.ParcelId != release.ParcelId)
                    throw new InvalidOperationException("Invalid tax release adjustment.");
                latest.TryGetValue(cycle.Id, out var prior);
                var remaining = adjustment.RemainingFootprint;
                var footprint = prior?.RemainingFootprint ?? cycle.Footprint;
                if (prior is { RemainingFootprint: null } || adjustment.Before != (prior?.After ?? cycle.Amount)
                    || (remaining == null ? adjustment.Before <= 0 || adjustment.After != 0 || !Obligations.Any(o => o?.CycleId == cycle.Id)
                        : !remaining.SequenceEqual(TerritoryGeometry.Union(remaining))
                            || TerritoryGeometry.Subtract(remaining, footprint).Count != 0
                            || remaining.SequenceEqual(footprint) || adjustment.After != cycle.AssessRemaining(TerritoryGeometry.Area(remaining))))
                    throw new InvalidOperationException("Tax release adjustment contradicts its assessment.");
                latest[cycle.Id] = adjustment;
            }
            foreach (string id in release.CancelledCycles)
                if (!IsId(id) || !affected.Add(id) || !cancelled.Add(id) || !cycles.TryGetValue(id, out var cycle)
                    || cycle.ParcelId != release.ParcelId || !ClosedCycles.Any(c => c.CycleId == id
                        && c.Reason == ParcelTaxClosureReason.ParcelReleased && c.RecordedDay == release.GameDay))
                    throw new InvalidOperationException("Invalid parcel release cycle closure.");
        }
        if (ClosedCycles.Any(c => c.Reason == ParcelTaxClosureReason.ParcelReleased && !cancelled.Contains(c.CycleId)))
            throw new InvalidOperationException("Missing parcel release evidence for a closed cycle.");
    }
}

public sealed partial class ParcelService
{
    internal (string Stamp, string Description) PreviewTaxRelease(string parcelId, ParcelSubplot? subplot)
    {
        var preview = data.Taxes.PreviewRelease(parcelId, subplot == null ? null : TerritoryRectangle.From(subplot), ReadSettledTaxCycles(), ReadDissolvedTaxBills());
        return (preview.Stamp, preview.Describe(data.Taxes));
    }

    private void ApplyTaxRelease(ParcelWorldData candidate, Caller caller, string parcelId, ParcelSubplot? subplot,
        string operationId, string expected, double gameDay)
    {
        if (HasActiveTaxPolicies && candidate.Taxes.RestructuringCycles([parcelId]).Any(c => c.DueDay <= gameDay))
            throw new InvalidOperationException("This parcel has a tax cutoff awaiting processing. Request a new preview after it is processed.");
        var preview = candidate.Taxes.PreviewRelease(parcelId, subplot == null ? null : TerritoryRectangle.From(subplot), ReadSettledTaxCycles(), ReadDissolvedTaxBills());
        if (preview.Stamp != expected)
            throw new InvalidOperationException("Parcel taxes changed after preview. Request a new preview.");
        candidate.Taxes.RecordRelease(parcelId, operationId, caller.Player?.PlayerUID ?? "server", gameDay, preview);
    }
}
