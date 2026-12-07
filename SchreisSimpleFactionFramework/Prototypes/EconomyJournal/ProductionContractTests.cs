using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using FactionFramework.EconomyJournal;
using Xunit;
using J = FactionFramework.EconomyJournal;

namespace EconomyJournalPrototype;

internal static class ContractFixture
{
    internal const string World = "contract-test-world";
    internal const string Catalogue = "{\"Format\":\"ssff-release\",\"SchemaVersion\":1,\"Currencies\":{}}";
    internal static string CatalogueHash => JournalPersistence.CatalogueHash(Catalogue);
    internal static string Id(int n) => n.ToString("x32");
    internal static ImmutableSortedDictionary<string, T> Map<T>(T value) => ImmutableSortedDictionary<string, T>.Empty.WithComparers(StringComparer.Ordinal).Add("coins", value);
    internal static readonly J.Party Alice = new(PartyKind.Player, "alice");
    internal static readonly J.Party Bob = new(PartyKind.Player, "bob");
    internal static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
    internal static CoinState Coin(int group, long count) => new(Id(group), "1", "{\"coinType\":4,\"coinShape\":-6,\"custom\":true}", count, 1);
    internal static TransactionTerms Terms(JournalTransactionKind kind = JournalTransactionKind.Transfer, long amount = 7)
        => new(kind, new("parcel", "parcel-test"), Alice, Bob, Map(amount), null, null);
    internal static JournalRequest Request(int id = 20, int transaction = 10, string body = "{\"amount\":7,\"currency\":\"coins\"}")
        => new(Id(id), Id(transaction), "alice", "pay", body);
    internal static RequestReceipt Receipt(JournalRequest request, long first, long last)
        => new(request.Id, request.TransactionId, request.Actor, JournalRequests.Fingerprint(request), first, last, RequestOutcome.Accepted);
    internal static JournalCommit Commit()
    {
        var request = Request();
        var movement = new MoneyMovement([
            new(new(EndpointKind.Ledger, Id(1)), "coins", -7), new(new(EndpointKind.Ledger, Id(2)), "coins", 7)],
            [new(Id(1), "coins", Id(3), Coin(3, 100), Coin(3, 93)), new(Id(2), "coins", Id(4), null, Coin(4, 7))], [],
            [new(Id(1), "coins", 0, 0), new(Id(2), "coins", 0, 0)], CatalogueHash);
        return new(request, Receipt(request, 1, 2), [
            new(1, Id(10), request.Id, "alice", Now, JournalTransactionKind.Transfer, new TransactionOpened(Terms())),
            new(2, Id(10), request.Id, "alice", Now, JournalTransactionKind.Transfer, new FundingCommitted(movement, false, null))]);
    }
    internal static EconomyCheckpoint Checkpoint()
    {
        var terms = Terms();
        var summary = new TransactionSummary(Id(10), null, terms, 2, 2, Map(new CurrencyProgress(7, 7, 7, 0, 0, 0, 0, 0)),
            new(EndpointKind.Ledger, Id(1)), null, null, [], false, null, false, Now, null);
        return new(World, 2, Catalogue,
            [new(Id(1), Alice, 0, false, false), new(Id(2), Bob, 0, false, false)],
            [Account(1, Coin(3, 93)), Account(2, Coin(4, 7))], [summary], [Commit().Receipt], []);
    }
    internal static CurrencyAccount Account(int ledger, params CoinState[] coins)
        => new(Id(ledger), "coins", 1, coins.ToImmutableSortedDictionary(c => c.Id, c => c, StringComparer.Ordinal));
    internal static EconomyCheckpoint Refund(bool funded = false, bool held = false)
    {
        var snapshot = Checkpoint(); var original = snapshot.Transactions[0]; long last = funded ? 4 : 3;
        original = original with { LastSequence = last, FinalizedUtc = null,
            Currencies = Map(new CurrencyProgress(7, 7, held ? 0 : 7, 0, funded ? 3 : 0, funded && held ? 3 : 0,
                !funded && held ? 3 : 0, !funded && !held ? 3 : 0)) };
        var terms = new TransactionTerms(JournalTransactionKind.Refund, new("refund", "refund-test"), Bob, Alice,
            Map(3L), Id(10), held ? RefundSource.HeldFunds : RefundSource.Recipient);
        var refund = new TransactionSummary(Id(11), null, terms, funded ? 2 : 1, last,
            Map(new CurrencyProgress(3, funded ? 3 : 0, funded ? 3 : 0, 0, 0, 0, 0, 0)),
            new(held ? EndpointKind.Held : EndpointKind.Ledger, Id(held ? 10 : 2)), null, null, [], false, null, false, funded ? Now : null, null);
        var request = Request(21, 11, "{\"refund\":3}");
        return snapshot with { Sequence = last, Transactions = [original, refund], Requests = [snapshot.Requests[0], Receipt(request, 3, last)],
            Accounts = [Account(1, Coin(3, funded ? 96 : 93)), held ? Account(2) : Account(2, Coin(4, funded ? 4 : 7))] };
    }
    internal static Dictionary<string, byte[]> Pages(PreparedCheckpoint checkpoint)
        => checkpoint.CopyPages().ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
    internal static EconomyCheckpoint Scale(int count)
    {
        var basis = Checkpoint(); var transactions = ImmutableArray.CreateBuilder<TransactionSummary>(count);
        var requests = ImmutableArray.CreateBuilder<RequestReceipt>(count);
        for (int i = 0; i < count; i++)
        {
            string transactionId = Id(1000 + i), requestId = Id(100000 + i);
            var terms = Terms() with { Payer = i % 2 == 0 ? Alice : Bob, Payee = i % 2 == 0 ? Bob : Alice };
            transactions.Add(basis.Transactions[0] with { Id = transactionId, Terms = terms, Revision = 1, LastSequence = i + 1,
                FundingSource = new(EndpointKind.Ledger, Id(i % 2 == 0 ? 1 : 2)) });
            var request = new JournalRequest(requestId, transactionId, terms.Payer.Id, "pay", "{\"amount\":7}");
            requests.Add(Receipt(request, i + 1, i + 1));
        }
        return basis with { Sequence = count, Transactions = transactions.ToImmutable(), Requests = requests.ToImmutable(),
            Accounts = [Account(1, Coin(3, count % 2 == 0 ? 100 : 93)), count % 2 == 0 ? Account(2) : Account(2, Coin(4, 7))] };
    }
}

public sealed class ProductionContractTests
{
    [Fact]
    public void ZeroCurrencyDomainActionsRemainRepresentableWithoutInventingPayments()
    {
        var summary = ContractFixture.Checkpoint().Transactions[0];
        var terms = summary.Terms with { Kind = JournalTransactionKind.ConditionalPayment, Amounts = summary.Terms.Amounts.Clear() };
        var evidence = new OperationEvidence(ContractFixture.Id(50), summary.Id, ContractFixture.Id(20), EvidenceKind.DomainAction,
            terms.Origin, OperationOutcome.Completed, new string('A', 64));
        summary = summary with { Terms = terms, Currencies = summary.Currencies.Clear(), FundingSource = null,
            Operation = new(ContractFixture.Id(51), OperationOutcome.Completed, evidence) };
        JournalValidation.Summary(summary, 2);
        Assert.Throws<InvalidDataException>(() => JournalValidation.Summary(summary with { Operation = null }, 2));
        Assert.Throws<InvalidDataException>(() => JournalValidation.Terms(terms with { Kind = JournalTransactionKind.Charge }));
        Assert.Throws<InvalidDataException>(() => JournalValidation.Terms(terms with { Kind = JournalTransactionKind.Refund }));
    }

    [Fact]
    public void CatalogueChangesWithNoStoredCoinsStillRetainTheirDefinitionsAndReason()
    {
        var request = ContractFixture.Request() with { Action = "catalogue", PayloadJson = "{\"edit\":true}" };
        const string after = "{\"Format\":\"ssff-release\",\"SchemaVersion\":1,\"Currencies\":{},\"Name\":\"edited\"}";
        var movement = new MoneyMovement([], [], [], [], ContractFixture.CatalogueHash);
        var payload = new CatalogueCommitted(ContractFixture.CatalogueHash, JournalPersistence.CatalogueHash(after),
            ContractFixture.Catalogue, after, movement, "configuration with no holdings");
        var entry = new JournalEvent(1, request.TransactionId, request.Id, request.Actor, ContractFixture.Now, JournalTransactionKind.CatalogueChange, payload);
        var commit = new JournalCommit(request, ContractFixture.Receipt(request, 1, 1), [entry]);
        JournalPersistence.EncodeCommit(ContractFixture.World, commit);
        JournalValidation.Terms(ContractFixture.Terms(JournalTransactionKind.CatalogueChange) with { Amounts = ContractFixture.Map(1L).Clear() });
    }

    [Fact]
    public void IdentityOnlyChangesCannotBeMisreportedAsCollectedPayments()
    {
        var commit = ContractFixture.Commit(); var funded = (FundingCommitted)commit.Events[1].Payload;
        var coin = ContractFixture.Coin(3, 93);
        var movement = funded.Movement with { Postings = [],
            Coins = [new(ContractFixture.Id(1), "coins", coin.Id, coin, coin with { Template = "{\"edited\":true}" })],
            ExpectedAccounts = [new(ContractFixture.Id(1), "coins", 0, 1)] };
        var error = Assert.Throws<InvalidDataException>(() => JournalValidation.Event(commit.Events[1] with {
            Payload = funded with { Movement = movement } }));
        Assert.Contains("value postings", error.Message);
    }

    [Fact]
    public void FundingCarriesAccountAndCatalogueVersionsForTheFutureCommitCoordinator()
    {
        var commit = ContractFixture.Commit(); var funded = (FundingCommitted)commit.Events[1].Payload;
        Assert.Equal(2, funded.Movement.ExpectedAccounts.Length); Assert.Equal(ContractFixture.CatalogueHash, funded.Movement.CatalogueHash);
        var missing = funded with { Movement = funded.Movement with { ExpectedAccounts = [] } };
        Assert.Throws<InvalidDataException>(() => JournalValidation.Event(commit.Events[1] with { Payload = missing }));
        var invalid = funded with { Movement = funded.Movement with { ExpectedAccounts = funded.Movement.ExpectedAccounts.SetItem(0,
            funded.Movement.ExpectedAccounts[0] with { CurrencyRevision = -1 }) } };
        Assert.Throws<InvalidDataException>(() => JournalValidation.Event(commit.Events[1] with { Payload = invalid }));
    }

    [Fact]
    public void CatalogueEventsRetainVerifiedDefinitionsWithoutRequiringAValueChange()
    {
        const string afterJson = "{\"Format\":\"ssff-release\",\"SchemaVersion\":1,\"Currencies\":{},\"Description\":\"edited\"}";
        var request = ContractFixture.Request() with { Action = "catalogue", PayloadJson = "{\"edit\":true}" };
        var before = ContractFixture.Coin(3, 93); var after = before with { Template = "{\"new-identity\":true}" };
        var movement = new MoneyMovement([], [new(ContractFixture.Id(1), "coins", before.Id, before, after)], [],
            [new(ContractFixture.Id(1), "coins", 0, 1)], ContractFixture.CatalogueHash);
        var payload = new CatalogueCommitted(ContractFixture.CatalogueHash, JournalPersistence.CatalogueHash(afterJson),
            ContractFixture.Catalogue, afterJson, movement, "identity change");
        var entry = new JournalEvent(1, request.TransactionId, request.Id, request.Actor, ContractFixture.Now, JournalTransactionKind.CatalogueChange, payload);
        var commit = new JournalCommit(request, ContractFixture.Receipt(request, 1, 1), [entry]);
        var loaded = JournalPersistence.DecodeCommit(ContractFixture.World, JournalPersistence.EncodeCommit(ContractFixture.World, commit));
        Assert.Equal(afterJson, Assert.IsType<CatalogueCommitted>(loaded.Events[0].Payload).AfterJson);
        Assert.Throws<InvalidDataException>(() => JournalValidation.Event(entry with { Payload = payload with { AfterJson = ContractFixture.Catalogue } }));
    }

    [Theory]
    [InlineData((int)OperationOutcome.Prepared)] [InlineData((int)OperationOutcome.Completed)]
    [InlineData((int)OperationOutcome.NotCompleted)] [InlineData((int)OperationOutcome.Uncertain)]
    public void ConditionalCancellationRequiresAnEstablishedNotCompletedOutcome(int state)
    {
        var outcome = (OperationOutcome)state;
        var summary = ContractFixture.Checkpoint().Transactions[0]; var terms = summary.Terms with { Kind = JournalTransactionKind.ConditionalPayment };
        var proof = new OperationEvidence(ContractFixture.Id(50), summary.Id, ContractFixture.Id(20), EvidenceKind.DomainAction,
            terms.Origin, outcome, new string('A', 64));
        summary = summary with { OriginalChargeTerms = null, Terms = terms, FinalizedUtc = null, Cancelled = true, CancellationReason = "cancel",
            Currencies = ContractFixture.Map(new CurrencyProgress(7, 0, 0, 0, 0, 0, 0, 0)), NeedsReview = outcome == OperationOutcome.Uncertain,
            Operation = new(ContractFixture.Id(51), outcome, outcome == OperationOutcome.Prepared ? null : proof) };
        if (outcome == OperationOutcome.NotCompleted) JournalValidation.Summary(summary, 2);
        else Assert.Throws<InvalidDataException>(() => JournalValidation.Summary(summary, 2));
    }

    [Fact]
    public void LedgerReservationCannotBecomeCollectedBeforeDomainCompletion()
    {
        var summary = ContractFixture.Checkpoint().Transactions[0]; var terms = summary.Terms with { Kind = JournalTransactionKind.ConditionalPayment };
        summary = summary with { OriginalChargeTerms = null, Terms = terms, FinalizedUtc = null,
            Currencies = ContractFixture.Map(new CurrencyProgress(7, 7, 0, 0, 0, 0, 0, 0)), Operation = new(ContractFixture.Id(51), OperationOutcome.Prepared, null) };
        Assert.Throws<InvalidDataException>(() => JournalValidation.Summary(summary, 2));
    }

    [Fact]
    public void InventoryEvidenceSurvivesCheckpointingAndMustIdentifyAnExistingRequest()
    {
        var snapshot = ContractFixture.Checkpoint(); var summary = snapshot.Transactions[0] with { FundingSource = new(EndpointKind.Inventory, "alice") };
        Assert.Throws<InvalidDataException>(() => JournalValidation.Summary(summary, 2));
        var proof = new OperationEvidence(ContractFixture.Id(50), summary.Id, ContractFixture.Id(20), EvidenceKind.InventoryFunding,
            new("inventory", "alice"), OperationOutcome.Completed, new string('A', 64));
        summary = summary with { Evidence = [proof] }; snapshot = snapshot with { Transactions = [summary] };
        var prepared = JournalPersistence.PrepareCheckpoint(snapshot); var pages = ContractFixture.Pages(prepared);
        var loaded = JournalPersistence.Load(ContractFixture.World, prepared.CopyManifest(), key => pages.GetValueOrDefault(key));
        Assert.Equal(proof, loaded.Checkpoint.Transactions[0].Evidence.Single());
        Assert.Throws<InvalidDataException>(() => JournalCheckpointValidation.Validate(snapshot with {
            Transactions = [summary with { Evidence = [proof with { RequestId = ContractFixture.Id(99) }] }] }));
    }

    [Fact]
    public void ExplicitAdjustmentsHaveBalancedSystemLegsAndMandatoryReasons()
    {
        var request = ContractFixture.Request(); var movement = new MoneyMovement([
            new(new(EndpointKind.System, "adjustment"), "coins", -7), new(new(EndpointKind.Ledger, ContractFixture.Id(2)), "coins", 7)],
            [new(ContractFixture.Id(2), "coins", ContractFixture.Id(4), null, ContractFixture.Coin(4, 7))], [],
            [new(ContractFixture.Id(2), "coins", 0, 0)], ContractFixture.CatalogueHash);
        var entry = new JournalEvent(1, request.TransactionId, request.Id, request.Actor, ContractFixture.Now,
            JournalTransactionKind.Adjustment, new AdjustmentCommitted(movement, "approved correction"));
        var commit = new JournalCommit(request, ContractFixture.Receipt(request, 1, 1), [entry]);
        JournalPersistence.EncodeCommit(ContractFixture.World, commit);
        Assert.Throws<InvalidDataException>(() => JournalPersistence.EncodeCommit(ContractFixture.World,
            commit with { Events = [entry with { Payload = new AdjustmentCommitted(movement, "") }] }));
        Assert.Throws<InvalidDataException>(() => JournalPersistence.EncodeCommit(ContractFixture.World,
            commit with { Events = [entry with { Payload = new FundingCommitted(movement, false, null) }] }));
    }

    [Fact]
    public void HeldCreditAndDeliveryCannotBorrowAnotherTransactionsEscrow()
    {
        var request = ContractFixture.Request();
        var movement = new MoneyMovement([
            new(new(EndpointKind.Held, ContractFixture.Id(10)), "coins", -7),
            new(new(EndpointKind.Inventory, "bob"), "coins", 7)], [], [
                new(ContractFixture.Id(50), request.TransactionId, request.Id, EvidenceKind.InventoryDelivery,
                    new("inventory", "bob"), OperationOutcome.Completed, new string('A', 64))], [], ContractFixture.CatalogueHash);
        var entry = new JournalEvent(1, request.TransactionId, request.Id, request.Actor, ContractFixture.Now,
            JournalTransactionKind.Transfer, new HeldDelivered(movement));
        JournalValidation.Event(entry);
        var wrong = movement with { Postings = movement.Postings.SetItem(0, movement.Postings[0] with {
            Endpoint = new(EndpointKind.Held, ContractFixture.Id(99)) }) };
        Assert.Throws<InvalidDataException>(() => JournalValidation.Event(entry with { Payload = new HeldDelivered(wrong) }));
        wrong = movement with { Postings = movement.Postings.SetItem(1, new(new(EndpointKind.Held, ContractFixture.Id(99)), "coins", 7)) };
        Assert.Throws<InvalidDataException>(() => JournalValidation.Event(entry with { Payload = new HeldDelivered(wrong) }));
    }

    [Fact]
    public void LargeAccountsAreCheckpointedAsIndividualCoinRows()
    {
        var snapshot = ContractFixture.Checkpoint(); var account = snapshot.Accounts[0];
        var first = account.Coins.Values.Single() with { Template = new string('x', 600000) };
        var second = ContractFixture.Coin(90, 1) with { Template = new string('y', 600000) };
        account = account with { Coins = ImmutableSortedDictionary<string, CoinState>.Empty.Add(first.Id, first).Add(second.Id, second) };
        snapshot = snapshot with { Accounts = [account, snapshot.Accounts[1]] };
        var prepared = JournalPersistence.PrepareCheckpoint(snapshot, 1); var pages = ContractFixture.Pages(prepared);
        Assert.Equal(3, prepared.Manifest.CheckpointPages.Count(p => p.Kind == JournalBlockKind.Coins));
        var loaded = JournalPersistence.Load(ContractFixture.World, prepared.CopyManifest(), key => pages.GetValueOrDefault(key));
        Assert.Equal(2, loaded.Checkpoint.Accounts[0].Coins.Count);
        Assert.Equal(600000, loaded.Checkpoint.Accounts[0].Coins[first.Id].Template.Length);
    }

    [Fact]
    public void RevisedChargesRetainOriginalTermsWithoutDuplicatingOrdinaryTerms()
    {
        var summary = ContractFixture.Checkpoint().Transactions[0];
        var original = summary.Terms with { Kind = JournalTransactionKind.Charge, Amounts = ContractFixture.Map(10L) };
        var current = original with { Amounts = ContractFixture.Map(7L), Payer = new(PartyKind.Player, "new-liable-player") };
        summary = summary with { OriginalChargeTerms = original, Terms = current };
        JournalValidation.Summary(summary, 2);
        Assert.Equal(10, summary.OriginalTerms.Amounts["coins"]); Assert.Equal(7, summary.Terms.Amounts["coins"]);
        var ordinary = ContractFixture.Checkpoint().Transactions[0]; Assert.Null(ordinary.OriginalChargeTerms);
        Assert.Same(ordinary.Terms, ordinary.OriginalTerms);
    }

    [Fact]
    public void OneTransactionCanHaveMultipleEventsAndIndependentRequestReceipts()
    {
        var snapshot = ContractFixture.Checkpoint();
        Assert.Single(snapshot.Requests); Assert.Equal(2, snapshot.Sequence);
        var prepared = JournalPersistence.PrepareCheckpoint(snapshot, 1); var pages = ContractFixture.Pages(prepared);
        var loaded = JournalPersistence.Load(ContractFixture.World, prepared.CopyManifest(), key => pages.GetValueOrDefault(key));
        Assert.Equal(JournalPersistence.Hash(snapshot), JournalPersistence.Hash(loaded.Checkpoint)); Assert.Empty(loaded.Commits);
        var commit = ContractFixture.Commit(); var roundTrip = JournalPersistence.DecodeCommit(ContractFixture.World, JournalPersistence.EncodeCommit(ContractFixture.World, commit));
        Assert.Equal(JournalPersistence.Hash(commit), JournalPersistence.Hash(roundTrip)); Assert.IsType<FundingCommitted>(roundTrip.Events[1].Payload);
        Assert.Equal(ContractFixture.Coin(3, 93).Template, loaded.Checkpoint.Accounts[0].Coins.Values.Single().Template);
    }

    [Fact]
    public void RequestFingerprintUsesCanonicalBusinessInputWithoutRequestIdOrEventTime()
    {
        var first = ContractFixture.Request(); var receipt = ContractFixture.Receipt(first, 1, 2);
        var reordered = first with { PayloadJson = " { \"currency\" : \"coins\", \"amount\" : 7 } " };
        Assert.Equal(receipt, JournalRequests.Match(reordered, receipt));
        Assert.Equal(JournalRequests.Fingerprint(first), JournalRequests.Fingerprint(first with { Id = ContractFixture.Id(99) }));
        Assert.Throws<InvalidDataException>(() => JournalRequests.Match(first with { Actor = "bob" }, receipt));
        Assert.Throws<InvalidDataException>(() => JournalRequests.Match(first with { PayloadJson = "{\"amount\":8}" }, receipt));
        Assert.Throws<InvalidDataException>(() => JournalRequests.Match(first with { Id = ContractFixture.Id(99) }, receipt));
        Assert.Throws<InvalidDataException>(() => JournalRequests.Fingerprint(first with { PayloadJson = "{\"amount\":7,\"amount\":8}" }));
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public void RefundsPreserveGrossHistoryAndRemainBackedByTheirLinkedPayment(bool funded, bool held)
    {
        var snapshot = ContractFixture.Refund(funded, held); JournalCheckpointValidation.Validate(snapshot);
        var parent = snapshot.Transactions[0].Currencies["coins"];
        Assert.Equal(7, parent.Collected); Assert.Equal(held ? 0 : 7, parent.Delivered);
        Assert.Equal(funded ? 3 : 0, parent.Refunded);
        var prepared = JournalPersistence.PrepareCheckpoint(snapshot, 1); var pages = ContractFixture.Pages(prepared);
        var loaded = JournalPersistence.Load(ContractFixture.World, prepared.CopyManifest(), key => pages.GetValueOrDefault(key));
        Assert.Equal(JournalPersistence.Hash(snapshot), JournalPersistence.Hash(loaded.Checkpoint));
    }

    [Fact]
    public void RefundReturnsToActualFundingOwnerWhenLiabilityBelongsToSomeoneElse()
    {
        var snapshot = ContractFixture.Refund(); var parent = snapshot.Transactions[0];
        var terms = parent.Terms with { Kind = JournalTransactionKind.Charge, Payer = new(PartyKind.Player, "liable-player") };
        parent = parent with { OriginalChargeTerms = null, Terms = terms };
        JournalCheckpointValidation.Validate(snapshot with { Transactions = [parent, snapshot.Transactions[1]] });
        var child = snapshot.Transactions[1]; var wrong = child.Terms with { Payee = terms.Payer };
        Assert.Throws<InvalidDataException>(() => JournalCheckpointValidation.Validate(snapshot with {
            Transactions = [parent, child with { OriginalChargeTerms = null, Terms = wrong }] }));
    }

    [Theory]
    [InlineData("unlinked")] [InlineData("excess")] [InlineData("unpaid")] [InlineData("wrong-payee")]
    [InlineData("counter")] [InlineData("cycle")]
    public void InvalidRefundEvidenceCannotCreateOrEraseValue(string fault)
    {
        var snapshot = ContractFixture.Refund(); var parent = snapshot.Transactions[0]; var child = snapshot.Transactions[1];
        switch (fault)
        {
            case "unlinked": snapshot = snapshot with { Transactions = [parent] }; break;
            case "excess": parent = parent with { Currencies = ContractFixture.Map(parent.Currencies["coins"] with { PendingRecipientRefunds = 8 }) }; break;
            case "unpaid": parent = parent with { Currencies = ContractFixture.Map(new CurrencyProgress(7, 0, 0, 0, 0, 0, 0, 0)) }; break;
            case "wrong-payee": var terms = child.Terms with { Payee = new(PartyKind.Player, "stranger") }; child = child with { Terms = terms, OriginalChargeTerms = null }; break;
            case "counter": parent = parent with { Currencies = ContractFixture.Map(parent.Currencies["coins"] with { PendingRecipientRefunds = 2 }) }; break;
            case "cycle": var cyclic = child.Terms with { OriginalTransactionId = child.Id }; child = child with { Terms = cyclic, OriginalChargeTerms = null }; break;
        }
        if (fault != "unlinked") snapshot = snapshot with { Transactions = [parent, child] };
        Assert.ThrowsAny<Exception>(() => JournalCheckpointValidation.Validate(snapshot));
    }

    [Fact]
    public void ArchivedPrefixCanRemainWhileANewRefundClaimPinsTheCurrentSummary()
    {
        var snapshot = ContractFixture.Refund(); var parent = snapshot.Transactions[0];
        var archive = new ArchiveReference(ContractFixture.Id(80), new string('A', 64), new string('B', 64), 2);
        parent = parent with { Archive = archive };
        JournalCheckpointValidation.Validate(snapshot with { Transactions = [parent, snapshot.Transactions[1]], Archives = [archive] });
        Assert.Throws<InvalidDataException>(() => JournalValidation.Summary(parent with { FinalizedUtc = ContractFixture.Now }, 3));
    }

    [Theory]
    [InlineData("partial")] [InlineData("held-negative")] [InlineData("delivered-excess")] [InlineData("reserved-funded")]
    [InlineData("cancel-funded")] [InlineData("finalize-held")]
    public void InvalidLifecycleTotalsAreRejected(string fault)
    {
        var summary = ContractFixture.Checkpoint().Transactions[0]; var progress = summary.Currencies["coins"];
        switch (fault)
        {
            case "partial": progress = progress with { Collected = 6 }; break;
            case "held-negative": progress = progress with { PendingHeldRefunds = 1 }; break;
            case "delivered-excess": progress = progress with { Delivered = 8 }; break;
            case "reserved-funded": progress = progress with { Reserved = 7 }; break;
            case "cancel-funded": summary = summary with { Cancelled = true, CancellationReason = "cancel" }; break;
            case "finalize-held": progress = progress with { Delivered = 0 }; break;
        }
        Assert.Throws<InvalidDataException>(() => JournalValidation.Summary(summary with { Currencies = ContractFixture.Map(progress) }, 2));
    }

    [Fact]
    public void ReservationsMatchExactGroupsAndCannotOverlapBeyondAvailableQuantity()
    {
        var snapshot = ContractFixture.Checkpoint(); var original = snapshot.Transactions[0];
        var reservation = new FundingReservation(ContractFixture.Id(30), [new(ContractFixture.Id(1), "coins", ContractFixture.Id(3), 7, 1,
            JournalPersistence.Hash(ContractFixture.Coin(3, 93).Template), 1)]);
        var pending = original with { Currencies = ContractFixture.Map(new CurrencyProgress(7, 0, 0, 7, 0, 0, 0, 0)), Reservation = reservation, FinalizedUtc = null };
        var valid = snapshot with { Transactions = [pending] }; JournalCheckpointValidation.Validate(valid);
        var bad = reservation with { Coins = [reservation.Coins[0] with { TemplateHash = new string('F', 64) }] };
        Assert.Throws<InvalidDataException>(() => JournalCheckpointValidation.Validate(valid with { Transactions = [pending with { Reservation = bad }] }));
        var second = pending with { Id = ContractFixture.Id(11), LastSequence = 3, Reservation = reservation with { Id = ContractFixture.Id(31) } };
        var request = ContractFixture.Request(21, 11);
        // Both reservations are individually valid, but only ten units remain in this group.
        valid = valid with { Sequence = 3, Transactions = [pending, second], Requests = [valid.Requests[0], ContractFixture.Receipt(request, 3, 3)],
            Accounts = [ContractFixture.Account(1, ContractFixture.Coin(3, 10)), valid.Accounts[1]] };
        Assert.Throws<InvalidDataException>(() => JournalCheckpointValidation.Validate(valid));
    }

    [Fact]
    public void MultiCurrencyAssessmentRequiresAnAtomicFullFundingState()
    {
        var summary = ContractFixture.Checkpoint().Transactions[0];
        var terms = summary.Terms with { Kind = JournalTransactionKind.ConditionalPayment, Amounts = summary.Terms.Amounts.Add("marks", 9) };
        summary = summary with { Terms = terms, OriginalChargeTerms = null, FinalizedUtc = null,
            Currencies = summary.Currencies.Add("marks", new(9, 0, 0, 0, 0, 0, 0, 0)) };
        Assert.Throws<InvalidDataException>(() => JournalValidation.Summary(summary, 2));
    }

    [Theory]
    [InlineData("unbalanced")] [InlineData("mint")] [InlineData("coin-mismatch")] [InlineData("gap")]
    [InlineData("mixed-request")] [InlineData("rejected-change")]
    public void InvalidJournalCommitCannotBeEncoded(string fault)
    {
        var commit = ContractFixture.Commit(); var second = commit.Events[1]; var payload = (FundingCommitted)second.Payload; var movement = payload.Movement;
        switch (fault)
        {
            case "unbalanced": movement = movement with { Postings = movement.Postings.SetItem(1, movement.Postings[1] with { Delta = 8 }) }; break;
            case "mint": movement = movement with { Postings = movement.Postings.SetItem(0, new(new(EndpointKind.System, "adjustment"), "coins", -7)), Coins = [movement.Coins[1]] }; break;
            case "coin-mismatch": movement = movement with { Coins = movement.Coins.SetItem(1, movement.Coins[1] with { After = ContractFixture.Coin(4, 8) }) }; break;
            case "gap": second = second with { Sequence = 3 }; commit = commit with { Receipt = commit.Receipt with { LastSequence = 3 } }; break;
            case "mixed-request": second = second with { RequestId = ContractFixture.Id(99) }; break;
            case "rejected-change": commit = commit with { Receipt = commit.Receipt with { Outcome = RequestOutcome.Rejected } }; break;
        }
        commit = commit with { Events = commit.Events.SetItem(1, second with { Payload = payload with { Movement = movement } }) };
        Assert.Throws<InvalidDataException>(() => JournalPersistence.EncodeCommit(ContractFixture.World, commit));
    }

    [Fact]
    public void AdapterEvidenceMayBelongToAnEarlierRequestOfTheSameTransaction()
    {
        var proof = new OperationEvidence(ContractFixture.Id(50), ContractFixture.Id(10), ContractFixture.Id(19), EvidenceKind.InventoryFunding,
            new("inventory", "alice"), OperationOutcome.Completed, new string('A', 64));
        var movement = new MoneyMovement([new(new(EndpointKind.Inventory, "alice"), "coins", -7), new(new(EndpointKind.Held, ContractFixture.Id(10)), "coins", 7)], [], [proof], [], ContractFixture.CatalogueHash);
        JournalValidation.Movement(movement, JournalTransactionKind.Transfer, ContractFixture.Id(10), ContractFixture.Id(20));
        Assert.Throws<InvalidDataException>(() => JournalValidation.Movement(movement with { Evidence = [proof with { TransactionId = ContractFixture.Id(99) }] },
            JournalTransactionKind.Transfer, ContractFixture.Id(10), ContractFixture.Id(20)));
    }

    [Fact]
    public void CommitTailLoadsAfterCheckpointWithoutAssumingOneEventPerTransaction()
    {
        var snapshot = ContractFixture.Checkpoint(); var prepared = JournalPersistence.PrepareCheckpoint(snapshot); var pages = ContractFixture.Pages(prepared);
        var request = ContractFixture.Request(21, 10, "{\"inspect\":true}");
        var commit = new JournalCommit(request, ContractFixture.Receipt(request, 3, 3), [new(3, request.TransactionId, request.Id, request.Actor,
            ContractFixture.Now, JournalTransactionKind.Transfer, new ReviewRequired("needs evidence"))]);
        var page = JournalPersistence.PrepareCommit(ContractFixture.World, commit); pages.Add(page.Reference.Key, page.CopyBytes());
        var manifest = prepared.Manifest with { LastSequence = 3, JournalPages = [page.Reference] };
        var loaded = JournalPersistence.Load(ContractFixture.World, JournalPersistence.EncodeManifest(manifest), key => pages.GetValueOrDefault(key));
        Assert.Equal(2, loaded.Checkpoint.Sequence); Assert.Equal(3, Assert.Single(loaded.Commits).Events[0].Sequence);
        Assert.Throws<InvalidDataException>(() => JournalPersistence.EncodeManifest(manifest with { LastSequence = 4 }));
        pages.Remove(page.Reference.Key);
        Assert.Throws<InvalidDataException>(() => JournalPersistence.Load(ContractFixture.World, JournalPersistence.EncodeManifest(manifest), key => pages.GetValueOrDefault(key)));
    }

    [Theory]
    [InlineData("schema")] [InlineData("world")] [InlineData("kind-number")] [InlineData("missing-field")]
    [InlineData("unknown-field")] [InlineData("payload")] [InlineData("duplicate-field")]
    public void UnknownOrCorruptFormatsAreRejectedWithoutMigration(string fault)
    {
        byte[] original = JournalPersistence.EncodeCommit(ContractFixture.World, ContractFixture.Commit());
        var node = JsonNode.Parse(original)!.AsObject();
        switch (fault)
        {
            case "schema": node["Schema"] = 99; break;
            case "world": node["WorldId"] = "different"; break;
            case "kind-number": node["Kind"] = 7; break;
            case "missing-field": node.Remove("Payload"); break;
            case "unknown-field": node["Undocumented"] = true; break;
            case "payload": node["Payload"]!["Events"]![1]!["Actor"] = "mallory"; break;
        }
        byte[] corrupt = fault == "duplicate-field" ? System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(original).Replace("\"Schema\":1", "\"Schema\":1,\"Schema\":1,\"Schema\":1"))
            : System.Text.Encoding.UTF8.GetBytes(node.ToJsonString());
        Assert.ThrowsAny<Exception>(() => JournalPersistence.DecodeCommit(ContractFixture.World, corrupt));
        Assert.Equal(JournalPersistence.Hash(ContractFixture.Commit()), JournalPersistence.Hash(JournalPersistence.DecodeCommit(ContractFixture.World, original)));
    }

    [Fact]
    public void MissingOrLegacyWorldDataNeverBecomesFreshMoney()
    {
        var empty = new EconomyCheckpoint(ContractFixture.World, 0, ContractFixture.Catalogue, [], [], [], [], []);
        Assert.Throws<InvalidDataException>(() => JournalPersistence.DecodeManifest(ContractFixture.World, null));
        Assert.Throws<InvalidDataException>(() => JournalPersistence.PrepareOpening(empty, true));
        var fresh = JournalPersistence.PrepareOpening(empty, false); Assert.Single(fresh.CopyPages());
        Assert.Equal(0, JournalPersistence.DecodeManifest(ContractFixture.World, fresh.CopyManifest()).LastSequence);
        Assert.Throws<InvalidDataException>(() => JournalPersistence.PrepareOpening(empty with {
            Ledgers = ContractFixture.Checkpoint().Ledgers, Accounts = ContractFixture.Checkpoint().Accounts }, false));
    }

    [Fact]
    public void PreparedCheckpointOwnsReturnedBytesAndMissingPagesFailClosed()
    {
        var prepared = JournalPersistence.PrepareCheckpoint(ContractFixture.Checkpoint(), 1); var original = prepared.CopyManifest();
        var copy = prepared.CopyManifest(); copy[0] = 0; Assert.Equal(original, prepared.CopyManifest());
        var pages = ContractFixture.Pages(prepared); var first = prepared.CopyPages().First(); first.Value[0] = 0;
        Assert.NotEqual(first.Value, prepared.CopyPages().Single(p => p.Key == first.Key).Value);
        pages.Remove(prepared.Manifest.CheckpointPages[0].Key);
        Assert.Throws<InvalidDataException>(() => JournalPersistence.Load(ContractFixture.World, original, key => pages.GetValueOrDefault(key)));
    }
}
