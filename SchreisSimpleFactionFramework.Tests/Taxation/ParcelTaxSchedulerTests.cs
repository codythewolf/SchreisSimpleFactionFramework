using System.Diagnostics;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelTaxScheduleRuntimeTests
{
    [Fact]
    public void EditedSchedulesAndMonthLengthsWaitForTheSavedCycleEnd()
    {
        var taxes = new ParcelTaxData();
        string creditor = Guid.NewGuid().ToString("N");
        var terms = new ParcelTaxTerms("coins", 5, 0);
        var original = new ParcelTaxPolicy(terms, new(3, 1), "governor", 13);
        taxes.EnablePolicy(creditor, original, 13, 12);
        Assert.Equal(24, taxes.ActivePolicies[creditor].NextCutoff);
        var parcel = new ParcelRecord
        {
            Id = Guid.NewGuid().ToString("N"), OwnerKind = "player", OwnerId = "payer",
            Subplots = [ParcelSubplot.Between(0, 0, 1, 1)]
        };
        var running = taxes.StartCycle(parcel, creditor, terms, 24, 60);
        var replacement = new ParcelTaxPolicy(terms with { Fixed = 7 }, new(2, 8), "governor", 29);
        taxes.EnablePolicy(creditor, replacement, 29, 12);
        Assert.Equal(67, taxes.ActivePolicies[creditor].NextCutoff);
        taxes.ReanchorCalendar(30, 10);
        Assert.Equal(67, taxes.ActivePolicies[creditor].NextCutoff);
        Assert.Equal(60, running.DueDay);
        Assert.Equal(5, running.Amount);
        taxes.RecordClockChange(32, 85);
        Assert.Equal(87, taxes.ActivePolicies[creditor].NextCutoff);
        Assert.Equal(ParcelTaxClosureReason.ForwardJump, Assert.Single(taxes.ClosedCycles).Reason);
        taxes.Validate();
    }
}

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxSchedulerBillsOnNativeProgressBeforeOwnershipChangesAndSurvivesReload()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("SchedTaxGov");
        var payer = await Ordinary("SchedTaxPayer");
        var buyer = await Ordinary("SchedTaxBuyer");
        await Found(governor, "town", "Scheduler Tax Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Scheduler Tax Town", Preview(governor, "Scheduler Tax Town", "found"));
        LandFees();
        Currencies();
        string parcelId = ClaimSelection(payer, "Scheduler Tax Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        Assert.True(parcels.TaxScheduler?.Ready == true);
        await governor.Say("/faction tax \"Scheduler Tax Town\" draft coins 10 0.25");
        await governor.Say("/faction tax \"Scheduler Tax Town\" enable");
        var active = Assert.Single(parcels.Snapshot().Taxes.ActivePolicies).Value;
        Assert.Equal(new BillingSchedule(1, 1), active.Policy.Schedule);
        Assert.Empty(parcels.Snapshot().Taxes.Cycles);
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        ApproachTaxBoundary(calendar, active.NextCutoff);
        Assert.Empty(parcels.Snapshot().Taxes.Cycles);
        TickPastTaxBoundary(calendar, active.NextCutoff);
        var first = Assert.Single(parcels.Snapshot().Taxes.Cycles);
        Assert.Equal(11, first.Amount);
        Assert.Equal(active.NextCutoff, first.OpenedDay);
        Assert.Empty(parcels.Snapshot().Taxes.Obligations);

        ApproachTaxBoundary(calendar, first.DueDay);
        var administrator = new ParcelAdministratorTransferService(World.Api, parcels, Mod.Factions!);
        string stale = Confirmation(administrator.Handle(Admin, [parcelId, "player", buyer.Player.PlayerUID]), "/parcel owner confirm ");
        TickPastTaxBoundary(calendar, first.DueDay);
        var billed = parcels.Snapshot().Taxes;
        var obligation = Assert.Single(billed.Obligations);
        Assert.Equal(first.Id, obligation.CycleId);
        Assert.Equal(payer.Player.PlayerUID, obligation.OwnerAtIssue?.Id);
        Assert.Equal(first.DueDay, billed.Cycles.Single(c => c.Id != first.Id).OpenedDay);
        Assert.False(administrator.Handle(Admin, ["confirm", stale]).Succeeded);

        var disclosed = administrator.Handle(Admin, [parcelId, "player", buyer.Player.PlayerUID]);
        Assert.Contains("11 coins base units", disclosed.Message);
        Good(administrator.Handle(Admin, ["confirm", Confirmation(disclosed, "/parcel owner confirm ")]));
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(parcelId).OwnerId);
        Assert.True(parcels.TaxScheduler!.Synchronize());
        var reassigned = Mod.Economy!.InspectRegister(Admin).Transactions.Single(t => t.Id == first.Id);
        Assert.Equal(payer.Player.PlayerUID, reassigned.ChargeHistory![0].PayerId);
        Assert.Equal(buyer.Player.PlayerUID, reassigned.ChargeHistory[^1].PayerId);

        parcels.Save();
        var scheduler = parcels.TaxScheduler!;
        scheduler.Dispose();
        parcels.Load();
        scheduler.Start();
        Assert.Equal(obligation, Assert.Single(parcels.Snapshot().Taxes.Obligations));
        long nextDue = parcels.Snapshot().Taxes.Cycles.Single(c => c.Id != first.Id).DueDay;
        ApproachTaxBoundary(calendar, nextDue);
        TickPastTaxBoundary(calendar, nextDue + calendar.DaysPerMonth);
        var caughtUp = parcels.Snapshot().Taxes;
        Assert.True(caughtUp.Obligations.Count >= 3);
        var dueDates = caughtUp.Obligations.Select(o => caughtUp.Cycles.Single(c => c.Id == o.CycleId).DueDay).ToArray();
        Assert.Equal(dueDates.Distinct().Order().ToArray(), dueDates);
        Assert.All(caughtUp.Obligations.Skip(1), bill => Assert.Equal(buyer.Player.PlayerUID, bill.OwnerAtIssue?.Id));

        await governor.Say("/faction tax \"Scheduler Tax Town\" disable");
        var disabled = parcels.Snapshot().Taxes;
        Assert.Empty(disabled.ActivePolicies);
        Assert.Equal(ParcelTaxClosureReason.PolicyDisabled, Assert.Single(disabled.ClosedCycles).Reason);
        Assert.Equal(caughtUp.Obligations, disabled.Obligations);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxSchedulerSkipsDirectCalendarJumpsAndRewinds()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("JumpTaxGov");
        var payer = await Ordinary("JumpTaxPayer");
        await Found(governor, "town", "Jump Tax Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Jump Tax Town", Preview(governor, "Jump Tax Town", "found"));
        LandFees();
        Currencies();
        string id = ClaimSelection(payer, "Jump Tax Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));
        await governor.Say("/faction tax \"Jump Tax Town\" draft coins 10 0");
        await governor.Say("/faction tax \"Jump Tax Town\" enable");
        var parcels = Mod.Parcels!;
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening = Assert.Single(parcels.Snapshot().Taxes.ActivePolicies).Value.NextCutoff;
        ApproachTaxBoundary(calendar, opening);
        TickPastTaxBoundary(calendar, opening);
        var interrupted = Assert.Single(parcels.Snapshot().Taxes.Cycles);
        calendar.Add((float)((interrupted.DueDay + 0.5 - calendar.TotalDays) * calendar.HoursPerDay));
        var jumped = parcels.Snapshot().Taxes;
        Assert.Equal(ParcelTaxClosureReason.ForwardJump, Assert.Single(jumped.ClosedCycles).Reason);
        Assert.Empty(jumped.Obligations);
        double highWater = calendar.TotalDays;
        calendar.Add(-calendar.HoursPerDay * 2);
        var rewound = parcels.Snapshot().Taxes;
        Assert.True(rewound.ResumeAfter >= highWater);
        long resumed = Assert.Single(rewound.ActivePolicies).Value.NextCutoff;
        Assert.True(resumed > highWater);
        ApproachTaxBoundary(calendar, resumed);
        TickPastTaxBoundary(calendar, resumed);
        var next = parcels.Snapshot().Taxes;
        Assert.Equal(resumed, next.Cycles.Single(c => c.Id != interrupted.Id).OpenedDay);
        Assert.Empty(next.Obligations);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CatchUpSuspendsAtTheEarlierCutoffBeforeBillingLaterTerritory()
    {
        using var selection = new SelectedMarker();
        var leader = await Ordinary("CatchupGovernor");
        var resident = await Ordinary("CatchupResident");
        const string name = "Catchup Town";
        await Found(leader, "town", name);
        string faction = Find(name)!.Id;
        Configure(new() { Reach = 16, Founding = [] });
        Place(leader);
        Commit(leader, name, Preview(leader, name, "found"));
        LandFees();
        Currencies();
        string incoming = ClaimSelection(resident, "Catchup Home", null);
        Good(Mod.Wilderness!.Claim(As(resident), ["confirm", ClaimPreview(resident)]));
        string outgoing = ClaimSelection(leader, "Catchup Estate", name, x: 90);
        Good(Mod.Wilderness!.Claim(As(leader), ["confirm", ClaimPreview(leader)]));
        var parcels = Mod.Parcels!;
        var commands = new ParcelTaxCommands(World.Api, Mod.Factions!, parcels, Mod.Currencies!);
        Good(commands.HandleMaintenance(Admin, ["draft", "coins", "10", "0"]));
        Good(commands.HandleMaintenance(Admin, ["enable"]));
        await leader.Say("/faction tax \"Catchup Town\" draft coins 10 0");
        await leader.Say("/faction tax \"Catchup Town\" enable");

        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        long opening = parcels.Snapshot().Taxes.ActivePolicies[faction].NextCutoff;
        ApproachTaxBoundary(calendar, opening);
        TickPastTaxBoundary(calendar, opening);
        var initial = parcels.Snapshot().Taxes.Cycles;
        var first = initial.Single(c => c.ParcelId == incoming);
        Assert.Equal(first.DueDay, initial.Single(c => c.ParcelId == outgoing).DueDay);

        ApproachTaxBoundary(calendar, first.DueDay);
        bool interrupted = false;
        using (new RegisterWriteFault((_, _) => { }, (key, bytes) =>
        {
            if (interrupted || key != "schreissimplefactions:factiondata") return;
            var world = JsonSerializer.Deserialize<FactionWorldData>(bytes)!;
            if (world.Economy.TaxCutoff?.Day != first.DueDay
                || world.Economy.Billing?.Phase != BillingPhase.FinancialState) return;
            interrupted = true;
            throw new IOException("Injected interruption during earlier cutoff settlement.");
        }))
            TickPastTaxBoundary(calendar, first.DueDay + calendar.DaysPerMonth);
        Assert.True(interrupted);
        Assert.Equal(first.DueDay, Mod.Economy!.InspectRegister(Admin).TaxCutoff?.Day);
        Good(Mod.Economy.BillingControl(Admin, "pause"));
        Assert.True(Mod.Economy.PendingCutoff!.Paused);
        Assert.False(parcels.TaxScheduler!.Synchronize());
        Good(Mod.Economy.BillingControl(Admin, "resume"));
        bool complete = false;
        for (int i = 0; i < 12 && !complete; i++) complete = parcels.TaxScheduler!.Synchronize();
        Assert.True(complete);
        var taxes = parcels.Snapshot().Taxes;
        Assert.Single(taxes.Obligations, b => b.CycleId == first.Id);
        Assert.DoesNotContain(taxes.Obligations, b => taxes.Cycles.Any(c => c.Id == b.CycleId
            && c.ParcelId == incoming && c.CreditorId == faction && c.DueDay > first.DueDay));
        Assert.All(Data.Records, r => Assert.False(r.Active));
        Assert.Equal((double)first.DueDay, Assert.Single(Data.Operations, o => o.Kind == "financial-state").GameDays);
        var economy = Mod.Economy!.InspectRegister(Admin);
        var charge = Assert.Single(economy.Transactions, t => t.Id == first.Id);
        Assert.Equal(TransactionState.Pending, charge.State);
        Assert.Equal(10, Assert.Single(charge.ChargeHistory!).Amount);
        Assert.Null(economy.TaxCutoff);
        var error = Assert.Single(World.BootDiagnostics, entry => entry.Level is EnumLogType.Error or EnumLogType.Fatal);
        Assert.Contains("Injected interruption during earlier cutoff settlement.", error.Message);
    }

    private static void ApproachTaxBoundary(GameCalendar calendar, long boundary)
        => calendar.Add((float)((boundary - 0.02 - calendar.TotalDays) * calendar.HoursPerDay));

    private static void TickPastTaxBoundary(GameCalendar calendar, long boundary)
    {
        calendar.Start();
        calendar.Tick();
        double advance = Math.Max(0.05, boundary - calendar.TotalDays + 0.05);
        float speed = (float)(advance * calendar.HoursPerDay * 3600 / (0.018 * calendar.CalendarSpeedMul));
        calendar.SetTimeSpeedModifier("tax-scheduler-test", speed);
        try
        {
            calendar.Start();
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 20) Thread.SpinWait(100);
            calendar.Tick();
            Assert.True(calendar.TotalDays >= boundary);
        }
        finally { calendar.RemoveTimeSpeedModifier("tax-scheduler-test"); }
    }
}
