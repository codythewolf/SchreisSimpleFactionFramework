using System.Collections.Immutable;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalParcelReservationTests
{
    private static (JournalCoordinator Bank, string Root, FundingReservation Reservation) Reserved(CoordinatorStore store)
    {
        var bank = CoordinatorFixture.Create(store); string root = RuntimeFixture.Id(); var read = bank.Read(); var coin = Assert.Single(read.Account(CoordinatorFixture.A, "coins")!.Coins.Values);
        var reservation = new FundingReservation(RuntimeFixture.Id(), [new(CoordinatorFixture.A, "coins", coin.Id, 10, coin.UnitValue, JournalPersistence.Hash(coin.Template), read.Account(CoordinatorFixture.A, "coins")!.Revision)]) {
            Change = ImmutableSortedDictionary<string, long>.Empty.Add("coins", 3) };
        CoordinatorFixture.Submit(bank, root, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.ConditionalPayment, 7)), new FundingReserved(reservation), new ExternalPrepared(RuntimeFixture.Id()));
        return (bank, root, reservation);
    }
    [Fact]
    public void GrossReservedCoinsAndNetChargeSurviveCheckpointAndSafeRelease()
    {
        var store = new CoordinatorStore(); var (bank, root, reservation) = Reserved(store);
        Assert.Equal(10, bank.Read().Reserved(CoordinatorFixture.A, "coins", reservation.Coins[0].GroupId)); Assert.Equal(7, bank.Read().Transaction(root)!.Currencies["coins"].Reserved);
        CoordinatorFixture.Checkpoint(bank); bank = JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World);
        Assert.Equal(3, bank.Read().Transaction(root)!.Reservation!.Change!["coins"]);
        var t = bank.Read().Transaction(root)!; string request = bank.Snapshot().Requests.First(r => r.TransactionId == root).Id;
        var proof = new OperationEvidence(t.Operation!.Id, root, request, EvidenceKind.DomainAction, t.Terms.Origin, OperationOutcome.NotCompleted, new string('A', 64));
        CoordinatorFixture.Submit(bank, root, new ExternalObserved(proof)); CoordinatorFixture.Submit(bank, root, new ReservationReleased(reservation.Id, "not completed"), new TransactionCancelled("cancelled"));
        Assert.Equal(100, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.False(bank.Read().HasReservations(CoordinatorFixture.A));
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(4)]
    public void ChangedChangeCannotHideAnOverReservation(long change)
    {
        var (bank, root, reservation) = Reserved(new()); var snapshot = bank.Snapshot();
        var transactions = snapshot.Transactions.Select(t => t.Id == root ? t with { Reservation = reservation with { Change = ImmutableSortedDictionary<string, long>.Empty.Add("coins", change) } } : t).ToImmutableArray();
        Assert.Throws<InvalidDataException>(() => JournalCheckpointValidation.Validate(snapshot with { Transactions = transactions }));
    }
}
