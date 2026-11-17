using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FactionFramework;

internal enum ParcelTaxEligibilityEvidence
{
    Verified,
    Ineligible,
    Incomplete
}

public enum ParcelTaxClosureReason
{
    LostEligibility,
    IncompleteHistory,
    ForwardJump,
    Rewind,
    ParcelReleased,
    Restructured,
    OwnerUnassigned,
    PolicyDisabled
}

public sealed record ParcelTaxClosure(
    [property: JsonRequired] string CycleId,
    [property: JsonRequired] ParcelTaxClosureReason Reason,
    [property: JsonRequired] double RecordedDay);

public sealed record ParcelTaxClockIntent(
    [property: JsonRequired] string Actor,
    [property: JsonRequired] double Before);

public sealed record ParcelTaxClockChange(
    [property: JsonRequired] ParcelTaxClockIntent Intent,
    [property: JsonRequired] double After);

public sealed partial class ParcelTaxData
{
    // Defaults preserve the tax drafts saved by the first version of the parcel tax component.
    public List<ParcelTaxClosure> ClosedCycles { get; set; } = new();
    public double? ResumeAfter { get; set; }
    public ParcelTaxClockIntent? PendingClockChange { get; set; }
    public ParcelTaxClockChange? LastClockChange { get; set; }
    internal bool NeedsClockTracking => ActivePolicies.Count > 0 || Cycles.Count > 0 || PendingClockChange != null;

    internal ParcelTaxCycle StartCycle(ParcelRecord parcel, string creditorId, ParcelTaxTerms terms, long start, long end,
        ParcelTaxOpeningEvidence? openingEvidence = null, ParcelTaxActivePolicy? schedule = null)
    {
        RequireResolvedClock();
        if (ResumeAfter is double threshold && start <= threshold)
            throw new InvalidOperationException("This cutoff was skipped by a calendar change.");
        if (Cycles.Any(c => c.ParcelId == parcel.Id && c.CreditorId == creditorId && c.OpenedDay == start))
            throw new InvalidOperationException("A cycle already exists for this parcel, creditor and cutoff.");
        var cycle = ParcelTaxCycle.Open(parcel, creditorId, terms, start, end) with
        {
            OpeningEvidence = openingEvidence,
            ScheduledPolicy = schedule
        };
        openingEvidence?.Validate(cycle);
        Cycles.Add(cycle);
        return cycle;
    }

    // The authority and ownership history reader supplies the evidence for each saved cycle.
    // Current eligibility alone is insufficient to authorize a missed bill.
    internal int CloseDueCycles(double gameDay, Func<ParcelTaxCycle, ParcelTaxEligibilityEvidence> verify,
        Func<ParcelTaxCycle, ParcelTaxLiableOwner?>? ownerAtCutoff = null, IReadOnlySet<string>? pendingRemoval = null)
    {
        RequireResolvedClock();
        CheckDay(gameDay);
        var decisions = UnprocessedCycles()
            .Where(c => c.DueDay <= gameDay && pendingRemoval?.Contains(c.CreditorId) != true)
            .OrderBy(c => c.DueDay)
            .ThenBy(c => c.OpenedDay)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => (Cycle: c, Evidence: verify(c)))
            .ToArray();
        if (decisions.Any(d => !Enum.IsDefined(d.Evidence)))
            throw new InvalidOperationException("Invalid tax eligibility evidence.");
        foreach (var decision in decisions)
        {
            switch (decision.Evidence)
            {
                case ParcelTaxEligibilityEvidence.Verified:
                    Issue(decision.Cycle.Id, gameDay, ownerAtCutoff?.Invoke(decision.Cycle));
                    break;
                case ParcelTaxEligibilityEvidence.Ineligible:
                    ClosedCycles.Add(new(decision.Cycle.Id, ParcelTaxClosureReason.LostEligibility, gameDay));
                    break;
                case ParcelTaxEligibilityEvidence.Incomplete:
                    ClosedCycles.Add(new(decision.Cycle.Id, ParcelTaxClosureReason.IncompleteHistory, gameDay));
                    break;
            }
        }
        return decisions.Length;
    }

    internal void RecordClockChange(double before, double after, bool unobserved = false)
    {
        CheckDay(before);
        CheckDay(after);
        if (before == after) return;

        bool rewind = after < before;
        double threshold = rewind ? before : after;
        ResumeAfter = Math.Max(ResumeAfter ?? 0, threshold);
        var interrupted = UnprocessedCycles()
            .Where(c => c.OpenedDay <= before && c.DueDay > before && (rewind || c.DueDay <= after))
            .ToArray();
        var reason = rewind ? ParcelTaxClosureReason.Rewind : unobserved ? ParcelTaxClosureReason.IncompleteHistory : ParcelTaxClosureReason.ForwardJump;
        foreach (var cycle in interrupted)
            ClosedCycles.Add(new(cycle.Id, reason, after));
        SkipScheduledCutoffs(before, after);
    }

    internal ParcelTaxClockIntent BeginClockChange(string actor, double before)
    {
        RequireResolvedClock();
        var intent = new ParcelTaxClockIntent(actor, before);
        ValidateClockIntent(intent);
        PendingClockChange = intent;
        return intent;
    }

    internal void FinishClockChange(ParcelTaxClockIntent intent, double after)
    {
        if (PendingClockChange != intent) throw new InvalidOperationException("The saved tax clock change does not match.");
        RecordClockChange(intent.Before, after);
        if (intent.Before != after) LastClockChange = new(intent, after);
        PendingClockChange = null;
    }

    internal void ValidateClockEvidence()
    {
        if (PendingClockChange != null) ValidateClockIntent(PendingClockChange);
        if (LastClockChange is { } change)
        {
            ValidateClockIntent(change.Intent);
            CheckDay(change.After);
            if (change.Intent.Before == change.After || !(ResumeAfter >= Math.Max(change.Intent.Before, change.After)))
                throw new InvalidOperationException("Saved tax clock change contradicts the restart threshold.");
        }
    }

    private void RequireResolvedClock()
    {
        if (PendingClockChange != null)
            throw new RecoveryRequiredException("A saved tax clock change is pending administrator review.");
    }

    private static void ValidateClockIntent(ParcelTaxClockIntent intent)
    {
        if (intent == null || string.IsNullOrWhiteSpace(intent.Actor) || intent.Actor.Any(char.IsControl))
            throw new InvalidOperationException("Invalid actor on saved tax clock change.");
        CheckDay(intent.Before);
    }

    internal void ObserveEligibility(ParcelRecord parcel, string? governorId, double gameDay)
    {
        if (Cycles.Count == 0) return;
        CheckDay(gameDay);
        bool taxableOwner = parcel.OwnerKind != "unowned"
            && (parcel.OwnerKind != "faction" || parcel.OwnerId != governorId);
        var interrupted = UnprocessedCycles().Where(c => c.ParcelId == parcel.Id
            && c.OpenedDay <= gameDay && gameDay < c.DueDay
            && (c.CreditorId == MaintenanceCreditor
                ? parcel.OwnerKind == "unowned" || !MatchesBillingPolicy(c.CreditorId, governorId)
                : !taxableOwner || !MatchesBillingPolicy(c.CreditorId, governorId))).ToArray();
        foreach (var cycle in interrupted)
            ClosedCycles.Add(new(cycle.Id, ParcelTaxClosureReason.LostEligibility, gameDay));
    }

    private IEnumerable<ParcelTaxCycle> UnprocessedCycles()
    {
        var processed = Obligations.Select(o => o.CycleId)
            .Concat(ZeroChargeCycles)
            .Concat(ClosedCycles.Select(c => c.CycleId))
            .ToHashSet(StringComparer.Ordinal);
        return Cycles.Where(c => !processed.Contains(c.Id));
    }

    private static void CheckDay(double value)
    {
        if (!double.IsFinite(value) || value < 0)
            throw new InvalidOperationException("Invalid billing time.");
    }
}
