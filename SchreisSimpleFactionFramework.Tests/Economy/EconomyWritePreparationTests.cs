using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class EconomyWritePreparationTests
{
    [Fact]
    public void ReplacementCandidatePreservesSerializedFieldsAndDetachesBothInputs()
    {
        var source = new FactionWorldData { SchemaVersion = 1, DiplomacyVersion = 1, CompletedFoundingTransactions = ["founding"] };
        source.Factions.Add(new() { Id = "faction", Name = "Original", MemberUids = ["alice"] });
        source.MembershipTaxes.Drafts["faction"] = new("coins", 2, new() { ["member"] = 3 }, new(1, 1));
        source.Influence.Records.Add(new() { Name = "Original influence" });
        source.Territory.Events.Add(new());
        source.Diplomacy.Relationships.Add(new());
        source.Economy.Ledgers.Add(new() { Id = "old-ledger" });
        var replacement = new EconomyWorldData { Revision = 7 };
        replacement.Ledgers.Add(new() { Id = "new-ledger", Currencies = [new() { Tag = "coins", Coins = [new() { Quantity = 4, UnitValue = 1 }] }] });
        string original = JsonSerializer.Serialize(source), supplied = JsonSerializer.Serialize(replacement);
        var expected = source.Copy(); expected.Economy = replacement.Copy();
        var candidate = source.CopyWithEconomy(replacement);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(candidate));
        candidate.CompletedFoundingTransactions.Clear();
        candidate.Factions[0].MemberUids.Clear();
        candidate.Factions[0].Name = "Changed";
        candidate.MembershipTaxes.Drafts["faction"].RankAmounts.Clear();
        candidate.Influence.Records[0].Name = "Changed";
        candidate.Territory.Events.Clear();
        candidate.Diplomacy.Relationships.Clear();
        candidate.Economy.Ledgers[0].Currencies[0].Coins[0].Quantity = 999;
        Assert.Equal(original, JsonSerializer.Serialize(source));
        Assert.Equal(supplied, JsonSerializer.Serialize(replacement));
    }

    [Theory]
    [InlineData(TransactionState.Pending, "", true, true, true)]
    [InlineData(TransactionState.Review, "", true, true, true)]
    [InlineData(TransactionState.Posted, "review required", true, true, true)]
    [InlineData(TransactionState.Posted, "", true, true, false)]
    [InlineData(TransactionState.Rejected, "rejected", true, true, false)]
    [InlineData(TransactionState.Held, "held", true, true, false)]
    [InlineData(TransactionState.Pending, "", false, true, false)]
    [InlineData(TransactionState.Review, "", true, false, false)]
    public void ScopedInventoryGuardsRetainLiveTransactionEligibility(TransactionState state, string outcome, bool inventory, bool matchingLedger, bool blocked)
    {
        var world = new FactionWorldData();
        world.Economy.Transactions.Add(new() { Id = "guarded", State = state, Outcome = outcome,
            InventoryPlayerUid = inventory ? "alice" : null, LedgerIds = [matchingLedger ? "target" : "other"] });
        var read = new EconomyReadState(world);
        if (blocked) Assert.Contains("guarded", Assert.Throws<RecoveryRequiredException>(() => read.RequireSettledInventory("target")).Message);
        else read.RequireSettledInventory("target");
        read.RequireSettledInventory("unrelated");
    }

    [Theory]
    [InlineData(TransactionState.Posted, "payment", false, true)]
    [InlineData(TransactionState.Pending, "payment", false, false)]
    [InlineData(TransactionState.Rejected, "payment", false, false)]
    [InlineData(TransactionState.Review, "payment", false, false)]
    [InlineData(TransactionState.Held, "tax-collected", true, true)]
    [InlineData(TransactionState.Held, "tax-collected", false, false)]
    [InlineData(TransactionState.Held, "payment", true, false)]
    public void CompletionEvidenceRetainsLiveAndArchivedSemanticsWithoutMutatingReceipts(TransactionState state, string operation, bool tax, bool expected)
    {
        foreach (bool archived in new[] { false, true })
        {
            var world = new FactionWorldData();
            var transaction = new EconomyTransaction { Id = "target", State = state, Operation = operation, Tax = tax ? new("bill") : null };
            var receipt = new EconomyArchiveReceipt { Summary = transaction, LedgerDeltas = [new("ledger", "coins", 1)] };
            if (archived) world.Economy.ArchivedTransactions.Add(receipt); else world.Economy.Transactions.Add(transaction);
            string before = JsonSerializer.Serialize(world);
            var read = new EconomyReadState(world);
            Assert.Equal(expected, read.HasPosted("target"));
            Assert.False(read.HasPosted("missing"));
            Assert.Equal(before, JsonSerializer.Serialize(world));
            Assert.Null(transaction.ArchivedDeltas);
        }
    }
}