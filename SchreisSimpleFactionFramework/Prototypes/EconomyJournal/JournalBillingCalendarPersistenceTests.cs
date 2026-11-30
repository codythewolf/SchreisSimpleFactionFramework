using FactionFramework;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalBillingCalendarPersistenceTests
{
    private static JournalBillingCalendarState Cutoff(JournalCoordinator coordinator) => new(new(30, 30.5), ContractFixture.Id(42),
        new BillingProgress { Day = 30, EffectiveDay = 30 }, coordinator.Read().Sequence, 29, 4, 3);

    private static JournalCoordinator Reopen(CoordinatorStore store)
        => JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World);

    [Fact]
    public void CheckpointKeepsTheLatestCursorSavedDuringCapture()
    {
        var store = new CoordinatorStore();
        var coordinator = CoordinatorFixture.Create(store);
        var initial = Cutoff(coordinator);
        coordinator.SaveBillingCalendar(initial);
        Assert.True(coordinator.BeginCheckpoint());
        var updated = initial.Run!.Copy();
        updated.Phase = BillingPhase.Upkeep;
        updated.Attempts = 3;
        coordinator.SaveBillingCalendar(initial with { Run = updated });
        while (!coordinator.StepCheckpoint()) { }

        var restored = Reopen(store).ReadBillingCalendar()!;
        Assert.Equal(initial.RunId, restored.RunId);
        Assert.Equal(BillingPhase.Upkeep, restored.Run!.Phase);
        Assert.Equal(3, restored.Run.Attempts);
        Assert.Equal(initial.ThroughSequence, restored.ThroughSequence);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingOrCorruptActiveCursorStopsJournalLoad(bool missing)
    {
        var store = new CoordinatorStore();
        var coordinator = CoordinatorFixture.Create(store);
        coordinator.SaveBillingCalendar(Cutoff(coordinator));
        string page = coordinator.Manifest.BillingCalendar!.Key;
        if (missing) store.Data.Remove(page);
        else store.Data[page][0] ^= 1;
        byte[]? priorRoot = store.Read(JournalPersistence.RootKey);

        Assert.Throws<InvalidDataException>(() => Reopen(store));
        Assert.Equal(priorRoot, store.Read(JournalPersistence.RootKey));
    }

    [Fact]
    public void FailedPublicationRetainsTheEarlierCalendarState()
    {
        var store = new CoordinatorStore();
        var coordinator = CoordinatorFixture.Create(store);
        var initial = Cutoff(coordinator);
        coordinator.SaveBillingCalendar(initial);
        store.Before = (key, _) => { if (key == JournalPersistence.RootKey) throw new IOException("Injected root write failure."); };

        Assert.Throws<IOException>(() => coordinator.SaveBillingCalendar(initial with { Cutoff = new(30, 31) }));
        Assert.Equal(initial.Cutoff, Reopen(store).ReadBillingCalendar()!.Cutoff);
    }
}
