using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FactionFramework;

public sealed record ParcelTaxTerms(
    [property: JsonRequired] string Currency,
    [property: JsonRequired] long Fixed,
    [property: JsonRequired] decimal PerBlock)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Currency) || Currency.Any(char.IsControl)
            || Fixed < 0 || Fixed > CurrencyMath.MaxValue || PerBlock < 0 || PerBlock > CurrencyMath.MaxValue
            || decimal.Round(PerBlock, 2) != PerBlock)
            throw new InvalidOperationException("Specify a currency and nonnegative rates. The per-block rate supports increments of 0.01 base units.");
    }

    public long Assess(long area)
    {
        Validate();
        if (area < 0) throw new InvalidOperationException("Taxable area cannot be negative.");
        decimal amount = decimal.Round(checked(Fixed + PerBlock * area), 0, MidpointRounding.AwayFromZero);
        if (amount > CurrencyMath.MaxValue) throw new InvalidOperationException("Tax exceeds the supported currency amount.");
        return (long)amount;
    }
}

// Day zero denotes the last day of the month. Other values are one-based.
public sealed record ParcelTaxSchedule([property: JsonRequired] int Months, [property: JsonRequired] int Day)
{
    public void Validate()
    {
        if (Months < 1 || Day < 0) throw new InvalidOperationException("Use a positive number of months and first, last, or a positive day number.");
    }

    public long Cutoff(long month, int daysPerMonth)
    {
        Validate();
        if (month < 0 || daysPerMonth < 1) throw new InvalidOperationException("Invalid billing calendar.");
        int day = Day == 0 ? daysPerMonth : Math.Min(Day, daysPerMonth);
        return checked(month * daysPerMonth + day - 1);
    }

    public long Anchor(double effectiveAt, int daysPerMonth)
    {
        if (!double.IsFinite(effectiveAt) || effectiveAt < 0 || daysPerMonth < 1)
            throw new InvalidOperationException("Invalid billing calendar time.");
        long month = checked((long)Math.Floor(effectiveAt / daysPerMonth));
        return Cutoff(month, daysPerMonth) > effectiveAt ? month : checked(month + 1);
    }
}

public sealed record ParcelTaxPolicy(
    [property: JsonRequired] ParcelTaxTerms Terms,
    [property: JsonRequired] ParcelTaxSchedule Schedule,
    [property: JsonRequired] string ConfiguredBy,
    [property: JsonRequired] double ConfiguredAt)
{
    public void Validate()
    {
        if (Terms == null || Schedule == null || string.IsNullOrWhiteSpace(ConfiguredBy)
            || !double.IsFinite(ConfiguredAt) || ConfiguredAt < 0)
            throw new InvalidOperationException("Invalid saved tax policy.");
        Terms.Validate();
        Schedule.Validate();
    }
}

public sealed record ParcelTaxCycle(
    [property: JsonRequired] string Id,
    [property: JsonRequired] string ParcelId,
    [property: JsonRequired] string CreditorId,
    [property: JsonRequired] long OpenedDay,
    [property: JsonRequired] long DueDay,
    [property: JsonRequired] ParcelTaxTerms Terms,
    [property: JsonRequired] List<TerritoryRectangle> Footprint)
{
    public ParcelTaxOpeningEvidence? OpeningEvidence { get; init; }
    public ParcelTaxCarry? Carry { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ParcelTaxActivePolicy? ScheduledPolicy { get; init; }
    [JsonIgnore] public long Area => TerritoryGeometry.Area(Footprint);
    [JsonIgnore] public long Amount => AssessRemaining(Area);

    internal decimal? RemainingAssignedShare(long area)
        => Carry?.AssignedShare is decimal amount ? Math.Max(0, amount - (Area - area) * Terms.PerBlock) : null;

    internal long AssessRemaining(long area) => RemainingAssignedShare(area) is decimal amount
        ? (long)decimal.Round(amount, 0, MidpointRounding.AwayFromZero) : Terms.Assess(area);

    internal static ParcelTaxCycle Open(ParcelRecord parcel, string creditorId, ParcelTaxTerms terms, long openedDay, long dueDay)
    {
        if (parcel.IsDraft || parcel.OwnerKind == "unowned" || parcel.OwnerKind == "faction" && parcel.OwnerId == creditorId)
            throw new InvalidOperationException("This parcel is exempt or has no liable owner.");
        var cycle = new ParcelTaxCycle(Guid.NewGuid().ToString("N"), parcel.Id, creditorId, openedDay, dueDay,
            terms, TerritoryGeometry.Union(parcel.Subplots.Select(TerritoryRectangle.From)));
        cycle.Validate();
        return cycle;
    }

    internal void Validate()
    {
        if (!ParcelTaxData.IsId(Id) || !ParcelTaxData.IsId(ParcelId) || !ParcelTaxData.IsPolicyOwner(CreditorId)
            || OpenedDay < 0 || DueDay <= OpenedDay || Terms == null || Footprint == null || Carry == null && Footprint.Count == 0
            || !Footprint.SequenceEqual(TerritoryGeometry.Union(Footprint)))
            throw new InvalidOperationException("Invalid saved parcel tax cycle.");
        Terms.Validate();
        if (ScheduledPolicy is { } scheduled && (scheduled.Policy.Terms != Terms || scheduled.NextCutoff != OpenedDay
            || scheduled.Policy.Schedule.Cutoff(checked(scheduled.NextMonth + scheduled.Policy.Schedule.Months), scheduled.DaysPerMonth) != DueDay))
            throw new InvalidOperationException("Tax cycle does not match its saved schedule.");
        if (Carry != null && (!ParcelTaxData.IsId(Carry.SourceCycleId) || !ParcelTaxData.IsId(Carry.OperationId)
            || !double.IsFinite(Carry.GameDay) || Carry.GameDay < OpenedDay || Carry.GameDay >= DueDay
            || Carry.AssignedShare is < 0 or > CurrencyMath.MaxValue || OpeningEvidence == null))
            throw new InvalidOperationException("Invalid tax cycle carry evidence.");
        _ = Amount;
        OpeningEvidence?.Validate(this);
    }
}

public sealed record ParcelTaxObligation(
    [property: JsonRequired] string CycleId,
    [property: JsonRequired] long IssuanceOrder,
    [property: JsonRequired] long Amount)
{
    public int ReleaseAdjustmentsAtIssuance { get; init; }
    public ParcelTaxLiableOwner? OwnerAtIssue { get; init; }
}

public sealed record ParcelTaxLiableOwner(string Kind, string Id);

public sealed partial class ParcelTaxData
{
    [JsonRequired] public int SchemaVersion { get; set; } = 1;
    [JsonRequired] public long Revision { get; set; }
    [JsonRequired] public Dictionary<string, ParcelTaxPolicy> Policies { get; set; } = new();
    [JsonRequired] public List<ParcelTaxCycle> Cycles { get; set; } = new();
    [JsonRequired] public List<ParcelTaxObligation> Obligations { get; set; } = new();
    [JsonRequired] public List<string> ZeroChargeCycles { get; set; } = new();

    internal static bool IsId(string? value) => Guid.TryParseExact(value, "N", out _);
    internal const string MaintenanceCreditor = "server";
    internal static bool IsPolicyOwner(string id) => id == MaintenanceCreditor || IsId(id);
    internal static string ChargeLabel(string originalCreditor) => originalCreditor == MaintenanceCreditor
        ? "Global maintenance" : "Territorial tax";

    // The caller must verify continuous eligibility before issuing a completed cycle.
    internal ParcelTaxObligation? Issue(string cycleId, double gameDay, ParcelTaxLiableOwner? liableOwner = null)
    {
        var cycle = Cycles.Single(c => c.Id == cycleId);
        if (!double.IsFinite(gameDay) || gameDay < 0)
            throw new InvalidOperationException("Invalid billing time.");
        var existing = Obligations.SingleOrDefault(o => o.CycleId == cycleId);
        if (existing != null || ZeroChargeCycles.Contains(cycleId)) return existing;
        RequireResolvedClock();
        if (gameDay < cycle.DueDay)
            throw new InvalidOperationException("The billing cycle has not reached its cutoff.");
        if (ClosedCycles.Any(closed => closed.CycleId == cycleId))
            throw new InvalidOperationException("This tax cycle ended without a bill.");
        var adjustments = AdjustmentsFor(cycleId).ToArray();
        long amount = adjustments.LastOrDefault()?.After ?? cycle.Amount;
        if (amount == 0)
        {
            ZeroChargeCycles.Add(cycleId);
            return null;
        }
        var obligation = new ParcelTaxObligation(cycleId, checked((long)Obligations.Count + 1), amount)
        {
            ReleaseAdjustmentsAtIssuance = adjustments.Length,
            OwnerAtIssue = liableOwner
        };
        Obligations.Add(obligation);
        return obligation;
    }

    internal void Validate()
    {
        if (SchemaVersion != 1 || Revision < 0 || Policies == null || Cycles == null || Obligations == null
            || ZeroChargeCycles == null || ClosedCycles == null || Releases == null || Transfers == null
            || ResumeAfter is double cutoff && (!double.IsFinite(cutoff) || cutoff < 0))
            throw new InvalidOperationException("Invalid parcel tax register.");
        ValidateClockEvidence();
        ValidateActiveSchedules();
        ValidateNotebooks();
        foreach (var policy in Policies)
        {
            if (!IsPolicyOwner(policy.Key) || policy.Value == null) throw new InvalidOperationException("Invalid tax policy owner.");
            policy.Value.Validate();
        }
        var cycles = new Dictionary<string, ParcelTaxCycle>();
        var starts = new HashSet<(string, string, long)>();
        foreach (var cycle in Cycles)
        {
            if (cycle == null) throw new InvalidOperationException("Missing saved tax cycle.");
            cycle.Validate();
            if (!cycles.TryAdd(cycle.Id, cycle) || cycle.Carry == null && !starts.Add((cycle.ParcelId, cycle.CreditorId, cycle.OpenedDay)))
                throw new InvalidOperationException("Duplicate tax cycle.");
        }
        var processed = new HashSet<string>();
        foreach (var closure in ClosedCycles)
            if (closure == null || !IsId(closure.CycleId) || !cycles.ContainsKey(closure.CycleId) || !processed.Add(closure.CycleId)
                || !Enum.IsDefined(closure.Reason) || !double.IsFinite(closure.RecordedDay) || closure.RecordedDay < 0)
                throw new InvalidOperationException("Invalid or conflicting tax cycle closure.");
        ValidateReleases(cycles);
        ValidateReminders(cycles);
        ValidateCarriedCycles(cycles);
        for (int index = 0; index < Obligations.Count; index++)
        {
            var obligation = Obligations[index];
            if (obligation == null || !IsId(obligation.CycleId) || !processed.Add(obligation.CycleId)
                || !cycles.TryGetValue(obligation.CycleId, out var cycle)
                || obligation.IssuanceOrder != (long)index + 1 || obligation.Amount <= 0)
                throw new InvalidOperationException("Invalid or duplicate tax obligation.");
            var adjustments = AdjustmentsFor(cycle.Id).ToArray();
            if (obligation.OwnerAtIssue is { } liable)
            {
                ParcelWorldData.ValidateOwner(liable.Kind, liable.Id);
                if (liable.Kind == "unowned" || liable.Kind == "faction" && liable.Id == cycle.CreditorId)
                    throw new InvalidOperationException("Invalid liable owner at issuance.");
            }
            int count = obligation.ReleaseAdjustmentsAtIssuance;
            if (count < 0 || count > adjustments.Length
                || obligation.Amount != (count == 0 ? cycle.Amount : adjustments[count - 1].After))
                throw new InvalidOperationException("The issued tax amount does not match its recorded assessment.");
        }
        foreach (var cycleId in ZeroChargeCycles)
            if (!IsId(cycleId) || !processed.Add(cycleId) || !cycles.TryGetValue(cycleId, out var cycle)
                || (AdjustmentsFor(cycleId).LastOrDefault()?.After ?? cycle.Amount) != 0)
                throw new InvalidOperationException("Invalid or duplicate zero-charge period evidence.");
        ValidateTransfers(cycles);
        ValidateForgiveness();
    }
}
