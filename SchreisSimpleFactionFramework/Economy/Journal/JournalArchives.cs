using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalArchiveLocation(string Id, string Hash, int Bytes);
internal sealed record JournalArchivedCommit(StoredPage Page, JournalCommit Commit);
internal sealed record JournalArchiveDocument(int Schema, string WorldId, string Id, string Actor, DateTimeOffset CreatedUtc,
    DateTimeOffset CutoffUtc, long SourceSequence, ImmutableArray<JournalArchivedCommit> Commits);
internal sealed record JournalArchiveLimits(int RetentionDays = 30, int TransactionsPerBatch = 256,
    int CommitsPerBatch = 1024, int DetailBytes = 8 * 1024 * 1024)
{
    internal void Validate() => Require(RetentionDays is >= 1 and <= 36500 && TransactionsPerBatch is >= 1 and <= 1024
        && CommitsPerBatch is >= 1 and <= 4096 && DetailBytes is >= 1024 and <= 8 * 1024 * 1024, "Invalid journal archive limits.");
}
internal sealed record JournalArchiveResult(int Transactions, int Commits, long NativeDetailBytes, JournalArchiveLocation? File);

internal interface IJournalArchiveFiles
{
    // Immutable publication must flush before returning; existing files must never be overwritten.
    void WriteNew(string id, byte[] bytes);
    byte[] Read(string id);
}

internal sealed class JournalArchiveFiles : IJournalArchiveFiles
{
    private readonly string directory;
    internal JournalArchiveFiles(string directory) { this.directory = Path.GetFullPath(directory); }
    internal static JournalArchiveFiles ForWorld(ICoreServerAPI api) => new(api.GetOrCreateDataPath(
        "FactionFrameworkJournalArchives/" + JournalPersistence.Hash(api.WorldManager.SaveGame.SavegameIdentifier)));
    private string PathFor(string id) { Id(id); return Path.Combine(directory, id + ".json"); }
    public void WriteNew(string id, byte[] bytes)
    {
        Require(bytes.Length is > 0 and <= JournalArchives.MaxFileBytes, "Archive exceeds its safeguard.");
        Directory.CreateDirectory(directory); string target = PathFor(id), temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            File.Move(temporary, target, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public byte[] Read(string id)
    {
        using var stream = new FileStream(PathFor(id), FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(stream.Length is > 0 and <= JournalArchives.MaxFileBytes, "Invalid archive file size.");
        var bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes); Require(stream.ReadByte() == -1, "Archive changed during read."); return bytes;
    }
}

internal sealed class JournalArchives(string world, IJournalArchiveFiles files)
{
    internal const int MaxFileBytes = 16 * 1024 * 1024;
    internal static void Location(JournalArchiveLocation location)
    { Require(location != null && location.Bytes is > 0 and <= MaxFileBytes, "Invalid archive reference."); Id(location.Id); Hash(location.Hash); }
    internal JournalArchiveDocument Read(JournalArchiveLocation location)
    {
        Location(location); byte[] bytes = files.Read(location.Id);
        Require(bytes.Length == location.Bytes && JournalPersistence.HashBytes(bytes) == location.Hash, "Archive length/checksum differs from its reference.");
        var document = JournalPersistence.DecodeArchive(bytes); Validate(document);
        Require(document.Id == location.Id, "Archive identity differs from its reference."); return document;
    }
    internal JournalArchiveLocation Write(JournalArchiveDocument document)
    {
        Validate(document); byte[] bytes = JournalPersistence.EncodeArchive(document);
        Require(bytes.Length <= MaxFileBytes, "Archive exceeds its safeguard; native history retained.");
        var location = new JournalArchiveLocation(document.Id, JournalPersistence.HashBytes(bytes), bytes.Length);
        files.WriteNew(document.Id, bytes); _ = Read(location); return location;
    }
    private void Validate(JournalArchiveDocument document)
    {
        Require(document.Schema == JournalPersistence.Schema && document.WorldId == world && document.SourceSequence > 0,
            "Wrong-world or unsupported archive."); Id(document.Id); Text(document.Actor);
        Require(document.CreatedUtc.Offset == TimeSpan.Zero && document.CutoffUtc.Offset == TimeSpan.Zero && document.CutoffUtc <= document.CreatedUtc
            && !document.Commits.IsDefaultOrEmpty && document.Commits.Length <= 4096, "Invalid archive header.");
        var keys = new HashSet<string>(StringComparer.Ordinal); long previous = 0;
        foreach (var row in document.Commits)
        {
            Require(row != null && row.Page != null && row.Page.Archive == null && row.Page.Kind == JournalBlockKind.Commit
                && keys.Add(row.Page.Key) && row.Page.FirstSequence > previous && row.Page.LastSequence <= document.SourceSequence,
                "Duplicate, nested or unordered archive row.");
            JournalHistory.CheckCommit(world, row.Page, JournalPersistence.EncodeCommit(world, row.Commit));
            previous = row.Page.LastSequence;
        }
    }
}

// One reader per maintenance/audit operation. Full batches are cached only for that operation,
// never in the live financial state or across ordinary requests.
internal sealed class JournalHistory(string world, IJournalStorage storage, JournalArchives? archives)
{
    private readonly Dictionary<JournalArchiveLocation, JournalArchiveDocument> batches = new();
    internal static JournalCommit CheckCommit(string world, StoredPage page, byte[] bytes)
    {
        JournalPersistence.ValidateReference(page);
        Require(page.Kind == JournalBlockKind.Commit && bytes.Length == page.Bytes && JournalPersistence.HashBytes(bytes) == page.Hash, "Historical commit checksum mismatch.");
        var commit = JournalPersistence.DecodeCommit(world, bytes);
        Require(commit.Receipt.FirstSequence == page.FirstSequence && commit.Receipt.LastSequence == page.LastSequence && commit.Events.Length == page.Count
            && (page.TransactionId == null || page.TransactionId == commit.Receipt.TransactionId), "Historical commit metadata mismatch."); return commit;
    }
    internal JournalCommit Read(StoredPage page)
    {
        if (page.Archive == null) return CheckCommit(world, page, storage.Read(page.Key) ?? throw new InvalidDataException("Historical detail is unavailable."));
        if (!batches.TryGetValue(page.Archive, out var document))
        {
            Require(archives != null, "Archive reader is unavailable; current balances were preserved.");
            if (batches.Count == 2) batches.Clear();
            document = archives.Read(page.Archive);
            batches.Add(page.Archive, document);
        }
        var row = document.Commits.SingleOrDefault(r => r.Page.Key == page.Key);
        Require(row != null && row.Page == (page with { Archive = null }), "Archive row differs from its historical reference."); return row.Commit;
    }
    internal void VerifyReferences(IEnumerable<StoredPage> references)
    {
        // Candidate keys are content hashes, so their order randomly interleaves
        // files. Group the proof reads to validate each batch once without keeping
        // unbounded full-file caches. Every selected row is still checked.
        foreach (var group in references.GroupBy(p => p.Archive))
            foreach (var page in group) _ = Read(page);
    }
    internal ImmutableArray<StoredPage> References(StoredPage? head, ISet<string>? indexKeys = null)
    {
        var chunks = new List<ImmutableArray<StoredPage>>(); var seen = new HashSet<string>(StringComparer.Ordinal);
        while (head != null)
        {
            Require(seen.Add(head.Key), "Cyclic history index."); indexKeys?.Add(head.Key);
            var segment = JournalPersistence.DecodeHistory(world, head, storage.Read(head.Key) ?? throw new InvalidDataException("Historical index is unavailable."));
            chunks.Add(segment.Commits); head = segment.Previous;
        }
        chunks.Reverse(); return chunks.SelectMany(c => c).ToImmutableArray();
    }
}
