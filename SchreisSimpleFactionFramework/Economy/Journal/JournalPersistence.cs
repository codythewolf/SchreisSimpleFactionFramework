using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal enum JournalBlockKind { Manifest, Catalogue, Ledgers, Accounts, Coins, Transactions, Requests, Archives, Commit, History, Coffers, CatalogueHistory, BillingCalendar }
internal sealed record StoredPage(string Key, string Hash, int Bytes, JournalBlockKind Kind, long FirstSequence, long LastSequence, int Count)
{
    public string? TransactionId { get; init; }
    public JournalArchiveLocation? Archive { get; init; }
}
internal sealed record JournalManifest(int Schema, string WorldId, long CheckpointSequence, long LastSequence, string CatalogueHash,
    ImmutableArray<StoredPage> CheckpointPages, ImmutableArray<StoredPage> JournalPages, StoredPage? HistoryHead)
{
    [JsonRequired] public string Format { get; init; } = ReleaseDataFormat.Identifier;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public StoredPage? BillingCalendar { get; init; }
}
internal sealed record JournalHistorySegment(StoredPage? Previous, ImmutableArray<StoredPage> Commits);
internal sealed record BlockEnvelope(int Schema, string WorldId, JournalBlockKind Kind, long FirstSequence, long LastSequence,
    string Hash, JsonElement Payload);
internal sealed record LoadedJournal(EconomyCheckpoint Checkpoint, ImmutableArray<JournalCommit> Commits);
internal sealed class PreparedJournalCommit
{
    private readonly ImmutableArray<byte> bytes;
    internal StoredPage Reference { get; }
    internal PreparedJournalCommit(StoredPage reference, byte[] bytes) { Reference = reference; this.bytes = ImmutableArray.CreateRange(bytes); }
    internal byte[] CopyBytes() => bytes.ToArray();
}

internal sealed class PreparedCheckpoint
{
    private readonly ImmutableDictionary<string, ImmutableArray<byte>> pages;
    private readonly ImmutableArray<byte> manifestBytes;
    internal JournalManifest Manifest { get; }
    internal PreparedCheckpoint(JournalManifest manifest, Dictionary<string, byte[]> pages, byte[] bytes)
    {
        Manifest = manifest;
        this.pages = pages.ToImmutableDictionary(p => p.Key, p => ImmutableArray.CreateRange(p.Value), StringComparer.Ordinal);
        manifestBytes = ImmutableArray.CreateRange(bytes);
    }
    internal IEnumerable<KeyValuePair<string, byte[]>> CopyPages() => pages.Select(p => KeyValuePair.Create(p.Key, p.Value.ToArray()));
    internal byte[] CopyManifest() => manifestBytes.ToArray();
}

// Shared format/validation contract. JournalWriter owns incremental publication;
// this codec neither activates gameplay nor acknowledges a durable native save.
internal static class JournalPersistence
{
    internal const int Schema = 1;
    internal const int MaxBlockBytes = 64 * 1024 * 1024;
    internal const string Prefix = "schreissimplefactions:economy-journal-v1:";
    internal const string RootKey = Prefix + "root";
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JournalDictionaryConverter(), new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Canonical(JsonSerializer.SerializeToElement(value, Options))));
    internal static string HashBytes(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
    internal static string CatalogueHash(string json)
    {
        Text(json); using var document = JsonDocument.Parse(json);
        Require(document.RootElement.ValueKind == JsonValueKind.Object, "Catalogue snapshot must be an object.");
        return Hash(document.RootElement);
    }

    private static byte[] Canonical(JsonElement value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) WriteCanonical(writer, value);
        return stream.ToArray();
    }
    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject(); var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            { Require(names.Add(property.Name), "Duplicate JSON property."); writer.WritePropertyName(property.Name); WriteCanonical(writer, property.Value); }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        { writer.WriteStartArray(); foreach (var item in value.EnumerateArray()) WriteCanonical(writer, item); writer.WriteEndArray(); }
        else value.WriteTo(writer);
    }

    internal static byte[] EncodeCommit(string worldId, JournalCommit commit)
    {
        Commit(commit);
        return Encode(worldId, JournalBlockKind.Commit, commit.Receipt.FirstSequence, commit.Receipt.LastSequence, commit);
    }
    internal static JournalCommit DecodeCommit(string worldId, byte[] bytes)
    {
        var envelope = DecodeEnvelope(worldId, JournalBlockKind.Commit, bytes);
        var commit = envelope.Payload.Deserialize<JournalCommit>(Options) ?? throw new InvalidDataException("Missing commit.");
        Commit(commit);
        Require(commit.Receipt.FirstSequence == envelope.FirstSequence && commit.Receipt.LastSequence == envelope.LastSequence, "Commit envelope range mismatch.");
        return commit;
    }
    internal static PreparedJournalCommit PrepareCommit(string worldId, JournalCommit commit)
    {
        byte[] bytes = EncodeCommit(worldId, commit); string hash = HashBytes(bytes);
        return new(new StoredPage(Prefix + "page:" + hash, hash, bytes.Length, JournalBlockKind.Commit,
            commit.Receipt.FirstSequence, commit.Receipt.LastSequence, commit.Events.Length) { TransactionId = commit.Receipt.TransactionId }, bytes);
    }

    internal static LoadedJournal Load(string worldId, byte[]? root, Func<string, byte[]?> readPage)
    {
        var manifest = DecodeManifest(worldId, root); var checkpoint = LoadCheckpoint(worldId, manifest, readPage);
        if (manifest.BillingCalendar is { } billing) _ = ReadBillingCalendar(worldId, billing, readPage(billing.Key));
        var requests = checkpoint.Requests.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var commits = ImmutableArray.CreateBuilder<JournalCommit>();
        foreach (var page in manifest.JournalPages)
        {
            byte[] bytes = readPage(page.Key) ?? throw new InvalidDataException("Required journal page is missing; data was preserved.");
            Require(bytes.Length == page.Bytes && HashBytes(bytes) == page.Hash, "Journal page length/hash mismatch.");
            var commit = DecodeCommit(worldId, bytes);
            Require(commit.Receipt.FirstSequence == page.FirstSequence && commit.Receipt.LastSequence == page.LastSequence
                && commit.Events.Length == page.Count && requests.Add(commit.Receipt.Id)
                && (page.TransactionId == null || page.TransactionId == commit.Receipt.TransactionId), "Journal page range/count or request identity mismatch.");
            commits.Add(commit);
        }
        // Applying these validated commits to balances/state belongs to the phase-2 coordinator.
        return new(checkpoint, commits.ToImmutable());
    }

    internal static PreparedCheckpoint PrepareOpening(EconomyCheckpoint checkpoint, bool legacyFinancialDataExists)
    {
        Require(!legacyFinancialDataExists, "An incompatible development economy exists. Preserve its save and use a fresh development world; migration is not enabled.");
        Require(checkpoint.Sequence == 0 && checkpoint.Transactions.IsEmpty && checkpoint.Requests.IsEmpty
            && checkpoint.Accounts.All(a => a.Coins.IsEmpty) && checkpoint.Archives.IsEmpty && (checkpoint.Coffers == null || checkpoint.Coffers.IsEmpty)
            && (checkpoint.CatalogueHistory == null || checkpoint.CatalogueHistory.IsEmpty),
            "Opening state must not introduce unrecorded funds or history.");
        return PrepareCheckpoint(checkpoint);
    }

    internal static PreparedCheckpoint PrepareCheckpoint(EconomyCheckpoint checkpoint, int recordsPerPage = 256)
    {
        Require(recordsPerPage is > 0 and <= 4096, "Invalid checkpoint record batch size.");
        JournalCheckpointValidation.Validate(checkpoint);
        var pages = new Dictionary<string, byte[]>(StringComparer.Ordinal); var references = ImmutableArray.CreateBuilder<StoredPage>();
        Add(new[] { checkpoint.CatalogueJson }, JournalBlockKind.Catalogue);
        Add(checkpoint.Ledgers, JournalBlockKind.Ledgers);
        Add(checkpoint.Accounts.Select(a => new AccountHeader(a.LedgerId, a.Currency, a.Revision)), JournalBlockKind.Accounts);
        // Split at individual stored groups instead of repeating whole-account after-images.
        Add(checkpoint.Accounts.SelectMany(a => a.Coins.Values.Select(c => new AccountCoin(a.LedgerId, a.Currency, c))), JournalBlockKind.Coins);
        Add(checkpoint.Transactions, JournalBlockKind.Transactions);
        Add(checkpoint.Requests, JournalBlockKind.Requests);
        Add(checkpoint.Archives, JournalBlockKind.Archives);
        if (checkpoint.Coffers != null) Add(checkpoint.Coffers.Values, JournalBlockKind.Coffers);
        if (checkpoint.CatalogueHistory != null) Add(checkpoint.CatalogueHistory.Select(p => new HistoricalCatalogue(p.Key, p.Value)), JournalBlockKind.CatalogueHistory);
        var manifest = new JournalManifest(Schema, checkpoint.WorldId, checkpoint.Sequence, checkpoint.Sequence,
            CatalogueHash(checkpoint.CatalogueJson), references.ToImmutable(), [], null);
        byte[] root = EncodeManifest(manifest);
        Require(pages.Values.Sum(p => (long)p.Length) + root.Length <= MaxBlockBytes, "Checkpoint exceeds the current 64 MiB safeguard.");
        return new(manifest, pages, root);

        void Add<T>(IEnumerable<T> values, JournalBlockKind kind)
        {
            foreach (var batch in values.Chunk(recordsPerPage))
            {
                byte[] bytes = Encode(checkpoint.WorldId, kind, checkpoint.Sequence, checkpoint.Sequence, batch);
                string hash = HashBytes(bytes); string key = Prefix + "page:" + hash;
                Require(pages.TryAdd(key, bytes), "Duplicate checkpoint page.");
                references.Add(new(key, hash, bytes.Length, kind, checkpoint.Sequence, checkpoint.Sequence, batch.Length));
            }
        }
    }

    internal static byte[] EncodeManifest(JournalManifest manifest)
    { ValidateManifest(manifest); return Encode(manifest.WorldId, JournalBlockKind.Manifest, manifest.CheckpointSequence, manifest.LastSequence, manifest); }
    internal static JournalManifest DecodeManifest(string worldId, byte[]? bytes)
    {
        Require(bytes != null, "Economy manifest is missing. No empty balances were created.");
        var envelope = DecodeEnvelope(worldId, JournalBlockKind.Manifest, bytes);
        Require(envelope.Payload.ValueKind == JsonValueKind.Object && envelope.Payload.TryGetProperty(nameof(JournalManifest.Format), out var format)
            && format.ValueKind == JsonValueKind.String && format.GetString() == ReleaseDataFormat.Identifier,
            "Unsupported economy journal format. Closed-development saves are not supported. Use a fresh world.");
        var manifest = envelope.Payload.Deserialize<JournalManifest>(Options) ?? throw new InvalidDataException("Missing manifest.");
        ValidateManifest(manifest);
        Require(manifest.WorldId == worldId && manifest.CheckpointSequence == envelope.FirstSequence && manifest.LastSequence == envelope.LastSequence, "Manifest envelope mismatch.");
        return manifest;
    }

    internal static EconomyCheckpoint LoadCheckpoint(string worldId, JournalManifest manifest, Func<string, byte[]?> readPage)
    {
        ValidateManifest(manifest); Require(manifest.WorldId == worldId, "Checkpoint belongs to another world.");
        var ledgers = ImmutableArray.CreateBuilder<LedgerDefinition>(); var accounts = new List<AccountHeader>();
        var catalogues = new List<string>();
        var coins = new List<AccountCoin>(); var transactions = ImmutableArray.CreateBuilder<TransactionSummary>();
        var requests = ImmutableArray.CreateBuilder<RequestReceipt>(); var archives = ImmutableArray.CreateBuilder<ArchiveReference>();
        var coffers = new List<JournalCofferDefinition>();
        var catalogueHistory = new List<HistoricalCatalogue>();
        foreach (var page in manifest.CheckpointPages)
        {
            byte[] bytes = readPage(page.Key) ?? throw new InvalidDataException("Required checkpoint page is missing; data was preserved.");
            Require(bytes.Length == page.Bytes && HashBytes(bytes) == page.Hash, "Checkpoint page length/hash mismatch.");
            var envelope = DecodeEnvelope(worldId, page.Kind, bytes);
            Require(envelope.FirstSequence == manifest.CheckpointSequence && envelope.LastSequence == manifest.CheckpointSequence, "Checkpoint page sequence mismatch.");
            Require(envelope.Payload.ValueKind == JsonValueKind.Array && envelope.Payload.GetArrayLength() == page.Count, "Checkpoint page count mismatch.");
            switch (page.Kind)
            {
                case JournalBlockKind.Catalogue: catalogues.AddRange(ReadArray<string>(envelope.Payload)); break;
                case JournalBlockKind.Ledgers: ledgers.AddRange(ReadArray<LedgerDefinition>(envelope.Payload)); break;
                case JournalBlockKind.Accounts: accounts.AddRange(ReadArray<AccountHeader>(envelope.Payload)); break;
                case JournalBlockKind.Coins: coins.AddRange(ReadArray<AccountCoin>(envelope.Payload)); break;
                case JournalBlockKind.Transactions: transactions.AddRange(ReadArray<TransactionSummary>(envelope.Payload)); break;
                case JournalBlockKind.Requests: requests.AddRange(ReadArray<RequestReceipt>(envelope.Payload)); break;
                case JournalBlockKind.Archives: archives.AddRange(ReadArray<ArchiveReference>(envelope.Payload)); break;
                case JournalBlockKind.Coffers: coffers.AddRange(ReadArray<JournalCofferDefinition>(envelope.Payload)); break;
                case JournalBlockKind.CatalogueHistory: catalogueHistory.AddRange(ReadArray<HistoricalCatalogue>(envelope.Payload)); break;
                default: throw new InvalidDataException("Unexpected checkpoint page kind.");
            }
        }
        var headers = accounts.ToDictionary(a => (a.LedgerId, a.Currency));
        Require(catalogues.Count == 1 && CatalogueHash(catalogues[0]) == manifest.CatalogueHash, "Checkpoint catalogue is missing or mismatched.");
        var groups = coins.GroupBy(c => (c.LedgerId, c.Currency)).ToDictionary(g => g.Key, g => g.ToArray());
        Require(groups.Keys.All(headers.ContainsKey), "Orphan stored coin page.");
        var holdings = accounts.Select(a => new CurrencyAccount(a.LedgerId, a.Currency, a.Revision,
            groups.GetValueOrDefault((a.LedgerId, a.Currency), []).ToImmutableSortedDictionary(c => c.Coin.Id, c => c.Coin, StringComparer.Ordinal))).ToImmutableArray();
        var result = new EconomyCheckpoint(worldId, manifest.CheckpointSequence, catalogues[0], ledgers.ToImmutable(), holdings,
            transactions.ToImmutable(), requests.ToImmutable(), archives.ToImmutable())
        {
            Coffers = coffers.Count == 0 ? null : coffers.ToImmutableSortedDictionary(c => c.Id, c => c, StringComparer.Ordinal),
            CatalogueHistory = catalogueHistory.Count == 0 ? null : catalogueHistory.ToImmutableSortedDictionary(c => c.Hash, c => c.Json, StringComparer.Ordinal)
        };
        JournalCheckpointValidation.Validate(result);
        return result;
    }

    private static T[] ReadArray<T>(JsonElement element) => element.Deserialize<T[]>(Options) ?? throw new InvalidDataException("Missing page records.");
    internal static void ValidateManifest(JournalManifest manifest)
    {
        Require(manifest != null && manifest.Schema == Schema && manifest.Format == ReleaseDataFormat.Identifier && !string.IsNullOrWhiteSpace(manifest.WorldId)
            && manifest.CheckpointSequence >= 0 && manifest.LastSequence >= manifest.CheckpointSequence
            && !manifest.CheckpointPages.IsDefault && !manifest.JournalPages.IsDefault, "Invalid or unsupported manifest.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        JournalValidation.Hash(manifest.CatalogueHash);
        foreach (var page in manifest.CheckpointPages.Concat(manifest.JournalPages))
        {
            ValidateReference(page); Require(page.Archive == null, "Operational recovery pages must remain native.");
            Require(page != null && page.Bytes is > 0 and <= MaxBlockBytes && page.Count > 0 && Enum.IsDefined(page.Kind), "Invalid page bounds."); JournalValidation.Hash(page.Hash);
            Require(page.Key == Prefix + "page:" + page.Hash && keys.Add(page.Key), "Invalid or repeated page identity.");
        }
        foreach (var page in manifest.CheckpointPages)
            Require(page.Kind is not (JournalBlockKind.Manifest or JournalBlockKind.Commit or JournalBlockKind.History or JournalBlockKind.BillingCalendar)
                && page.FirstSequence == manifest.CheckpointSequence && page.LastSequence == manifest.CheckpointSequence, "Invalid checkpoint page reference.");
        long next = checked(manifest.CheckpointSequence + 1);
        foreach (var page in manifest.JournalPages)
        {
            Require(page.Kind == JournalBlockKind.Commit && page.FirstSequence == next && page.LastSequence >= next, "Journal gap, overlap or invalid page kind.");
            next = checked(page.LastSequence + 1);
        }
        Require(next - 1 == manifest.LastSequence, "Manifest journal does not reach the published sequence.");
        if (manifest.HistoryHead != null)
        {
            ValidateReference(manifest.HistoryHead);
            Require(manifest.HistoryHead.Kind == JournalBlockKind.History && manifest.HistoryHead.LastSequence == manifest.CheckpointSequence,
                "History index does not reach the checkpoint.");
        }
        if (manifest.BillingCalendar is { } billing)
        {
            ValidateReference(billing);
            Require(billing.Kind == JournalBlockKind.BillingCalendar && billing.Count == 1
                && billing.FirstSequence == billing.LastSequence && billing.LastSequence <= manifest.LastSequence
                && keys.Add(billing.Key), "Invalid billing calendar reference.");
        }
    }

    internal static byte[] EncodeBillingCalendar(string world, long sequence, JournalBillingCalendarState calendar)
    {
        calendar.Validate(sequence);
        return Encode(world, JournalBlockKind.BillingCalendar, sequence, sequence, calendar);
    }

    internal static JournalBillingCalendarState ReadBillingCalendar(string world, StoredPage reference, byte[]? bytes)
    {
        Require(bytes != null && bytes.Length == reference.Bytes && HashBytes(bytes) == reference.Hash, "Billing continuation is missing or corrupt.");
        var envelope = DecodeEnvelope(world, JournalBlockKind.BillingCalendar, bytes);
        Require(envelope.FirstSequence == reference.FirstSequence && envelope.LastSequence == reference.LastSequence, "Billing continuation sequence mismatch.");
        var calendar = envelope.Payload.Deserialize<JournalBillingCalendarState>(Options) ?? throw new InvalidDataException("Billing continuation is missing.");
        calendar.Validate(reference.LastSequence);
        return calendar;
    }

    internal static void ValidateReference(StoredPage page)
    {
        Require(page != null && page.Bytes is > 0 and <= MaxBlockBytes && page.Count > 0 && Enum.IsDefined(page.Kind), "Invalid stored page.");
        JournalValidation.Hash(page.Hash); Require(page.Key == Prefix + "page:" + page.Hash && page.FirstSequence >= 0 && page.LastSequence >= page.FirstSequence,
            "Invalid stored page identity/range.");
        if (page.TransactionId != null) { Id(page.TransactionId); Require(page.Kind == JournalBlockKind.Commit, "Only commit pages identify a transaction."); }
        if (page.Archive != null)
        {
            Require(page.Kind == JournalBlockKind.Commit && page.TransactionId != null, "Only identified historical commits may be archived.");
            JournalArchives.Location(page.Archive);
        }
    }
    internal static int RowBytes(object row) => JsonSerializer.SerializeToUtf8Bytes(row, Options).Length;
    internal static byte[] EncodeArchive(JournalArchiveDocument document) => JsonSerializer.SerializeToUtf8Bytes(document, Options);
    internal static JournalArchiveDocument DecodeArchive(byte[] bytes)
    {
        Require(bytes.Length is > 0 and <= JournalArchives.MaxFileBytes, "Invalid archive length.");
        using var document = JsonDocument.Parse(bytes); _ = Canonical(document.RootElement);
        return document.RootElement.Deserialize<JournalArchiveDocument>(Options) ?? throw new InvalidDataException("Missing archive document.");
    }
    internal static byte[] EncodeRows(string world, JournalBlockKind kind, long sequence, object[] rows)
        => Encode(world, kind, sequence, sequence, rows);
    internal static byte[] EncodeHistory(string world, long first, long last, JournalHistorySegment history)
    { ValidateHistory(history, first, last); return Encode(world, JournalBlockKind.History, first, last, history); }
    internal static JournalHistorySegment DecodeHistory(string world, StoredPage reference, byte[] bytes)
    {
        ValidateReference(reference);
        Require(reference.Kind == JournalBlockKind.History && reference.Bytes == bytes.Length && HashBytes(bytes) == reference.Hash, "Corrupt history index.");
        var envelope = DecodeEnvelope(world, JournalBlockKind.History, bytes);
        var history = envelope.Payload.Deserialize<JournalHistorySegment>(Options) ?? throw new InvalidDataException("Missing history index.");
        Require(envelope.FirstSequence == reference.FirstSequence && envelope.LastSequence == reference.LastSequence && history.Commits.Length == reference.Count,
            "History index metadata mismatch.");
        ValidateHistory(history, reference.FirstSequence, reference.LastSequence); return history;
    }
    private static void ValidateHistory(JournalHistorySegment history, long first, long last)
    {
        Require(history != null && !history.Commits.IsDefaultOrEmpty && first > 0, "Empty historical commit index.");
        if (history.Previous != null) { ValidateReference(history.Previous); Require(history.Previous.Kind == JournalBlockKind.History
            && history.Previous.LastSequence == first - 1, "History index has a gap."); }
        else Require(first == 1, "Historical index does not begin at genesis.");
        long next = first;
        foreach (var page in history.Commits)
        { ValidateReference(page); Require(page.Kind == JournalBlockKind.Commit && page.FirstSequence == next, "Historical commits have a gap/overlap."); next = checked(page.LastSequence + 1); }
        Require(next - 1 == last, "Historical index end mismatch.");
    }

    private static byte[] Encode<T>(string world, JournalBlockKind kind, long first, long last, T value)
    {
        Text(world); Require(first >= 0 && last >= first, "Invalid block sequence range.");
        var payload = JsonSerializer.SerializeToElement(value, Options);
        string hash = Hash(new { Schema, WorldId = world, Kind = kind, FirstSequence = first, LastSequence = last, Payload = payload });
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new BlockEnvelope(Schema, world, kind, first, last, hash, payload), Options);
        Require(bytes.Length <= MaxBlockBytes, "Economy block exceeds the current 64 MiB safeguard.");
        return bytes;
    }
    private static BlockEnvelope DecodeEnvelope(string world, JournalBlockKind kind, byte[] bytes)
    {
        Require(bytes.Length is > 0 and <= MaxBlockBytes, "Invalid economy block length.");
        using var document = JsonDocument.Parse(bytes); _ = Canonical(document.RootElement); // Reject ambiguous duplicate fields, including nested payloads.
        var envelope = document.RootElement.Deserialize<BlockEnvelope>(Options) ?? throw new InvalidDataException("Missing economy envelope.");
        Require(envelope.Schema == Schema && envelope.WorldId == world && envelope.Kind == kind
            && envelope.FirstSequence >= 0 && envelope.LastSequence >= envelope.FirstSequence, "Wrong world, block kind or unsupported economy schema.");
        JournalValidation.Hash(envelope.Hash);
        Require(envelope.Hash == Hash(new { envelope.Schema, envelope.WorldId, envelope.Kind, envelope.FirstSequence, envelope.LastSequence, envelope.Payload }), "Economy block checksum mismatch.");
        return envelope with { Payload = envelope.Payload.Clone() };
    }
}
