using Xunit;

namespace EconomyJournalPrototype;

public sealed class SaveBufferTests
{
    [Fact]
    public void PaymentsAndCheckpointStepsDoNotMutateNativeKeysDuringBackgroundEnumeration()
    {
        var native = new MemoryStore(); using var buffer = new SaveBufferedStore(native);
        var engine = JournalTests.Create(buffer, new(TailEntries: 1)); buffer.Flush();
        var keys = native.Data.Keys.ToArray(); long writes = native.Writes;
        engine.Pay(JournalTests.Request()); engine.BeginCheckpoint(); engine.StepCheckpoint(1);
        engine.Pay(JournalTests.Request(9)); while (!engine.StepCheckpoint(1)) { }
        Assert.Equal(writes, native.Writes);
        var serializedImage = new MemoryStore();
        foreach (string key in keys) serializedImage.Data[key] = native.Read(key)!;
        var before = JournalEngine.Open(serializedImage, "world", "coins", limits: new(TailEntries: 1));
        Assert.Equal(0, before.Sequence); Assert.Equal(100, before.Inspect("alice").Value);
        buffer.Flush();
        var after = JournalEngine.Open(native, "world", "coins", limits: new(TailEntries: 1));
        Assert.Equal(2, after.Sequence); Assert.Equal(84, after.Inspect("alice").Value);
    }

    [Fact]
    public void DirectMultiKeyPublicationCanExposeNewRootAfterEnumeratingAnOlderPageSet()
    {
        var native = new MemoryStore(); var engine = JournalTests.Create(native, new(TailEntries: 1));
        engine.Pay(JournalTests.Request()); string[] keys = native.Data.Keys.ToArray();
        var serializedImage = new MemoryStore();
        foreach (string key in keys.Where(k => k != engine.RootKey)) serializedImage.Data[key] = native.Read(key)!;
        // An allowed interleaving for a non-snapshot dictionary enumeration.
        engine.Pay(JournalTests.Request(9));
        serializedImage.Data[engine.RootKey] = native.Read(engine.RootKey)!;
        Assert.Throws<RecoveryException>(() => JournalEngine.Open(serializedImage, "world", "coins", limits: new(TailEntries: 1)));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void FailedNativeSaveRestoresPriorRootAndBlocksBuffer(bool accepted)
    {
        var native = new MemoryStore(); using var buffer = new SaveBufferedStore(native);
        var engine = JournalTests.Create(buffer); buffer.Flush(); byte[] previous = native.Read(engine.RootKey)!;
        engine.Pay(JournalTests.Request()); engine.BeginCheckpoint(); while (!engine.StepCheckpoint(1)) { }
        int roots = 0;
        Action<string, byte[]> fail = (key, _) => { if (key == engine.RootKey && ++roots == 1) throw new IOException("save fault"); };
        if (accepted) native.After = fail; else native.Before = fail;
        Assert.Throws<RecoveryException>(() => buffer.Flush()); native.Before = native.After = null;
        Assert.Equal(previous, native.Read(engine.RootKey)); Assert.Equal(0, JournalEngine.Open(native, "world", "coins").Sequence);
        Assert.Throws<RecoveryException>(() => engine.Pay(JournalTests.Request()));
        Assert.Throws<RecoveryException>(() => buffer.Flush());
    }
}
