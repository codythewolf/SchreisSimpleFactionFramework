using System.Text;
using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class RegistryReadEncodingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplayProjectionPreservesAllStatesWithoutExposingOrMutatingEvidence(bool archived)
    {
        foreach (var state in Enum.GetValues<TransactionState>())
        {
            var world = new FactionWorldData(); world.Economy.Revision = 17;
            var record = new EconomyTransaction { Id = "target", Operation = "payment", Actor = "alice", Request = "quoted \"request\"", State = state, Outcome = "original outcome" };
            if (archived) world.Economy.ArchivedTransactions.Add(new() { Summary = record, LedgerDeltas = [new("ledger", "coins", 1)] });
            else world.Economy.Transactions.Add(record);
            string bytes = JsonSerializer.Serialize(world);
            var read = new EconomyReadState(world);
            var projection = read.TransactionReplay("target")!;
            Assert.Equal(new EconomyTransactionReplayRead("payment", "alice", "quoted \"request\"", state, "original outcome"), projection);
            Assert.Null(read.TransactionReplay("missing"));
            Assert.Equal(bytes, JsonSerializer.Serialize(world));
            Assert.Null(record.ArchivedDeltas);
            record.Actor = "changed"; record.Request = null; record.Outcome = "changed";
            Assert.Equal("alice", projection.Actor); Assert.Equal("original outcome", projection.Outcome);
            Assert.Equal("quoted \"request\"", projection.Request);
        }
    }

    [Fact]
    public void ReplayLookupRejectsAmbiguousIdsAcrossLiveAndArchivedEvidence()
    {
        var world = new FactionWorldData();
        world.Economy.Transactions.Add(new() { Id = "duplicate" });
        world.Economy.ArchivedTransactions.Add(new() { Summary = new() { Id = "duplicate" } });
        Assert.Throws<InvalidOperationException>(() => new EconomyReadState(world).TransactionReplay("duplicate"));
    }

    [Fact]
    public void PublishedReadRevisionRemainsBoundToItsSource()
    {
        var world = new FactionWorldData(); world.Economy.Revision = 7;
        var before = new EconomyReadState(world);
        var next = world.Copy(); next.Economy.Revision = 8;
        Assert.Equal(7, before.Revision);
        Assert.Equal(8, new EconomyReadState(next).Revision);
    }

    [Fact]
    public void DirectUtf8WorldSerializationMatchesLegacyEncodingForEscapesUnicodeAndSurrogates()
    {
        foreach (string text in new[] { "", "plain text", "£ Élan 雪 🪙", "quote \" slash \\ newline\n tab\t", "<tag>&'", "\uD800" })
        {
            var world = new FactionWorldData { SchemaVersion = 9 };
            world.Factions.Add(new() { Id = "faction", Name = text });
            world.Economy.Transactions.Add(new() { Actor = text, Reason = text });
            world.Territory.Events.Add(new() { Actor = text, GameDays = 40.502 });
            Assert.Equal(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(world)), JsonSerializer.SerializeToUtf8Bytes(world));
        }
    }
}