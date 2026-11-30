using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalArchiveRestartScenarios : AtlasScenarioBase
{
    private static string world = "", directory = "", removedCommit = "", removedRefund = "";
    private static (string Id, JournalRequest Request, RequestReceipt Receipt) payment;
    private static JournalRequest refundRequest = null!;

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_ArchiveAndRetireNativeCopiesWithoutChangingBalances()
    {
        Assert.Null(World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>());
        world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        directory = Path.Combine(Environment.GetEnvironmentVariable("SSFF_ARCHIVE_OUTPUT") ?? Path.GetTempPath(), "native-restart", JournalPersistence.Hash(world));
        var files = new JournalArchiveFiles(directory); var raw = new NativeJournalData(World.Api.WorldManager.SaveGame);
        using var store = new WorldSaveJournalStore(World.Api); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), world: world, archiveFiles: files);
        payment = CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank); await World.SaveNow();
        removedCommit = ArchiveFixture.References(bank, store, world).Single(p => p.TransactionId == payment.Id).Key;
        byte[] previousRoot = raw.Read(JournalPersistence.RootKey)!;
        Assert.Equal(1, bank.CompactHistory("admin", ArchiveFixture.OldEnough).Commits);
        bank.PrepareRetirement("admin"); await World.SaveNow();
        // The previous published root still needed this native page, so the first
        // cleanup must retain it even though the new root references the archive.
        Assert.NotNull(raw.Read(removedCommit)); Assert.NotEqual(previousRoot, raw.Read(JournalPersistence.RootKey));
        Assert.True(bank.PrepareRetirement("admin").Pages > 0); await World.SaveNow();
        Assert.Null(raw.Read(removedCommit)); Assert.Null(store.LastRetirementError);
        Assert.Equal(3, bank.AuditHistory().Count()); Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins")); CoordinatorFixture.Check(bank);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartUsesReceiptsForDuplicateAndRefundWithoutRestoringNativeAuditDetail()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        var files = new JournalArchiveFiles(directory); var raw = new NativeJournalData(World.Api.WorldManager.SaveGame);
        using var store = new WorldSaveJournalStore(World.Api); var bank = JournalCoordinator.Open(store, ArchiveFixture.Policy(), world, archiveFiles: files);
        Assert.Null(raw.Read(removedCommit)); Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins"));
        bank.Submit(payment.Request, 0, [], ContractFixture.Now); Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins"));
        string id = Guid.NewGuid().ToString("N"); refundRequest = CoordinatorFixture.Request(id);
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.Refund, 2, ContractFixture.Bob, ContractFixture.Alice) with {
            OriginalTransactionId = payment.Id, RefundSource = RefundSource.Recipient };
        bank.Submit(refundRequest, 0, [new TransactionOpened(terms), new FundingCommitted(CoordinatorFixture.Move(bank, id, 2, CoordinatorFixture.B, CoordinatorFixture.A), false, null)], ContractFixture.Now);
        Assert.Equal(95, bank.Read().Balance(CoordinatorFixture.A, "coins")); CoordinatorFixture.Checkpoint(bank); await World.SaveNow();
        removedRefund = ArchiveFixture.References(bank, store, world).Single(p => p.TransactionId == id).Key;
        Assert.Equal(1, bank.CompactHistory("admin", ContractFixture.Now.AddDays(62)).Commits); await World.SaveNow();
        bank.PrepareRetirement("admin"); await World.SaveNow(); Assert.Null(raw.Read(removedRefund));
        Assert.Equal(4, bank.AuditHistory().Count()); CoordinatorFixture.Check(bank);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_RestartRetainsGrossRefundAndTwoVerifiedArchiveBatches()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        using var store = new WorldSaveJournalStore(World.Api);
        var bank = JournalCoordinator.Open(store, ArchiveFixture.Policy(), world, archiveFiles: new JournalArchiveFiles(directory));
        Assert.Null(World.Api.WorldManager.SaveGame.GetData(removedCommit)); Assert.Null(World.Api.WorldManager.SaveGame.GetData(removedRefund));
        long sequence = bank.Read().Sequence; bank.Submit(payment.Request, 0, [], ContractFixture.Now); bank.Submit(refundRequest, 0, [], ContractFixture.Now);
        Assert.Equal(sequence, bank.Read().Sequence); Assert.Equal(95, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(5, bank.Read().Balance(CoordinatorFixture.B, "coins"));
        var gross = bank.Read().Transaction(payment.Id)!.Currencies["coins"];
        Assert.Equal(7, gross.Collected); Assert.Equal(7, gross.Delivered); Assert.Equal(2, gross.Refunded);
        Assert.Equal(2, Directory.GetFiles(directory, "*.json").Length); Assert.Equal(4, bank.AuditHistory().Count());
        CoordinatorFixture.Pay(bank, 1); CoordinatorFixture.Check(bank); await World.SaveNow();
    }
}

public sealed class JournalRetirementNativeScenarios : AtlasScenarioBase
{
    private static string Orphan(WorldSaveJournalStore store, byte[] bytes)
    { string key = JournalPersistence.Prefix + "page:" + JournalPersistence.HashBytes(bytes); store.WriteImmutable(key, bytes); return key; }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FinancialPublicationFailureNeverRunsQueuedRetirement()
    {
        var raw = new FaultingRetirementNative(new NativeJournalData(World.Api.WorldManager.SaveGame));
        using var store = new WorldSaveJournalStore(World.Api, raw); string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var bank = CoordinatorFixture.Create(store, world: world); CoordinatorFixture.Checkpoint(bank);
        string orphan = Orphan(store, [21, 22, 23]); await World.SaveNow(); byte[] previous = raw.Read(JournalPersistence.RootKey)!;
        CoordinatorFixture.Pay(bank); Assert.True(bank.PrepareRetirement("admin").Pages > 0); int roots = 0;
        raw.AfterWrite = key => { if (key == JournalPersistence.RootKey && ++roots == 1) throw new IOException("injected accepted root write fault"); };
        Assert.Throws<JournalRecoveryException>(() => store.Flush()); raw.AfterWrite = null;
        Assert.Equal(0, raw.Removals); Assert.Equal(previous, raw.Read(JournalPersistence.RootKey)); Assert.NotNull(raw.Read(orphan));
        Assert.Throws<JournalRecoveryException>(() => CoordinatorFixture.Pay(bank)); store.Dispose();
        using var reopened = new WorldSaveJournalStore(World.Api);
        Assert.Equal(100, JournalCoordinator.Open(reopened, ArchiveFixture.Policy(), world).Read().Balance(CoordinatorFixture.A, "coins"));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task BoundedCleanupLeavesForeignDataAndCurrentHistoryUntouched()
    {
        using var store = new WorldSaveJournalStore(World.Api); string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var bank = CoordinatorFixture.Create(store, world: world); CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank);
        Orphan(store, [4, 5, 6]); Orphan(store, [7, 8, 9]); await World.SaveNow();
        var raw = new NativeJournalData(World.Api.WorldManager.SaveGame); raw.Write("anothermod:keep", [9]);
        int before = raw.PageKeys().Count(); var result = bank.PrepareRetirement("admin", maxPages: 1);
        Assert.Equal(1, result.Pages); await World.SaveNow(); Assert.Equal(before - 1, raw.PageKeys().Count());
        while (bank.PrepareRetirement("admin").Pages > 0) await World.SaveNow();
        Assert.Equal(new byte[] { 9 }, raw.Read("anothermod:keep")); Assert.Equal(3, bank.AuditHistory().Count()); CoordinatorFixture.Check(bank);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task NewWritesInvalidateRetirementAndCheckpointPagesCannotBeSweptWhileStaged()
    {
        using var store = new WorldSaveJournalStore(World.Api); string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var bank = CoordinatorFixture.Create(store, limits: new(RecordsPerStep: 1), world: world);
        string orphan = Orphan(store, [10, 11, 12]); await World.SaveNow(); Assert.True(bank.PrepareRetirement("admin").Pages > 0);
        CoordinatorFixture.Pay(bank); await World.SaveNow(); Assert.NotNull(World.Api.WorldManager.SaveGame.GetData(orphan));
        bank.BeginCheckpoint(); Assert.False(bank.StepCheckpoint());
        Assert.Throws<InvalidDataException>(() => bank.PrepareRetirement("admin")); while (!bank.StepCheckpoint()) { }
        bank.PrepareRetirement("admin"); await World.SaveNow(); Assert.Null(World.Api.WorldManager.SaveGame.GetData(orphan)); CoordinatorFixture.Check(bank);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MissingArchiveAfterPreparationDefersCleanupWithoutBlockingPayments()
    {
        var files = new ArchiveMemoryFiles(); using var store = new WorldSaveJournalStore(World.Api);
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), world: world, archiveFiles: files);
        var paid = CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank); await World.SaveNow();
        string key = ArchiveFixture.References(bank, store, world).Single(p => p.TransactionId == paid.Id).Key;
        bank.CompactHistory("admin", ArchiveFixture.OldEnough); await World.SaveNow(); bank.PrepareRetirement("admin"); files.Data.Clear();
        await World.SaveNow(); Assert.NotNull(store.LastRetirementError); Assert.Null(store.Failure);
        Assert.NotNull(World.Api.WorldManager.SaveGame.GetData(key)); CoordinatorFixture.Pay(bank, 1); CoordinatorFixture.Check(bank); await World.SaveNow();
        Assert.Equal(92, bank.Read().Balance(CoordinatorFixture.A, "coins"));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task BeforeAndAfterRemovalFaultsOnlyAffectUnreachablePagesAndCanRetry()
    {
        var raw = new FaultingRetirementNative(new NativeJournalData(World.Api.WorldManager.SaveGame));
        using var store = new WorldSaveJournalStore(World.Api, raw); string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var bank = CoordinatorFixture.Create(store, world: world); CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank);
        foreach (bool after in new[] { false, true })
        {
            Orphan(store, after ? [18, 19, 20] : [15, 16, 17]); await World.SaveNow(); bank.PrepareRetirement("admin");
            int attempts = 0; Action fault = () => { if (++attempts == 1) throw new IOException("injected unreachable-page removal fault"); };
            if (after) raw.After = fault; else raw.Before = fault;
            await World.SaveNow(); Assert.NotNull(store.LastRetirementError); Assert.Null(store.Failure); raw.Before = raw.After = null;
            CoordinatorFixture.Pay(bank, 1); CoordinatorFixture.Check(bank); bank.PrepareRetirement("admin"); await World.SaveNow(); Assert.Null(store.LastRetirementError);
        }
        Assert.Equal(91, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(5, bank.AuditHistory().Count());
    }

    private sealed class FaultingRetirementNative(IJournalNativeRetirement inner) : IJournalNativeRetirement
    {
        internal Action? Before, After;
        internal Action<string>? AfterWrite;
        internal int Removals;
        public byte[]? Read(string key) => inner.Read(key);
        public void Write(string key, byte[] bytes) { inner.Write(key, bytes); AfterWrite?.Invoke(key); }
        public IEnumerable<string> PageKeys() => inner.PageKeys();
        public void RemovePage(string key) { Before?.Invoke(); inner.RemovePage(key); Removals++; After?.Invoke(); }
    }
}
