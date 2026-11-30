using System.Reflection;
using Atlas.XUnit;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace EconomyJournalPrototype;

public sealed class StageOrderer : ITestCaseOrderer
{
    public IEnumerable<T> OrderTestCases<T>(IEnumerable<T> cases) where T : ITestCase
        => cases.OrderBy(c => c.TestMethod.Method.Name, StringComparer.Ordinal);
}

[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class NativeJournalRestartScenarios : AtlasScenarioBase
{
    private static string world = "";
    private static Payment first = null!;
    private static Payment second = null!;
    private static Payment third = null!;

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveCommittedJournalWithAnUnfinishedCheckpoint()
    {
        world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        using var store = new SaveBufferedStore(World.Api);
        var engine = JournalEngine.Create(store, world, "coins", [
            Account.Create("alice", new Coin("1", "{\"mint\":4,\"shape\":-6}", 1, 100)), Account.Create("bob")], "native");
        first = JournalTests.Request(); engine.Pay(first); engine.BeginCheckpoint();
        Assert.False(engine.StepCheckpoint(1)); // Staged page is an orphan until activation.
        Assert.Equal(0, engine.InspectControl().CheckpointSequence);
        await World.SaveNow();
        Assert.Equal(93, JournalEngine.Open(store, world, "coins", "native").Inspect("alice").Value);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartReplaysOnceAndSavesNewCheckpointWithConcurrentPayments()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        using var store = new SaveBufferedStore(World.Api);
        var engine = JournalEngine.Open(store, world, "coins", "native");
        engine.Pay(first); Assert.Equal(1, engine.Sequence); Assert.Equal(7, engine.Inspect("bob").Value);
        Assert.Equal("{\"mint\":4,\"shape\":-6}", Assert.Single(engine.Inspect("bob").Coins).Value.Attributes);
        engine.BeginCheckpoint(); Assert.False(engine.StepCheckpoint(1));
        second = JournalTests.Request(11); engine.Pay(second);
        while (!engine.StepCheckpoint(1)) { }
        third = JournalTests.Request(5); engine.Pay(third);
        Assert.Equal(1, engine.InspectControl().CheckpointSequence);
        Assert.Equal(3, engine.Sequence); await World.SaveNow();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_RestartLoadsCheckpointAndTailAndRejectsAllDuplicatePayments()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        using var store = new SaveBufferedStore(World.Api);
        var engine = JournalEngine.Open(store, world, "coins", "native");
        engine.Pay(first); engine.Pay(second); engine.Pay(third);
        Assert.Equal(3, engine.Sequence); Assert.Equal(77, engine.Inspect("alice").Value); Assert.Equal(23, engine.Inspect("bob").Value);
        Assert.Throws<InvalidDataException>(() => engine.Pay(first with { Amount = 99 }));
        engine.BeginCheckpoint(); while (!engine.StepCheckpoint(1)) { }
        await World.SaveNow();
    }
}

public sealed class NativeJournalFailureScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PaymentsAfterTheSaveCallbackRemainPrivateUntilTheNextNativeSave()
    {
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var native = new NativeStore(World.Api.WorldManager.SaveGame);
        using var buffer = new SaveBufferedStore(World.Api);
        var engine = JournalEngine.Create(buffer, world, "coins", [Account.Create("alice", new Coin("1", "{}", 1, 100)), Account.Create("bob")], "freeze");
        await World.SaveNow(); engine.Pay(JournalTests.Request());
        Assert.Equal(0, JournalEngine.Open(native, world, "coins", "freeze").Sequence);
        int callbacks = 0;
        void DuringSave()
        {
            callbacks++; byte[] frozen = native.Read(engine.RootKey)!;
            engine.Pay(JournalTests.Request(9)); engine.BeginCheckpoint(); engine.StepCheckpoint(1);
            Assert.Equal(frozen, native.Read(engine.RootKey));
        }
        World.Api.Event.GameWorldSave += DuringSave;
        try { await World.SaveNow(); }
        finally { World.Api.Event.GameWorldSave -= DuringSave; }
        Assert.Equal(1, callbacks); Assert.Equal(2, engine.Sequence);
        Assert.Equal(1, JournalEngine.Open(native, world, "coins", "freeze").Sequence);
        while (!engine.StepCheckpoint(1)) { }
        await World.SaveNow();
        Assert.Equal(2, JournalEngine.Open(native, world, "coins", "freeze").Sequence);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task BufferedNativePublicationFailureRestoresRootAndBlocksFurtherPayments()
    {
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var native = new FaultStore(new NativeStore(World.Api.WorldManager.SaveGame));
        using var buffer = new SaveBufferedStore(World.Api, native);
        var engine = JournalEngine.Create(buffer, world, "coins", [Account.Create("alice", new Coin("1", "{}", 1, 100)), Account.Create("bob")], "bufferfault");
        await World.SaveNow(); byte[] previous = native.Read(engine.RootKey)!;
        engine.Pay(JournalTests.Request()); engine.BeginCheckpoint(); while (!engine.StepCheckpoint(1)) { }
        bool failed = false;
        native.After = key => { if (key == engine.RootKey && !failed) { failed = true; throw new IOException("Accepted buffered native publication fault."); } };
        // Exercise the same flush used by GameWorldSave without letting the engine swallow a deliberate callback exception.
        Assert.Throws<RecoveryException>(() => buffer.Flush()); native.After = null;
        Assert.True(failed); Assert.Equal(previous, native.Read(engine.RootKey));
        Assert.Equal(0, JournalEngine.Open(native, world, "coins", "bufferfault").Sequence);
        Assert.Throws<RecoveryException>(() => engine.Pay(JournalTests.Request()));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AcceptedNativeRootWriteRestoresAndSurvivesNativeSave()
    {
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var store = new FaultStore(new NativeStore(World.Api.WorldManager.SaveGame));
        var engine = JournalEngine.Create(store, world, "coins", [Account.Create("alice", new Coin("1", "{}", 1, 100)), Account.Create("bob")], "fault");
        byte[] before = store.Read(engine.RootKey)!; int roots = 0;
        store.After = key => { if (key == engine.RootKey && ++roots == 1) throw new IOException("Accepted native write fault."); };
        Assert.Throws<IOException>(() => engine.Pay(JournalTests.Request())); store.After = null;
        Assert.Equal(2, roots); Assert.Equal(before, store.Read(engine.RootKey));
        await World.SaveNow();
        var loaded = JournalEngine.Open(store, world, "coins", "fault");
        Assert.Equal(0, loaded.Sequence); Assert.Equal(100, loaded.Inspect("alice").Value);
    }

    private sealed class FaultStore(IStore inner) : IStore
    {
        internal Action<string>? After;
        public byte[]? Read(string key) => inner.Read(key);
        public void Write(string key, byte[] bytes) { inner.Write(key, bytes); After?.Invoke(key); }
    }
}
