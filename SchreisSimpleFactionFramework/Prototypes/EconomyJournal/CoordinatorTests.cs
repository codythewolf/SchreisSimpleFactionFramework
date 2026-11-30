using System.Collections.Immutable;
using FactionFramework.EconomyJournal;
using Xunit;
using J = FactionFramework.EconomyJournal;

namespace EconomyJournalPrototype;

internal sealed class CoordinatorStore : IJournalStorage
{
    private readonly object gate = new();
    internal Dictionary<string, byte[]> Data { get; } = new(StringComparer.Ordinal);
    internal Action<string, byte[]?>? Before;
    internal Action<string, byte[]?>? After;
    internal Exception? Failure;
    internal int Writes;
    public void EnsureReady() { if (Failure != null) throw new JournalRecoveryException("Injected storage fault.", Failure); }
    public byte[]? Read(string key) { lock (gate) { EnsureReady(); return Data.TryGetValue(key, out var bytes) ? bytes.ToArray() : null; } }
    public void WriteImmutable(string key, byte[] value)
    {
        lock (gate)
        {
            EnsureReady(); Before?.Invoke(key, value);
            if (Data.TryGetValue(key, out var existing)) Assert.Equal(existing, value); else Data.Add(key, value.ToArray());
            Writes++; After?.Invoke(key, value);
        }
    }
    public void CompareExchangeRoot(byte[]? expected, byte[]? value)
    {
        lock (gate)
        {
            EnsureReady();
            if (!WorldSaveJournalStore.Same(Read(JournalPersistence.RootKey), expected)) throw new JournalRootConflictException("Stale root.");
            Before?.Invoke(JournalPersistence.RootKey, value);
            if (value == null) Data.Remove(JournalPersistence.RootKey); else Data[JournalPersistence.RootKey] = value.ToArray();
            Writes++; After?.Invoke(JournalPersistence.RootKey, value);
        }
    }
    public void Fault(Exception error) => Failure = error;
}

// Explicit synthetic policy. No permissive implementation ships in production.
internal sealed class CoordinatorPolicy : IJournalPolicy
{
    internal Func<TransactionSummary, bool>? ArchiveCheck;
    public void AuthorizeMaintenance(JournalReadView state, string actor, string action) { Deny?.Invoke(); }
    public bool CanArchive(JournalReadView state, TransactionSummary transaction) => ArchiveCheck?.Invoke(transaction) ?? true;
    internal int Authorizations, Movements, Evidence;
    internal Action? Deny;
    internal Action<J.MoneyMovement>? CheckMovement;
    internal Action<OperationEvidence>? CheckEvidence;
    public void AuthorizeRequest(JournalReadView state, JournalRequest request) { Authorizations++; Deny?.Invoke(); }
    public void AuthorizeCommit(JournalReadView state, JournalCommit commit) { Authorizations++; Deny?.Invoke(); }
    public void ValidateMovement(JournalReadView state, JournalEvent entry, J.MoneyMovement movement) { Movements++; CheckMovement?.Invoke(movement); }
    public void VerifyEvidence(JournalReadView state, JournalEvent entry, OperationEvidence evidence) { Evidence++; CheckEvidence?.Invoke(evidence); }
}

internal static class CoordinatorFixture
{
    internal static string A => ContractFixture.Id(1);
    internal static string B => ContractFixture.Id(2);
    internal static EconomyCheckpoint Opening(string world = ContractFixture.World) => new(world, 0, ContractFixture.Catalogue,
        [new(A, ContractFixture.Alice, 0, true, false), new(B, ContractFixture.Bob, 0, false, false)], [], [], [], []);
    internal static JournalRequest Request(string transaction, string action = "test", string actor = "alice", string payload = "{}")
        => new(Guid.NewGuid().ToString("N"), transaction, actor, action, payload);
    internal static TransactionTerms Terms(JournalTransactionKind kind, long amount, J.Party? payer = null, J.Party? payee = null)
        => new(kind, new("parcel", "parcel-test"), payer ?? ContractFixture.Alice, payee ?? ContractFixture.Bob,
            amount > 0 ? ContractFixture.Map(amount) : ContractFixture.Map(1L).Clear(), null, null);
    internal static RequestReceipt Submit(JournalCoordinator coordinator, string transaction, params JournalPayload[] events)
        => coordinator.Submit(Request(transaction), coordinator.Read().Transaction(transaction)?.Revision ?? 0, events.ToImmutableArray(), ContractFixture.Now);
    internal static JournalCoordinator Create(IJournalStorage store, IJournalPolicy? policy = null, JournalWriterLimits? limits = null, string world = ContractFixture.World, IJournalArchiveFiles? archiveFiles = null)
    {
        var coordinator = JournalCoordinator.Create(store, policy ?? new CoordinatorPolicy(), Opening(world), false, limits, archiveFiles);
        Seed(coordinator); return coordinator;
    }
    internal static void Seed(JournalCoordinator coordinator)
    {
        string id = Guid.NewGuid().ToString("N"); var view = coordinator.Read();
        var movement = new J.MoneyMovement([new(new(EndpointKind.System, "adjustment"), "coins", -100), new(new(EndpointKind.Ledger, A), "coins", 100)],
            [new(A, "coins", ContractFixture.Id(3), null, ContractFixture.Coin(3, 100))], [], [new(A, "coins", 0, 0)], view.CatalogueHash);
        Submit(coordinator, id, new TransactionOpened(Terms(JournalTransactionKind.Adjustment, 100, new(PartyKind.System, "adjustment"), ContractFixture.Alice)),
            new AdjustmentCommitted(movement, "explicit fixture issuance"));
        Status(coordinator, A, false);
    }
    internal static void Status(JournalCoordinator coordinator, string ledger, bool frozen, bool closed = false)
    {
        string id = Guid.NewGuid().ToString("N"); var current = coordinator.Read().Ledger(ledger)!;
        var terms = Terms(JournalTransactionKind.LedgerAdministration, 0) with { Origin = new("ledger", ledger) };
        Submit(coordinator, id, new TransactionOpened(terms), new LedgerStatusChanged(ledger, current.Revision, frozen, closed, "fixture status"));
    }
    internal static J.MoneyMovement Move(JournalCoordinator bank, string id, long amount, string? from = null, string? to = null, bool held = false)
    {
        from ??= A; to ??= B; var view = bank.Read();
        var source = view.Account(from, "coins")!; var old = source.Coins.Values.Single();
        Assert.Equal(1, old.UnitValue); // This synthetic planner does not replace production denomination/change handling.
        var changes = ImmutableArray.CreateBuilder<CoinChange>(); var expectations = ImmutableArray.CreateBuilder<AccountExpectation>();
        changes.Add(new(from, "coins", old.Id, old, old.Quantity == amount ? null : old with { Quantity = old.Quantity - amount }));
        expectations.Add(new(from, "coins", view.Ledger(from)!.Revision, source.Revision));
        if (!held)
        {
            var destination = view.Account(to, "coins"); var before = destination?.Coins.Values.SingleOrDefault();
            var after = (before ?? ContractFixture.Coin(to == A ? 3 : 4, 1)) with { Quantity = checked((before?.Quantity ?? 0) + amount) };
            changes.Add(new(to, "coins", after.Id, before, after)); expectations.Add(new(to, "coins", view.Ledger(to)!.Revision, destination?.Revision ?? 0));
        }
        return new([new(new(EndpointKind.Ledger, from), "coins", -amount), new(new(held ? EndpointKind.Held : EndpointKind.Ledger, held ? id : to), "coins", amount)],
            changes.ToImmutable(), [], expectations.ToImmutable(), view.CatalogueHash);
    }
    internal static (string Id, JournalRequest Request, RequestReceipt Receipt) Pay(JournalCoordinator bank, long amount = 7, bool held = false,
        JournalTransactionKind kind = JournalTransactionKind.Transfer)
    {
        string id = Guid.NewGuid().ToString("N"); var request = Request(id, "pay", payload: "{\"amount\":" + amount + "}");
        var receipt = bank.Submit(request, 0, [new TransactionOpened(Terms(kind, amount)), new FundingCommitted(Move(bank, id, amount, held: held), held, null)], ContractFixture.Now);
        return (id, request, receipt);
    }
    internal static void Check(JournalCoordinator coordinator)
    { JournalCheckpointValidation.Validate(coordinator.Snapshot()); Assert.Equal(100, coordinator.Snapshot().Accounts.Sum(a => a.Coins.Values.Sum(c => c.Quantity * c.UnitValue))
        + coordinator.Snapshot().Transactions.Sum(t => t.Currencies.Values.Sum(p => p.Collected - p.Delivered - p.RefundedFromHeld))); }
    internal static void Checkpoint(JournalCoordinator coordinator)
    { if (coordinator.BeginCheckpoint()) while (!coordinator.StepCheckpoint()) { } }
}

public sealed class CoordinatorTests
{
    [Fact]
    public void RealReducerPostsBothAccountsAndReplaysWithoutPolicyOrExternalCalls()
    {
        var store = new CoordinatorStore(); var policy = new CoordinatorPolicy(); var bank = CoordinatorFixture.Create(store, policy);
        var oldView = bank.Read(); var payment = CoordinatorFixture.Pay(bank);
        Assert.Equal(100, oldView.Balance(CoordinatorFixture.A, "coins")); Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins"));
        Assert.Equal(7, bank.Read().Balance(CoordinatorFixture.B, "coins")); CoordinatorFixture.Check(bank);
        int writes = store.Writes;
        Assert.Equal(payment.Receipt, bank.Submit(payment.Request, 0, [], ContractFixture.Now.AddDays(1))); Assert.Equal(writes, store.Writes);
        Assert.Throws<InvalidDataException>(() => bank.Submit(payment.Request with { PayloadJson = "{\"amount\":8}" }, 0, [], ContractFixture.Now));
        var recoveryPolicy = new CoordinatorPolicy { Deny = () => throw new Exception("Recovery must not invoke current caller policy.") };
        var recovered = JournalCoordinator.Open(store, recoveryPolicy, ContractFixture.World);
        Assert.Equal(93, recovered.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(0, recoveryPolicy.Authorizations);
        Assert.Equal(0, recoveryPolicy.Movements); Assert.Equal(0, recoveryPolicy.Evidence); CoordinatorFixture.Check(recovered);
    }

    [Fact]
    public void FailedCandidatesLeaveEveryPublishedRecordAndBalanceUnchanged()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); var id = Guid.NewGuid().ToString("N");
        var movement = CoordinatorFixture.Move(bank, id, 7); var stale = movement with { ExpectedAccounts = movement.ExpectedAccounts.SetItem(0,
            movement.ExpectedAccounts[0] with { CurrencyRevision = 9 }) };
        string before = JournalPersistence.Hash(bank.Snapshot()); int writes = store.Writes;
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.Transfer, 7)), new FundingCommitted(stale, false, null)));
        Assert.Equal(before, JournalPersistence.Hash(bank.Snapshot())); Assert.Equal(writes, store.Writes);
        var wrong = movement with { Coins = movement.Coins.SetItem(0, movement.Coins[0] with { Before = movement.Coins[0].Before! with { Template = "wrong" } }) };
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.Transfer, 7)), new FundingCommitted(wrong, false, null)));
        Assert.Equal(before, JournalPersistence.Hash(bank.Snapshot()));
    }

    [Fact]
    public void AuthorityCurrencyPlannerAndProviderChecksAreMandatoryAndPrecedePublication()
    {
        var store = new CoordinatorStore(); var policy = new CoordinatorPolicy(); var bank = CoordinatorFixture.Create(store, policy);
        long sequence = bank.Read().Sequence; policy.Deny = () => throw new UnauthorizedAccessException();
        Assert.Throws<UnauthorizedAccessException>(() => CoordinatorFixture.Pay(bank)); Assert.Equal(sequence, bank.Read().Sequence);
        policy.Deny = null; policy.CheckMovement = _ => throw new InvalidDataException("invalid currency plan");
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Pay(bank)); Assert.Equal(sequence, bank.Read().Sequence);
        Assert.Throws<ArgumentNullException>(() => JournalCoordinator.Open(store, null!, ContractFixture.World));
        policy.CheckMovement = null;
        string tx = Guid.NewGuid().ToString("N"); CoordinatorFixture.Submit(bank, tx, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.ConditionalPayment, 0)),
            new ExternalPrepared(ContractFixture.Id(90)));
        sequence = bank.Read().Sequence;
        var proof = new OperationEvidence(ContractFixture.Id(91), tx, bank.Snapshot().Requests.Single(r => r.TransactionId == tx).Id,
            EvidenceKind.DomainAction, new("parcel", "parcel-test"), OperationOutcome.Completed, new string('A', 64));
        policy.CheckEvidence = _ => throw new InvalidDataException("provider denied");
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, tx, new ExternalObserved(proof)));
        Assert.Equal(sequence, bank.Read().Sequence); Assert.True(policy.Evidence > 0);
    }

    [Fact]
    public void ReservationPreventsOtherSpendingAndConditionalFundingWaitsForDomainEvidence()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); string id = Guid.NewGuid().ToString("N");
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.ConditionalPayment, 70); var account = bank.Read().Account(CoordinatorFixture.A, "coins")!;
        var coin = account.Coins.Values.Single(); var reservation = new FundingReservation(Guid.NewGuid().ToString("N"), [new(CoordinatorFixture.A,
            "coins", coin.Id, 70, 1, JournalPersistence.Hash(coin.Template), account.Revision)]);
        CoordinatorFixture.Submit(bank, id, new TransactionOpened(terms), new FundingReserved(reservation), new ExternalPrepared(ContractFixture.Id(90)));
        Assert.Equal(70, bank.Read().Reserved(CoordinatorFixture.A, "coins", coin.Id));
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Pay(bank, 40));
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, new ReservationReleased(reservation.Id, "timeout")));
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, new FundingCommitted(CoordinatorFixture.Move(bank, id, 70), false, reservation.Id)));
        var proof = new OperationEvidence(ContractFixture.Id(91), id, bank.Snapshot().Requests.Single(r => r.TransactionId == id).Id,
            EvidenceKind.DomainAction, terms.Origin, OperationOutcome.Completed, new string('A', 64));
        CoordinatorFixture.Submit(bank, id, new ExternalObserved(proof));
        CoordinatorFixture.Submit(bank, id, new FundingCommitted(CoordinatorFixture.Move(bank, id, 70), false, reservation.Id));
        Assert.Equal(30, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(70, bank.Read().Balance(CoordinatorFixture.B, "coins"));
        Assert.Equal(0, bank.Read().Reserved(CoordinatorFixture.A, "coins", coin.Id)); CoordinatorFixture.Check(bank);
        CoordinatorFixture.Checkpoint(bank); CoordinatorFixture.Check(JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World));
    }

    [Fact]
    public void ChargeFailureDoesNotWaiveDebtAndTermChangesStopAfterFunding()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); string id = Guid.NewGuid().ToString("N");
        CoordinatorFixture.Submit(bank, id, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.Charge, 90)));
        var request = CoordinatorFixture.Request(id);
        bank.Submit(request, bank.Read().Transaction(id)!.Revision, [new AttemptRejected("insufficient", "not paid")], ContractFixture.Now, RequestOutcome.Rejected);
        Assert.Equal(0, bank.Read().Transaction(id)!.Currencies["coins"].Collected);
        var revised = CoordinatorFixture.Terms(JournalTransactionKind.Charge, 7) with { Payer = new(PartyKind.Player, "liable-player") };
        CoordinatorFixture.Submit(bank, id, new ChargeRevised(revised, "recalculate unpaid charge"));
        CoordinatorFixture.Submit(bank, id, new FundingCommitted(CoordinatorFixture.Move(bank, id, 7), false, null));
        Assert.Equal(90, bank.Read().Transaction(id)!.OriginalTerms.Amounts["coins"]);
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, new ChargeRevised(revised, "late revision")));
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, new ChargeWaived("late waiver")));
        CoordinatorFixture.Check(bank);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void HeldAndRecipientRefundsConsumeOneClaimAndPreserveOriginalGrossAmounts(bool held)
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); var original = CoordinatorFixture.Pay(bank, held: held);
        string refund = Guid.NewGuid().ToString("N"); var terms = CoordinatorFixture.Terms(JournalTransactionKind.Refund, 3,
            ContractFixture.Bob, ContractFixture.Alice) with { OriginalTransactionId = original.Id, RefundSource = held ? RefundSource.HeldFunds : RefundSource.Recipient };
        CoordinatorFixture.Submit(bank, refund, new TransactionOpened(terms));
        J.MoneyMovement movement;
        if (held)
        {
            var view = bank.Read(); var before = view.Account(CoordinatorFixture.A, "coins")!.Coins.Values.Single();
            movement = new([new(new(EndpointKind.Held, original.Id), "coins", -3), new(new(EndpointKind.Ledger, CoordinatorFixture.A), "coins", 3)],
                [new(CoordinatorFixture.A, "coins", before.Id, before, before with { Quantity = before.Quantity + 3 })], [],
                [new(CoordinatorFixture.A, "coins", view.Ledger(CoordinatorFixture.A)!.Revision, view.Account(CoordinatorFixture.A, "coins")!.Revision)], view.CatalogueHash);
        }
        else movement = CoordinatorFixture.Move(bank, refund, 3, CoordinatorFixture.B, CoordinatorFixture.A);
        CoordinatorFixture.Submit(bank, refund, new FundingCommitted(movement, false, null));
        var gross = bank.Read().Transaction(original.Id)!.Currencies["coins"];
        Assert.Equal(7, gross.Collected); Assert.Equal(held ? 0 : 7, gross.Delivered); Assert.Equal(3, gross.Refunded);
        Assert.Equal(96, bank.Read().Balance(CoordinatorFixture.A, "coins"));
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, refund, new FundingCommitted(movement, false, null)));
        string excess = Guid.NewGuid().ToString("N");
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, excess, new TransactionOpened(terms with { Amounts = ContractFixture.Map(5L) })));
        CoordinatorFixture.Check(bank); CoordinatorFixture.Checkpoint(bank); CoordinatorFixture.Check(JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World));
    }

    [Fact]
    public void FailedRefundCancellationReleasesBudgetAndHeldDeliveryNeverChargesAgain()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); var original = CoordinatorFixture.Pay(bank, held: true);
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.Refund, 3, ContractFixture.Bob, ContractFixture.Alice) with {
            OriginalTransactionId = original.Id, RefundSource = RefundSource.HeldFunds };
        string refund = Guid.NewGuid().ToString("N"); CoordinatorFixture.Submit(bank, refund, new TransactionOpened(terms));
        CoordinatorFixture.Submit(bank, refund, new TransactionCancelled("cancel refund"));
        var before = bank.Read().Account(CoordinatorFixture.B, "coins"); Assert.Null(before);
        var view = bank.Read(); var movement = new J.MoneyMovement([
            new(new(EndpointKind.Held, original.Id), "coins", -7), new(new(EndpointKind.Ledger, CoordinatorFixture.B), "coins", 7)],
            [new(CoordinatorFixture.B, "coins", ContractFixture.Id(4), null, ContractFixture.Coin(4, 7))], [],
            [new(CoordinatorFixture.B, "coins", view.Ledger(CoordinatorFixture.B)!.Revision, 0)], view.CatalogueHash);
        CoordinatorFixture.Submit(bank, original.Id, new HeldDelivered(movement));
        Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(7, bank.Read().Balance(CoordinatorFixture.B, "coins"));
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, original.Id, new HeldDelivered(movement)));
        CoordinatorFixture.Check(bank);
    }

    [Fact]
    public void IncrementalCheckpointKeepsConcurrentPaymentsAndCompleteAuditReferences()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store, limits: new(RecordsPerStep: 1));
        var first = CoordinatorFixture.Pay(bank); Assert.True(bank.BeginCheckpoint()); Assert.False(bank.StepCheckpoint());
        var second = CoordinatorFixture.Pay(bank, 5); while (!bank.StepCheckpoint()) { }
        Assert.Equal(6, bank.Manifest.CheckpointSequence); Assert.Equal(8, bank.Read().Sequence); Assert.NotNull(bank.Manifest.HistoryHead);
        Assert.Equal(4, bank.AuditHistory().Count());
        var recovered = JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World, new(RecordsPerStep: 1));
        Assert.Equal(88, recovered.Read().Balance(CoordinatorFixture.A, "coins"));
        recovered.Submit(first.Request, 0, [], ContractFixture.Now); recovered.Submit(second.Request, 0, [], ContractFixture.Now);
        CoordinatorFixture.Checkpoint(recovered); Assert.Empty(recovered.Manifest.JournalPages); Assert.Equal(4, recovered.AuditHistory().Count());
        CoordinatorFixture.Check(recovered);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void RootWriteFailureBeforeOrAfterAcceptanceNeverPublishesOneSidedBalances(bool accepted)
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); string before = JournalPersistence.Hash(bank.Snapshot());
        int roots = 0; Action<string, byte[]?> fault = (key, _) => { if (key == JournalPersistence.RootKey && ++roots == 1) throw new IOException("root fault"); };
        if (accepted) store.After = fault; else store.Before = fault;
        Assert.Throws<IOException>(() => CoordinatorFixture.Pay(bank)); store.Before = store.After = null;
        Assert.Equal(before, JournalPersistence.Hash(bank.Snapshot()));
        Assert.Equal(before, JournalPersistence.Hash(JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World).Snapshot()));
    }

    [Fact]
    public void UncertainRootRestorationBlocksFurtherCommitsAndKnownReplayDoesNotDuplicate()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); int roots = 0;
        store.Before = (key, _) => { if (key == JournalPersistence.RootKey && ++roots > 1) throw new IOException("rollback fault"); };
        store.After = (key, _) => { if (key == JournalPersistence.RootKey) throw new IOException("accepted fault"); };
        Assert.Throws<JournalRecoveryException>(() => CoordinatorFixture.Pay(bank));
        Assert.Throws<JournalRecoveryException>(() => CoordinatorFixture.Pay(bank)); Assert.NotNull(store.Failure);
        Assert.Equal(100, bank.Read().Balance(CoordinatorFixture.A, "coins"));
    }

    [Fact]
    public void FailedCheckpointIsAbandonedWithoutDroppingCommitsAndStaleWritersCannotOverwrite()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); var stale = JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World);
        CoordinatorFixture.Pay(bank); Assert.Throws<JournalRootConflictException>(() => CoordinatorFixture.Pay(stale));
        bank.BeginCheckpoint(); store.Before = (key, _) => { if (key != JournalPersistence.RootKey) throw new IOException("page fault"); };
        Assert.Throws<IOException>(() => { while (!bank.StepCheckpoint()) { } }); store.Before = null;
        Assert.False(bank.IsCheckpointing); CoordinatorFixture.Checkpoint(bank);
        Assert.Equal(93, JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World).Read().Balance(CoordinatorFixture.A, "coins"));
    }

    [Fact]
    public void MissingAuditDetailsDoNotRecreateFundsOrDisableCurrentBalanceReads()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank);
        store.Data.Remove(bank.Manifest.HistoryHead!.Key);
        var loaded = JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World);
        Assert.Equal(93, loaded.Read().Balance(CoordinatorFixture.A, "coins"));
        Assert.Throws<InvalidDataException>(() => loaded.AuditHistory().ToArray());
    }

    [Fact]
    public void LedgerMetadataEventsAreJournaledAndZeroValueAdminOperationsCannotRepeat()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); string ledger = ContractFixture.Id(99), tx = Guid.NewGuid().ToString("N");
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.LedgerAdministration, 0) with { Origin = new("ledger", ledger) };
        CoordinatorFixture.Submit(bank, tx, new TransactionOpened(terms), new LedgerRegistered(new(ledger, new(PartyKind.Player, "new-player"), 0, false, false)));
        Assert.NotNull(bank.Read().Ledger(ledger));
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, tx, new LedgerStatusChanged(ledger, 0, true, false, "second effect")));
        CoordinatorFixture.Status(bank, CoordinatorFixture.B, true);
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Pay(bank));
    }
}
