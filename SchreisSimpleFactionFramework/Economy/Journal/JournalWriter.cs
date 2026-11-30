using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalWriterLimits(int RecordsPerStep = 128, int TargetPageBytes = 256 * 1024,
    int MaxJournalPages = 1024, int MaxManifestBytes = 1024 * 1024)
{
    internal void Validate() => Require(RecordsPerStep is > 0 and <= 4096 && TargetPageBytes is >= 1024 and <= JournalPersistence.MaxBlockBytes
        && MaxJournalPages is > 0 and <= 4096 && MaxManifestBytes is >= 1024 and <= JournalPersistence.MaxBlockBytes, "Invalid writer limits.");
}

internal sealed class JournalWriter
{
    private readonly IJournalStorage storage;
    private readonly string world;
    private readonly JournalWriterLimits limits;
    private readonly JournalArchives? archives;
    private byte[]? published;
    private CheckpointJob? job;
    internal JournalManifest Manifest { get; private set; }
    internal bool IsCheckpointing => job != null;
    internal JournalWriter(IJournalStorage storage, string world, JournalManifest manifest, byte[]? published, JournalWriterLimits limits, JournalArchives? archives = null)
    { this.storage = storage; this.world = world; this.limits = limits; this.archives = archives; limits.Validate(); Manifest = manifest; this.published = published?.ToArray(); }
    internal void Initialize(JournalState state)
    {
        Require(published == null && state.Sequence == 0, "Journal is already initialized."); Begin(state);
        while (!Step()) { }
    }
    internal void Append(JournalCommit commit)
    {
        storage.EnsureReady(); Require(Manifest.JournalPages.Length < limits.MaxJournalPages, "Checkpoint must finish before more journal pages can be committed.");
        Require(commit.Receipt.FirstSequence == Manifest.LastSequence + 1, "Writer commit sequence changed.");
        var page = JournalPersistence.PrepareCommit(world, commit); Stage(page.Reference.Key, page.CopyBytes());
        Publish(Manifest with { JournalPages = Manifest.JournalPages.Add(page.Reference), LastSequence = commit.Receipt.LastSequence });
    }
    internal void Begin(JournalState state)
    {
        storage.EnsureReady(); Require(job == null, "Checkpoint already running."); Require(state.Sequence == Manifest.LastSequence, "Checkpoint capture is stale.");
        job = new(state, Manifest.JournalPages);
    }
    internal bool Step()
    {
        storage.EnsureReady(); var current = job ?? throw new InvalidOperationException("No checkpoint is running.");
        try
        {
            if (!current.Step(this, limits)) return false;
            StoredPage? head = Manifest.HistoryHead;
            if (!current.CapturedCommits.IsEmpty)
            {
                var history = new JournalHistorySegment(head, current.CapturedCommits);
                byte[] bytes = JournalPersistence.EncodeHistory(world, current.CapturedCommits[0].FirstSequence, current.Snapshot.Sequence, history);
                head = Reference(bytes, JournalBlockKind.History, current.CapturedCommits[0].FirstSequence, current.Snapshot.Sequence, current.CapturedCommits.Length);
                Stage(head.Key, bytes);
            }
            var next = new JournalManifest(JournalPersistence.Schema, world, current.Snapshot.Sequence, Manifest.LastSequence,
                current.Snapshot.CatalogueHash, current.Pages.ToImmutableArray(), Manifest.JournalPages.Where(p => p.FirstSequence > current.Snapshot.Sequence).ToImmutableArray(), head)
                { BillingCalendar = Manifest.BillingCalendar };
            Publish(next, current.Bytes); current.Dispose(); job = null; return true;
        }
        catch { current.Dispose(); job = null; throw; } // Advanced iterators are never retried after failure.
    }
    internal void SaveBillingCalendar(JournalBillingCalendarState calendar)
    {
        long sequence = Manifest.LastSequence;
        byte[] bytes = JournalPersistence.EncodeBillingCalendar(world, sequence, calendar);
        var page = Reference(bytes, JournalBlockKind.BillingCalendar, sequence, sequence, 1);
        var previous = Manifest.BillingCalendar;
        if (previous == page) return;
        Stage(page.Key, bytes);
        Publish(Manifest with { BillingCalendar = page });
        if (previous != null && storage is WorldSaveJournalStore native)
            native.DiscardSupersededBillingCalendar(previous);
    }
    private void Stage(string key, byte[] bytes)
    {
        storage.WriteImmutable(key, bytes);
        Require(WorldSaveJournalStore.Same(storage.Read(key), bytes), "Staged page verification failed.");
    }
    private void Publish(JournalManifest candidate, long checkpointBytes = 0)
    {
        byte[] bytes = JournalPersistence.EncodeManifest(candidate); Require(bytes.Length <= limits.MaxManifestBytes, "Journal manifest exceeds its limit.");
        Require(checkpointBytes + bytes.Length <= JournalPersistence.MaxBlockBytes, "Checkpoint and manifest exceed the current 64 MiB safeguard.");
        try { storage.CompareExchangeRoot(published, bytes); }
        catch (JournalRootConflictException) { throw; }
        catch (Exception error)
        {
            try
            {
                byte[]? observed = storage.Read(JournalPersistence.RootKey);
                if (!WorldSaveJournalStore.Same(observed, published)) storage.CompareExchangeRoot(bytes, published);
                Require(WorldSaveJournalStore.Same(storage.Read(JournalPersistence.RootKey), published), "Logical root restoration did not verify.");
            }
            catch (Exception restoration)
            {
                var failure = new JournalRecoveryException("Journal publication outcome requires review.", new AggregateException(error, restoration));
                storage.Fault(failure); throw failure;
            }
            throw new System.IO.IOException("Journal publication rejected; prior root retained.", error);
        }
        published = bytes; Manifest = candidate;
    }
    private static StoredPage Reference(byte[] bytes, JournalBlockKind kind, long first, long last, int count)
    { string hash = JournalPersistence.HashBytes(bytes); return new(JournalPersistence.Prefix + "page:" + hash, hash, bytes.Length, kind, first, last, count); }

    internal IEnumerable<JournalCommit> History(string? transaction = null, IReadOnlySet<string>? transactions = null)
    {
        // Snapshot references before enumeration. This maintenance path is independent of live reads.
        return EnumerateHistory(Manifest.JournalPages, Manifest.HistoryHead, transaction, transactions);
    }
    private IEnumerable<JournalCommit> EnumerateHistory(ImmutableArray<StoredPage> active, StoredPage? head, string? transaction, IReadOnlySet<string>? transactions)
    {
        var reader = new JournalHistory(world, storage, archives);
        IEnumerable<StoredPage> Pages()
        {
            foreach (var page in active.Reverse()) yield return page;
            foreach (var page in reader.References(head).Reverse()) yield return page;
        }
        foreach (var page in Pages())
        {
            if (page.TransactionId is { } id && (transaction != null && id != transaction || transactions?.Contains(id) == false)) continue;
            var commit = reader.Read(page);
            if (transaction != null && commit.Receipt.TransactionId != transaction || transactions?.Contains(commit.Receipt.TransactionId) == false) continue;
            yield return commit;
            if (transaction != null && commit.Events[0].Payload is TransactionOpened) yield break;
        }
    }
    internal JournalArchiveResult Compact(JournalState state, string actor, DateTimeOffset utc, JournalArchiveLimits bounds,
        Func<TransactionSummary, bool> safe, bool preview = false)
    {
        storage.EnsureReady(); bounds.Validate(); Require((preview || job == null) && archives != null, "Finish checkpointing and provide an archive store before compaction.");
        Require(utc.Offset == TimeSpan.Zero, "Archive timestamps must be UTC.");
        var captured = Manifest; DateTimeOffset cutoff = utc.AddDays(-bounds.RetentionDays);
        var reader = new JournalHistory(world, storage, archives); var references = reader.References(captured.HistoryHead);
        var eligible = state.Transactions.Values.Where(t => t.FinalizedUtc <= cutoff && t.LastSequence <= captured.CheckpointSequence && !JournalState.Pinned(t))
            .OrderBy(t => t.FinalizedUtc).ThenBy(t => t.LastSequence).ThenBy(t => t.Id, StringComparer.Ordinal).ToArray();
        var ids = eligible.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var groups = new Dictionary<string, List<StoredPage>>(StringComparer.Ordinal);
        foreach (var reference in references.Where(p => p.Archive == null))
        {
            string id = reference.TransactionId ?? reader.Read(reference).Receipt.TransactionId;
            if (!ids.Contains(id)) continue;
            if (!groups.TryGetValue(id, out var list)) groups.Add(id, list = new());
            list.Add(reference with { TransactionId = id });
        }
        var selected = new List<StoredPage>(); long bytes = 0; int transactions = 0;
        foreach (var transaction in eligible)
        {
            if (transactions == bounds.TransactionsPerBatch) break;
            if (!groups.TryGetValue(transaction.Id, out var group)) continue;
            long size = group.Sum(p => (long)p.Bytes);
            if (bytes + size > bounds.DetailBytes || selected.Count + group.Count > bounds.CommitsPerBatch || !safe(transaction)) continue;
            selected.AddRange(group); bytes += size; transactions++;
        }
        if (preview || selected.Count == 0) return new(transactions, selected.Count, bytes, null);
        var rows = selected.OrderBy(p => p.FirstSequence).Select(p => new JournalArchivedCommit(p, reader.Read(p))).ToImmutableArray();
        var document = new JournalArchiveDocument(JournalPersistence.Schema, world, Guid.NewGuid().ToString("N"), actor, utc, cutoff, state.Sequence, rows);
        var location = archives.Write(document); // Flush, publish and read back before changing any native reference.
        Require(ReferenceEquals(Manifest, captured) && job == null, "History changed during archive preparation; the unreferenced file was retained.");
        var replacements = rows.ToDictionary(r => r.Page.Key, r => r.Page with { Archive = location }, StringComparer.Ordinal);
        StoredPage? head = null;
        foreach (var chunk in references.Select(p => replacements.GetValueOrDefault(p.Key, p)).Chunk(128))
        {
            var segment = new JournalHistorySegment(head, chunk.ToImmutableArray());
            byte[] data = JournalPersistence.EncodeHistory(world, chunk[0].FirstSequence, chunk[^1].LastSequence, segment);
            head = Reference(data, JournalBlockKind.History, chunk[0].FirstSequence, chunk[^1].LastSequence, chunk.Length); Stage(head.Key, data);
        }
        Publish(captured with { HistoryHead = head }); return new(transactions, rows.Length, bytes, location);
    }
    private sealed class CheckpointJob : IDisposable
    {
        internal JournalState Snapshot { get; }
        internal ImmutableArray<StoredPage> CapturedCommits { get; }
        internal List<StoredPage> Pages { get; } = new();
        private readonly IEnumerator<(JournalBlockKind Kind, object Value)> rows;
        private (JournalBlockKind Kind, object Value)? pending;
        private long bytes;
        internal long Bytes => bytes;
        private bool done;
        internal CheckpointJob(JournalState state, ImmutableArray<StoredPage> commits)
        { Snapshot = state; CapturedCommits = commits; rows = Rows(state).GetEnumerator(); }
        internal bool Step(JournalWriter writer, JournalWriterLimits limits)
        {
            if (done) return true;
            var batch = new List<object>(); JournalBlockKind? kind = null; int size = 0;
            for (int i = 0; i < limits.RecordsPerStep; i++)
            {
                (JournalBlockKind Kind, object Value) row;
                if (pending != null) { row = pending.Value; pending = null; }
                else if (rows.MoveNext()) row = rows.Current;
                else { done = true; break; }
                int length = JournalPersistence.RowBytes(row.Value);
                if (batch.Count > 0 && (kind != row.Kind || size + length > limits.TargetPageBytes)) { pending = row; break; }
                kind = row.Kind; batch.Add(row.Value); size = checked(size + length);
            }
            if (batch.Count > 0)
            {
                byte[] data = JournalPersistence.EncodeRows(writer.world, kind!.Value, Snapshot.Sequence, batch.ToArray());
                bytes = checked(bytes + data.Length); Require(bytes <= JournalPersistence.MaxBlockBytes, "Checkpoint exceeds the current 64 MiB safeguard.");
                var page = Reference(data, kind.Value, Snapshot.Sequence, Snapshot.Sequence, batch.Count);
                writer.Stage(page.Key, data); Pages.Add(page);
            }
            return done;
        }
        private static IEnumerable<(JournalBlockKind, object)> Rows(JournalState state)
        {
            yield return (JournalBlockKind.Catalogue, state.CatalogueJson);
            foreach (var ledger in state.Ledgers.Values) yield return (JournalBlockKind.Ledgers, ledger);
            foreach (var account in state.Accounts.Values) yield return (JournalBlockKind.Accounts, new AccountHeader(account.LedgerId, account.Currency, account.Revision));
            foreach (var account in state.Accounts.Values) foreach (var coin in account.Coins.Values)
                yield return (JournalBlockKind.Coins, new AccountCoin(account.LedgerId, account.Currency, coin));
            foreach (var transaction in state.Transactions.Values) yield return (JournalBlockKind.Transactions, transaction);
            foreach (var receipt in state.Requests.Values) yield return (JournalBlockKind.Requests, receipt);
            foreach (var archive in state.Archives) yield return (JournalBlockKind.Archives, archive);
            foreach (var coffer in state.Coffers.Values) yield return (JournalBlockKind.Coffers, coffer);
            foreach (var catalogue in state.CatalogueHistory) yield return (JournalBlockKind.CatalogueHistory, new HistoricalCatalogue(catalogue.Key, catalogue.Value));
        }
        public void Dispose() => rows.Dispose();
    }
}
