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
    private readonly EconomyService economy;
    private readonly FactionService? factions;
    private GameCalendar? calendar;
    private double? observedDay;
    private double? reminderDay;
    private long? collectionDay;
    private long collectionOrder;
    private long membershipCollectionOrder;
    private int upkeepIssued;
    private long? upkeepDay;
    private object? influenceFinanceVersion;
    private object? influenceFinanceConfiguration;
    private long influenceFinanceTaxRevision;
    private string? collectionFailure;
    private bool collecting;
    private bool processing;
    private string? lastFailure;

    internal ParcelTaxScheduler(ICoreServerAPI api, ParcelService parcels, ParcelTaxClockCommands clockCommands, EconomyService economy,
        FactionService? factions = null)
    {
        this.api = api;
        this.parcels = parcels;
        this.clockCommands = clockCommands;
        this.economy = economy;
        this.factions = factions;
    }

    internal bool Ready => calendar != null && clockCommands.Installed;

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
        double current = calendar.TotalDays;
        if (!parcels.HasActiveTaxPolicies && factions?.TracksMembershipTaxClock != true && factions?.TracksInfluenceUpkeep != true)
        {
            observedDay = current;
            return CollectTaxes(current);
        }
        processing = true;
        try
        {
            parcels.RequireSupportedTaxCalendar(calendar.HoursPerDay);
            double? before = observedDay ?? parcels.SavedTaxObservation;
            double? upkeepJump = null;
            if (before is double prior && prior != current)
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
            bool membershipReady = factions?.ProcessMembershipTaxes(current, calendar.DaysPerMonth, calendar.HoursPerDay,
                before, nativeProgress, parcels.LastTaxClockChange, observedDay == null) != false;
            observedDay = current;
            bool parcelsReady = parcels.ProcessScheduledTaxes(current, calendar.DaysPerMonth, calendar.HoursPerDay);
            if (!membershipReady || !parcelsReady
                || factions?.ProcessInfluenceUpkeep(current, calendar.DaysPerMonth, calendar.HoursPerDay, upkeepJump, parcels.LastTaxClockChange) == false
                || !CollectTaxes(current)) return false;
            double today = Math.Floor(current);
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
            || parcels.TaxRevision != influenceFinanceTaxRevision);
        if (!taxesDue && !influenceChanged) return true;
        collecting = true;
        try
        {
            if (taxesDue && (parcels.HasScheduledTaxBills() || factions?.HasMembershipTaxBills == true || influenceIssued != 0))
            {
                parcels.RequireSupportedTaxCalendar(calendar!.HoursPerDay);
                economy.ProcessTaxCollections(parcels, day, forceFactionTax: upkeepDue);
            }
            if (factions?.HasInfluence == true)
            {
                economy.ProcessInfluenceFinance(parcels, day, upkeepDue || upkeepDay == null || day > upkeepDay);
                influenceFinanceVersion = factions.InfluenceFinanceVersion;
                influenceFinanceConfiguration = factions.InfluenceFinanceConfiguration;
                influenceFinanceTaxRevision = parcels.TaxRevision;
                upkeepDay = Math.Max(upkeepDay ?? day, day);
            }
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
            upkeepIssued = 0;
            upkeepDay = null;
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

    internal bool ProcessScheduledTaxes(double day, int daysPerMonth, float hoursPerDay)
    {
        if (!HasActiveTaxPolicies) return true;
        if (data.Taxes.PendingClockChange != null) return false;
        if (indexedTaxSchedule != data.Taxes)
        {
            indexedTaxSchedule = data.Taxes;
            nextTaxBoundary = data.Taxes.NextBoundary();
        }
        bool calendarChanged = data.Taxes.ActivePolicies.Values.Any(p => p.DaysPerMonth != daysPerMonth);
        if (!calendarChanged && !(nextTaxBoundary <= day)) return true;

        Authority?.EnsureReady();
        var candidate = Copy(data);
        var taxes = candidate.Taxes;
        if (calendarChanged) taxes.ReanchorCalendar(day, daysPerMonth);
        var source = factions?.InfluenceSnapshot().Territory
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
        for (int processed = 0; processed < 64 && taxes.NextBoundary(pendingRemoval) is long boundary && boundary <= day; processed++)
        {
            taxes.CloseDueCycles(boundary, reader.Verify, cycle => TaxOwnerAtCutoff(candidate, cycle), pendingRemoval);
            taxes.OpenScheduledCycles(candidate, boundary, pendingRemoval);
        }
        taxes.RecordCalendarObservation(day, hoursPerDay);
        Store(candidate, taxWrite: true);
        data = candidate;
        return !(taxes.NextBoundary(pendingRemoval) <= day);
    }

    private static ParcelTaxLiableOwner TaxOwnerAtCutoff(ParcelWorldData world, ParcelTaxCycle cycle)
    {
        var owner = world.Parcels.Single(p => p.Id == cycle.ParcelId).OwnershipHistory.Last(e => e.GameTotalDays < cycle.DueDay);
        return new(owner.OwnerKind, owner.OwnerId!);
    }
}
