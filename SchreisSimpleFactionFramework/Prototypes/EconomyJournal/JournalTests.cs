using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace EconomyJournalPrototype;

internal sealed class MemoryStore : IStore
{
    internal Dictionary<string, byte[]> Data { get; } = new(StringComparer.Ordinal);
    internal Action<string, byte[]>? Before;
    internal Action<string, byte[]>? After;
    internal long BytesWritten;
    internal long Writes;
    internal readonly List<Dictionary<string, byte[]>> Snapshots = new();
    internal bool Capture;
    public byte[]? Read(string key) => Data.TryGetValue(key, out var bytes) ? bytes.ToArray() : null;
    public void Write(string key, byte[] bytes)
    {
        Before?.Invoke(key, bytes);
        Data[key] = bytes.ToArray(); BytesWritten += bytes.Length; Writes++;
        if (Capture) Snapshots.Add(Clone());
        After?.Invoke(key, bytes);
    }
    internal Dictionary<string, byte[]> Clone() => Data.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);
    internal static MemoryStore From(Dictionary<string, byte[]> data)
    {
        var store = new MemoryStore(); foreach (var p in data) store.Data.Add(p.Key, p.Value.ToArray()); return store;
    }
}

public sealed class JournalTests
{
    internal static Payment Request(long amount = 7) => new(Guid.NewGuid().ToString("N"), "alice", "alice", "bob", "coins", amount);
    internal static JournalEngine Create(IStore store, Limits? limits = null)
        => JournalEngine.Create(store, "world", "coins", [
            Account.Create("alice", new Coin("1", "{\"mint\":\"alice\"}", 1, 100)), Account.Create("bob")], limits: limits);

    [Fact]
    public void LedgerMovementPreservesIdentityAndRejectsConflictingReplay()
    {
        var store = new MemoryStore(); var engine = Create(store); var payment = Request();
        engine.Pay(payment); Assert.Equal(93, engine.Inspect("alice").Value); Assert.Equal(7, engine.Inspect("bob").Value);
        Assert.Equal("{\"mint\":\"alice\"}", Assert.Single(engine.Inspect("bob").Coins).Value.Attributes);
        long writes = store.Writes; var receipt = engine.Pay(payment); Assert.Equal(1, receipt.Sequence); Assert.Equal(writes, store.Writes);
        Assert.Throws<InvalidDataException>(() => engine.Pay(payment with { Amount = 8 }));
        Assert.Throws<InvalidDataException>(() => engine.Pay(payment with { Actor = "mallory" }));
        var loaded = JournalEngine.Open(store, "world", "coins"); loaded.Pay(payment);
        Assert.Equal(1, loaded.Sequence); Assert.Equal(93, loaded.Inspect("alice").Value); Assert.Equal(7, loaded.Inspect("bob").Value);
    }

    [Theory]
    [InlineData("zero")] [InlineData("negative")] [InlineData("same")] [InlineData("currency")]
    [InlineData("actor")] [InlineData("id")] [InlineData("insufficient")] [InlineData("missing")]
    public void InvalidOrUnfundableRequestsChangeNoSavedState(string kind)
    {
        var store = new MemoryStore(); var engine = Create(store); var request = Request();
        request = kind switch { "zero" => request with { Amount = 0 }, "negative" => request with { Amount = -1 },
            "same" => request with { To = "alice" }, "currency" => request with { Currency = "other" },
            "actor" => request with { Actor = "" }, "id" => request with { Id = "bad" },
            "insufficient" => request with { Amount = 101 }, "missing" => request with { To = "nobody" }, _ => request };
        long writes = store.Writes;
        Assert.ThrowsAny<Exception>(() => engine.Pay(request));
        Assert.Equal(writes, store.Writes); Assert.Equal(0, engine.Sequence); Assert.Equal(100, engine.Inspect("alice").Value);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void RejectedRootPublicationRestoresExactBytes(bool accepted)
    {
        var store = new MemoryStore(); var engine = Create(store); byte[] original = store.Read(engine.RootKey)!;
        int roots = 0;
        Action<string, byte[]> fault = (key, _) => { if (key == engine.RootKey && ++roots == 1) throw new IOException("root fault"); };
        if (accepted) store.After = fault; else store.Before = fault;
        Assert.Throws<IOException>(() => engine.Pay(Request()));
        store.Before = store.After = null;
        Assert.Equal(2, roots); Assert.Equal(original, store.Read(engine.RootKey));
        Assert.Equal(0, engine.Sequence); Assert.Equal(100, JournalEngine.Open(store, "world", "coins").Inspect("alice").Value);
        engine.Pay(Request()); Assert.Equal(1, engine.Sequence);
    }

    [Fact]
    public void UncertainRestorationBlocksWriterAndReopenDoesNotRepeatAcceptedPayment()
    {
        var store = new MemoryStore(); var engine = Create(store); var payment = Request(); int roots = 0;
        store.Before = (key, _) => { if (key == engine.RootKey && ++roots > 1) throw new IOException("rollback failed"); };
        store.After = (key, _) => { if (key == engine.RootKey) throw new IOException("accepted root fault"); };
        Assert.Throws<RecoveryException>(() => engine.Pay(payment));
        Assert.Throws<RecoveryException>(() => engine.Inspect("alice"));
        Assert.Throws<RecoveryException>(() => engine.Pay(Request()));
        store.Before = store.After = null;
        var loaded = JournalEngine.Open(store, "world", "coins"); loaded.Pay(payment);
        Assert.Equal(1, loaded.Sequence); Assert.Equal(7, loaded.Inspect("bob").Value);
    }

    [Fact]
    public void CheckpointCapturesASequenceWhilePaymentsContinueAndRetainsOldReceipts()
    {
        var store = new MemoryStore(); var engine = Create(store, new(TailEntries: 2)); var first = Request(); engine.Pay(first);
        engine.BeginCheckpoint(); Assert.False(engine.StepCheckpoint(1));
        var second = Request(11); engine.Pay(second);
        while (!engine.StepCheckpoint(1)) { }
        Assert.Equal(1, engine.InspectControl().CheckpointSequence); Assert.Equal(2, engine.Sequence);
        var loaded = JournalEngine.Open(store, "world", "coins", limits: new(TailEntries: 2));
        loaded.Pay(first); loaded.Pay(second);
        Assert.Equal(2, loaded.Sequence); Assert.Equal(82, loaded.Inspect("alice").Value); Assert.Equal(18, loaded.Inspect("bob").Value);
        loaded.BeginCheckpoint(); while (!loaded.StepCheckpoint(1)) { }
        Assert.Empty(loaded.InspectControl().Segments); Assert.Empty(loaded.InspectControl().Tail);
        Assert.Equal(2, JournalEngine.Open(store, "world", "coins", limits: new(TailEntries: 2)).ReceiptCount);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void FailedCheckpointStepLeavesPublishedRootUsableAndAbandonsAdvancedEnumerator(bool accepted)
    {
        var store = new MemoryStore(); var engine = Create(store); engine.Pay(Request()); engine.BeginCheckpoint();
        byte[] before = store.Read(engine.RootKey)!;
        Action<string, byte[]> fail = (key, _) => { if (key != engine.RootKey) throw new IOException("checkpoint page fault"); };
        if (accepted) store.After = fail; else store.Before = fail;
        Assert.Throws<IOException>(() => engine.StepCheckpoint(1)); store.Before = store.After = null;
        Assert.Equal(before, store.Read(engine.RootKey));
        Assert.Throws<InvalidOperationException>(() => engine.StepCheckpoint());
        Assert.Equal(93, JournalEngine.Open(store, "world", "coins").Inspect("alice").Value);
        engine.BeginCheckpoint(); while (!engine.StepCheckpoint(1)) { }
        Assert.Equal(1, engine.InspectControl().CheckpointSequence);
    }

    [Fact]
    public void FailedCheckpointActivationCanRetryWithoutDroppingPaymentsAfterCapture()
    {
        var store = new MemoryStore(); var engine = Create(store); engine.Pay(Request()); engine.BeginCheckpoint(); engine.Pay(Request(9));
        bool failed = false; store.After = (key, _) => { if (key == engine.RootKey && !failed) { failed = true; throw new IOException("activation fault"); } };
        Assert.Throws<IOException>(() => { while (!engine.StepCheckpoint(1)) { } }); store.After = null;
        Assert.Equal(0, engine.InspectControl().CheckpointSequence); Assert.True(engine.StepCheckpoint());
        var loaded = JournalEngine.Open(store, "world", "coins");
        Assert.Equal(2, loaded.Sequence); Assert.Equal(84, loaded.Inspect("alice").Value);
    }

    [Fact]
    public void EveryAcceptedWriteSnapshotDuringRolloverAndCheckpointIsRecoverable()
    {
        var store = new MemoryStore(); var engine = Create(store, new(TailEntries: 1));
        engine.Pay(Request()); store.Capture = true;
        engine.Pay(Request(9)); engine.BeginCheckpoint(); engine.StepCheckpoint(1); engine.Pay(Request(5));
        while (!engine.StepCheckpoint(1)) { }
        Assert.True(store.Snapshots.Count > 6);
        foreach (var snapshot in store.Snapshots)
        {
            var loaded = JournalEngine.Open(MemoryStore.From(snapshot), "world", "coins", limits: new(TailEntries: 1));
            Assert.Equal(100, loaded.Inspect("alice").Value + loaded.Inspect("bob").Value);
            Assert.Contains(loaded.Inspect("bob").Value, new long[] { 7, 16, 21 });
        }
    }

    [Theory]
    [InlineData("missing-page")] [InlineData("corrupt-page")] [InlineData("wrong-world")]
    [InlineData("wrong-currency")] [InlineData("missing-root")] [InlineData("bad-root")]
    [InlineData("sequence")] [InlineData("missing-receipts")]
    public void IncompleteOrCorruptPublishedStateFailsClosed(string fault)
    {
        var store = new MemoryStore(); var engine = Create(store); engine.Pay(Request()); engine.BeginCheckpoint(); while (!engine.StepCheckpoint(1)) { }
        var root = engine.InspectControl();
        switch (fault)
        {
            case "missing-page": store.Data.Remove(root.Accounts[0].Key); break;
            case "corrupt-page": store.Data[root.Accounts[0].Key][0] = (byte)'!'; break;
            case "missing-root": store.Data.Remove(engine.RootKey); break;
            case "bad-root": store.Data[engine.RootKey] = [0, 1, 2]; break;
            case "sequence": store.Data[engine.RootKey] = Encoding.Bytes(root with { Sequence = 99 }); break;
            case "missing-receipts": store.Data[engine.RootKey] = Encoding.Bytes(root with { Receipts = [], ReceiptCount = 0 }); break;
        }
        Assert.ThrowsAny<Exception>(() => JournalEngine.Open(store, fault == "wrong-world" ? "another" : "world",
            fault == "wrong-currency" ? "another" : "coins"));
    }

    [Fact]
    public void JournalDoesNotAcceptValuePreservingCoinReplacement()
    {
        var store = new MemoryStore(); var engine = Create(store); engine.Pay(Request());
        var root = engine.InspectControl(); var movement = root.Tail[0]; var credit = movement.Changes[1];
        var forged = new Coin("different", "{}", 1, 7);
        var after = credit.After with { Coins = ImmutableSortedDictionary<string, Coin>.Empty.Add(forged.Identity, forged) };
        movement.Changes[1] = credit with { After = after };
        store.Data[engine.RootKey] = Encoding.Bytes(root);
        Assert.Throws<InvalidDataException>(() => JournalEngine.Open(store, "world", "coins"));
    }

    [Fact]
    public void MixedGenerationWithNewRootButMissingCheckpointPageNeverFallsBackToEmptyBalances()
    {
        var store = new MemoryStore(); var engine = Create(store); engine.Pay(Request()); var old = store.Clone();
        engine.BeginCheckpoint(); while (!engine.StepCheckpoint(1)) { }
        old[engine.RootKey] = store.Read(engine.RootKey)!;
        Assert.Throws<RecoveryException>(() => JournalEngine.Open(MemoryStore.From(old), "world", "coins"));
    }

    [Fact]
    public void StaleSecondWriterCannotOverwriteAnotherCommittedMovement()
    {
        var store = new MemoryStore(); var first = Create(store); var stale = JournalEngine.Open(store, "world", "coins");
        first.Pay(Request()); Assert.Throws<InvalidDataException>(() => stale.Pay(Request(3)));
        Assert.Equal(7, JournalEngine.Open(store, "world", "coins").Inspect("bob").Value);
    }

    [Fact]
    public void SegmentCapacityAppliesBackpressureUntilCheckpointCompletes()
    {
        var limits = new Limits(TailEntries: 1, Segments: 1); var store = new MemoryStore(); var engine = Create(store, limits);
        engine.Pay(Request(1)); engine.BeginCheckpoint(); engine.Pay(Request(1));
        Assert.Throws<InvalidOperationException>(() => engine.Pay(Request(1))); Assert.Equal(2, engine.Sequence);
        while (!engine.StepCheckpoint(1)) { }
        engine.Pay(Request(1)); Assert.Equal(3, engine.Sequence);
        Assert.Equal(97, JournalEngine.Open(store, "world", "coins", limits: limits).Inspect("alice").Value);
    }

    [Fact]
    public void OversizedMovementRejectsBeforePublication()
    {
        var limits = new Limits(TailBytes: 1024, PageBytes: 8192); var store = new MemoryStore();
        var engine = JournalEngine.Create(store, "world", "coins", [
            Account.Create("alice", new Coin("1", new string('x', 1500), 1, 100)), Account.Create("bob")], limits: limits);
        long writes = store.Writes;
        Assert.Throws<InvalidDataException>(() => engine.Pay(Request())); Assert.Equal(writes, store.Writes);
        Assert.Equal(100, engine.Inspect("alice").Value);
    }

    [Fact]
    public void UnreferencedOrphanAndOldCheckpointPagesAreNotReadOnOpen()
    {
        var store = new MemoryStore(); var engine = Create(store); var old = engine.InspectControl();
        engine.Pay(Request()); engine.BeginCheckpoint(); while (!engine.StepCheckpoint(1)) { }
        store.Data[old.Accounts[0].Key] = [0]; store.Data["unreferenced-orphan"] = [0];
        Assert.Equal(93, JournalEngine.Open(store, "world", "coins").Inspect("alice").Value);
    }
}
