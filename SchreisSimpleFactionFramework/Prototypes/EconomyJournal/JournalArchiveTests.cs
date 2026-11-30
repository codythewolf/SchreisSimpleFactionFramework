using System.Collections.Immutable;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

internal sealed class ArchiveMemoryFiles : IJournalArchiveFiles
{
    internal readonly Dictionary<string, byte[]> Data = new();
    internal Action? BeforeWrite, AfterWrite, BeforeRead;
    internal int Reads;
    public void WriteNew(string id, byte[] bytes) { BeforeWrite?.Invoke(); Data.Add(id, bytes.ToArray()); AfterWrite?.Invoke(); }
    public byte[] Read(string id) { Reads++; BeforeRead?.Invoke(); return Data[id].ToArray(); }
}
internal static class ArchiveFixture
{
    internal static CoordinatorPolicy Policy() => new() { ArchiveCheck = t => t.Terms.Kind is JournalTransactionKind.Transfer or JournalTransactionKind.Refund };
    internal static readonly DateTimeOffset OldEnough = ContractFixture.Now.AddDays(31);
    internal static ImmutableArray<StoredPage> References(JournalCoordinator bank, IJournalStorage store, string world = ContractFixture.World)
        => new JournalHistory(world, store, null).References(bank.Manifest.HistoryHead);
}

public sealed class JournalArchiveTests
{
    [Theory]
    [InlineData("en-US")] [InlineData("tr-TR")]
    public void MultiCurrencyArchiveRoundTripsPreserveExactHashesAcrossLocales(string locale)
    {
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(locale);
            var request = ContractFixture.Request();
            var terms = CoordinatorFixture.Terms(JournalTransactionKind.ConditionalPayment, 1) with {
                Amounts = ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal).Add("a-b", 1).Add("a_b", 2) };
            var commit = new JournalCommit(request, ContractFixture.Receipt(request, 1, 1), [
                new(1, request.TransactionId, request.Id, request.Actor, ContractFixture.Now, terms.Kind, new TransactionOpened(terms))]);
            var prepared = JournalPersistence.PrepareCommit(ContractFixture.World, commit);
            var decoded = JournalPersistence.DecodeCommit(ContractFixture.World, prepared.CopyBytes());
            Assert.Equal(prepared.CopyBytes(), JournalPersistence.EncodeCommit(ContractFixture.World, decoded));
            var files = new ArchiveMemoryFiles(); var archive = new JournalArchives(ContractFixture.World, files);
            var document = new JournalArchiveDocument(JournalPersistence.Schema, ContractFixture.World, Guid.NewGuid().ToString("N"), "admin",
                ArchiveFixture.OldEnough, ContractFixture.Now.AddDays(1), 1, [new(prepared.Reference, decoded)]);
            var location = archive.Write(document); var restored = archive.Read(location).Commits.Single().Commit;
            Assert.Equal(prepared.CopyBytes(), JournalPersistence.EncodeCommit(ContractFixture.World, restored));
            var fromCulture = terms with { Amounts = terms.Amounts.WithComparers(StringComparer.CurrentCulture) };
            var summary = new TransactionSummary(request.TransactionId, null, fromCulture, 1, 1,
                terms.Amounts.ToImmutableSortedDictionary(p => p.Key, p => new CurrencyProgress(p.Value, 0, 0, 0, 0, 0, 0, 0), StringComparer.Ordinal),
                null, null, null, [], false, null, false, null, null);
            JournalValidation.Summary(summary, 1); // Key membership, not the caller's dictionary comparer, defines the assessment.
            var alternate = commit with { Events = commit.Events.SetItem(0, commit.Events[0] with { Payload = new TransactionOpened(fromCulture) }) };
            Assert.Equal(prepared.CopyBytes(), JournalPersistence.EncodeCommit(ContractFixture.World, alternate));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void InterleavedRetirementProofsReadEachBatchOnceWithoutAnUnboundedCache()
    {
        var store = new CoordinatorStore(); var files = new ArchiveMemoryFiles(); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), archiveFiles: files);
        for (int i = 0; i < 4; i++) CoordinatorFixture.Pay(bank, 1);
        CoordinatorFixture.Checkpoint(bank);
        for (int i = 0; i < 4; i++) Assert.Equal(1, bank.CompactHistory("admin", ArchiveFixture.OldEnough, new(TransactionsPerBatch: 1)).Commits);
        var references = ArchiveFixture.References(bank, store).Where(p => p.Archive != null).ToArray(); Assert.Equal(4, references.Length);
        int reads = files.Reads;
        new JournalHistory(ContractFixture.World, store, new JournalArchives(ContractFixture.World, files)).VerifyReferences(references.Concat(references.Reverse()));
        Assert.Equal(4, files.Reads - reads); CoordinatorFixture.Check(bank);
    }

    [Fact]
    public void CompactionPreservesOperationalStateAndReceiptsWithoutRequiringArchiveReadsForPayments()
    {
        var store = new CoordinatorStore(); var files = new ArchiveMemoryFiles(); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), archiveFiles: files);
        var paid = CoordinatorFixture.Pay(bank); var held = CoordinatorFixture.Pay(bank, 3, held: true);
        CoordinatorFixture.Submit(bank, ContractFixture.Id(92), new TransactionOpened(CoordinatorFixture.Terms(JournalTransactionKind.Charge, 9)));
        CoordinatorFixture.Checkpoint(bank); string state = JournalPersistence.Hash(bank.Snapshot());
        Assert.Equal(0, bank.CompactHistory("admin", ContractFixture.Now.AddDays(29)).Commits); Assert.Empty(files.Data);
        var result = bank.CompactHistory("admin", ArchiveFixture.OldEnough);
        Assert.Equal(1, result.Transactions); Assert.Equal(1, result.Commits); Assert.Single(files.Data);
        Assert.Equal(state, JournalPersistence.Hash(bank.Snapshot()));
        var refs = ArchiveFixture.References(bank, store); Assert.NotNull(refs.Single(p => p.TransactionId == paid.Id).Archive);
        Assert.Null(refs.Single(p => p.TransactionId == held.Id).Archive); Assert.Equal(5, bank.AuditHistory().Count());
        files.Data.Clear(); int reads = files.Reads;
        var loaded = JournalCoordinator.Open(store, ArchiveFixture.Policy(), ContractFixture.World, archiveFiles: files);
        loaded.Submit(paid.Request, 0, [], ContractFixture.Now); Assert.Equal(90, loaded.Read().Balance(CoordinatorFixture.A, "coins"));
        CoordinatorFixture.Pay(loaded, 1); Assert.Equal(reads, files.Reads); Assert.Equal(89, loaded.Read().Balance(CoordinatorFixture.A, "coins"));
        Assert.ThrowsAny<Exception>(() => loaded.AuditHistory().ToArray()); CoordinatorFixture.Check(loaded);
    }

    [Theory]
    [InlineData("before")] [InlineData("after")] [InlineData("readback")]
    public void ArchiveFailureLeavesNativeAuthorityUnchanged(string phase)
    {
        var store = new CoordinatorStore(); var files = new ArchiveMemoryFiles(); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), archiveFiles: files);
        CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank); byte[] root = store.Read(JournalPersistence.RootKey)!;
        string state = JournalPersistence.Hash(bank.Snapshot()); Action fault = () => throw new IOException("injected file fault");
        if (phase == "before") files.BeforeWrite = fault; else if (phase == "after") files.AfterWrite = fault; else files.BeforeRead = fault;
        Assert.Throws<IOException>(() => bank.CompactHistory("admin", ArchiveFixture.OldEnough));
        Assert.Equal(root, store.Read(JournalPersistence.RootKey)); Assert.Equal(state, JournalPersistence.Hash(bank.Snapshot()));
        Assert.Equal(3, bank.AuditHistory().Count()); files.BeforeWrite = files.AfterWrite = files.BeforeRead = null;
        Assert.Equal(1, bank.CompactHistory("admin", ArchiveFixture.OldEnough).Commits); Assert.Equal(3, bank.AuditHistory().Count());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void RootFaultAfterArchivePublicationRetainsNativeHistoryAndDoesNotImportOrphans(bool accepted)
    {
        var store = new CoordinatorStore(); var files = new ArchiveMemoryFiles(); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), archiveFiles: files);
        CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank); byte[] root = store.Read(JournalPersistence.RootKey)!;
        int roots = 0; Action<string, byte[]?> fault = (key, _) => { if (key == JournalPersistence.RootKey && ++roots == 1) throw new IOException("root fault"); };
        if (accepted) store.After = fault; else store.Before = fault;
        Assert.Throws<IOException>(() => bank.CompactHistory("admin", ArchiveFixture.OldEnough)); store.Before = store.After = null;
        Assert.Single(files.Data); Assert.Equal(root, store.Read(JournalPersistence.RootKey)); Assert.Equal(3, bank.AuditHistory().Count());
        Assert.Equal(1, bank.CompactHistory("admin", ArchiveFixture.OldEnough).Commits); Assert.Equal(2, files.Data.Count);
        Assert.Equal(3, JournalCoordinator.Open(store, ArchiveFixture.Policy(), ContractFixture.World, archiveFiles: files).AuditHistory().Count());
    }

    [Fact]
    public void ProviderPolicyAndReviewPreventArchivalEvenAfterRetentionExpires()
    {
        var store = new CoordinatorStore(); var files = new ArchiveMemoryFiles(); var policy = ArchiveFixture.Policy();
        var bank = CoordinatorFixture.Create(store, policy, archiveFiles: files); var review = CoordinatorFixture.Pay(bank);
        CoordinatorFixture.Submit(bank, review.Id, new ReviewRequired("external outcome needs review")); CoordinatorFixture.Pay(bank, 5);
        CoordinatorFixture.Checkpoint(bank); policy.ArchiveCheck = _ => false;
        Assert.Equal(0, bank.CompactHistory("admin", ArchiveFixture.OldEnough).Commits); Assert.Empty(files.Data);
        policy.ArchiveCheck = t => t.Terms.Kind == JournalTransactionKind.Transfer;
        Assert.Equal(1, bank.CompactHistory("admin", ArchiveFixture.OldEnough).Commits);
        Assert.All(ArchiveFixture.References(bank, store).Where(p => p.TransactionId == review.Id), p => Assert.Null(p.Archive));
        policy.Deny = () => throw new UnauthorizedAccessException();
        Assert.Throws<UnauthorizedAccessException>(() => bank.CompactHistory("intruder", ArchiveFixture.OldEnough));
    }

    [Fact]
    public void BoundsSkipOversizedHistoryAndNeverMoveRecoveryTailOutOfNativeStorage()
    {
        var store = new CoordinatorStore(); var files = new ArchiveMemoryFiles(); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), archiveFiles: files);
        string big = ContractFixture.Id(94); var terms = CoordinatorFixture.Terms(JournalTransactionKind.Transfer, 7) with { Origin = new("parcel", new string('x', 16000)) };
        CoordinatorFixture.Submit(bank, big, new TransactionOpened(terms), new FundingCommitted(CoordinatorFixture.Move(bank, big, 7), false, null));
        var small = CoordinatorFixture.Pay(bank, 5); CoordinatorFixture.Checkpoint(bank); var tail = CoordinatorFixture.Pay(bank, 1);
        var result = bank.CompactHistory("admin", ArchiveFixture.OldEnough, new(TransactionsPerBatch: 1, DetailBytes: 8000));
        Assert.Equal(1, result.Transactions); var refs = ArchiveFixture.References(bank, store);
        Assert.Null(refs.Single(p => p.TransactionId == big).Archive); Assert.NotNull(refs.Single(p => p.TransactionId == small.Id).Archive);
        Assert.Null(bank.Manifest.JournalPages.Single(p => p.TransactionId == tail.Id).Archive);
        var location = result.File!;
        Assert.Throws<InvalidDataException>(() => JournalPersistence.EncodeManifest(bank.Manifest with {
            JournalPages = bank.Manifest.JournalPages.SetItem(0, bank.Manifest.JournalPages[0] with { Archive = location }) }));
        CoordinatorFixture.Check(JournalCoordinator.Open(store, ArchiveFixture.Policy(), ContractFixture.World));
    }

    [Fact]
    public void ChangedRootDuringFilePreparationCannotPublishStaleCompaction()
    {
        var store = new CoordinatorStore(); var files = new ArchiveMemoryFiles(); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), archiveFiles: files);
        CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank); long sequence = bank.Read().Sequence;
        files.AfterWrite = () => CoordinatorFixture.Pay(bank, 1);
        Assert.Throws<InvalidDataException>(() => bank.CompactHistory("admin", ArchiveFixture.OldEnough));
        Assert.Equal(sequence + 2, bank.Read().Sequence); Assert.Equal(92, bank.Read().Balance(CoordinatorFixture.A, "coins"));
        Assert.Single(files.Data); Assert.All(ArchiveFixture.References(bank, store), p => Assert.Null(p.Archive)); CoordinatorFixture.Check(bank);
    }

    [Theory]
    [InlineData("world")] [InlineData("checksum")] [InlineData("duplicate")]
    public void AuditRejectsWrongWorldCorruptionAndDuplicateRows(string mutation)
    {
        var store = new CoordinatorStore(); var files = new ArchiveMemoryFiles(); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), archiveFiles: files);
        CoordinatorFixture.Pay(bank); CoordinatorFixture.Checkpoint(bank); var result = bank.CompactHistory("admin", ArchiveFixture.OldEnough);
        var location = result.File!; var reader = new JournalArchives(ContractFixture.World, files); var document = reader.Read(location);
        if (mutation == "world") document = document with { WorldId = "different-world" };
        if (mutation == "duplicate") document = document with { Commits = document.Commits.Add(document.Commits[0]) };
        byte[] changed = JournalPersistence.EncodeArchive(document); files.Data[location.Id] = changed;
        if (mutation != "checksum") location = location with { Hash = JournalPersistence.HashBytes(changed), Bytes = changed.Length };
        else files.Data[location.Id][0] ^= 1;
        Assert.Throws<InvalidDataException>(() => reader.Read(location)); Assert.Equal(93, bank.Read().Balance(CoordinatorFixture.A, "coins"));
    }

    [Fact]
    public void FilePublicationIsImmutableAndRejectsPathTraversal()
    {
        string directory = Path.Combine(Environment.GetEnvironmentVariable("SSFF_ARCHIVE_OUTPUT") ?? Path.GetTempPath(), "file-store-" + Guid.NewGuid().ToString("N"));
        var files = new JournalArchiveFiles(directory); string id = Guid.NewGuid().ToString("N");
        files.WriteNew(id, [1, 2, 3]); Assert.Throws<IOException>(() => files.WriteNew(id, [4, 5, 6])); Assert.Equal(new byte[] { 1, 2, 3 }, files.Read(id));
        Assert.Throws<InvalidDataException>(() => files.WriteNew("../escape", [4])); Assert.Throws<InvalidDataException>(() => files.Read("../escape"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }
}
