using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public sealed record MembershipTaxPolicy(string Currency, long DefaultAmount, Dictionary<string, long> RankAmounts,
    BillingSchedule Schedule)
{
    internal MembershipTaxPolicy Copy() => this with { RankAmounts = new(RankAmounts) };
    internal long ForRank(string id) => RankAmounts.GetValueOrDefault(id, DefaultAmount);
    internal static bool ValidAmount(long amount) => amount is >= 0 and <= CurrencyMath.MaxValue;
}

public sealed record MembershipTaxSchedule(MembershipTaxPolicy Policy, long NextMonth, int DaysPerMonth)
{
    internal long NextCutoff => Policy.Schedule.Cutoff(NextMonth, DaysPerMonth);
}

public sealed record MembershipTaxCycle(string Id, string FactionId, string PlayerUid, string RankId,
    string Currency, long Amount, long OpenedDay, long DueDay, long? IssuanceOrder = null,
    MembershipTaxClosure? Closure = null, MembershipTaxClearance? Clearance = null);

public sealed record MembershipTaxClosure(string Reason, double GameDay);
public sealed record MembershipTaxClearance(string Reason, double GameDay, string Actor);

public sealed partial class MembershipTaxData
{
    public Dictionary<string, MembershipTaxPolicy> Drafts { get; set; } = new();
    public Dictionary<string, MembershipTaxSchedule> Active { get; set; } = new();
    public List<MembershipTaxCycle> Cycles { get; set; } = new();
    public HashSet<string> Reminded { get; set; } = new();
    public long Issued { get; set; }
    public double? ResumeAfter { get; set; }
    public double? LastObservedDay { get; set; }
    public float? HoursPerDay { get; set; }
    public ParcelTaxClockChange? AppliedClockChange { get; set; }

    internal MembershipTaxData Copy() => new()
    {
        Drafts = Drafts.ToDictionary(p => p.Key, p => p.Value.Copy()),
        Active = Active.ToDictionary(p => p.Key, p => p.Value with { Policy = p.Value.Policy.Copy() }),
        Cycles = new(Cycles),
        Reminded = new(Reminded),
        Issued = Issued,
        ResumeAfter = ResumeAfter,
        LastObservedDay = LastObservedDay,
        HoursPerDay = HoursPerDay,
        AppliedClockChange = AppliedClockChange
    };

    internal bool Tracking => Active.Count != 0;
    internal static bool Open(MembershipTaxCycle cycle) => cycle.IssuanceOrder == null && cycle.Closure == null;

    internal void Validate(FactionWorldData world)
    {
        if (Drafts == null || Active == null || Cycles == null || Reminded == null || Issued < 0
            || !ValidDay(ResumeAfter) || !ValidDay(LastObservedDay)
            || (HoursPerDay is float hours && (!float.IsFinite(hours) || hours <= 0)))
            throw new InvalidOperationException("Invalid membership tax register.");
        var factions = world.Factions.ToDictionary(f => f.Id);
        foreach (var (id, draft) in Drafts)
            ValidatePolicy(draft, factions.GetValueOrDefault(id));
        foreach (var (id, active) in Active)
        {
            if (active == null) throw new InvalidOperationException("Missing membership tax schedule.");
            ValidatePolicy(active.Policy, factions.GetValueOrDefault(id));
            active.Policy.Schedule.ValidateCursor(active.NextMonth, active.DaysPerMonth);
        }
        var ids = new HashSet<string>();
        var keys = new HashSet<(string, string, long)>();
        long order = 0;
        foreach (var cycle in Cycles)
        {
            if (cycle == null || !ParcelTaxData.IsId(cycle.Id) || !ids.Add(cycle.Id)
                || !ParcelTaxData.IsId(cycle.FactionId) || !ValidText(cycle.PlayerUid) || !ValidText(cycle.RankId)
                || !keys.Add((cycle.FactionId, cycle.PlayerUid, cycle.OpenedDay)) || !CurrencyCatalogue.IsId(cycle.Currency)
                || !MembershipTaxPolicy.ValidAmount(cycle.Amount) || cycle.OpenedDay < 0 || cycle.DueDay <= cycle.OpenedDay
                || cycle.IssuanceOrder != null && (cycle.Closure != null || cycle.Amount == 0)
                || cycle.Closure is { } closed && (!ValidText(closed.Reason) || !ValidDay(closed.GameDay))
                || cycle.Clearance is { } clear && (cycle.IssuanceOrder == null || !ValidText(clear.Reason)
                    || !ValidText(clear.Actor) || !ValidDay(clear.GameDay)))
                throw new InvalidOperationException("Invalid membership tax cycle.");
        }
        foreach (long issued in Cycles.Select(c => c.IssuanceOrder).OfType<long>().Order())
            if (issued != ++order) throw new InvalidOperationException("Invalid membership tax issuance order.");
        if (order != Issued || !Reminded.IsSubsetOf(ids) || world.Economy.MembershipTaxCollectionThroughOrder > Issued)
            throw new InvalidOperationException("Invalid membership tax cursor or reminder evidence.");
        var byId = Cycles.ToDictionary(c => c.Id);
        foreach (var payment in world.Economy.TaxPayments.Where(p => p.Membership))
            if (!byId.TryGetValue(payment.CycleId, out var bill) || bill.IssuanceOrder == null || bill.Clearance != null
                || bill.FactionId != payment.CreditorId || bill.Currency != payment.Currency || bill.Amount != payment.Amount
                || payment.InventoryPayerUid != null && payment.InventoryPayerUid != bill.PlayerUid)
                throw new InvalidOperationException("Membership tax funding disagrees with the issued bill.");
    }

    private static void ValidatePolicy(MembershipTaxPolicy policy, FactionRecord? faction)
    {
        if (policy == null || faction?.RankData == null || !CurrencyCatalogue.IsId(policy.Currency)
            || !MembershipTaxPolicy.ValidAmount(policy.DefaultAmount) || policy.Schedule == null || policy.RankAmounts == null
            || policy.RankAmounts.Any(p => !MembershipTaxPolicy.ValidAmount(p.Value)
                || !faction.RankData.Ranks.Any(r => r.Id == p.Key && r.Kind != FactionRankKind.Initiate)))
            throw new InvalidOperationException("Invalid membership tax policy or rank override.");
        policy.Schedule.Validate();
    }

    private static bool ValidText(string s) => !string.IsNullOrWhiteSpace(s) && !s.Any(char.IsControl);
    private static bool ValidDay(double? day) => day == null || double.IsFinite(day.Value) && day.Value >= 0;
}
