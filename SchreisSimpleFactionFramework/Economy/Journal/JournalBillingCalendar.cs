using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Serialization;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalBillingCalendarState(TaxCutoffProgress? Cutoff, string? RunId, BillingProgress? Run,
    long ThroughSequence, long? LastCollectionDay, long ParcelIssuance, long MembershipIssuance)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? DeferredHeld { get; init; }
    internal static JournalBillingCalendarState Empty => new(null, null, null, 0, null, 0, 0);

    internal void Validate(long sequence)
    {
        Require(ThroughSequence >= 0 && ThroughSequence <= sequence && LastCollectionDay is null or >= 0
            && ParcelIssuance >= 0 && MembershipIssuance >= 0 && (Run == null) == (RunId == null)
            && (Run != null || ThroughSequence == 0), "Invalid journal billing continuation.");
        if (Cutoff is { } cutoff)
            Require(cutoff.Day >= 0 && double.IsFinite(cutoff.Through) && cutoff.Day <= cutoff.Through
                && (Run == null || Run.Day == cutoff.Day), "Billing continuation disagrees with the cutoff.");
        if (RunId != null) Id(RunId);
        Run?.Validate();
        if (DeferredHeld != null)
        {
            Require(Run == null && Cutoff != null && DeferredHeld.Length != 0 && DeferredHeld.Distinct(StringComparer.Ordinal).Count() == DeferredHeld.Length,
                "Invalid held deliveries for a cutoff awaiting assessment.");
            foreach (string id in DeferredHeld) Id(id);
        }
    }
}

// The live calendar and domain rules provide assessments. Only the replacement
// journal writes money and its cursor, even while several batches run unsaved.
internal sealed class JournalBillingCalendar : IParcelBillingBackend
{
    private readonly JournalCoordinator bank;
    private readonly JournalRecurringCharges charges;
    private readonly JournalBillingBatch batches;
    private readonly JournalBillingDomain domain;
    private readonly System.Func<long, bool> published;
    private readonly Action ensureWritable;
    private JournalBillingCalendarState state;
    private long notBefore;

    internal JournalBillingCalendar(JournalCoordinator bank, JournalRecurringCharges charges, JournalBillingBatch batches,
        JournalBillingDomain domain, System.Func<long, bool> published, Action ensureWritable)
    {
        this.bank = bank; this.charges = charges; this.batches = batches; this.domain = domain;
        this.published = published; this.ensureWritable = ensureWritable;
        state = bank.ReadBillingCalendar() ?? JournalBillingCalendarState.Empty;
    }

    public BillingProgress? PendingBilling => state.Run;
    public TaxCutoffProgress? PendingCutoff => state.Cutoff;
    public bool BillingMayAdvance => state.Cutoff?.Paused != true && state.Run?.Paused != true && Stopwatch.GetTimestamp() >= notBefore;
    public bool HasQueuedDelivery => state.DeferredHeld != null;
    public long FinancialRevision => charges.FinancialSequence;
    internal long? CutoffPublicationSequence { get; private set; }

    public void SaveTaxCutoff(TaxCutoffProgress? cutoff)
    {
        if (state.Cutoff == cutoff) return;
        if (state.Cutoff is { } previous && cutoff != null && previous.Day == cutoff.Day && previous.Paused == cutoff.Paused
            && Math.Floor(previous.Through) == Math.Floor(cutoff.Through)) return;
        if (cutoff?.Day != state.Cutoff?.Day) CutoffPublicationSequence = null;
        Save(state with { Cutoff = cutoff });
    }

    public bool ProcessTaxCollections(ParcelService parcels, long day, bool forceFactionTax, double effectiveDay)
    {
        CheckParcels(parcels);
        if (!BillingMayAdvance) return false;
        if (state.Run == null)
        {
            var next = Prepare(day, forceFactionTax, effectiveDay);
            if (next == null) return true;
            Save(state with { RunId = Guid.NewGuid().ToString("N"), Run = next, DeferredHeld = null });
        }
        var run = state.Run!;
        Require(run.Day == day, "Finish the saved billing cutoff before processing another day.");
        if (run.Phase == BillingPhase.FinancialState) return true;
        try
        {
            var next = batches.Advance(state.RunId!, run, domain.Pacing.BillingBatchAttempts, DateTimeOffset.UtcNow, domain.UnpaidFactionDebtors);
            Save(state with { Run = next.Progress, ThroughSequence = Math.Max(state.ThroughSequence, next.ThroughSequence) });
            return next.Progress.Phase == BillingPhase.FinancialState;
        }
        finally { LimitRate(); }
    }

    public bool SynchronizeTaxCharges(ParcelService parcels, long day)
    {
        CheckParcels(parcels);
        if (!BillingMayAdvance) return false;
        int budget = domain.Pacing.BillingBatchAttempts;
        int writes = 0;
        try
        {
            foreach (string id in domain.IssuedBills(day))
            {
                if (!charges.NeedsSynchronization(id)) continue;
                if (writes == budget) return false;
                writes++;
                charges.Synchronize(id, DateTimeOffset.UtcNow);
            }
            return true;
        }
        finally { if (writes > 0) LimitRate(); }
    }

    public bool FinishBilling(ParcelService parcels, double effectiveDay)
    {
        CheckParcels(parcels);
        var run = state.Run;
        Require(run == null || run.Phase == BillingPhase.FinancialState, "Billing collection is unfinished.");
        long through = Math.Max(state.ThroughSequence, charges.FinancialSequence);
        if (through != 0 && !published(through))
        {
            if (state.Cutoff != null) CutoffPublicationSequence = through;
            return false;
        }
        CutoffPublicationSequence = null;
        long day = run?.Day ?? (long)Math.Floor(effectiveDay);
        domain.ApplyFinancialState(day, run?.EffectiveDay ?? effectiveDay);
        if (run != null)
        {
            var next = state with { Run = null, RunId = null, ThroughSequence = 0 };
            if (!run.DeliveryOnly)
                next = next with
                {
                    LastCollectionDay = Math.Max(day, state.LastCollectionDay ?? day),
                    ParcelIssuance = Math.Max(state.ParcelIssuance, run.ParcelIssuance),
                    MembershipIssuance = Math.Max(state.MembershipIssuance, run.MembershipIssuance)
                };
            Save(next);
        }
        return true;
    }

    private BillingProgress? Prepare(long day, bool force, double effectiveDay)
    {
        bool daily = state.LastCollectionDay == null || day > state.LastCollectionDay;
        long parcelIssued = domain.Parcels.TaxIssuanceCount;
        long membershipIssued = domain.Factions.MembershipTaxIssuance;
        if (!daily && !force && !HasQueuedDelivery && parcelIssued <= state.ParcelIssuance && membershipIssued <= state.MembershipIssuance) return null;
        var bills = domain.Factions.PayableMembershipTaxes(day).Concat(domain.Parcels.PayableJournalTaxes(day))
            .OrderByDescending(b => b.Membership).ThenBy(b => b.IssuanceOrder).ToArray();
        var newScopes = bills.Where(b => b.IssuanceOrder > (b.Membership ? state.MembershipIssuance : state.ParcelIssuance))
            .Select(Scope).ToHashSet();
        var players = bills.Where(b => b.PayerKind == "player" && (daily || force || newScopes.Contains(Scope(b)))).ToList();
        var factions = bills.Where(b => b.PayerKind == "faction").ToList();
        var fees = domain.PayableUpkeep(day);
        var held = daily || force ? bank.Read().RecurringCharges.Where(t => t.Currencies.Values.Any(p => p.AvailableHeld > 0))
            .OrderBy(t => t.LastSequence).ThenBy(t => t.Id, StringComparer.Ordinal).Select(t => t.Id).ToList() : [];
        if (state.DeferredHeld is { } waiting) held = held.Concat(waiting).Distinct(StringComparer.Ordinal).ToList();
        if (players.Count == 0 && factions.Count == 0 && fees.Count == 0 && held.Count == 0
            && parcelIssued <= state.ParcelIssuance && membershipIssued <= state.MembershipIssuance) return null;
        var cohort = players.Concat(factions).Concat(fees).ToArray();
        return new BillingProgress
        {
            Day = day, EffectiveDay = effectiveDay, ParcelIssuance = parcelIssued, MembershipIssuance = membershipIssued,
            Held = held, Players = players, Factions = factions, Upkeep = fees,
            Scopes = cohort.Select(Scope).Distinct().ToList(),
            ParcelIds = domain.Parcels.BillingParcelIds(bills.Select(b => b.CycleId)),
            FactionIds = domain.Factions.BillingFactionIds(bills.Concat(fees))
        };
    }

    internal void RequireFundsAvailable(Party owner, string currency)
    {
        var run = state.Run;
        if (run == null && state.Cutoff == null) return;
        string kind = owner.Kind == PartyKind.Player ? "player" : "faction";
        if (owner.Kind is PartyKind.Player or PartyKind.Faction
            && (run == null ? domain.HasOutstandingCharge(kind, owner.Id, currency, state.Cutoff!.Day)
                : run.Scopes.Contains(new(kind, owner.Id, currency))))
            throw new InvalidOperationException(run == null ? "Billing is preparing this cutoff." : TransactionService.BillingMessage(run));
    }

    internal void QueueHeldCredits(Party? target, double effectiveDay)
    {
        ensureWritable();
        var read = bank.Read();
        var held = read.RecurringCharges.Where(t => (target == null || t.Terms.Payee == target)
            && t.Currencies.Values.Any(p => p.AvailableHeld > 0) && read.Ledger(t.Terms.Payee) is { Frozen: false, Closed: false })
            .OrderBy(t => t.LastSequence).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        if (held.Count == 0) return;
        if (state.Run is { } active)
        {
            var pending = active.Copy();
            pending.Held = pending.Held.Concat(held.Select(t => t.Id)).Distinct(StringComparer.Ordinal).ToList();
            TransactionService.RestartBillingPass(pending);
            Save(state with { Run = pending });
        }
        else if (state.Cutoff != null)
        {
            string[] queued = (state.DeferredHeld ?? []).Concat(held.Select(t => t.Id)).Distinct(StringComparer.Ordinal).ToArray();
            Save(state with { DeferredHeld = queued });
        }
        else
        {
            var pending = new BillingProgress
            {
                Day = (long)Math.Floor(effectiveDay), EffectiveDay = effectiveDay, DeliveryOnly = true,
                Held = held.Select(t => t.Id).ToList(),
                FactionIds = held.Where(t => t.Terms.Payee.Kind == PartyKind.Faction).Select(t => t.Terms.Payee.Id).Distinct().ToList()
            };
            Save(state with { Run = pending, RunId = Guid.NewGuid().ToString("N") });
        }
        notBefore = 0;
    }

    internal void RequireManualPriority(ParcelTaxCollectionBill bill, Party? source = null)
    {
        if (state.Cutoff == null && state.Run == null) return;
        long day = state.Run?.Day ?? state.Cutoff!.Day;
        var candidates = state.Run is { } run ? run.Players.Concat(run.Factions).Concat(run.Upkeep)
            : domain.Factions.PayableMembershipTaxes(day).Concat(domain.Parcels.PayableJournalTaxes(day)).Concat(domain.PayableUpkeep(day));
        var read = bank.Read();
        string? sourceKind = source?.Kind == PartyKind.Player ? "player" : source?.Kind == PartyKind.Faction ? "faction" : null;
        string? sourceId = source?.Id;
        if (candidates.Any(other => other.CycleId != bill.CycleId && !read.RecurringChargeFunded(other.CycleId)
            && (other.PayerKind == bill.PayerKind && other.PayerId == bill.PayerId
                && (bill.Upkeep || other.Currency == bill.Currency)
                && (other.Upkeep != bill.Upkeep ? !other.Upkeep
                    : other.Membership != bill.Membership ? other.Membership : other.IssuanceOrder < bill.IssuanceOrder)
                || sourceKind != null && (sourceKind != bill.PayerKind || sourceId != bill.PayerId) && other.PayerKind == sourceKind
                    && other.PayerId == sourceId && other.Currency == bill.Currency)))
            throw new InvalidOperationException("Earlier obligations must be settled first.");
    }

    internal void SetPaused(bool paused)
    {
        var run = state.Run?.Copy();
        var cutoff = state.Cutoff;
        if (run == null && cutoff == null) return;
        if (run != null) run.Paused = paused;
        Save(state with { Run = run, Cutoff = cutoff == null ? null : cutoff with { Paused = paused } });
        if (!paused) notBefore = 0;
    }

    private static BillingScope Scope(ParcelTaxCollectionBill bill) => new(bill.PayerKind, bill.PayerId, bill.Currency);
    private void CheckParcels(ParcelService parcels) { ensureWritable(); Require(ReferenceEquals(domain.Parcels, parcels), "Wrong parcel register for journal billing."); }
    private void Save(JournalBillingCalendarState next) { ensureWritable(); bank.SaveBillingCalendar(next); state = next; }
    private void LimitRate() => notBefore = Stopwatch.GetTimestamp()
        + (long)(Stopwatch.Frequency * (domain.Pacing.BillingBatchIntervalMilliseconds / 1000d));
}
