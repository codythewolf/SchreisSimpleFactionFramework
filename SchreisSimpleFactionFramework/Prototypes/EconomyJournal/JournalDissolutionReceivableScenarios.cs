using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class JournalDissolutionSeed
{
    internal string World = "", Creditor = "", Relief = "", Treasurer = "", Payer = "", Kept = "", Paid = "", Waived = "", Parcel = "";
    internal string TreasuryLedger = "", ClosedLedger = "", Confirmation = "", Posting = "";
    internal int Group;
    internal Dictionary<string, Dictionary<string, byte[]>> Files = new();
}

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalDissolutionReceivableScenarios(JournalDissolutionSeed seed) : AtlasScenarioBase, IClassFixture<JournalDissolutionSeed>
{
    private const string Closing = "Closing Journal Treasury";
    private const string Relief = "Closing Journal Relief";
    private ICoreServerAPI Api => World.Api;

    private (FactionService Factions, ParcelService Parcels, JournalRuntime Journal, FactionGroupService Groups, FactionNativeGroupCommandGuard Guard) Open(bool fresh)
    {
        Good(ConfigurationInitialization.Initialize(Api));
        var types = new FactionTypeService(Api, new FactionRequirementService(Api));
        Assert.True(types.Load());
        var factions = new FactionService(Api, types);
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        var parcels = new ParcelService(Api, factions: factions);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        factions.CheckExternalRemoval = parcels.CheckFactionRemoval;
        factions.CheckExternalChanges = parcels.CheckFactionChanges;
        var guard = new FactionNativeGroupCommandGuard(Api, factions);
        guard.Register();
        var groups = new FactionGroupService(Api, factions, guard);
        var removal = new FactionRemovalService(Api, factions, groups);
        var options = new EconomyConfig();
        var domain = new JournalBillingDomain(factions, parcels, options);
        var journal = new JournalRuntime(Api, RuntimeFixture.Catalogue, factions.ParcelOwnerRecord,
            new(AllowFreshInitialization: fresh, TickMilliseconds: 60000, AutomaticArchives: false, InventoryAdapters: true),
            dissolution: JournalDissolutionEnvironment.ForWorld(Api, factions, parcels, options.AllowedDisposalPolicies.Contains, removal), billingDomain: domain);
        journal.Load();
        Assert.True(journal.IsReady, journal.LoadError?.ToString());
        Api.ChatCommands.Create("parcel").RequiresPrivilege(Privilege.chat);
        Api.ChatCommands.Create("faction").RequiresPrivilege(Privilege.chat);
        journal.RegisterBillingCommands();
        journal.RegisterEconomyCommands(reference => factions.ReadEconomy().FactionSnapshot(reference));
        return (factions, parcels, journal, groups, guard);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_ConfirmedRemovalDisbandsNativeGroupAndPostsOneDurableReceivableResolution()
    {
        var (factions, parcels, runtime, groups, guards) = Open(fresh: true);
        using var host = runtime;
        using var guard = guards;
        var leader = await Ordinary("JournalTaxLeader");
        var payer = await Ordinary("JournalTaxDebtor");
        var relief = await Ordinary("JournalTaxRelief");
        seed.World = host.Read().WorldId;
        seed.Treasurer = leader.Player.PlayerUID;
        seed.Payer = payer.Player.PlayerUID;
        seed.Creditor = RuntimeFixture.Id();
        seed.Relief = RuntimeFixture.Id();
        seed.Group = await CreateGroup(groups, leader);
        Good(factions.AddFaction(new() { Id = seed.Creditor, Name = Closing, TypeId = "settlement", LeaderUid = seed.Treasurer,
            MemberUids = [seed.Treasurer], NativeGroupId = seed.Group }));
        Good(factions.AddFaction(new() { Id = seed.Relief, Name = Relief, TypeId = "settlement", LeaderUid = relief.Player.PlayerUID,
            MemberUids = [relief.Player.PlayerUID] }));
        seed.Parcel = RuntimeFixture.Id();
        Good(parcels.RegisterWilderness(seed.Parcel, "Dissolution farm", 0, [ParcelSubplot.Between(160, 160, 162, 162)],
            "player", seed.Payer, seed.Payer, "server", RuntimeFixture.Id()));
        long today = (long)Math.Floor(Api.World.Calendar.TotalDays);
        seed.Kept = Bill(parcels, seed.Creditor, 6, today - 5);
        seed.Paid = Bill(parcels, seed.Creditor, 2, today - 4);
        seed.Waived = Bill(parcels, seed.Relief, 4, today - 3);
        host.Billing!.Synchronize(seed.Kept, ContractFixture.Now);
        host.Billing.Synchronize(seed.Waived, ContractFixture.Now);

        seed.ClosedLedger = RuntimeFixture.Register(host, new(PartyKind.Faction, seed.Creditor));
        RuntimeFixture.Issue(host, seed.ClosedLedger, "3", 1);
        string payerLedger = RuntimeFixture.Register(host, new(PartyKind.Player, seed.Payer));
        RuntimeFixture.Issue(host, payerLedger, "2", 2);
        await Say(payer, $"/ledger dissolve {seed.ClosedLedger} treasury", "Only the faction Leader");
        await Say(leader, $"/ledger disposal {seed.ClosedLedger} policy Server", "settings saved");
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), seed.ClosedLedger, true, "Hold incoming tax", ContractFixture.Now);
        Assert.Equal(2, host.Billing!.Collect(seed.Paid, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].AvailableHeld);
        await Say(leader, $"/ledger dissolve {seed.ClosedLedger} treasury", "Resolve held or unsettled payments");
        var resolution = host.BillingResolution!.Preview(RuntimeFixture.Admin, seed.Paid, TaxPaymentDisposition.Treasury, "Deliver held tax to treasury for review", DateTimeOffset.UtcNow);
        host.BillingResolution.Confirm(RuntimeFixture.Admin, resolution.Id, DateTimeOffset.UtcNow);
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), seed.ClosedLedger, false, "Open closing ledger", ContractFixture.Now);
        await Say(leader, $"/ledger dissolve {seed.ClosedLedger}", "forgive|treasury");

        string preview = await Say(leader, $"/ledger dissolve {seed.ClosedLedger} treasury", seed.Kept);
        Assert.DoesNotContain(seed.Paid, preview);
        string stale = Confirmation(preview);
        string additional = Bill(parcels, seed.Creditor, 1, today - 2);
        await Say(leader, stale, "Dissolution terms changed");
        Assert.False(factions.ParcelOwnerRecord(seed.Creditor)!.RemovalPending);
        Assert.Empty(host.Read().TaxReceivableDispositions);
        string fresh = await Say(leader, $"/ledger dissolve {seed.ClosedLedger} treasury", additional);
        seed.Confirmation = Confirmation(fresh);
        const string shortPrefix = "Confirm within 60 seconds by typing: ";
        string shortForm = Assert.Single(fresh.Split('\n'), line => line.StartsWith(shortPrefix, StringComparison.Ordinal))[shortPrefix.Length..];
        Assert.StartsWith($"/ledger dissolve \"faction:{Closing}\" confirm q-", shortForm);
#if SSFF_DEVELOPER_DIAGNOSTICS
        Good(factions.SetRemovalCompletionFailureTest(Closing, true));
        await Say(leader, shortForm, "Deliberate test failure after native group cleanup");
        Assert.False(Api.Groups.PlayerGroupsById.ContainsKey(seed.Group));
        Assert.Equal(32, host.Read().Balance(seed.ClosedLedger, "coins"));
        Assert.Empty(host.Read().TaxReceivableDispositions);
        await Say(leader, seed.Confirmation, "pending until a world save publishes");
#else
        await Say(leader, shortForm, "pending until a world save publishes");
#endif
        Assert.True(factions.ParcelOwnerRecord(seed.Creditor)!.RemovalPending);
        Assert.False(Api.Groups.PlayerGroupsById.ContainsKey(seed.Group));
        Assert.True(host.Read().Ledger(seed.ClosedLedger)!.Closed);
        var audit = Assert.Single(host.Read().TaxReceivableResolutions);
        Assert.Equal(seed.Treasurer, audit.Actor);
        Assert.Equal(TaxReceivableDisposition.Treasury, audit.Disposition);
        Assert.Equal(new[] { seed.Kept, additional }, audit.Bills.Select(b => b.CycleId));
        Assert.Equal("server", parcels.CurrentTaxCollectionBill(seed.Kept, today)!.CreditorId);
        seed.TreasuryLedger = host.Read().Ledger(new Party(PartyKind.Server, "server"))!.Id;
        Assert.Equal(34, host.Read().Balance(seed.TreasuryLedger, "coins"));
        seed.Posting = host.ReadAudit(commits => Assert.Single(commits, c => c.Request.Action == "dissolution.post").Request.Id);
        Assert.Throws<RecoveryRequiredException>(() => host.Dissolution!.RequireFinalRemoval(seed.Creditor));

        Assert.True(host.PrepareCheckpoint());
        while (host.IsCheckpointing) host.Pulse(DateTimeOffset.UtcNow);
        await SavePlayers(leader, payer, relief);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartFinalizesOnceAndRoutesTheBillToTheTreasury()
    {
        RestoreFiles();
        var (factions, parcels, runtime, _, guards) = Open(fresh: false);
        using var host = runtime;
        using var guard = guards;
        Assert.Equal(seed.World, host.Read().WorldId);
        Assert.Equal(TaxReceivableDisposition.Treasury, host.Read().TaxReceivableDispositions[seed.Kept]);
        Assert.True(factions.ParcelOwnerRecord(seed.Creditor)!.RemovalPending);
        Assert.False(Api.Groups.PlayerGroupsById.ContainsKey(seed.Group));
        Assert.NotNull(host.Read().Transaction(seed.Posting));
        var leader = await World.JoinPlayer("JournalTaxLeader");
        Assert.Equal(seed.Treasurer, leader.Player.PlayerUID);
        await Say(leader, seed.Confirmation, "has been removed");
        Assert.Null(factions.ParcelOwnerRecord(seed.Creditor));
        await Say(leader, seed.Confirmation, "already completed");
        Assert.Equal(34, host.Read().Balance(seed.TreasuryLedger, "coins"));
        Assert.Equal(1, host.ReadAudit(commits => commits.Count(c => c.Request.Action == "dissolution.post")));
        var bill = parcels.CurrentTaxCollectionBill(seed.Kept, (long)Api.World.Calendar.TotalDays)!;
        Assert.Equal("server", bill.CreditorId);
        var posted = host.Billing!.Collect(bill.CycleId, RuntimeFixture.Id(), ContractFixture.Now);
        Assert.Equal(new Party(PartyKind.Server, "server"), posted.Terms.Payee);
        Assert.Equal(6, host.Billing.Deliver(bill.CycleId, RuntimeFixture.Id(), ContractFixture.Now).Currencies["coins"].Delivered);
        Assert.Equal(40, host.Read().Balance(seed.TreasuryLedger, "coins"));
        var log = new ParcelTaxCreditorLog(Api, parcels, factions, host);
        Assert.Contains("Bill reassigned to server treasury", log.Read(seed.Creditor, Closing, false, 1));
        Assert.Contains(seed.Kept, log.Read("server", "Server treasury", true, 1));
        Assert.DoesNotContain(seed.Kept, log.Read(seed.Creditor, Closing, true, 1));

        var relief = await World.JoinPlayer("JournalTaxRelief");
        string owned = RuntimeFixture.Id();
        Good(parcels.RegisterWilderness(owned, "Relief retains land", 0, [ParcelSubplot.Between(180, 180, 181, 181)],
            "faction", seed.Relief, relief.Player.PlayerUID, "server", RuntimeFixture.Id()));
        string account = RuntimeFixture.Register(host, new(PartyKind.Faction, seed.Relief));
        await Say(relief, $"/ledger disposal {account} policy Destroy", "settings saved");
        string rejected = Confirmation(await Say(relief, $"/ledger dissolve {account} forgive", seed.Waived));
        await Say(relief, rejected, "Transfer faction-owned parcels before dissolution");
        Assert.Null(host.Read().Ledger(account)!.DissolutionApproval);
        Assert.False(factions.ParcelOwnerRecord(seed.Relief)!.RemovalPending);
        Assert.DoesNotContain(seed.Waived, host.Read().TaxReceivableDispositions.Keys);
        var record = parcels.Find(owned);
        string taxes = parcels.PreviewTaxTransfer(owned, "player", seed.Payer).Stamp;
        Good(parcels.TransferOwnership(owned, ParcelService.Fingerprint(record), "player", seed.Payer, seed.Payer,
            "server", taxes));
        string confirmation = Confirmation(await Say(relief, $"/ledger dissolve {account} forgive", "Policy: Destroy"));
        await Say(relief, confirmation, "pending until a world save publishes");
        Assert.Equal(TaxReceivableDisposition.Forgive, host.Read().TaxReceivableDispositions[seed.Waived]);
        Assert.Null(parcels.CurrentTaxCollectionBill(seed.Waived, (long)Api.World.Calendar.TotalDays));
        Assert.True(host.Billing.Synchronize(seed.Waived, ContractFixture.Now).Cancelled);
        await World.SaveNow();
        await Say(relief, confirmation, "has been removed");
        Assert.Null(factions.ParcelOwnerRecord(seed.Relief));
        Assert.Equal(40, host.Read().Balance(seed.TreasuryLedger, "coins"));
        Assert.Empty(factions.EconomySnapshot().TaxReceivableResolutions);
        Assert.Contains("Bill forgiven", log.Read(seed.Relief, Relief, false, 1));
    }

    private string Bill(ParcelService parcels, string creditor, long amount, long start)
    {
        var world = parcels.Snapshot();
        var cycle = world.Taxes.StartCycle(parcels.Find(seed.Parcel), creditor, new("coins", amount, 0), start, start + 1);
        world.Taxes.Issue(cycle.Id, (long)Api.World.Calendar.TotalDays);
        Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(world));
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        return cycle.Id;
    }

    private async Task<int> CreateGroup(FactionGroupService groups, ITestPlayer leader)
    {
        FactionOperationResult? result = null;
        int? id = null;
        groups.CreateOwnedGroup(new() { Caller = RuntimeFixture.As(leader), RawArgs = new CmdArgs("") }, "FF_JournalTest", (created, group) =>
        {
            id = group;
            result = created;
        });
        await World.Until(() => result != null, timeoutTicks: 600);
        Good(result!);
        return id!.Value;
    }

    private async Task<ITestPlayer> Ordinary(string name)
    {
        var player = await World.JoinPlayer(name);
        Api.Permissions.SetRole(player.Player, "suplayer");
        Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
        return player;
    }

    private async Task SavePlayers(params ITestPlayer[] players)
    {
        foreach (var player in players) player.Player.Disconnect();
        await World.Until(() => players.All(p => !p.IsConnected));
        await World.Ticks(3);
        await World.SaveNow();
        var server = (ServerMain)Api.World;
        await World.Until(() => !server.PlayerDataManager.playerDataDirty && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
        foreach (string part in new[] { "Playerdata", "ModConfig" })
        {
            string path = Api.GetOrCreateDataPath(part);
            seed.Files[part] = Directory.EnumerateFiles(path, "*.json", SearchOption.AllDirectories)
                .ToDictionary(file => Path.GetRelativePath(path, file), File.ReadAllBytes);
        }
    }

    private void RestoreFiles()
    {
        foreach (var (part, files) in seed.Files)
        {
            string path = Api.GetOrCreateDataPath(part);
            foreach (var (relative, bytes) in files)
            {
                string target = Path.Combine(path, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, bytes);
            }
        }
    }

    private static string Confirmation(string reply) => Assert.Single(reply.Split('\n'), line => line.StartsWith("/ledger dissolve ", StringComparison.Ordinal)).Trim();
    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);
}
