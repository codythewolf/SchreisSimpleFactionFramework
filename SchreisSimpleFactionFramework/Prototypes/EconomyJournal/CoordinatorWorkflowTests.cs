using System.Collections.Immutable;
using FactionFramework.EconomyJournal;
using Xunit;
using J = FactionFramework.EconomyJournal;

namespace EconomyJournalPrototype;

public sealed class CoordinatorWorkflowTests
{
    [Fact]
    public void MultiCurrencyConditionalFundingIsAtomicEvenWhenTheSecondAccountIsStale()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store);
        CoordinatorFixture.Status(bank, CoordinatorFixture.A, true); var view = bank.Read();
        var extra = ContractFixture.Coin(81, 50);
        var issue = new J.MoneyMovement([new(new(EndpointKind.System, "adjustment"), "credits", -50), new(new(EndpointKind.Ledger, CoordinatorFixture.A), "credits", 50)],
            [new(CoordinatorFixture.A, "credits", extra.Id, null, extra)], [], [new(CoordinatorFixture.A, "credits", view.Ledger(CoordinatorFixture.A)!.Revision, 0)], view.CatalogueHash);
        var issueTerms = CoordinatorFixture.Terms(JournalTransactionKind.Adjustment, 50) with { Amounts = ImmutableSortedDictionary<string, long>.Empty.Add("credits", 50) };
        CoordinatorFixture.Submit(bank, Guid.NewGuid().ToString("N"), new TransactionOpened(issueTerms), new AdjustmentCommitted(issue, "second fixture currency"));
        CoordinatorFixture.Status(bank, CoordinatorFixture.A, false); view = bank.Read();
        string id = Guid.NewGuid().ToString("N"); var request = CoordinatorFixture.Request(id);
        var amounts = ContractFixture.Map(7L).Add("credits", 5);
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.ConditionalPayment, 7) with { Amounts = amounts };
        var reservation = new FundingReservation(ContractFixture.Id(82), amounts.Select(p => {
            var account = view.Account(CoordinatorFixture.A, p.Key)!; var coin = account.Coins.Values.Single();
            return new ReservedCoin(CoordinatorFixture.A, p.Key, coin.Id, p.Value, coin.UnitValue, JournalPersistence.Hash(coin.Template), account.Revision);
        }).ToImmutableArray());
        bank.Submit(request, 0, [new TransactionOpened(terms), new FundingReserved(reservation), new ExternalPrepared(ContractFixture.Id(83))], ContractFixture.Now);
        var proof = new OperationEvidence(ContractFixture.Id(87), id, request.Id, EvidenceKind.DomainAction, terms.Origin, OperationOutcome.Completed, new string('A', 64));
        CoordinatorFixture.Submit(bank, id, new ExternalObserved(proof)); view = bank.Read();
        var first = CoordinatorFixture.Move(bank, id, 7); var old = view.Account(CoordinatorFixture.A, "credits")!;
        var movement = first with {
            Postings = first.Postings.AddRange(new J.MoneyPosting[] { new(new(EndpointKind.Ledger, CoordinatorFixture.A), "credits", -5), new(new(EndpointKind.Ledger, CoordinatorFixture.B), "credits", 5) }),
            Coins = first.Coins.AddRange(new CoinChange[] { new(CoordinatorFixture.A, "credits", extra.Id, extra, extra with { Quantity = 45 }),
                new(CoordinatorFixture.B, "credits", ContractFixture.Id(88), null, extra with { Id = ContractFixture.Id(88), Quantity = 5 }) }),
            ExpectedAccounts = first.ExpectedAccounts.AddRange(new AccountExpectation[] { new(CoordinatorFixture.A, "credits", view.Ledger(CoordinatorFixture.A)!.Revision, old.Revision),
                new(CoordinatorFixture.B, "credits", view.Ledger(CoordinatorFixture.B)!.Revision, 0) }) };
        var stale = movement with { ExpectedAccounts = movement.ExpectedAccounts.SetItem(2, movement.ExpectedAccounts[2] with { CurrencyRevision = 99 }) };
        string before = JournalPersistence.Hash(bank.Snapshot()); int writes = store.Writes;
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, new FundingCommitted(stale, false, reservation.Id)));
        Assert.Equal(before, JournalPersistence.Hash(bank.Snapshot())); Assert.Equal(writes, store.Writes);
        CoordinatorFixture.Submit(bank, id, new FundingCommitted(movement, false, reservation.Id));
        Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(45, bank.Read().Balance(CoordinatorFixture.A, "credits"));
        Assert.Equal(7, bank.Read().Balance(CoordinatorFixture.B, "coins")); Assert.Equal(5, bank.Read().Balance(CoordinatorFixture.B, "credits"));
        CoordinatorFixture.Checkpoint(bank); JournalCheckpointValidation.Validate(JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World).Snapshot());
    }

    [Fact]
    public void CorruptButChecksummedReplayRejectsInsteadOfInventingAnOpeningBalance()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); CoordinatorFixture.Pay(bank);
        var manifest = bank.Manifest; var reference = manifest.JournalPages[^1];
        var commit = JournalPersistence.DecodeCommit(ContractFixture.World, store.Read(reference.Key)!);
        var funded = (FundingCommitted)commit.Events[^1].Payload;
        var invalid = funded.Movement with { ExpectedAccounts = funded.Movement.ExpectedAccounts.SetItem(0,
            funded.Movement.ExpectedAccounts[0] with { CurrencyRevision = 99 }) };
        var changed = commit with { Events = commit.Events.SetItem(commit.Events.Length - 1, commit.Events[^1] with { Payload = funded with { Movement = invalid } }) };
        var page = JournalPersistence.PrepareCommit(ContractFixture.World, changed); store.WriteImmutable(page.Reference.Key, page.CopyBytes());
        store.CompareExchangeRoot(store.Read(JournalPersistence.RootKey), JournalPersistence.EncodeManifest(manifest with {
            JournalPages = manifest.JournalPages.SetItem(manifest.JournalPages.Length - 1, page.Reference) }));
        Assert.Throws<InvalidDataException>(() => JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World));
        Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins"));
    }

    [Fact]
    public void UncommittedProofReferencesAndRewrittenEstablishedEvidenceRejectBeforePublication()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store);
        string id = Guid.NewGuid().ToString("N"); var request = CoordinatorFixture.Request(id);
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.ConditionalPayment, 0);
        bank.Submit(request, 0, [new TransactionOpened(terms), new ExternalPrepared(ContractFixture.Id(84))], ContractFixture.Now);
        var proof = new OperationEvidence(ContractFixture.Id(85), id, ContractFixture.Id(86), EvidenceKind.DomainAction,
            terms.Origin, OperationOutcome.Completed, new string('A', 64));
        long sequence = bank.Read().Sequence; int writes = store.Writes;
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, new ExternalObserved(proof)));
        Assert.Equal(sequence, bank.Read().Sequence); Assert.Equal(writes, store.Writes);
        proof = proof with { RequestId = request.Id };
        CoordinatorFixture.Submit(bank, id, new ExternalObserved(proof));
        sequence = bank.Read().Sequence; writes = store.Writes;
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id,
            new EvidenceRecorded(proof with { Outcome = OperationOutcome.NotCompleted })));
        Assert.Equal(sequence, bank.Read().Sequence); Assert.Equal(writes, store.Writes);
        CoordinatorFixture.Checkpoint(bank); JournalCheckpointValidation.Validate(JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World).Snapshot());
    }

    [Fact]
    public void InventoryAdaptersSupplyProofButReplayNeverDeductsPhysicalItems()
    {
        var store = new CoordinatorStore(); var policy = new CoordinatorPolicy(); var bank = CoordinatorFixture.Create(store, policy);
        string id = Guid.NewGuid().ToString("N"); var request = CoordinatorFixture.Request(id); var view = bank.Read();
        var before = view.Account(CoordinatorFixture.A, "coins")!.Coins.Values.Single();
        var proof = new OperationEvidence(ContractFixture.Id(80), id, request.Id, EvidenceKind.InventoryFunding,
            new("inventory", "alice"), OperationOutcome.Completed, new string('A', 64));
        var movement = new J.MoneyMovement([new(new(EndpointKind.Inventory, "alice"), "coins", -5), new(new(EndpointKind.Ledger, CoordinatorFixture.A), "coins", 5)],
            [new(CoordinatorFixture.A, "coins", before.Id, before, before with { Quantity = before.Quantity + 5 })], [proof],
            [new(CoordinatorFixture.A, "coins", view.Ledger(CoordinatorFixture.A)!.Revision, view.Account(CoordinatorFixture.A, "coins")!.Revision)], view.CatalogueHash);
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.Deposit, 5, ContractFixture.Alice, ContractFixture.Alice);
        bank.Submit(request, 0, [new TransactionOpened(terms), new FundingCommitted(movement, false, null)], ContractFixture.Now);
        Assert.Equal(105, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(1, policy.Evidence);
        var recovery = new CoordinatorPolicy(); var loaded = JournalCoordinator.Open(store, recovery, ContractFixture.World);
        Assert.Equal(105, loaded.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(0, recovery.Evidence);
        JournalCheckpointValidation.Validate(loaded.Snapshot());
    }

    [Fact]
    public void RevaluationAndZeroValueCatalogueEditsAreExplicitAndCannotBeRepeated()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); string id = Guid.NewGuid().ToString("N");
        var view = bank.Read(); var account = view.Account(CoordinatorFixture.A, "coins")!; var before = account.Coins.Values.Single();
        const string nextJson = "{\"Format\":\"ssff-release\",\"SchemaVersion\":1,\"Currencies\":{},\"TestRevision\":2}"; string afterHash = JournalPersistence.CatalogueHash(nextJson);
        var movement = new J.MoneyMovement([new(new(EndpointKind.System, "valuation"), "coins", -100), new(new(EndpointKind.Ledger, CoordinatorFixture.A), "coins", 100)],
            [new(CoordinatorFixture.A, "coins", before.Id, before, before with { UnitValue = 2 })], [],
            [new(CoordinatorFixture.A, "coins", view.Ledger(CoordinatorFixture.A)!.Revision, account.Revision)], view.CatalogueHash);
        var payload = new CatalogueCommitted(view.CatalogueHash, afterHash, view.CatalogueJson, nextJson, movement, "explicit test revaluation");
        CoordinatorFixture.Submit(bank, id, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.CatalogueChange, 0)), payload);
        Assert.Equal(200, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(100, bank.Read().Account(CoordinatorFixture.A, "coins")!.Coins.Values.Single().Quantity);
        Assert.Equal(afterHash, bank.Read().CatalogueHash); Assert.True(bank.Read().Transaction(id)!.AdministrativeEffectCommitted);
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, id, payload));
        CoordinatorFixture.Checkpoint(bank); var loaded = JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World);
        Assert.Equal(200, loaded.Read().Balance(CoordinatorFixture.A, "coins")); JournalCheckpointValidation.Validate(loaded.Snapshot());
        string zero = Guid.NewGuid().ToString("N"); const string finalJson = "{\"Format\":\"ssff-release\",\"SchemaVersion\":1,\"Currencies\":{},\"TestRevision\":3}";
        var empty = new J.MoneyMovement([], [], [], [], loaded.Read().CatalogueHash);
        CoordinatorFixture.Submit(loaded, zero, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.CatalogueChange, 0)),
            new CatalogueCommitted(loaded.Read().CatalogueHash, JournalPersistence.CatalogueHash(finalJson), loaded.Read().CatalogueJson, finalJson, empty, "metadata only"));
        Assert.Equal(200, loaded.Read().Balance(CoordinatorFixture.A, "coins")); Assert.NotNull(loaded.Read().Transaction(zero)!.FinalizedUtc);
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(loaded, zero, new TransactionCancelled("cannot erase committed configuration")));
    }

    [Fact]
    public void DistributionConsumesApprovedFundsAndClosureCannotDiscardRemainingMoney()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); string id = Guid.NewGuid().ToString("N"); var view = bank.Read();
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Status(bank, CoordinatorFixture.A, false, true));
        var coin = view.Account(CoordinatorFixture.A, "coins")!.Coins.Values.Single();
        var movement = new J.MoneyMovement([new(new(EndpointKind.Ledger, CoordinatorFixture.A), "coins", -100), new(new(EndpointKind.System, "destroyed"), "coins", 100)],
            [new(CoordinatorFixture.A, "coins", coin.Id, coin, null)], [], [new(CoordinatorFixture.A, "coins", view.Ledger(CoordinatorFixture.A)!.Revision, view.Account(CoordinatorFixture.A, "coins")!.Revision)], view.CatalogueHash);
        CoordinatorFixture.Submit(bank, id, new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.Distribution, 100, ContractFixture.Alice, new(PartyKind.System, "destroyed"))), new DistributionCommitted(movement));
        Assert.Equal(0, bank.Read().Balance(CoordinatorFixture.A, "coins")); CoordinatorFixture.Status(bank, CoordinatorFixture.A, false, true);
        Assert.True(bank.Read().Ledger(CoordinatorFixture.A)!.Closed); Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Status(bank, CoordinatorFixture.A, false, false));
        JournalCheckpointValidation.Validate(bank.Snapshot());
    }

    [Fact]
    public void RefundsWaitForEstablishedOriginalOutcomesAndRejectedProofCannotClearReview()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); var paid = CoordinatorFixture.Pay(bank, held: true);
        CoordinatorFixture.Submit(bank, paid.Id, new ReviewRequired("inspect original"));
        var terms = CoordinatorFixture.Terms(JournalTransactionKind.Refund, 3, ContractFixture.Bob, ContractFixture.Alice) with {
            OriginalTransactionId = paid.Id, RefundSource = RefundSource.HeldFunds };
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, Guid.NewGuid().ToString("N"), new TransactionOpened(terms)));
        CoordinatorFixture.Check(bank);
    }

    [Fact]
    public void AdministrativePostingsCannotConsumeHeldFundsOutsideTheirTransactionAccounting()
    {
        var store = new CoordinatorStore(); var bank = CoordinatorFixture.Create(store); var held = CoordinatorFixture.Pay(bank, held: true);
        CoordinatorFixture.Status(bank, CoordinatorFixture.A, true); var view = bank.Read();
        var coin = view.Account(CoordinatorFixture.A, "coins")!.Coins.Values.Single();
        var movement = new J.MoneyMovement([new(new(EndpointKind.Held, held.Id), "coins", -7), new(new(EndpointKind.Ledger, CoordinatorFixture.A), "coins", 7)],
            [new(CoordinatorFixture.A, "coins", coin.Id, coin, coin with { Quantity = coin.Quantity + 7 })], [],
            [new(CoordinatorFixture.A, "coins", view.Ledger(CoordinatorFixture.A)!.Revision, view.Account(CoordinatorFixture.A, "coins")!.Revision)], view.CatalogueHash);
        long sequence = view.Sequence; int writes = store.Writes;
        Assert.Throws<InvalidDataException>(() => CoordinatorFixture.Submit(bank, Guid.NewGuid().ToString("N"),
            new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.Adjustment, 7)), new AdjustmentCommitted(movement, "invalid held debit")));
        Assert.Equal(sequence, bank.Read().Sequence); Assert.Equal(writes, store.Writes); CoordinatorFixture.Check(bank);
    }
}
