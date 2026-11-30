using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public sealed partial class MembershipTaxData
{
    internal long? Boundary(IReadOnlySet<string> pending) => Active.Where(p => !pending.Contains(p.Key)).Select(p => (long?)p.Value.NextCutoff)
        .Concat(Cycles.Where(c => Open(c) && !pending.Contains(c.FactionId)).Select(c => (long?)c.DueDay)).Min();

    internal void Enable(string id, MembershipTaxPolicy policy, double day, int daysPerMonth)
    {
        if (Active.TryGetValue(id, out var previous) && previous.Policy.Schedule == policy.Schedule && previous.DaysPerMonth == daysPerMonth)
        {
            Active[id] = previous with { Policy = policy.Copy() };
            return;
        }
        long lastDue = Cycles.Where(c => c.FactionId == id && Open(c)).Select(c => c.DueDay).DefaultIfEmpty(-1).Max();
        Active[id] = new(policy.Copy(), policy.Schedule.StartMonth(day, daysPerMonth, ResumeAfter, lastDue), daysPerMonth);
    }

    internal void Disable(string id, double day)
    {
        Active.Remove(id);
        for (int i = 0; i < Cycles.Count; i++)
            if (Cycles[i].FactionId == id && Open(Cycles[i]))
                Cycles[i] = Cycles[i] with { Closure = new("Policy disabled", day) };
    }

    internal void ObserveClockChange(double before, double after)
    {
        if (before == after) return;
        bool rewind = after < before;
        if (!rewind && !Active.Values.Any(p => p.NextCutoff <= after)
            && !Cycles.Any(c => Open(c) && c.DueDay <= after)) return;
        double threshold = Math.Max(before, after);
        ResumeAfter = Math.Max(ResumeAfter ?? 0, threshold);
        for (int i = 0; i < Cycles.Count; i++)
        {
            var cycle = Cycles[i];
            if (Open(cycle) && cycle.OpenedDay <= before && cycle.DueDay > before && (rewind || cycle.DueDay <= after))
                Cycles[i] = cycle with { Closure = new(rewind ? "Calendar rewind" : "Calendar jump", after) };
        }
        foreach (var (id, active) in Active.ToArray())
        {
            Active[id] = active with { NextMonth = active.Policy.Schedule.SkipThrough(active.NextMonth, active.DaysPerMonth, threshold) };
        }
    }

    internal void ProcessBoundary(long boundary, Dictionary<string, FactionRecord> factions, IReadOnlySet<string> pending)
    {
        for (int i = 0; i < Cycles.Count; i++)
        {
            var cycle = Cycles[i];
            if (!Open(cycle) || cycle.DueDay != boundary || pending.Contains(cycle.FactionId)) continue;
            Cycles[i] = cycle.Amount == 0
                ? cycle with { Closure = new("Zero rate", boundary) }
                : cycle with { IssuanceOrder = checked(++Issued) };
        }
        foreach (var (id, active) in Active.Where(p => p.Value.NextCutoff == boundary && !pending.Contains(p.Key)).ToArray())
        {
            var next = active with { NextMonth = active.Policy.Schedule.Advance(active.NextMonth) };
            Active[id] = next;
            if (boundary <= ResumeAfter) continue;
            var faction = factions[id];
            foreach (var (uid, rankId) in faction.RankData!.MemberRankIds.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!FactionRanks.Full(faction, uid)) continue;
                Cycles.Add(new(Guid.NewGuid().ToString("N"), id, uid, rankId,
                    active.Policy.Currency, active.Policy.ForRank(rankId), boundary, next.NextCutoff));
            }
        }
    }

    internal void ApplyFactionChanges(FactionWorldData candidate, double day, string actor, CurrencyJournal? journal, Func<string, bool>? journalFunded = null,
        IReadOnlySet<string>? journalPending = null)
    {
        var factions = candidate.Factions.ToDictionary(f => f.Id);
        foreach (string id in Drafts.Keys.Concat(Active.Keys).Distinct().ToArray())
        {
            if (!factions.TryGetValue(id, out var faction))
            {
                Drafts.Remove(id);
                Active.Remove(id);
                continue;
            }
            var ranks = faction.RankData!.Ranks.Select(r => r.Id).ToHashSet();
            if (Drafts.TryGetValue(id, out var draft)) RemoveDeletedOverrides(draft, ranks);
            if (Active.TryGetValue(id, out var active)) RemoveDeletedOverrides(active.Policy, ranks);
        }

        var paid = candidate.Economy.TaxPayments.Where(p => p.Membership).Select(p => p.CycleId).ToHashSet();
        for (int i = 0; i < Cycles.Count; i++)
        {
            var cycle = Cycles[i];
            if (cycle.Closure != null || cycle.Clearance != null || (journalFunded?.Invoke(cycle.Id) ?? paid.Contains(cycle.Id))) continue;
            bool dissolved = !factions.TryGetValue(cycle.FactionId, out var faction);
            if (!dissolved && FactionRanks.Full(faction!, cycle.PlayerUid)) continue;
            string reason = dissolved ? "Faction dissolved" : "Direct full membership ended";
            if (Open(cycle))
            {
                Cycles[i] = cycle with { Closure = new(reason, day) };
                continue;
            }
            if (journalPending?.Contains(cycle.Id) == true || journal is { IsAvailable: false } || journal?.Transactions.Any(t => t.Kind == "economy" && t.Cost != null
                && t.ReferenceId == cycle.Id && t.State is "prepared" or "review") == true)
                throw new RecoveryRequiredException("Resolve the membership bill's inventory payment before changing eligibility.");
            Cycles[i] = cycle with { Clearance = new(reason, day, actor) };
        }
    }

    private static void RemoveDeletedOverrides(MembershipTaxPolicy policy, HashSet<string> ranks)
    {
        foreach (string id in policy.RankAmounts.Keys.Where(id => !ranks.Contains(id)).ToArray()) policy.RankAmounts.Remove(id);
    }
}

public sealed partial class FactionService
{
    internal System.Func<bool>? SynchronizeMembershipTaxes { get; set; }
    internal bool TracksMembershipTaxClock => IsLoaded && factionData.MembershipTaxes.Tracking;
    internal bool HasMembershipTaxBills => IsLoaded && factionData.MembershipTaxes.Issued != 0;
    internal long MembershipTaxIssuance => IsLoaded ? factionData.MembershipTaxes.Issued : 0;
    internal object? MembershipChargeVersion => IsLoaded ? factionData.MembershipTaxes : null;
    internal long? NextMembershipTaxCutoff() => !TracksMembershipTaxClock ? null
        : factionData.MembershipTaxes.Boundary(factionData.Factions.Where(f => f.RemovalPending).Select(f => f.Id).ToHashSet());
    internal MembershipTaxCycle[] UpcomingMembershipReminders(double day, int lead)
    {
        if (!TracksMembershipTaxClock) return Array.Empty<MembershipTaxCycle>();
        var taxes = factionData.MembershipTaxes;
        var pending = factionData.Factions.Where(f => f.RemovalPending).Select(f => f.Id).ToHashSet();
        return taxes.Cycles.Where(c => MembershipTaxData.Open(c) && c.Amount > 0 && !pending.Contains(c.FactionId)
            && !taxes.Reminded.Contains(c.Id) && c.OpenedDay <= day && day < c.DueDay && c.DueDay - day <= lead).ToArray();
    }

    internal void RecordMembershipReminders(IEnumerable<string> ids)
    {
        var candidate = factionData.Copy();
        candidate.MembershipTaxes.Reminded.UnionWith(ids);
        RequireMembershipTaxSave(SaveAndActivate(candidate));
    }
    internal MembershipTaxData MembershipTaxSnapshot() => IsLoaded
        ? factionData.MembershipTaxes.Copy() : throw new RecoveryRequiredException("Membership tax register unavailable.");

    private string DescribeRemovedTaxOverride(string factionId, string rankId)
    {
        var taxes = factionData.MembershipTaxes;
        var draft = taxes.Drafts.GetValueOrDefault(factionId);
        var active = taxes.Active.GetValueOrDefault(factionId)?.Policy;
        var descriptions = new List<string>();
        if (draft?.RankAmounts.TryGetValue(rankId, out long draftAmount) == true)
            descriptions.Add($"draft {draftAmount} {draft.Currency}");
        if (active?.RankAmounts.TryGetValue(rankId, out long activeAmount) == true)
            descriptions.Add($"active {activeAmount} {active.Currency}");
        return descriptions.Count == 0 ? "" : ". Membership tax overrides to remove: " + string.Join(", ", descriptions);
    }

    internal string DescribeMembershipTaxDissolution(string factionId)
    {
        int open = factionData.MembershipTaxes.Cycles.Count(c => c.FactionId == factionId && MembershipTaxData.Open(c));
        int unpaid = PayableMembershipTaxes(long.MaxValue).Count(c => c.CreditorId == factionId);
        return open == 0 && unpaid == 0 ? "" : $"\nMembership dues: {unpaid} unpaid bill(s) will be cleared and {open} running cycle(s) will end.";
    }

    internal string[] UnpaidMembershipTaxIds(string factionId)
    {
        var paid = factionData.Economy.TaxPayments.Where(p => p.Membership).Select(p => p.CycleId).ToHashSet();
        return factionData.MembershipTaxes.Cycles.Where(c => c.FactionId == factionId && c.IssuanceOrder != null
            && c.Clearance == null && !(JournalBillFunded != null ? JournalBillSettled(c.Id) : paid.Contains(c.Id))).Select(c => c.Id).ToArray();
    }

    internal bool ProcessMembershipTaxes(double day, int daysPerMonth, float hours, double? prior, bool nativeProgress,
        ParcelTaxClockChange? clockChange, bool restarting, bool prepareOnly = false)
    {
        if (!TracksMembershipTaxClock) return true;
        var current = factionData.MembershipTaxes;
        if (current.HoursPerDay != null && current.HoursPerDay != hours)
            throw new RecoveryRequiredException("Restore the prior calendar day length to resume membership tax billing.");
        var pending = factionData.Factions.Where(f => f.RemovalPending).Select(f => f.Id).ToHashSet();
        bool changedClock = clockChange != null && current.AppliedClockChange != clockChange;
        bool editedMonth = current.Active.Values.Any(a => a.DaysPerMonth != daysPerMonth);
        double? before = prior ?? current.LastObservedDay;
        double tolerance = restarting ? 1.0 / (hours * 3600) : 0;
        bool jump = before is double previous && Math.Abs(day - previous) > tolerance && (!nativeProgress || day < previous)
            && (day < previous || current.Boundary(pending) <= day);
        if (!changedClock && !editedMonth && !jump && (prepareOnly || !(current.Boundary(pending) <= day))) return true;
        var candidate = factionData.Copy();
        var taxes = candidate.MembershipTaxes;
        if (changedClock)
        {
            taxes.ObserveClockChange(clockChange!.Intent.Before, clockChange.After);
            taxes.AppliedClockChange = clockChange;
        }
        else if (jump) taxes.ObserveClockChange(before!.Value, day);
        if (editedMonth)
            foreach (var (id, active) in taxes.Active.ToArray())
                if (active.DaysPerMonth != daysPerMonth) taxes.Enable(id, active.Policy, day, daysPerMonth);
        var factions = candidate.Factions.ToDictionary(f => f.Id);
        for (int i = 0; !prepareOnly && i < 64 && taxes.Boundary(pending) is long boundary && boundary <= day; i++)
            taxes.ProcessBoundary(boundary, factions, pending);
        taxes.LastObservedDay = day;
        taxes.HoursPerDay = hours;
        RequireMembershipTaxSave(SaveAndActivate(candidate));
        return prepareOnly || !(taxes.Boundary(pending) <= day);
    }

    private static void RequireMembershipTaxSave(FactionOperationResult result)
    {
        if (result.RequiresRecovery) throw new RecoveryRequiredException(result.Message);
        if (!result.Succeeded) throw new InvalidOperationException(result.Message);
    }

    private bool MembershipTaxCutoffNeeded(FactionWorldData candidate)
    {
        var taxes = factionData.MembershipTaxes;
        if (!taxes.Tracking && taxes.Issued == 0) return false;
        foreach (var previous in factionData.Factions.Where(f => !f.RemovalPending && (taxes.Active.ContainsKey(f.Id)
            || taxes.Cycles.Any(c => c.FactionId == f.Id && c.IssuanceOrder != null && c.Clearance == null && JournalBillForgiveness?.Invoke(c.Id) == null))))
        {
            var next = candidate.Factions.SingleOrDefault(f => f.Id == previous.Id);
            if (next == null || next.RemovalPending || !previous.MemberUids.ToHashSet().SetEquals(next.MemberUids)
                || !previous.RankData!.MemberRankIds.OrderBy(p => p.Key)
                    .SequenceEqual(next.RankData!.MemberRankIds.OrderBy(p => p.Key))) return true;
        }
        return false;
    }

    internal void EditMembershipTaxes(Action<MembershipTaxData> edit)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Membership tax register unavailable.");
        if (SynchronizeMembershipTaxes?.Invoke() != true) throw new RecoveryRequiredException("Tax cutoffs are awaiting processing.");
        var candidate = factionData.Copy();
        edit(candidate.MembershipTaxes);
        RequireMembershipTaxSave(SaveAndActivate(candidate));
    }

    internal bool MembershipTaxUsesCurrency(string tag)
    {
        if (!IsLoaded) return false;
        var taxes = factionData.MembershipTaxes;
        return taxes.Active.Values.Any(a => a.Policy.Currency == tag) || taxes.Cycles.Any(c => c.Currency == tag &&
            (MembershipTaxData.Open(c) || c.IssuanceOrder != null && c.Clearance == null
            && !(JournalBillFunded != null ? JournalBillSettled(c.Id) : factionData.Economy.TaxPayments.Any(p => p.CycleId == c.Id))));
    }

    internal ParcelTaxCollectionBill[] PayableMembershipTaxes(long day)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Membership tax register unavailable.");
        var paid = factionData.Economy.TaxPayments.Where(p => p.Membership).Select(p => p.CycleId).ToHashSet();
        return factionData.MembershipTaxes.Cycles.Where(c => !(JournalBillFunded != null ? JournalBillSettled(c.Id) : paid.Contains(c.Id))).Select(c => MembershipBill(c, day))
            .OfType<ParcelTaxCollectionBill>().ToArray();
    }

    internal ParcelTaxCollectionBill? CurrentMembershipTaxBill(string id, long day)
    {
        if (!IsLoaded || (JournalBillFunded != null ? JournalBillSettled(id) : factionData.Economy.TaxPayments.Any(p => p.CycleId == id))) return null;
        var cycle = factionData.MembershipTaxes.Cycles.SingleOrDefault(c => c.Id == id);
        return cycle == null ? null : MembershipBill(cycle, day);
    }

    internal void ForgiveMembershipTaxBill(ParcelTaxCollectionBill expected, string actor, string reason)
    {
        if (JournalPendingBills?.Invoke().Contains(expected.CycleId) == true)
            throw new RecoveryRequiredException("Resolve the membership bill's carried payment before clearing it.");
        EditMembershipTaxes(taxes =>
        {
            double day = api.World.Calendar.TotalDays;
            if (CurrentMembershipTaxBill(expected.CycleId, (long)Math.Floor(day)) != expected)
                throw new InvalidOperationException("The membership bill changed. Request a fresh preview.");
            int index = taxes.Cycles.FindIndex(c => c.Id == expected.CycleId);
            taxes.Cycles[index] = taxes.Cycles[index] with { Clearance = new("Forgiven: " + reason, day, actor) };
        });
    }

    private ParcelTaxCollectionBill? MembershipBill(MembershipTaxCycle cycle, long day)
        => cycle.IssuanceOrder is long order && cycle.Clearance == null && cycle.DueDay <= day
            && factionData.Factions.SingleOrDefault(f => f.Id == cycle.FactionId) is { RemovalPending: false } faction
            && FactionRanks.Full(faction, cycle.PlayerUid)
            ? new(cycle.Id, order, "player", cycle.PlayerUid, cycle.FactionId, cycle.Currency, cycle.Amount, true) : null;
}
