using System;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Common;

namespace FactionFramework;

internal sealed class ParcelTaxScheduler : IDisposable
{
    private static readonly ConditionalWeakTable<GameCalendar, ParcelTaxScheduler> Worlds = new();
    private static readonly Harmony Harmony = new("schreissimplefactions.tax-calendar");
    private static readonly System.Reflection.MethodInfo CalendarTick = AccessTools.Method(typeof(GameCalendar), nameof(GameCalendar.Tick));
    private static int installed;

    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly ParcelTaxClockCommands clockCommands;
    private readonly IParcelBillingBackend economy;
    private readonly FactionService? factions;
    private GameCalendar? calendar;
    private double? observedDay;
    private double? reminderDay;
    private long? collectionDay;
    private long collectionOrder;
    private long membershipCollectionOrder;
    private long chargeRevision = -1;
    private object? membershipChargeVersion;
    private object? upkeepChargeVersion;
    private int upkeepIssued;
    private object? influenceFinanceVersion;
    private object? influenceFinanceConfiguration;
    private long influenceFinanceTaxRevision;
    private long influenceFinancialRevision;
    private string? collectionFailure;
    private bool collecting;
    private bool processing;
    private string? lastFailure;

    internal ParcelTaxScheduler(ICoreServerAPI api, ParcelService parcels, ParcelTaxClockCommands clockCommands, IParcelBillingBackend economy,
        FactionService? factions = null)
    {
        this.api = api;
        this.parcels = parcels;
        this.clockCommands = clockCommands;
        this.economy = economy;
        this.factions = factions;
    }

    internal bool Ready => calendar != null && clockCommands.Installed;

    internal bool ObserveAtWorldSave() => economy is EconomyJournal.JournalBillingCalendar
        ? calendar != null && observedDay == calendar.TotalDays : Synchronize();

    internal void Start()
    {
        if (!clockCommands.Installed || api.World.Calendar is not GameCalendar native || calendar != null) return;
        try
        {
            lock (Worlds)
            {
                if (installed == 0)
                    Harmony.Patch(CalendarTick, prefix: new HarmonyMethod(typeof(ParcelTaxScheduler), nameof(BeforeTick)),
                        postfix: new HarmonyMethod(typeof(ParcelTaxScheduler), nameof(AfterTick)));
                Worlds.Add(native, this);
                installed++;
                calendar = native;
            }
            parcels.TaxScheduler = this;
            Synchronize();
        }
        catch (Exception ex) { Warn(ex); }
    }

    private static void BeforeTick(GameCalendar __instance)
    {
        if (Worlds.TryGetValue(__instance, out var scheduler)) scheduler.Synchronize();
    }

    private static void AfterTick(GameCalendar __instance)
    {
        if (Worlds.TryGetValue(__instance, out var scheduler)) scheduler.Synchronize(nativeProgress: true);
    }

    internal bool Synchronize(bool nativeProgress = false)
    {
        if (processing || calendar == null || !parcels.IsLoaded) return false;
        if ((economy.PendingBilling != null || economy.PendingCutoff != null) && !economy.BillingMayAdvance) return false;
        double current = calendar.TotalDays;
        if (!parcels.HasActiveTaxPolicies && factions?.TracksMembershipTaxClock != true && factions?.TracksInfluenceUpkeep != true
            && economy.PendingCutoff == null && economy.PendingBilling == null)
        {
            observedDay = current;
            return CollectTaxes(current);
        }
        processing = true;
        try
        {
            // A daily retry can still be running when the calendar reaches a new monthly
            // cutoff. Finish its money attempts and influence effects before issuing later bills.
            if (economy.PendingCutoff == null && economy.PendingBilling is { } retry
                && !CollectTaxes(retry.EffectiveDay)) return false;
            parcels.RequireSupportedTaxCalendar(calendar.HoursPerDay);
            var pending = economy.PendingCutoff;
            double horizon = pending == null || nativeProgress ? current : pending.Through;
            if (pending != null && current + 1.0 / (calendar.HoursPerDay * 3600) < pending.Through)
                throw new RecoveryRequiredException("The calendar is before the saved billing catch-up horizon.");
            if (pending != null) horizon = Math.Max(horizon, pending.Through);
            double? before = pending?.Through ?? observedDay ?? parcels.SavedTaxObservation;
            double? upkeepJump = null;
            if (pending == null && before is double prior && prior != current)
            {
                // The game saves whole calendar seconds. Allow its rounding when reattaching to a saved world.
                bool unobservedRestart = observedDay == null;
                double tolerance = unobservedRestart ? 1.0 / (calendar.HoursPerDay * 3600) : 0;
                if ((!nativeProgress || current < prior) && Math.Abs(current - prior) > tolerance)
                {
                    upkeepJump = prior;
                    if (parcels.HasActiveTaxPolicies) parcels.SkipUnobservedTaxTime(prior, current, unobservedRestart);
                }
            }
            if (pending == null)
            {
                factions?.ProcessMembershipTaxes(horizon, calendar.DaysPerMonth, calendar.HoursPerDay,
                    before, nativeProgress, parcels.LastTaxClockChange, observedDay == null, prepareOnly: true);
                parcels.ProcessScheduledTaxes(horizon, calendar.DaysPerMonth, calendar.HoursPerDay, prepareOnly: true);
                factions?.ProcessInfluenceUpkeep(horizon, calendar.DaysPerMonth, calendar.HoursPerDay,
                    upkeepJump, parcels.LastTaxClockChange, prepareOnly: true);
            }

            long? cutoff = pending?.Day ?? NextCutoff();
            if (cutoff is long day && day <= horizon)
            {
                economy.SaveTaxCutoff(new(day, horizon));
                if (factions?.ProcessMembershipTaxes(day, calendar.DaysPerMonth, calendar.HoursPerDay, day,
                        true, parcels.LastTaxClockChange, false) == false
                    || !parcels.ProcessScheduledTaxes(day, calendar.DaysPerMonth, calendar.HoursPerDay)
                    || factions?.ProcessInfluenceUpkeep(day, calendar.DaysPerMonth, calendar.HoursPerDay, null, parcels.LastTaxClockChange) == false
                    || !CollectTaxes(day)) return false;
                cutoff = NextCutoff();
                if (cutoff is long next && next <= horizon)
                {
                    economy.SaveTaxCutoff(new(next, horizon));
                    return false; // assessment for a later cutoff gets its own callback too
                }
            }
            economy.SaveTaxCutoff(null);
            if (!CollectTaxes(horizon)) return false;
            observedDay = horizon;
            double today = Math.Floor(horizon);
            if (today != reminderDay)
            {
                reminderDay = today;
                parcels.DeliverUpcomingTaxReminders();
            }
            lastFailure = null;
            return true;
        }
        catch (Exception ex) { Warn(ex); return false; }
        finally { processing = false; }
    }

    private long? NextCutoff()
        => new[] { parcels.NextParcelTaxCutoff(), factions?.NextMembershipTaxCutoff(), factions?.NextUpkeepCutoff() }.Min();

    internal void AcknowledgeClockChange(double day) => observedDay = day;

    private bool CollectTaxes(double current)
    {
        if (collecting) return false;
        long day = (long)Math.Floor(current);
        long issued = parcels.TaxIssuanceCount;
        long membershipIssued = factions?.MembershipTaxIssuance ?? 0;
        int influenceIssued = factions?.InfluenceUpkeepIssued ?? 0;
        bool upkeepDue = influenceIssued != upkeepIssued;
        bool taxesDue = collectionDay == null || day > collectionDay || issued != collectionOrder || membershipIssued != membershipCollectionOrder || upkeepDue;
        bool influenceChanged = factions?.HasInfluence == true && (!ReferenceEquals(factions.InfluenceFinanceVersion, influenceFinanceVersion)
            || !ReferenceEquals(factions.InfluenceFinanceConfiguration, influenceFinanceConfiguration)
            || parcels.TaxRevision != influenceFinanceTaxRevision || economy.FinancialRevision != influenceFinancialRevision);
        bool chargesChanged = (issued != 0 || membershipIssued != 0 || influenceIssued != 0)
            && (chargeRevision != parcels.TaxRevision || !ReferenceEquals(membershipChargeVersion, factions?.MembershipChargeVersion)
                || !ReferenceEquals(upkeepChargeVersion, factions?.UpkeepChargeVersion));
        if (!taxesDue && !influenceChanged && !chargesChanged && economy.PendingBilling == null && !economy.HasQueuedDelivery) return true;
        collecting = true;
        try
        {
            if (economy.PendingBilling != null || economy.HasQueuedDelivery
                || taxesDue && (parcels.HasScheduledTaxBills() || factions?.HasMembershipTaxBills == true || influenceIssued != 0))
            {
                parcels.RequireSupportedTaxCalendar(calendar!.HoursPerDay);
                if (!economy.ProcessTaxCollections(parcels, day, forceFactionTax: upkeepDue, effectiveDay: current)) return false;
            }
            if (chargesChanged)
            {
                if (!economy.SynchronizeTaxCharges(parcels, day)) return false;
                chargeRevision = parcels.TaxRevision;
                membershipChargeVersion = factions?.MembershipChargeVersion;
                upkeepChargeVersion = factions?.UpkeepChargeVersion;
            }
            if (factions?.HasInfluence == true)
            {
                if (!economy.FinishBilling(parcels, current)) return false;
                influenceFinanceVersion = factions.InfluenceFinanceVersion;
                influenceFinanceConfiguration = factions.InfluenceFinanceConfiguration;
                influenceFinanceTaxRevision = parcels.TaxRevision;
                influenceFinancialRevision = economy.FinancialRevision;
            }
            else if (economy.PendingBilling != null && !economy.FinishBilling(parcels, current)) return false;
            upkeepIssued = influenceIssued;
            collectionDay = Math.Max(collectionDay ?? day, day);
            collectionOrder = issued;
            membershipCollectionOrder = membershipIssued;
            collectionFailure = null;
            return true;
        }
        catch (Exception ex)
        {
            if (collectionFailure != ex.Message)
            {
                collectionFailure = ex.Message;
                api.Logger.Warning("[FactionFramework] Tax collection will retry: {0}", ex.Message);
            }
            return false;
        }
        finally { collecting = false; }
    }

    private void Warn(Exception ex)
    {
        if (lastFailure == ex.Message) return;
        lastFailure = ex.Message;
        api.Logger.Warning("[FactionFramework] Parcel tax scheduling needs attention: {0}", ex.Message);
    }

    public void Dispose()
    {
        if (calendar == null) return;
        parcels.TaxScheduler = null;
        lock (Worlds)
        {
            Worlds.Remove(calendar);
            calendar = null;
            observedDay = null;
            reminderDay = null;
            collectionDay = null;
            collectionOrder = 0;
            membershipCollectionOrder = 0;
            chargeRevision = -1;
            membershipChargeVersion = upkeepChargeVersion = null;
            upkeepIssued = 0;
            influenceFinanceVersion = null;
            influenceFinanceConfiguration = null;
            collectionFailure = null;
            if (--installed == 0) Harmony.Unpatch(CalendarTick, HarmonyPatchType.All, Harmony.Id);
        }
    }
}

public sealed partial class ParcelService
{
    internal ParcelTaxScheduler? TaxScheduler { get; set; }
    internal bool HasActiveTaxPolicies => data.Taxes.ActivePolicies.Count > 0;
    internal double? SavedTaxObservation => data.Taxes.LastObservedDay;
    internal long? NextParcelTaxCutoff() => !HasActiveTaxPolicies ? null
        : data.Taxes.NextBoundary(data.Taxes.ActivePolicies.Keys.Concat(data.Taxes.OpenCycleCreditorIds())
            .Where(id => factions?.ParcelOwnerRecord(id) is { RemovalPending: true }).ToHashSet());
    internal ParcelTaxClockChange? LastTaxClockChange => data.Taxes.LastClockChange;
    private ParcelTaxData? indexedTaxSchedule;
    private long? nextTaxBoundary;

    internal void RequireSupportedTaxCalendar(float hoursPerDay)
    {
        if (data.Taxes.PendingClockChange != null)
            throw new RecoveryRequiredException("A saved tax clock change is pending administrator review.");
        if (data.Taxes.ObservedHoursPerDay is float saved && saved != hoursPerDay)
            throw new RecoveryRequiredException("Tax scheduling is suspended because the calendar hours per day changed. Restore the prior day length to resume this schedule.");
    }

    internal void SkipUnobservedTaxTime(double before, double after, bool unobservedRestart)
    {
        if (after >= before && !(data.Taxes.NextBoundary() <= after)) return;
        Authority?.EnsureReady();
        var candidate = Copy(data);
        candidate.Taxes.RecordClockChange(before, after, unobservedRestart);
        candidate.Taxes.RecordCalendarObservation(after, api.World.Calendar.HoursPerDay);
        ParcelAuthorityEngine.Audit(candidate.Authority, "tax-calendar-discontinuity", "server", null, after,
            new { Before = before, After = after, UnobservedRestart = unobservedRestart });
        Store(candidate, taxWrite: true);
        data = candidate;
    }

    internal bool ProcessScheduledTaxes(double day, int daysPerMonth, float hoursPerDay, bool prepareOnly = false)
    {
        if (!HasActiveTaxPolicies) return true;
        if (data.Taxes.PendingClockChange != null) return false;
        if (indexedTaxSchedule != data.Taxes)
        {
            indexedTaxSchedule = data.Taxes;
            nextTaxBoundary = data.Taxes.NextBoundary();
        }
        bool calendarChanged = data.Taxes.ActivePolicies.Values.Any(p => p.DaysPerMonth != daysPerMonth);
        if (prepareOnly && !calendarChanged) return true;
        if (!calendarChanged && !(nextTaxBoundary <= day)) return true;

        Authority?.EnsureReady();
        var candidate = Copy(data);
        var taxes = candidate.Taxes;
        if (calendarChanged) taxes.ReanchorCalendar(day, daysPerMonth);
        var source = factions?.TerritorySnapshot()
            ?? throw new RecoveryRequiredException("Tax billing requires the faction territory register.");
        var pendingRemoval = taxes.ActivePolicies.Keys.Concat(taxes.OpenCycleCreditorIds()).Distinct()
            .Where(id => factions!.ParcelOwnerRecord(id) is { RemovalPending: true }).ToHashSet();
        if (!calendarChanged && !(taxes.NextBoundary(pendingRemoval) <= day))
        {
            nextTaxBoundary = taxes.NextBoundary(pendingRemoval);
            return true;
        }
        var reader = new ParcelTaxEligibilityReader(candidate, source, day);
        // Bound each transaction. Later ticks continue from the saved schedule cursor.
        for (int processed = 0; !prepareOnly && processed < 64 && taxes.NextBoundary(pendingRemoval) is long boundary && boundary <= day; processed++)
        {
            taxes.CloseDueCycles(boundary, reader.Verify, cycle => TaxOwnerAtCutoff(candidate, cycle), pendingRemoval);
            taxes.OpenScheduledCycles(candidate, boundary, pendingRemoval);
        }
        taxes.RecordCalendarObservation(day, hoursPerDay);
        Store(candidate, taxWrite: true);
        data = candidate;
        return prepareOnly || !(taxes.NextBoundary(pendingRemoval) <= day);
    }

    private static ParcelTaxLiableOwner TaxOwnerAtCutoff(ParcelWorldData world, ParcelTaxCycle cycle)
    {
        var owner = world.Parcels.Single(p => p.Id == cycle.ParcelId).OwnershipHistory.Last(e => e.GameTotalDays < cycle.DueDay);
        return new(owner.OwnerKind, owner.OwnerId!);
    }
}
