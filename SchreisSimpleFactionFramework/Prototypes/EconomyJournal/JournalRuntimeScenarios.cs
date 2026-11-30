using System.Collections.Immutable;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace EconomyJournalPrototype;

internal static class RuntimeFixture
{
    internal static Caller Admin => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    internal static Caller As(ITestPlayer player) => new() { Type = EnumCallerType.Player, Player = player.Player };
    internal static string Id() => Guid.NewGuid().ToString("N");
    internal static CurrencyCatalogue Catalogue() => new() { SchemaVersion = 2, Currencies = new() { ["coins"] = new() {
        Enabled = true, DisplayName = "Native test coins", Items = [
            new() { Id = "1", DisplayName = "Copper", BaseUnits = 1, ItemCode = "game:gear-rusty" },
            new() { Id = "2", DisplayName = "Silver", BaseUnits = 8, ItemCode = "game:ingot-copper" },
            new() { Id = "3", DisplayName = "Gold", BaseUnits = 32, ItemCode = "game:gear-temporal" },
            new() { Id = "4", DisplayName = "Alternate silver", BaseUnits = 8, ItemCode = "game:ingot-tin" }
        ] } } };
    internal static string Register(JournalRuntime host, Party owner)
    { string id = Id(); host.Ledgers.Register(Admin, Id(), Id(), id, owner, ContractFixture.Now); return id; }
    internal static void Issue(JournalRuntime host, string ledger, string entry, long quantity)
    {
        host.Ledgers.Freeze(Admin, Id(), Id(), ledger, true, "fixture issuance", ContractFixture.Now);
        host.Ledgers.Issue(Admin, Id(), Id(), ledger, "coins", entry, quantity, "explicit recorded fixture issuance", ContractFixture.Now);
        host.Ledgers.Freeze(Admin, Id(), Id(), ledger, false, "fixture ready", ContractFixture.Now);
    }
}

public sealed class JournalRuntimeScenarios : AtlasScenarioBase
{
    private async Task<ITestPlayer> Ordinary(string name)
    {
        var player = await World.JoinPlayer(name); World.Api.Permissions.SetRole(player.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(player.Player.PlayerUID, Privilege.controlserver, false);
        World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.False(player.Player.HasPrivilege(Privilege.controlserver)); return player;
    }
    private JournalRuntime Host(System.Func<string, FactionRecord?>? factions = null, JournalRuntimeOptions? options = null, JournalWriterLimits? limits = null)
    {
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, factions ?? (_ => null), options ?? new(AllowFreshInitialization: true), limits);
        host.Load(); Assert.True(host.IsReady, host.LoadError?.ToString()); return host;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RealCallerAndNativeChangePlannerPayExactlyAndRetainRequestOutcomes()
    {
        var payer = await Ordinary("JrPayer"); var recipient = await Ordinary("JrRecipient"); using var host = Host();
        string source = RuntimeFixture.Register(host, new(PartyKind.Player, payer.Player.PlayerUID));
        string target = RuntimeFixture.Register(host, new(PartyKind.Player, recipient.Player.PlayerUID)); RuntimeFixture.Issue(host, source, "3", 1);
        string request = RuntimeFixture.Id(), transaction = RuntimeFixture.Id(); int notifications = 0;
        host.Changed += () => notifications++;
        var paid = host.Ledgers.Pay(RuntimeFixture.As(payer), request, transaction, source, target, "coins", 13, ContractFixture.Now);
        Assert.True(paid.Paid); Assert.Equal(19, host.Read().Balance(source, "coins")); Assert.Equal(13, host.Read().Balance(target, "coins"));
        Assert.Equal(1, notifications); Assert.DoesNotContain(host.Read().Account(target, "coins")!.Coins.Values, c => c.EntryId == "4");
        Assert.Equal(5, host.Read().Account(target, "coins")!.Coins.Values.Single(c => c.EntryId == "1").Quantity);
        long sequence = host.Read().Sequence;
        Assert.True(host.Ledgers.Pay(RuntimeFixture.As(payer), request, transaction, source, target, "coins", 13, ContractFixture.Now).Paid);
        Assert.Equal(sequence, host.Read().Sequence); Assert.Equal(1, notifications);
        Assert.ThrowsAny<Exception>(() => host.Ledgers.Pay(RuntimeFixture.As(payer), request, transaction, source, target, "coins", 14, ContractFixture.Now));
        Assert.ThrowsAny<Exception>(() => host.Ledgers.Pay(RuntimeFixture.As(recipient), RuntimeFixture.Id(), RuntimeFixture.Id(), source, target, "coins", 1, ContractFixture.Now));
        var failed = host.Ledgers.Pay(RuntimeFixture.As(payer), RuntimeFixture.Id(), RuntimeFixture.Id(), source, target, "coins", 100, ContractFixture.Now);
        Assert.False(failed.Paid); Assert.Equal(RequestOutcome.Rejected, failed.Attempt.Outcome); Assert.Equal(19, host.Read().Balance(source, "coins"));
        RuntimeFixture.Issue(host, source, "3", 4);
        Assert.Equal(RequestOutcome.Accepted, host.Ledgers.RetryPayment(RuntimeFixture.As(payer), RuntimeFixture.Id(), failed.TransactionId, ContractFixture.Now).Outcome);
        Assert.Equal(47, host.Read().Balance(source, "coins")); Assert.Equal(113, host.Read().Balance(target, "coins")); await World.SaveNow();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FactionRightsAreDirectAndRecoveryBlocksSpendingEvenForItsLeader()
    {
        var leader = await Ordinary("JrLeader"); var officer = await Ordinary("JrOfficer"); var outsider = await Ordinary("JrOutside");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Custom faction", TypeId = "custom", LeaderUid = leader.Player.PlayerUID,
            MemberUids = [leader.Player.PlayerUID, officer.Player.PlayerUID] };
        faction.RankData = FactionRankData.Create(faction, true); faction.RankData.MemberRankIds[officer.Player.PlayerUID] = "officer";
        var rank = FactionRanks.Required(faction, FactionRankKind.Officer); rank.Permissions.Clear(); rank.Permissions.Add(FactionPermission.LedgerPay);
        using var host = Host(id => id == faction.Id ? faction : null);
        string treasury = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id));
        string target = RuntimeFixture.Register(host, new(PartyKind.Player, outsider.Player.PlayerUID)); RuntimeFixture.Issue(host, treasury, "2", 3);
        Assert.True(host.Ledgers.Pay(RuntimeFixture.As(officer), RuntimeFixture.Id(), RuntimeFixture.Id(), treasury, target, "coins", 5, ContractFixture.Now).Paid);
        rank.Permissions.Clear(); long sequence = host.Read().Sequence;
        Assert.ThrowsAny<Exception>(() => host.Ledgers.Pay(RuntimeFixture.As(officer), RuntimeFixture.Id(), RuntimeFixture.Id(), treasury, target, "coins", 1, ContractFixture.Now));
        Assert.Equal(sequence, host.Read().Sequence); faction.RemovalPending = true;
        Assert.ThrowsAny<Exception>(() => host.Ledgers.Pay(RuntimeFixture.As(leader), RuntimeFixture.Id(), RuntimeFixture.Id(), treasury, target, "coins", 1, ContractFixture.Now));
        Assert.ThrowsAny<Exception>(() => host.Ledgers.Pay(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), treasury, target, "coins", 1, ContractFixture.Now));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MaintenanceCoexistsWithWritesAndSynchronousAuditWithoutImplicitCollection()
    {
        var player = await Ordinary("JrMaintenance"); using var host = Host(options: new(AllowFreshInitialization: true, CheckpointAfterPages: 2));
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Player, player.Player.PlayerUID)); RuntimeFixture.Issue(host, ledger, "3", 1);
        long sequence = host.Read().Sequence; var future = ContractFixture.Now.AddDays(40);
        host.Pulse(future); Assert.True(host.IsCheckpointing);
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, true, "while checkpointing", ContractFixture.Now);
        for (int i = 0; i < 200 && host.IsCheckpointing; i++) host.Pulse(future);
        host.Pulse(future); for (int i = 0; i < 200 && host.IsCheckpointing; i++) host.Pulse(future);
        host.Pulse(future); Assert.Null(host.MaintenanceError);
        int events = host.ReadAudit(history => { host.Pulse(future.AddDays(1)); return history.Count(); }); Assert.True(events >= 5);
        Assert.Equal(sequence + 2, host.Read().Sequence); Assert.Equal(32, host.Read().Balance(ledger, "coins")); await World.SaveNow();
        Assert.Throws<InvalidDataException>(() => { _ = host.ReadAudit(_ => Task.CompletedTask); });
        Assert.Throws<InvalidDataException>(() => { _ = host.ReadAudit(history => history); });
        host.Dispose(); Assert.Throws<ObjectDisposedException>(() => host.Read()); await World.Ticks(3);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FreshInitializationAndCatalogueMismatchNeverSilentlyResetData()
    {
        using (var missing = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null))
        { missing.Load(); Assert.False(missing.IsReady); Assert.NotNull(missing.LoadError); }
        using (var host = Host()) { await World.SaveNow(); }
        byte[] saved = World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey).ToArray();
        var different = RuntimeFixture.Catalogue(); different.Currencies["coins"].DisplayName = "Changed configuration";
        using var mismatch = new JournalRuntime(World.Api, () => different, _ => null); mismatch.Load();
        Assert.False(mismatch.IsReady); Assert.NotNull(mismatch.LoadError); Assert.Equal(saved, World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CorruptPriorFrameworkEvidenceIsNotTreatedAsAnEmptyWorld()
    {
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata", new byte[] { 123 });
        using var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null, new(AllowFreshInitialization: true));
        host.Load(); Assert.False(host.IsReady); Assert.NotNull(host.LoadError);
        Assert.Null(World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
        Assert.Equal(new byte[] { 123 }, World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata")); await World.SaveNow();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public void PublishedArchiveEvidencePreventsUnrecordedFreshInitialization()
    {
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        string directory = World.Api.GetOrCreateDataPath("FactionFrameworkJournalArchives/" + JournalPersistence.Hash(world));
        File.WriteAllText(Path.Combine(directory, RuntimeFixture.Id() + ".json"), "uninterpreted prior evidence");
        using var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null, new(AllowFreshInitialization: true));
        host.Load(); Assert.False(host.IsReady); Assert.Contains("Prior framework", host.LoadError!.Message);
        Assert.Null(World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MissingRecoveryProviderBlocksStartupRatherThanIgnoringPreparedWork()
    {
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        using (var store = new WorldSaveJournalStore(World.Api))
        {
            var bank = JournalCoordinator.Create(store, new CoordinatorPolicy(), new(world, 0, JsonSerializer.Serialize(RuntimeFixture.Catalogue()), [], [], [], [], []), false);
            CoordinatorFixture.Submit(bank, RuntimeFixture.Id(), new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.ConditionalPayment, 0)), new ExternalPrepared(RuntimeFixture.Id()));
            await World.SaveNow();
        }
        byte[] saved = World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey).ToArray();
        using var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null); host.Load();
        Assert.False(host.IsReady); Assert.Contains("recovery adapter", host.LoadError!.Message);
        Assert.Equal(saved, World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AdmissionBackpressureStartsCheckpointBeforeAddingAPartialPayment()
    {
        var player = await Ordinary("JrCapacity");
        using var host = Host(options: new(AllowFreshInitialization: true, CheckpointAfterPages: 3), limits: new(MaxJournalPages: 4));
        string first = RuntimeFixture.Register(host, new(PartyKind.Player, player.Player.PlayerUID));
        string second = RuntimeFixture.Register(host, new(PartyKind.Server, "server"));
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), first, true, "capacity", ContractFixture.Now);
        long sequence = host.Read().Sequence;
        Assert.Throws<InvalidOperationException>(() => host.Ledgers.Pay(RuntimeFixture.As(player), RuntimeFixture.Id(), RuntimeFixture.Id(), first, second, "coins", 1, ContractFixture.Now));
        Assert.Equal(sequence, host.Read().Sequence); Assert.True(host.IsCheckpointing);
        for (int i = 0; i < 200 && host.IsCheckpointing; i++) host.Pulse(DateTimeOffset.UtcNow);
        Assert.False(host.IsCheckpointing); await World.SaveNow();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PolicyRejectsForgedActorsAndCurrencyPlansAndAllUnimplementedProviders()
    {
        var player = await Ordinary("JrPolicy"); var catalogue = RuntimeFixture.Catalogue(); var store = new CoordinatorStore();
        var planner = new JournalCurrencyPlanner(World.Api.World); var policy = new JournalLedgerPolicy(World.Api, _ => null, planner, () => { });
        var bank = JournalCoordinator.Create(store, policy, new(ContractFixture.World, 0, JsonSerializer.Serialize(catalogue), [], [], [], [], []), false);
        var adapter = new JournalLedgerAdapter(bank, policy, planner, () => { }, _ => { }); string ledger = RuntimeFixture.Id();
        adapter.Register(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, new(PartyKind.Player, player.Player.PlayerUID), ContractFixture.Now);
        adapter.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, true, "seed", ContractFixture.Now);
        string id = RuntimeFixture.Id(), requestId = RuntimeFixture.Id(); var request = new JournalRequest(requestId, id, "forged", "ledger.issue", JournalLedgerAdapter.Json(new JournalLedgerIssue(ledger, "coins", "2", 1, "test")));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Run(RuntimeFixture.Admin, () => bank.Submit(request, 0, [], ContractFixture.Now)));
        request = request with { Actor = "server" }; var movement = planner.Issue(bank.Read(), requestId, ledger, "coins", "4", 1); // Same value, different intended entry.
        var terms = JournalLedgerAdapter.Terms(JournalTransactionKind.Adjustment, ledger, new(PartyKind.System, "adjustment"), new(PartyKind.Player, player.Player.PlayerUID), "coins", 8);
        Assert.Throws<InvalidDataException>(() => policy.Run(RuntimeFixture.Admin, () => bank.Submit(request, 0, [new TransactionOpened(terms), new AdjustmentCommitted(movement, "test")], ContractFixture.Now)));
        Assert.Equal(0, bank.Read().Balance(ledger, "coins"));
        var unknown = request with { Id = RuntimeFixture.Id(), Action = "parcel.purchase" };
        Assert.Throws<UnauthorizedAccessException>(() => policy.Run(RuntimeFixture.Admin, () => bank.Submit(unknown, 0, [new TransactionOpened(terms)], ContractFixture.Now)));
        Assert.Throws<UnauthorizedAccessException>(() => policy.VerifyEvidence(bank.Read(), null!, null!));
    }
}

public sealed class JournalRuntimeOptionTests
{
    [Theory]
    [InlineData(0, 100)] [InlineData(1024, 100)] [InlineData(64, 0)]
    public void InvalidPacingCannotArmAHost(int pages, int tick)
        => Assert.Throws<InvalidDataException>(() => new JournalRuntimeOptions(CheckpointAfterPages: pages, TickMilliseconds: tick).Validate(new()));
}
