using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Xunit;
using J = FactionFramework.EconomyJournal;

namespace EconomyJournalPrototype;

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class CoordinatorRestartScenarios : AtlasScenarioBase
{
    private static string world = "";
    private static (string Id, JournalRequest Request, RequestReceipt Receipt) held;
    private static (string Id, JournalRequest Request, RequestReceipt Receipt) direct;
    private static string refund = "";

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveRealCoordinatorWithHeldFundsAndUnfinishedCheckpoint()
    {
        Assert.Null(World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>());
        world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        using var store = new WorldSaveJournalStore(World.Api);
        var bank = CoordinatorFixture.Create(store, limits: new(RecordsPerStep: 1), world: world);
        held = CoordinatorFixture.Pay(bank, held: true);
        Assert.True(bank.BeginCheckpoint()); Assert.False(bank.StepCheckpoint());
        direct = CoordinatorFixture.Pay(bank, 5); CoordinatorFixture.Check(bank);
        Assert.Null(World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
        await World.SaveNow(); Assert.NotNull(World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
        Assert.Equal(88, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(5, bank.Read().Balance(CoordinatorFixture.B, "coins"));
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartReplaysFundingAndCommitsDeliveryAndRefundDuringCheckpoint()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        using var store = new WorldSaveJournalStore(World.Api); var policy = new CoordinatorPolicy();
        var bank = JournalCoordinator.Open(store, policy, world, new(RecordsPerStep: 1));
        Assert.Equal(0, policy.Authorizations); Assert.Equal(0, policy.Movements); Assert.Equal(0, policy.Evidence);
        bank.Submit(held.Request, 0, [], ContractFixture.Now); bank.Submit(direct.Request, 0, [], ContractFixture.Now);
        Assert.Equal(88, bank.Read().Balance(CoordinatorFixture.A, "coins"));
        Assert.True(bank.BeginCheckpoint()); Assert.False(bank.StepCheckpoint());
        var view = bank.Read(); var coin = view.Account(CoordinatorFixture.B, "coins")!.Coins.Values.Single();
        var delivery = new J.MoneyMovement([new(new(EndpointKind.Held, held.Id), "coins", -7), new(new(EndpointKind.Ledger, CoordinatorFixture.B), "coins", 7)],
            [new(CoordinatorFixture.B, "coins", coin.Id, coin, coin with { Quantity = coin.Quantity + 7 })], [],
            [new(CoordinatorFixture.B, "coins", view.Ledger(CoordinatorFixture.B)!.Revision, view.Account(CoordinatorFixture.B, "coins")!.Revision)], view.CatalogueHash);
        CoordinatorFixture.Submit(bank, held.Id, new HeldDelivered(delivery));
        refund = Guid.NewGuid().ToString("N");
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.Refund, 2, ContractFixture.Bob, ContractFixture.Alice) with {
            OriginalTransactionId = direct.Id, RefundSource = RefundSource.Recipient };
        CoordinatorFixture.Submit(bank, refund, new TransactionOpened(terms), new FundingCommitted(
            CoordinatorFixture.Move(bank, refund, 2, CoordinatorFixture.B, CoordinatorFixture.A), false, null));
        while (!bank.StepCheckpoint()) { }
        Assert.Equal(90, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(10, bank.Read().Balance(CoordinatorFixture.B, "coins"));
        Assert.Equal(6, bank.AuditHistory().Count()); CoordinatorFixture.Check(bank); await World.SaveNow();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_RestartKeepsGrossAmountsRefundsHistoryAndDuplicateProtection()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        using var store = new WorldSaveJournalStore(World.Api); var policy = new CoordinatorPolicy();
        var bank = JournalCoordinator.Open(store, policy, world);
        Assert.Equal(0, policy.Movements); Assert.Equal(0, policy.Evidence);
        Assert.Equal(90, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(10, bank.Read().Balance(CoordinatorFixture.B, "coins"));
        var original = bank.Read().Transaction(direct.Id)!; Assert.Equal(5, original.Currencies["coins"].Collected);
        Assert.Equal(5, original.Currencies["coins"].Delivered); Assert.Equal(2, original.Currencies["coins"].Refunded);
        Assert.NotNull(bank.Read().Transaction(refund)!.FinalizedUtc);
        bank.Submit(direct.Request, 0, [], ContractFixture.Now); Assert.Equal(90, bank.Read().Balance(CoordinatorFixture.A, "coins"));
        Assert.Equal(6, bank.AuditHistory().Count()); CoordinatorFixture.Checkpoint(bank); CoordinatorFixture.Check(bank); await World.SaveNow();
    }
}

public sealed class CoordinatorNativeFailureScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ForeignNativeRootIsPreservedAndBlocksTheStoreInsteadOfBeingOverwritten()
    {
        var raw = new NativeJournalData(World.Api.WorldManager.SaveGame);
        using var store = new WorldSaveJournalStore(World.Api, raw);
        var bank = CoordinatorFixture.Create(store, world: World.Api.WorldManager.SaveGame.SavegameIdentifier);
        await World.SaveNow(); CoordinatorFixture.Pay(bank);
        byte[] foreign = System.Text.Encoding.UTF8.GetBytes("foreign root evidence");
        raw.Write(JournalPersistence.RootKey, foreign);
        Assert.Throws<JournalRecoveryException>(() => store.Flush());
        Assert.Equal(foreign, raw.Read(JournalPersistence.RootKey));
        Assert.Throws<JournalRecoveryException>(() => CoordinatorFixture.Pay(bank));
        Assert.NotEqual(foreign, store.CopyPendingForReview()[JournalPersistence.RootKey]);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SaveCallbackFreezesNativeImageWhileLogicalPaymentsContinue()
    {
        using var store = new WorldSaveJournalStore(World.Api);
        Assert.Throws<InvalidOperationException>(() => new WorldSaveJournalStore(World.Api));
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var bank = CoordinatorFixture.Create(store, world: world); await World.SaveNow(); CoordinatorFixture.Pay(bank);
        byte[]? frozen = null; int callbacks = 0;
        void DuringSave()
        {
            callbacks++; frozen = World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey).ToArray();
            CoordinatorFixture.Pay(bank, 5);
            Assert.Equal(frozen, World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
        }
        World.Api.Event.GameWorldSave += DuringSave;
        try { await World.SaveNow(); } finally { World.Api.Event.GameWorldSave -= DuringSave; }
        Assert.Equal(1, callbacks); Assert.Equal(8, bank.Read().Sequence);
        Assert.Equal(6, JournalPersistence.DecodeManifest(world, frozen).LastSequence);
        await World.SaveNow(); Assert.Equal(8, JournalPersistence.DecodeManifest(world, World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey)).LastSequence);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task NativeAcceptedWriteFailureRetainsPrivateEvidenceAndStopsFurtherSpending()
    {
        var raw = new FaultingNative(new NativeJournalData(World.Api.WorldManager.SaveGame));
        using var store = new WorldSaveJournalStore(World.Api, raw);
        var bank = CoordinatorFixture.Create(store, world: World.Api.WorldManager.SaveGame.SavegameIdentifier); await World.SaveNow();
        byte[] previous = raw.Read(JournalPersistence.RootKey)!; CoordinatorFixture.Pay(bank); int roots = 0;
        raw.After = key => { if (key == JournalPersistence.RootKey && ++roots == 1) throw new IOException("Injected accepted native publication failure."); };
        Assert.Throws<JournalRecoveryException>(() => store.Flush()); raw.After = null;
        Assert.Equal(previous, raw.Read(JournalPersistence.RootKey)); Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins"));
        Assert.NotEqual(previous, store.CopyPendingForReview()[JournalPersistence.RootKey]);
        Assert.Throws<JournalRecoveryException>(() => CoordinatorFixture.Pay(bank)); Assert.NotNull(store.Failure);
        // The deliberately faulted callback is removed by Dispose before native shutdown.
    }

    private sealed class FaultingNative(IJournalNativeData inner) : IJournalNativeData
    {
        internal Action<string>? After;
        public byte[]? Read(string key) => inner.Read(key);
        public void Write(string key, byte[] value) { inner.Write(key, value); After?.Invoke(key); }
    }
}
