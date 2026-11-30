using System.Diagnostics;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using HarmonyLib;
using Vintagestory.Common;
using Vintagestory.Common.Database;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace EconomyJournalPrototype;

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalBillingCalendarScenarios : AtlasScenarioBase
{
    private static string world = "", faction = "", soi = "", dues = "", upkeep = "", maintenance = "", ledger = "";
    private static long due;
    private static FactionConfig savedConfig = null!;
    private static FactionSeparationSettings savedSeparation = null!;

    private (FactionService Factions, ParcelService Parcels, JournalRuntime Journal, ParcelAuthorityService Authority) Open(bool fresh, bool inventory = false)
    {
        return Open(World.Api, fresh, inventory, 1);
    }

    internal static (FactionService Factions, ParcelService Parcels, JournalRuntime Journal, ParcelAuthorityService Authority) Open(
        ICoreServerAPI api, bool fresh, bool inventory, int batchAttempts,
        JournalBillingPublication publication = JournalBillingPublication.SaveImage)
    {
        var types = new FactionTypeService(api, new FactionRequirementService(api));
        if (!fresh)
        {
            api.StoreModConfig(savedConfig, ConfigurationDefaults.Factions);
            api.StoreModConfig(savedSeparation, ConfigurationDefaults.Separation);
        }
        Assert.True(types.Load());
        if (fresh)
        {
            var config = api.LoadModConfig<FactionConfig>(ConfigurationDefaults.Factions);
            config.Types["settlement"].Influence!.Upkeep = new("coins", 5, new(1, 0));
            api.StoreModConfig(config, ConfigurationDefaults.Factions);
            savedConfig = config;
            Assert.True(types.Load());
        }
        var factions = new FactionService(api, types);
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        if (fresh) savedSeparation = api.LoadModConfig<FactionSeparationSettings>(ConfigurationDefaults.Separation);
        var parcels = new ParcelService(api, factions: factions);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var domain = new JournalBillingDomain(factions, parcels, new()
        {
            BillingBatchAttempts = batchAttempts,
            BillingBatchIntervalMilliseconds = 0
        });
        var journal = new JournalRuntime(api, RuntimeFixture.Catalogue, factions.ParcelOwnerRecord,
            new(AllowFreshInitialization: fresh, AutomaticArchives: false, InventoryAdapters: inventory, BillingPublication: publication),
            billingDomain: domain);
        journal.Load();
        Assert.True(journal.IsReady, journal.LoadError?.ToString());
        var authority = new ParcelAuthorityService(api, factions, types, parcels);
        authority.Start();
        Good(authority.Reconcile());
        return (factions, parcels, journal, authority);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveAClockIssuedCutoffBeforeInfluenceIsSuspended()
    {
        world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var (factions, parcels, journal, authority) = Open(fresh: true);
        using var host = journal;
        using var territorial = authority;
        using var hooks = new ParcelTaxClockCommands(World.Api, parcels);
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        faction = RuntimeFixture.Id();
        const string uid = "atlas-billing-leader";
        Good(factions.AddFaction(new() { Id = faction, Name = "Calendar settlement", TypeId = "settlement", LeaderUid = uid, MemberUids = [uid] }));
        soi = AddInfluence(factions, faction, calendar);
        ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction));
        string parcel = RuntimeFixture.Id();
        Good(parcels.RegisterWilderness(parcel, "Maintenance parcel", 0, [ParcelSubplot.Between(150, 150, 151, 151)],
            "faction", faction, uid, "server", RuntimeFixture.Id()));

        hooks.Install();
        var scheduler = host.StartBillingCalendar(hooks);
        Assert.True(scheduler.Ready);
        factions.EditMembershipTaxes(taxes => taxes.Enable(faction, new("coins", 3, new(), new(1, 0)), calendar.TotalDays, calendar.DaysPerMonth));
        parcels.SaveTaxPolicy(ParcelTaxData.MaintenanceCreditor, new(new("coins", 2, 0), new(1, 0), "server", calendar.TotalDays));
        parcels.SetTaxPolicyEnabled(ParcelTaxData.MaintenanceCreditor, true);
        long opening = factions.MembershipTaxSnapshot().Active[faction].NextCutoff;
        Cross(calendar, opening);
        var membership = Assert.Single(factions.MembershipTaxSnapshot().Cycles);
        var fee = Assert.Single(factions.InfluenceSnapshot().Influence.Upkeep.Cycles);
        var parcelCycle = Assert.Single(parcels.Snapshot().Taxes.Cycles, c => c.ParcelId == parcel);
        dues = membership.Id;
        upkeep = fee.Id;
        maintenance = parcelCycle.Id;
        due = fee.DueDay;
        Assert.Equal(due, membership.DueDay);
        Assert.Equal(due, parcelCycle.DueDay);

        Cross(calendar, due);
        for (int i = 0; i < 6 && host.BillingCalendar!.PendingBilling?.Phase != BillingPhase.FinancialState; i++)
            scheduler.Synchronize();
        Assert.Equal(BillingPhase.FinancialState, host.BillingCalendar!.PendingBilling!.Phase);
        Assert.Equal(due, host.BillingCalendar.PendingCutoff!.Day);
        Assert.Throws<InvalidOperationException>(() => host.BillingCalendar.RequireFundsAvailable(new(PartyKind.Faction, faction), "coins"));
        host.BillingCalendar.RequireFundsAvailable(new(PartyKind.Player, "unrelated"), "coins");
        Assert.Equal(0, host.Billing!.Read(dues)!.Currencies["coins"].Collected);
        Assert.Equal(0, host.Billing.Read(maintenance)!.Currencies["coins"].Collected);
        Assert.Equal(0, host.Billing.Read(upkeep)!.Currencies["coins"].Collected);
        Assert.True(Assert.Single(factions.InfluenceSnapshot().Influence.Records).Active);
        Assert.False(scheduler.Synchronize());
        scheduler.Dispose();
        await World.SaveNow();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_ResumeSavedCutoffAndReactivateAfterPublishedUpkeepPayment()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        var (factions, parcels, journal, authority) = Open(fresh: false);
        using var host = journal;
        using var territorial = authority;
        using var hooks = new ParcelTaxClockCommands(World.Api, parcels);
        Assert.Equal(due, host.BillingCalendar!.PendingCutoff!.Day);
        Assert.True(Assert.Single(factions.InfluenceSnapshot().Influence.Records).Active);
        hooks.Install();
        var scheduler = host.StartBillingCalendar(hooks);
        Assert.Null(host.BillingCalendar.PendingBilling);
        var suspended = Assert.Single(factions.InfluenceSnapshot().Influence.Records);
        Assert.False(suspended.Active);
        Assert.Equal(FactionService.TaxSuspension, suspended.StateReason);
        Assert.Equal(due, Assert.Single(factions.InfluenceSnapshot().Influence.Operations, o => o.Kind == "financial-state").GameDays);

        RuntimeFixture.Issue(host, ledger, "2", 1);
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        Cross(calendar, due + 1);
        for (int i = 0; i < 6 && host.BillingCalendar.PendingBilling?.Phase != BillingPhase.FinancialState; i++)
            scheduler.Synchronize();
        Assert.Equal(5, host.Billing!.Read(upkeep)!.Currencies["coins"].Delivered);
        Assert.Equal(2, host.Billing.Read(maintenance)!.Currencies["coins"].Delivered);
        Assert.True(host.Billing.Read(maintenance)!.LastSequence < host.Billing.Read(upkeep)!.LastSequence);
        Assert.Equal(1, host.Read().Balance(ledger, "coins"));
        Assert.False(Assert.Single(factions.InfluenceSnapshot().Influence.Records).Active);
        await World.SaveNow();
        Assert.True(scheduler.Synchronize());
        Assert.True(Assert.Single(factions.InfluenceSnapshot().Influence.Records).Active);
        Assert.Equal(2, factions.InfluenceSnapshot().Influence.Operations.Count(o => o.Kind == "financial-state"));
        Assert.Equal(0, host.Billing.Read(dues)!.Currencies["coins"].Collected);
        Assert.Empty(factions.TaxPaymentsSnapshot());
        await World.SaveNow();
    }

    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);

    internal static string AddInfluence(FactionService factions, string factionId, GameCalendar calendar, int x = 100)
    {
        var candidate = factions.InfluenceSnapshot();
        string id = RuntimeFixture.Id();
        candidate.Influence.Sequence++;
        candidate.Influence.Revision++;
        candidate.Influence.Records.Add(new()
        {
            Id = id, FactionId = factionId, Name = $"Calendar marker {x}", X = x, Y = 32, Z = 100, Reach = 8,
            FoundedGameDays = calendar.TotalDays, FoundedSequence = candidate.Influence.Sequence, Active = true, StateReason = "founded"
        });
        candidate.Influence.Operations.Add(new()
        {
            Id = RuntimeFixture.Id(), Kind = "found", FactionId = factionId, InfluenceId = id, Actor = "server",
            Utc = DateTimeOffset.UtcNow, GameDays = calendar.TotalDays,
            Details = JsonSerializer.Serialize(new { Payment = JsonSerializer.Serialize(new InfluencePaymentEvidence()) })
        });
        Good(factions.CommitInfluence(candidate));
        return id;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S04_ChatRoutesPaymentsUpkeepAndAdministrativeResolutionToTheJournal()
    {
        var (factions, parcels, journal, authority) = Open(fresh: true, inventory: true);
        using var host = journal;
        using var territorial = authority;
        using var hooks = new ParcelTaxClockCommands(World.Api, parcels);
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        var payer = await World.JoinPlayer("JBillCommand");
        var admin = await World.JoinPlayer("JBillAdmin");
        World.Api.Permissions.SetRole(payer.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(payer.Player.PlayerUID, Privilege.controlserver, false);
        World.Api.Permissions.DenyPrivilege(payer.Player.PlayerUID, Privilege.controlserver);
        World.Api.Permissions.SetRole(admin.Player, "admin");
        string uid = payer.Player.PlayerUID, settlement = RuntimeFixture.Id(), parcel = RuntimeFixture.Id();
        Good(factions.AddFaction(new() { Id = settlement, Name = "Command Settlement", TypeId = "settlement", LeaderUid = uid, MemberUids = [uid] }));
        AddInfluence(factions, settlement, calendar);
        Good(parcels.RegisterWilderness(parcel, "Command Parcel", 0, [ParcelSubplot.Between(150, 150, 151, 151)], "player", uid, uid, "server", RuntimeFixture.Id()));
        string creditor = RuntimeFixture.Register(host, new(PartyKind.Faction, settlement));
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, true, "hold", ContractFixture.Now);
        World.Api.ChatCommands.Create("parcel").RequiresPrivilege(Privilege.chat);
        World.Api.ChatCommands.Create("faction").RequiresPrivilege(Privilege.chat);
        host.RegisterBillingCommands();
        Assert.Throws<InvalidDataException>(() => host.RegisterBillingCommands());
        host.RegisterEconomyCommands(factions.ReadEconomy().FactionSnapshot);
        await Expect(payer, "/ledger help", "Use /ledger info");
        await Expect(payer, "/ledger help", "Use /ledger billing");
        hooks.Install();
        var scheduler = host.StartBillingCalendar(hooks);
        factions.EditMembershipTaxes(t => t.Enable(settlement, new("coins", 3, new(), new(1, 0)), calendar.TotalDays, calendar.DaysPerMonth));
        parcels.SaveTaxPolicy(ParcelTaxData.MaintenanceCreditor, new(new("coins", 2, 0), new(1, 0), "server", calendar.TotalDays));
        parcels.SetTaxPolicyEnabled(ParcelTaxData.MaintenanceCreditor, true);
        Cross(calendar, factions.MembershipTaxSnapshot().Active[settlement].NextCutoff);
        var membership = Assert.Single(factions.MembershipTaxSnapshot().Cycles);
        var fee = Assert.Single(factions.InfluenceSnapshot().Influence.Upkeep.Cycles);
        var parcelCycle = Assert.Single(parcels.Snapshot().Taxes.Cycles);
        Cross(calendar, membership.DueDay);
        await Expect(admin, "/ledger billing pause", "Billing paused");
        Assert.True(host.BillingCalendar!.PendingCutoff?.Paused);
        await Expect(payer, "/ledger billing status", "administrator paused");
        string personal = RuntimeFixture.Register(host, new(PartyKind.Player, uid));
        RuntimeFixture.Issue(host, personal, "2", 1);
        await Expect(admin, $"/ledger freeze {personal} true \"Inspect affected account\"", "frozen");
        string group = Assert.Single(host.Read().Account(personal, "coins")!.Coins.Keys);
        await Expect(admin, $"/ledger adjust {personal} coins remove {group} 1 \"Check cutoff protection\"", "Billing");
        Assert.Equal(8, host.Read().Balance(personal, "coins"));
        await Expect(admin, "/ledger billing resume", "Billing resumed");
        for (int i = 0; i < 6 && host.BillingCalendar.PendingBilling?.Phase != BillingPhase.FinancialState; i++) scheduler.Synchronize();
        await World.SaveNow();
        Assert.True(scheduler.Synchronize());

        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
        await Expect(payer, "/faction membertaxbills \"Command Settlement\"", membership.Id);
        string cash = await Confirmation(payer, $"/faction membertaxpay {membership.Id} inventory", "/faction membertaxpay confirm ");
        await Expect(payer, cash, "funded and held");
        Assert.Equal(29, InventoryPaymentFixture.Value(payer.Player));
        await Expect(payer, "/ledger taxresolve list", "Administrator privilege required");
        await Expect(admin, "/ledger taxresolve info " + membership.Id, membership.Id);
        string refund = await Confirmation(admin, $"/ledger taxresolve {membership.Id} refund \"Closed for review\"", "/ledger taxresolve confirm ");
        await Expect(admin, refund, "refund approved");
        await Expect(payer, "/faction taxlog \"Command Settlement\" membership full", "Refund approved, awaiting claim");
        await Expect(payer, "/faction taxlog \"Command Settlement\" membership incoming", "No entries.");
        await Expect(payer, "/ledger taxrefund", membership.Id);
        await Expect(payer, "/ledger taxrefund " + membership.Id, "refund added");
        await Expect(payer, "/faction taxlog \"Command Settlement\" membership full", "Inventory refund claimed");
        await Expect(payer, "/faction membertaxbills", "payment refunded");
        Assert.Equal(32, InventoryPaymentFixture.Value(payer.Player));

        await Expect(admin, $"/ledger freeze {personal} false \"Cutoff published\"", "unfrozen");
        string land = await Confirmation(payer, $"/parcel taxpay \"Command Parcel\" {parcelCycle.Id} ledger me", "/parcel taxpay confirm ");
        await Expect(payer, land, "credited to the creditor ledger");
        await Expect(payer, "/parcel taxbills \"Command Parcel\"", "Paid");
        await Expect(payer, "/faction soi \"Command Settlement\" upkeep", fee.Id);
        string upkeepCommand = await Confirmation(payer, $"/faction soi \"Command Settlement\" upkeep pay {fee.Id} ledger me",
            "/faction soi \"Command Settlement\" upkeep confirm ");
        await Expect(payer, upkeepCommand, "credited to the creditor ledger");
        Assert.Equal(1, host.Read().Balance(personal, "coins"));
        Assert.Equal(7, host.Read().Balance(host.Read().Ledger(new Party(PartyKind.Server, "server"))!.Id, "coins"));
        Assert.Equal(5, host.Billing!.Read(fee.Id)!.Currencies["coins"].Delivered);
        string treasury = await JournalEconomyCommandScenarios.Say(admin, "/faction taxlog server parcel incoming", "Payment received");
        Assert.Contains("SoI upkeep", treasury);
        Assert.Contains("Command Parcel", treasury);
    }

    private static async Task Expect(ITestPlayer player, string command, string wanted)
    {
        int start = player.Client.ChatLines().Count();
        await player.Say(command);
        Assert.Contains(player.Client.ChatLines().Skip(start), line => line.Contains(wanted, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string> Confirmation(ITestPlayer player, string command, string prefix)
    {
        int start = player.Client.ChatLines().Count();
        await player.Say(command);
        var text = player.Client.ChatLines().Skip(start).SelectMany(line => line.Split('\n')).ToArray();
        return Assert.Single(text, line => line.StartsWith(prefix, StringComparison.Ordinal)).Trim();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S03_UnfreezeQueuesCarriedMembershipCreditWithoutAdvancingTheDay()
    {
        var (factions, parcels, journal, authority) = Open(fresh: true, inventory: true);
        using var host = journal;
        using var territorial = authority;
        using var hooks = new ParcelTaxClockCommands(World.Api, parcels);
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        var payer = await World.JoinPlayer("UnfreezeDues");
        string uid = payer.Player.PlayerUID, creditorId = RuntimeFixture.Id();
        Good(factions.AddFaction(new() { Id = creditorId, Name = "Held settlement", TypeId = "settlement", LeaderUid = uid, MemberUids = [uid] }));
        var creditor = RuntimeFixture.Register(host, new(PartyKind.Faction, creditorId));
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, true, "hold", ContractFixture.Now);
        hooks.Install();
        var scheduler = host.StartBillingCalendar(hooks);
        factions.EditMembershipTaxes(taxes => taxes.Enable(creditorId, new("coins", 3, new(), new(1, 0)), calendar.TotalDays, calendar.DaysPerMonth));
        Cross(calendar, factions.MembershipTaxSnapshot().Active[creditorId].NextCutoff);
        var cycle = Assert.Single(factions.MembershipTaxSnapshot().Cycles);
        Cross(calendar, cycle.DueDay);
        for (int i = 0; i < 6 && host.BillingCalendar!.PendingBilling?.Phase != BillingPhase.FinancialState; i++)
            scheduler.Synchronize();
        await World.SaveNow();
        Assert.True(scheduler.Synchronize());
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1);
        var caller = RuntimeFixture.As(payer);
        var quote = host.BillingInventory!.Preview(caller, cycle.Id, ContractFixture.Now);
        Assert.Equal(3, host.BillingInventory.Confirm(caller, quote.Id, ContractFixture.Now).Currencies["coins"].AvailableHeld);
        Assert.Equal(0, host.Read().Balance(creditor, "coins"));
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, false, "restored", ContractFixture.Now);
        var run = host.BillingCalendar!.PendingBilling!;
        Assert.Equal(cycle.DueDay, run.Day);
        Assert.True(run.DeliveryOnly);
        scheduler.Synchronize();
        Assert.Equal(3, host.Read().Balance(creditor, "coins"));
        Assert.Equal(3, host.Billing!.Read(cycle.Id)!.Currencies["coins"].Delivered);
        await World.SaveNow();
        Assert.True(scheduler.Synchronize());
        Assert.Null(host.BillingCalendar.PendingBilling);
        Assert.Equal(29, InventoryPaymentFixture.Value(payer.Player));

        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, true, "hold again", ContractFixture.Now);
        long nextDay = factions.MembershipTaxSnapshot().Cycles.Single(c => c.Id != cycle.Id).DueDay;
        Cross(calendar, nextDay);
        for (int i = 0; i < 6 && host.BillingCalendar.PendingBilling?.Phase != BillingPhase.FinancialState; i++) scheduler.Synchronize();
        await World.SaveNow();
        Assert.True(scheduler.Synchronize());
        string nextBill = factions.MembershipTaxSnapshot().Cycles.Single(c => c.DueDay == nextDay).Id;
        var second = host.BillingInventory.Preview(caller, nextBill, ContractFixture.Now);
        Assert.Equal(3, host.BillingInventory.Confirm(caller, second.Id, ContractFixture.Now).Currencies["coins"].AvailableHeld);
        host.BillingCalendar.SaveTaxCutoff(new(nextDay, calendar.TotalDays));
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), creditor, false, "reopened during assessment", ContractFixture.Now);
        Assert.True(host.BillingCalendar.HasQueuedDelivery);
        scheduler.Synchronize();
        Assert.False(host.BillingCalendar.HasQueuedDelivery);
        Assert.Equal(6, host.Read().Balance(creditor, "coins"));
        Assert.Equal(3, host.Billing.Read(nextBill)!.Currencies["coins"].Delivered);
        Assert.Equal(26, InventoryPaymentFixture.Value(payer.Player));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S05_NativeBillingSaveRetriesWithoutPublishingASkippedDatabaseWrite()
    {
        var (factions, parcels, journal, authority) = Open(World.Api, fresh: true, inventory: false, batchAttempts: 16,
            JournalBillingPublication.RequestNativeSave);
        using var host = journal;
        using var territorial = authority;
        using var hooks = new ParcelTaxClockCommands(World.Api, parcels);
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        string id = RuntimeFixture.Id();
        const string uid = "billing-save-leader";
        Good(factions.AddFaction(new() { Id = id, Name = "Billing save settlement", TypeId = "settlement", LeaderUid = uid, MemberUids = [uid] }));
        AddInfluence(factions, id, calendar);
        RuntimeFixture.Register(host, new(PartyKind.Faction, id));
        hooks.Install();
        var scheduler = host.StartBillingCalendar(hooks);
        Cross(calendar, Assert.IsType<long>(factions.NextUpkeepCutoff()));
        long cutoff = Assert.Single(factions.InfluenceSnapshot().Influence.Upkeep.Cycles).DueDay;
        var native = host.BillingNativeSave!;
        await World.SaveNow();
        await World.Until(() => native.LastWrite?.Count > 0, timeoutTicks: 500);

        using var fault = new SkipDatabaseWrite(native.Connection);
        Cross(calendar, cutoff);
        Assert.False(scheduler.Synchronize());
        await World.Until(() => fault.Skipped && native.Requests == 1, timeoutTicks: 500);
        Assert.False(scheduler.Synchronize());
        Assert.Equal(cutoff, host.BillingCalendar!.PendingCutoff!.Day);
        Assert.True(Assert.Single(factions.InfluenceSnapshot().Influence.Records).Active);
        Assert.Throws<InvalidOperationException>(() => host.BillingCalendar.RequireFundsAvailable(new(PartyKind.Faction, id), "coins"));

        await World.Until(() => scheduler.Synchronize() && host.BillingCalendar.PendingCutoff == null, timeoutTicks: 1500);
        Assert.Equal(2, native.Requests);
        Assert.False(Assert.Single(factions.InfluenceSnapshot().Influence.Records).Active);
        Assert.Equal(cutoff, Assert.Single(factions.InfluenceSnapshot().Influence.Operations, o => o.Kind == "financial-state").GameDays);
    }

    private sealed class SkipDatabaseWrite : IDisposable
    {
        private static SkipDatabaseWrite? current;
        private readonly Harmony hook = new("ssff.tests.skip-billing-save");
        private readonly IGameDbConnection connection;
        private int skipped;
        internal bool Skipped => Volatile.Read(ref skipped) != 0;

        internal SkipDatabaseWrite(IGameDbConnection connection)
        {
            this.connection = connection;
            current = this;
            hook.Patch(AccessTools.Method(connection.GetType(), nameof(IGameDbConnection.StoreGameData)),
                prefix: new HarmonyMethod(typeof(SkipDatabaseWrite), nameof(Write)) { priority = Priority.First });
        }

        private static bool Write(IGameDbConnection __instance)
        {
            var fault = current;
            return fault == null || !ReferenceEquals(fault.connection, __instance) || Interlocked.Exchange(ref fault.skipped, 1) != 0;
        }

        public void Dispose()
        {
            hook.UnpatchAll(hook.Id);
            current = null;
        }
    }

    internal static void Cross(GameCalendar calendar, long boundary)
    {
        calendar.Add((float)((boundary - 0.02 - calendar.TotalDays) * calendar.HoursPerDay));
        calendar.Start();
        calendar.Tick();
        double advance = Math.Max(0.05, boundary - calendar.TotalDays + 0.05);
        float speed = (float)(advance * calendar.HoursPerDay * 3600 / (0.018 * calendar.CalendarSpeedMul));
        calendar.SetTimeSpeedModifier("journal-billing-test", speed);
        try
        {
            calendar.Start();
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 20) Thread.SpinWait(100);
            calendar.Tick();
            Assert.True(calendar.TotalDays >= boundary);
        }
        finally { calendar.RemoveTimeSpeedModifier("journal-billing-test"); }
    }
}
