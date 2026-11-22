using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FactionFramework;

public sealed record ArchivedLedgerDelta(string LedgerId, string Currency, long Amount);
public sealed class EconomyArchiveBatch
{
    public string Id { get; set; } = "";
    public string WorldId { get; set; } = "";
    public string CreatedUtc { get; set; } = "";
    public string CutoffUtc { get; set; } = "";
    public string Checksum { get; set; } = "";
    public string HoldingsHash { get; set; } = "";
    public long SourceRevision { get; set; }
    public int Count { get; set; }
    public long Bytes { get; set; }
}
public sealed partial class EconomyArchiveReceipt
{
    public string BatchId { get; set; } = "";
    public string RecordHash { get; set; } = "";
    public string ProofHash { get; set; } = "";
    public EconomyTransaction Summary { get; set; } = new();
    public List<ArchivedLedgerDelta> LedgerDeltas { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    internal EconomyTransaction Evidence { get { Summary.ArchivedDeltas = LedgerDeltas; return Summary; } }
    internal string Checksum() => EconomyArchiveHash.Of(new { BatchId, RecordHash, Summary, LedgerDeltas });
    internal static EconomyArchiveReceipt Create(string batch, EconomyTransaction record)
    {
        var summary = EconomyService.Copy(record);
        summary.Changes.Clear(); summary.Reason = "";
        var receipt = new EconomyArchiveReceipt { BatchId = batch, RecordHash = EconomyArchiveHash.Of(record), Summary = summary,
            LedgerDeltas = record.Changes.GroupBy(c => (c.LedgerId, c.Currency)).Select(g => new ArchivedLedgerDelta(g.Key.LedgerId,
                g.Key.Currency, g.Sum(c => checked(c.After * c.UnitValue - c.Before * c.BeforeUnitValue)))).ToList() };
        receipt.ProofHash = receipt.Checksum(); return receipt;
    }
}
public sealed class EconomyArchiveFile
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string WorldId { get; set; } = "";
    public string CreatedUtc { get; set; } = "";
    public string CutoffUtc { get; set; } = "";
    public long SourceRevision { get; set; }
    public string HoldingsHash { get; set; } = "";
    public List<EconomyTransaction> Transactions { get; set; } = new();
}
internal static class EconomyArchiveHash
{
    internal static string Of<T>(T value) => Bytes(JsonSerializer.SerializeToUtf8Bytes(value));
    internal static string Bytes(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
    internal static bool Valid(string? value) => value?.Length == 64 && value.All(Uri.IsHexDigit);
}
public sealed partial class EconomyWorldData
{
    private void ValidateArchives()
    {
        if (ArchiveBatches == null || ArchivedTransactions == null) throw new InvalidOperationException("Missing economy archive records.");
        var batches = new Dictionary<string, EconomyArchiveBatch>();
        foreach (var batch in ArchiveBatches)
            if (batch == null || !Guid.TryParseExact(batch.Id, "N", out _) || !batches.TryAdd(batch.Id, batch)
                || string.IsNullOrWhiteSpace(batch.WorldId) || !DateTimeOffset.TryParse(batch.CreatedUtc, out _)
                || !DateTimeOffset.TryParse(batch.CutoffUtc, out _) || batch.SourceRevision < 0 || batch.Count < 1
                || batch.Bytes < 1 || batch.Bytes > 16 * 1024 * 1024 || !EconomyArchiveHash.Valid(batch.Checksum) || !EconomyArchiveHash.Valid(batch.HoldingsHash))
                throw new InvalidOperationException("Invalid economy archive checkpoint.");
        var ids = Transactions.Select(t => t.Id).ToHashSet();
        var ledgerIds = Ledgers.Select(l => l.Id).ToHashSet();
        var counts = new Dictionary<string, int>();
        foreach (var receipt in ArchivedTransactions)
        {
            var t = receipt?.Summary;
            if (receipt == null || t == null || receipt.BatchId == null || !batches.ContainsKey(receipt.BatchId) || !Guid.TryParseExact(t.Id, "N", out _)
                || !ids.Add(t.Id) || !EconomyArchiveHash.Valid(receipt.RecordHash) || !EconomyArchiveHash.Valid(receipt.ProofHash)
                || !receipt.VerifyProof() || receipt.LedgerDeltas == null || t.Changes == null || t.Changes.Count != 0
                || !TransactionArchiveStore.IsFinal(t) || !DateTimeOffset.TryParse(t.FinalizedUtc, out _)
                || !DateTimeOffset.TryParse(t.Utc, out _) || string.IsNullOrWhiteSpace(t.Actor) || string.IsNullOrWhiteSpace(t.Operation)
                || t.LedgerIds == null || t.Legs == null || t.Outcome == null || t.Reason != ""
                || t.LedgerIds.Any(id => !ledgerIds.Contains(id)) || receipt.LedgerDeltas.Any(d => d == null)
                || receipt.LedgerDeltas.Select(d => (d.LedgerId, d.Currency)).Distinct().Count() != receipt.LedgerDeltas.Count
                || receipt.LedgerDeltas.Any(d => d == null || !t.LedgerIds.Contains(d.LedgerId) || !CurrencyCatalogue.IsId(d.Currency)))
                throw new InvalidOperationException("Invalid archived transaction evidence.");
            counts[receipt.BatchId] = counts.GetValueOrDefault(receipt.BatchId) + 1;
        }
        foreach (var batch in ArchiveBatches)
            if (counts.GetValueOrDefault(batch.Id) > batch.Count)
                throw new InvalidOperationException("Archive checkpoint has too many receipts.");
    }
}
