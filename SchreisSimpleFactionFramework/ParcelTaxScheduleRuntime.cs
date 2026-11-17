using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public sealed record ParcelTaxActivePolicy(ParcelTaxPolicy Policy, long AnchorMonth, long NextMonth, int DaysPerMonth)
{
    internal long NextCutoff => Policy.Schedule.Cutoff(NextMonth, DaysPerMonth);

    internal ParcelTaxActivePolicy SkipThrough(double day)
    {
        if (NextCutoff > day) return this;
        long first = Policy.Schedule.Anchor(day, DaysPerMonth);
        long distance = checked(first - NextMonth);
        long intervals = checked((distance - 1) / Policy.Schedule.Months + 1);
        return this with { NextMonth = checked(NextMonth + intervals * Policy.Schedule.Months) };
    }
}

public sealed partial class ParcelTaxData
{
    public Dictionary<string, ParcelTaxActivePolicy> ActivePolicies { get; set; } = new();
    public double? LastObservedDay { get; set; }
    public float? ObservedHoursPerDay { get; set; }

    internal bool MatchesBillingPolicy(string creditor, string? governor)
        => creditor == MaintenanceCreditor ? governor == null || !ActivePolicies.ContainsKey(governor) : creditor == governor;

    internal void EnablePolicy(string factionId, ParcelTaxPolicy policy, double day, int daysPerMonth)
    {
        RequireResolvedClock();
        if (ActivePolicies.TryGetValue(factionId, out var active) && active.Policy.Schedule == policy.Schedule
            && active.DaysPerMonth == daysPerMonth)
        {
            ActivePolicies[factionId] = active with { Policy = policy };
            return;
        }
        long lastDue = UnprocessedCycles().Where(c => c.CreditorId == factionId).Select(c => c.DueDay).DefaultIfEmpty(-1).Max();
        double earliest = Math.Max(day, ResumeAfter ?? 0);
        long month = policy.Schedule.Anchor(earliest, daysPerMonth);
        if (lastDue > earliest) month = Math.Max(month, policy.Schedule.Anchor(lastDue - 0.5, daysPerMonth));
        ActivePolicies[factionId] = new(policy, month, month, daysPerMonth);
    }

    internal void DisablePolicy(string factionId, double day)
    {
        RequireResolvedClock();
        if (!ActivePolicies.Remove(factionId)) return;
        foreach (var cycle in UnprocessedCycles().Where(c => c.CreditorId == factionId).ToArray())
            ClosedCycles.Add(new(cycle.Id, ParcelTaxClosureReason.PolicyDisabled, day));
    }

    internal bool UsesCurrency(string tag, IReadOnlySet<string>? funded = null,
        IReadOnlyDictionary<string, TaxReceivableDisposition>? resolved = null)
        => ActivePolicies.Values.Any(p => p.Policy.Terms.Currency == tag)
            || UnprocessedCycles().Any(c => c.Terms.Currency == tag)
            || HasOutstandingTax(c => c.Terms.Currency == tag, funded, resolved);

    internal bool HasOutstandingTax(Func<ParcelTaxCycle, bool> matches, IReadOnlySet<string>? funded = null,
        IReadOnlyDictionary<string, TaxReceivableDisposition>? resolved = null)
    {
        var cycles = Cycles.Where(matches).Select(c => c.Id).ToHashSet();
        return Obligations.Any(o => cycles.Contains(o.CycleId) && OutstandingAmount(o, funded, resolved) > 0);
    }

    internal bool HasDuePolicyCycle(string factionId, double day)
        => UnprocessedCycles().Any(c => c.CreditorId == factionId && c.DueDay <= day);

    internal void EndDissolvedCreditorCycles(string factionId, double day)
    {
        ActivePolicies.Remove(factionId);
        foreach (var cycle in UnprocessedCycles().Where(c => c.CreditorId == factionId).ToArray())
            ClosedCycles.Add(new(cycle.Id, ParcelTaxClosureReason.LostEligibility, day));
    }

    internal void RecordCalendarObservation(double day, float hoursPerDay)
    {
        LastObservedDay = day;
        ObservedHoursPerDay = hoursPerDay;
    }

    internal void SkipScheduledCutoffs(double before, double after)
    {
        if (before == after) return;
        double threshold = Math.Max(before, after);
        foreach (var entry in ActivePolicies.ToArray())
            ActivePolicies[entry.Key] = entry.Value.SkipThrough(threshold);
    }

    internal void ReanchorCalendar(double day, int daysPerMonth)
    {
        foreach (var (id, active) in ActivePolicies.ToArray())
            if (active.DaysPerMonth != daysPerMonth)
                EnablePolicy(id, active.Policy, day, daysPerMonth);
    }

    internal IEnumerable<string> OpenCycleCreditorIds() => UnprocessedCycles().Select(c => c.CreditorId).Distinct();

    internal long? NextBoundary(IReadOnlySet<string>? pendingRemoval = null)
    {
        var candidates = ActivePolicies.Where(p => pendingRemoval?.Contains(p.Key) != true).Select(p => p.Value.NextCutoff)
            .Concat(UnprocessedCycles().Where(c => pendingRemoval?.Contains(c.CreditorId) != true).Select(c => c.DueDay));
        return candidates.Select(c => (long?)c).Min();
    }

    internal void OpenScheduledCycles(ParcelWorldData world, long boundary, IReadOnlySet<string>? pendingRemoval = null)
    {
        foreach (var (factionId, active) in ActivePolicies.Where(pair => pair.Value.NextCutoff == boundary && pendingRemoval?.Contains(pair.Key) != true).ToArray())
        {
            long nextMonth = checked(active.NextMonth + active.Policy.Schedule.Months);
            ActivePolicies[factionId] = active with { NextMonth = nextMonth };
            if (boundary <= ResumeAfter) continue;
            long nextDue = active.Policy.Schedule.Cutoff(nextMonth, active.DaysPerMonth);
            var alreadyOpen = UnprocessedCycles().Where(c => c.CreditorId == factionId).Select(c => c.ParcelId).ToHashSet();
            foreach (var parcel in world.Parcels.Where(p => !p.IsDraft && p.OwnerKind != "unowned"
                && (p.OwnerKind != "faction" || p.OwnerId != factionId)))
            {
                if (!world.Authority.Parcels.TryGetValue(parcel.Id, out var territory) || alreadyOpen.Contains(parcel.Id))
                    continue;
                string? governor = ParcelAuthorityResolver.Resolve(territory, world.Authority.Source, updateChoice: false).GovernorId;
                if (!MatchesBillingPolicy(factionId, governor)) continue;
                if (!ParcelTaxEligibilityReader.HasOpeningHistory(world, parcel, boundary)
                    || factionId == MaintenanceCreditor && governor != null && world.Authority.Events.Any(e =>
                        e.Action == ParcelTaxEligibilityReader.PolicyEvent && e.ReferenceId == governor && e.GameDays >= boundary))
                {
                    ParcelAuthorityEngine.Audit(world.Authority, "tax-opening-skipped", "server", parcel.Id, boundary,
                        new { FactionId = factionId, Reason = "Incomplete opening history" });
                    continue;
                }
                try { _ = active.Policy.Terms.Assess(parcel.Area); }
                catch (Exception ex) when (ex is InvalidOperationException or OverflowException)
                {
                    ParcelAuthorityEngine.Audit(world.Authority, "tax-opening-skipped", "server", parcel.Id, boundary,
                        new { FactionId = factionId, Reason = "Assessment exceeds the supported amount" });
                    continue;
                }
                var evidence = ParcelTaxEligibilityReader.CaptureOpening(world, parcel, factionId, boundary);
                StartCycle(parcel, factionId, active.Policy.Terms, boundary, nextDue, evidence, active);
            }
        }
    }

    internal void ValidateActiveSchedules()
    {
        if (ActivePolicies == null || (LastObservedDay == null) != (ObservedHoursPerDay == null)
            || LastObservedDay is double day && (!double.IsFinite(day) || day < 0)
            || ObservedHoursPerDay is float hours && (!float.IsFinite(hours) || hours <= 0))
            throw new InvalidOperationException("Invalid saved tax calendar observation.");
        foreach (var (id, active) in ActivePolicies)
        {
            if (!IsPolicyOwner(id) || active?.Policy == null || active.DaysPerMonth < 1 || active.AnchorMonth < 0 || active.NextMonth < active.AnchorMonth)
                throw new InvalidOperationException("Invalid active parcel tax schedule.");
            active.Policy.Validate();
            if ((active.NextMonth - active.AnchorMonth) % active.Policy.Schedule.Months != 0)
                throw new InvalidOperationException("Invalid parcel tax schedule cadence.");
            _ = active.NextCutoff;
        }
    }
}
