using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace FactionFramework;

public sealed record InfluenceUpkeepPolicy(string Currency, long Amount, ParcelTaxSchedule Schedule)
{
    internal void Validate()
    {
        if (!CurrencyCatalogue.IsId(Currency) || Amount is < 1 or > CurrencyMath.MaxValue || Schedule == null)
            throw new InvalidOperationException("SoI upkeep needs a currency tag, a positive fee and a schedule.");
        Schedule.Validate();
    }
}

public sealed record InfluenceUpkeepSchedule(InfluenceUpkeepPolicy Policy, long NextMonth, int DaysPerMonth)
{
    internal long Cutoff => Policy.Schedule.Cutoff(NextMonth, DaysPerMonth);
}

public sealed record InfluenceUpkeepCycle(string Id, string FactionId, string InfluenceId, string Name, long FoundedSequence,
    string Currency, long Amount, long OpenDay, long DueDay, bool Issued = false, string? Closure = null, double? ClosedDay = null);

public sealed class InfluenceUpkeepData
{
    public Dictionary<string, InfluenceUpkeepSchedule> Schedules { get; set; } = new();
    public List<InfluenceUpkeepCycle> Cycles { get; set; } = new();
    public double? ResumeAfter { get; set; }
    public float? HoursPerDay { get; set; }
    public ParcelTaxClockChange? AppliedClockChange { get; set; }
    internal static bool Open(InfluenceUpkeepCycle c) => !c.Issued && c.Closure == null;

    internal void Close(int index, string reason, double day) => Cycles[index] = Cycles[index] with { Closure = reason, ClosedDay = day };

    internal void ObserveRecords(InfluenceWorldData world, EconomyWorldData economy, double day)
    {
        if (Cycles.Count == 0) return;
        var records = world.Records.ToDictionary(r => r.Id);
        var funded = economy.TaxPayments.Where(p => p.Upkeep).Select(p => p.CycleId).ToHashSet();
        for (int i = 0; i < Cycles.Count; i++)
        {
            var c = Cycles[i];
            if (c.Closure != null || funded.Contains(c.Id)) continue;
            if (!records.TryGetValue(c.InfluenceId, out var record))
                Close(i, c.Issued ? "Waived on SoI deletion" : "SoI deleted", day);
            else if (Open(c) && !record.Active) Close(i, "SoI disabled", day);
        }
    }

    internal void Validate(InfluenceWorldData world, EconomyWorldData economy)
    {
        if (Schedules == null || Cycles == null || ResumeAfter is double resume && (!double.IsFinite(resume) || resume < 0)
            || HoursPerDay is float hours && (!float.IsFinite(hours) || hours <= 0))
            throw new InvalidOperationException("Invalid SoI upkeep register.");
        foreach (var (type, schedule) in Schedules)
        {
            if (string.IsNullOrWhiteSpace(type) || schedule?.Policy == null) throw new InvalidOperationException("Invalid SoI upkeep schedule.");
            schedule.Policy.Validate();
            _ = schedule.Cutoff;
        }
        if (Cycles.Count == 0 && !economy.TaxPayments.Any(p => p.Upkeep)) return;
        var foundations = world.Operations.Where(o => o.Kind == "found").ToDictionary(o => o.InfluenceId!);
        var ids = new Dictionary<string, InfluenceUpkeepCycle>();
        var openings = new HashSet<(string, long)>();
        foreach (var cycle in Cycles)
        {
            if (cycle == null || !ParcelTaxData.IsId(cycle.Id) || !ids.TryAdd(cycle.Id, cycle)
                || !foundations.TryGetValue(cycle.InfluenceId, out var foundation) || cycle.FactionId != foundation.FactionId
                || !openings.Add((cycle.InfluenceId, cycle.OpenDay)) || cycle.OpenDay < 0 || cycle.DueDay <= cycle.OpenDay
                || cycle.Amount is < 1 or > CurrencyMath.MaxValue || !CurrencyCatalogue.IsId(cycle.Currency)
                || cycle.FoundedSequence < 1 || string.IsNullOrWhiteSpace(cycle.Name)
                || (cycle.Closure == null) != (cycle.ClosedDay == null)
                || cycle.ClosedDay is double closed && (!double.IsFinite(closed) || closed < 0))
                throw new InvalidOperationException("Invalid SoI upkeep cycle.");
        }
        foreach (var payment in economy.TaxPayments.Where(p => p.Upkeep))
            if (!ids.TryGetValue(payment.CycleId, out var cycle) || !cycle.Issued || cycle.Closure != null
                || cycle.Amount != payment.Amount || cycle.Currency != payment.Currency)
                throw new InvalidOperationException("SoI upkeep payment differs from its bill.");
    }
}

public sealed partial class FactionService
{
    internal const string TaxSuspension = "unpaid faction taxes";
    internal const string UpkeepSuspension = "unpaid SoI upkeep";
    internal bool HasInfluence => IsLoaded && factionData.Influence.Records.Count != 0;
    internal int InfluenceUpkeepIssued => IsLoaded ? factionData.Influence.Upkeep.Cycles.Count(c => c.Issued) : 0;
    internal object? UpkeepChargeVersion => IsLoaded ? factionData.Influence.Upkeep : null;
    internal long? NextUpkeepCutoff() => !TracksInfluenceUpkeep ? null
        : NextBoundary(factionData.Influence.Upkeep, factionData.Factions.Where(f => !f.RemovalPending).ToDictionary(f => f.Id));
    internal bool TracksInfluenceUpkeep => IsLoaded && (factionData.Influence.Upkeep.Schedules.Count != 0
        || HasInfluence && types.HasInfluenceUpkeep);
    internal object InfluenceFinanceVersion => factionData;
    internal object InfluenceFinanceConfiguration => types.CurrentConfiguration;

    internal bool ProcessInfluenceUpkeep(double day, int daysPerMonth, float hoursPerDay, double? jumpBefore, ParcelTaxClockChange? clockChange, bool prepareOnly = false)
    {
        if (!TracksInfluenceUpkeep) return true;
        var current = factionData.Influence.Upkeep;
        if (current.Schedules.Count != 0 && current.HoursPerDay is float hours && hours != hoursPerDay)
            throw new RecoveryRequiredException("Restore the prior calendar day length before processing SoI upkeep.");
        var policies = types.InfluenceUpkeepPolicies();
        bool edited = current.Schedules.Count != policies.Count || policies.Any(p =>
            !current.Schedules.TryGetValue(p.Key, out var s) || s.Policy != p.Value || s.DaysPerMonth != daysPerMonth);
        bool clockEdited = clockChange != null && current.AppliedClockChange != clockChange;
        if (!edited && !clockEdited && jumpBefore == null && (prepareOnly || !(NextBoundary(current) <= day))) return true;
        var candidate = factionData.Copy();
        var upkeep = candidate.Influence.Upkeep;
        upkeep.HoursPerDay = hoursPerDay;
        var factions = candidate.Factions.Where(f => !f.RemovalPending).ToDictionary(f => f.Id);
        if (clockEdited || jumpBefore != null)
        {
            double before = clockEdited ? clockChange!.Intent.Before : jumpBefore!.Value;
            double after = clockEdited ? clockChange!.After : day;
            if (after < before || NextBoundary(upkeep) <= after && after > before)
            {
                upkeep.ResumeAfter = Math.Max(upkeep.ResumeAfter ?? 0, Math.Max(before, after));
                for (int i = 0; i < upkeep.Cycles.Count; i++)
                    if (InfluenceUpkeepData.Open(upkeep.Cycles[i]) && (after < before || upkeep.Cycles[i].DueDay <= after))
                        upkeep.Close(i, "Calendar changed", after);
                foreach (var (id, schedule) in upkeep.Schedules.ToArray())
                {
                    if (schedule.Cutoff > upkeep.ResumeAfter) continue;
                    var cadence = schedule.Policy.Schedule;
                    long first = cadence.Anchor(upkeep.ResumeAfter.Value, schedule.DaysPerMonth);
                    long intervals = (first - schedule.NextMonth - 1) / cadence.Months + 1;
                    upkeep.Schedules[id] = schedule with { NextMonth = checked(schedule.NextMonth + intervals * cadence.Months) };
                }
            }
            upkeep.AppliedClockChange = clockChange;
        }

        // Previously opened cycles retain their due dates even when the type's schedule changes.
        foreach (string removed in upkeep.Schedules.Keys.Except(policies.Keys).ToArray())
            upkeep.Schedules.Remove(removed);
        for (int i = 0; i < upkeep.Cycles.Count; i++)
        {
            var c = upkeep.Cycles[i];
            if (InfluenceUpkeepData.Open(c) && factions.TryGetValue(c.FactionId, out var faction) && !policies.ContainsKey(faction.TypeId))
                upkeep.Close(i, "Upkeep policy disabled", day);
        }
        foreach (var (type, policy) in policies)
        {
            if (upkeep.Schedules.TryGetValue(type, out var saved) && saved.DaysPerMonth == daysPerMonth
                && saved.Policy.Schedule == policy.Schedule)
                upkeep.Schedules[type] = saved with { Policy = policy };
            else
            {
                double earliest = Math.Max(day, upkeep.ResumeAfter ?? 0);
                upkeep.Schedules[type] = new(policy, policy.Schedule.Anchor(earliest, daysPerMonth), daysPerMonth);
            }
        }

        for (int processed = 0; !prepareOnly && processed < 64 && NextBoundary(upkeep, factions) is long boundary && boundary <= day; processed++)
        {
            for (int i = 0; i < upkeep.Cycles.Count; i++)
                if (InfluenceUpkeepData.Open(upkeep.Cycles[i]) && upkeep.Cycles[i].DueDay == boundary
                    && factions.ContainsKey(upkeep.Cycles[i].FactionId))
                    upkeep.Cycles[i] = upkeep.Cycles[i] with { Issued = true };
            var open = upkeep.Cycles.Where(InfluenceUpkeepData.Open).Select(c => c.InfluenceId).ToHashSet();
            foreach (var (type, schedule) in upkeep.Schedules.Where(p => p.Value.Cutoff == boundary).ToArray())
            {
                var next = schedule with { NextMonth = checked(schedule.NextMonth + schedule.Policy.Schedule.Months) };
                upkeep.Schedules[type] = next;
                if (boundary <= upkeep.ResumeAfter) continue;
                foreach (var record in candidate.Influence.Records.Where(r => r.Active && r.FoundedGameDays < boundary
                    && !open.Contains(r.Id) && factions.GetValueOrDefault(r.FactionId)?.TypeId == type))
                    upkeep.Cycles.Add(new(Guid.NewGuid().ToString("N"), record.FactionId, record.Id, record.Name,
                        record.FoundedSequence, next.Policy.Currency, next.Policy.Amount, boundary, next.Cutoff));
            }
        }
        SaveInfluenceFinance(candidate);
        return prepareOnly || !(NextBoundary(upkeep, factions) <= day);
    }

    private static long? NextBoundary(InfluenceUpkeepData data, Dictionary<string, FactionRecord>? factions = null)
        => data.Schedules.Values.Select(p => (long?)p.Cutoff)
            .Concat(data.Cycles.Where(c => InfluenceUpkeepData.Open(c) && (factions == null || factions.ContainsKey(c.FactionId)))
                .Select(c => (long?)c.DueDay)).Min();

    internal InfluenceUpkeepCycle[] OutstandingUpkeep(string? faction = null)
    {
        var funded = factionData.Economy.TaxPayments.Where(p => p.Upkeep).Select(p => p.CycleId).ToHashSet();
        return factionData.Influence.Upkeep.Cycles.Where(c => c.Issued && c.Closure == null && !funded.Contains(c.Id)
            && (faction == null || c.FactionId == faction)).OrderBy(c => c.DueDay).ThenBy(c => c.FoundedSequence).ToArray();
    }

    internal bool UpkeepUsesCurrency(string tag) => IsLoaded && (factionData.Influence.Upkeep.Cycles.Any(c =>
        InfluenceUpkeepData.Open(c) && c.Currency == tag) || OutstandingUpkeep().Any(c => c.Currency == tag));
    internal bool WasTaxSuspended(string factionId) => factionData.Influence.Records.Any(r =>
        r.FactionId == factionId && r.StateReason == TaxSuspension);

    internal void ApplyInfluenceFinancialState(IReadOnlyList<ParcelTaxCollectionBill> taxes, double day)
    {
        if (!HasInfluence) return;
        var candidate = factionData.Copy();
        var model = new FactionMembershipModel(candidate.Factions, types.GetTypes());
        var upkeep = OutstandingUpkeep().Where(b => b.DueDay <= day).ToLookup(b => b.InfluenceId);
        var changes = new List<(FactionRecord Faction, string Notice)>();
        foreach (var group in candidate.Influence.Records.GroupBy(r => r.FactionId))
        {
            var faction = candidate.Factions.Single(f => f.Id == group.Key);
            if (faction.RemovalPending || faction.OwnershipTransition != null || faction.MembershipRecovery != null
                || candidate.Economy.Ledgers.Any(l => l.OwnerKind == "faction" && l.OwnerId == faction.Id && l.Dissolution != null)) continue;
            var taxBills = taxes.Where(t => t.PayerId == faction.Id).Select(t => t.CycleId).ToArray();
            int active = group.Count(r => r.Active);
            int members = model.Beneficiaries(faction.Id).Count;
            var settings = types.TryGetType(faction.TypeId, out var definition)
                ? definition.Influence ?? InfluenceSettings.Defaults(faction.TypeId) : InfluenceSettings.Defaults(faction.TypeId);
            var notices = new List<string>();
            foreach (var record in group.OrderBy(r => r.FoundedSequence))
            {
                bool suspended = record.StateReason is TaxSuspension or UpkeepSuspension;
                if (!record.Active && !suspended) continue;
                string? reason = taxBills.Length != 0 ? TaxSuspension : upkeep[record.Id].Any() ? UpkeepSuspension : null;
                if (reason == null && (!suspended || InfluenceMaintenanceRules.RequiredMembers(settings, active + 1) > members)) continue;
                if (reason != null && !record.Active && record.StateReason == reason) continue;
                record.Active = reason == null;
                active += record.Active ? 1 : suspended ? 0 : -1;
                record.StateReason = reason ?? "financial suspension resolved";
                var ids = (reason == TaxSuspension ? taxBills : upkeep[record.Id].Select(b => b.Id)).ToArray();
                notices.Add(record.Name + (record.Active ? " reactivated" : $" suspended | {reason} | Bills {string.Join(", ", ids)}"));
                candidate.Influence.Operations.Add(new()
                {
                    Id = Guid.NewGuid().ToString("N"), Kind = "financial-state", FactionId = faction.Id, InfluenceId = record.Id,
                    Actor = "server", Utc = DateTimeOffset.UtcNow, GameDays = day,
                    Details = JsonSerializer.Serialize(new { record.Active, record.StateReason, Bills = ids })
                });
            }
            if (notices.Count != 0) changes.Add((faction, string.Join("\n", notices)));
        }
        if (changes.Count == 0) return;
        SaveInfluenceFinance(candidate, day);
        foreach (var (faction, notice) in changes)
            if (api.World.PlayerByUid(faction.LeaderUid) is Vintagestory.API.Server.IServerPlayer leader)
                leader.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(notice), EnumChatType.Notification);
    }

    private void SaveInfluenceFinance(FactionWorldData candidate, double? effectiveDay = null)
    {
        candidate.Influence.Revision = checked(candidate.Influence.Revision + 1);
        var saved = CommitInfluence(candidate, effectiveDay);
        if (saved.RequiresRecovery) throw new RecoveryRequiredException(saved.Message);
        if (!saved.Succeeded) throw new InvalidOperationException(saved.Message);
    }
}

public sealed partial class EconomyService
{
    internal ParcelTaxCollectionBill[] OutstandingFactionTaxes(ParcelService parcels, long day, string? faction = null)
        => parcels.TaxIssuanceCount == 0 ? [] : parcels.PayableTaxes(day,
            Data().TaxPayments.Where(p => p.IsParcelCharge).ToArray(), includePendingCreditors: true)
            .Where(b => b.PayerKind == "faction" && (faction == null || b.PayerId == faction)).ToArray();

    internal void ProcessInfluenceFinance(ParcelService parcels, long day, bool collectUpkeep, double? effectiveDay = null)
    {
        var taxes = OutstandingFactionTaxes(parcels, day);
        var blocked = taxes.Select(t => t.PayerId).ToHashSet();
        if (collectUpkeep || factions.OutstandingUpkeep().Any(f => !blocked.Contains(f.FactionId) && factions.WasTaxSuspended(f.FactionId)))
        {
            var attempts = new List<(string Cycle, string Creditor, TaxRetryOutcome Outcome)>();
            foreach (var fee in factions.OutstandingUpkeep().Where(b => b.DueDay <= day))
            {
                if (blocked.Contains(fee.FactionId) || factions.ParcelOwnerRecord(fee.FactionId) is not { RemovalPending: false }) continue;
                if (TryFundTax(UpkeepBill(fee)) is TaxRetryOutcome outcome)
                {
                    blocked.Add(fee.FactionId);
                    attempts.Add((fee.Id, "server", outcome));
                }
            }
            if (attempts.Count > 0)
            {
                var candidate = Data();
                candidate.RecordTaxRetries(attempts, day);
                Require(Commit(candidate, "upkeep-collection-checked", "server", [], $"In-game day {day}."));
            }
        }
        factions.ApplyInfluenceFinancialState(taxes, effectiveDay ?? api.World.Calendar.TotalDays);
    }

    internal static ParcelTaxCollectionBill UpkeepBill(InfluenceUpkeepCycle fee)
        => new(fee.Id, fee.FoundedSequence, "faction", fee.FactionId, "server", fee.Currency, fee.Amount, Upkeep: true);
}
