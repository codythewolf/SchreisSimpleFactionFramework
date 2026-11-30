using System.Collections.Immutable;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalInventoryIntentTests
{
    private static (JournalCoordinator Bank, string Root, string Intent) Create()
    {
        var bank = CoordinatorFixture.Create(new CoordinatorStore()); string root = RuntimeFixture.Id(), id = RuntimeFixture.Id();
        CoordinatorFixture.Submit(bank, root, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.Transfer, 7)));
        var input = new JournalInventoryInput("alice", "coins", 7, EvidenceKind.InventoryFunding, new string('A', 64));
        bank.Submit(new(id, root, "alice", "inventory.prepare", JournalInventoryCodec.Input(input)), bank.Read().Transaction(root)!.Revision, [new InventoryIntentRecorded(input)], ContractFixture.Now);
        return (bank, root, id);
    }
    [Fact]
    public void InventoryIntentSurvivesCheckpointAndPinsUntilExplicitCancellation()
    {
        var (bank, root, intent) = Create(); var snapshot = bank.Snapshot(); Assert.True(JournalState.Pinned(snapshot.Transactions.Single(t => t.Id == root)));
        var loaded = JournalState.Load(snapshot); Assert.Equal(intent, loaded.Transactions[root].InventoryPlans!.Single().Key);
        CoordinatorFixture.Submit(bank, root, new InventoryIntentCancelled(intent, "explicit test cancellation"));
        Assert.False(JournalState.Pinned(bank.Read().Transaction(root)!)); Assert.True(JournalState.Load(bank.Snapshot()).Transactions[root].InventoryPlans![intent].Cancelled);
    }
    [Fact]
    public void CheckpointCannotReplaceIntentActorWithoutReplacingItsCommittedRequest()
    {
        var (bank, root, intent) = Create(); var snapshot = bank.Snapshot(); var transaction = snapshot.Transactions.Single(t => t.Id == root);
        var forged = transaction with { InventoryPlans = transaction.InventoryPlans!.SetItem(intent, transaction.InventoryPlans[intent] with { Actor = "mallory" }) };
        var changed = snapshot with { Transactions = snapshot.Transactions.Select(t => t.Id == root ? forged : t).ToImmutableArray() };
        Assert.Throws<InvalidDataException>(() => JournalState.Load(changed));
    }
}
