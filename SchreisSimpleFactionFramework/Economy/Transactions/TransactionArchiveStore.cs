using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed class TransactionArchiveStore(ICoreServerAPI api)
{
    private string WorldId => api.WorldManager.SaveGame.SavegameIdentifier;
    private string DirectoryPath => api.GetOrCreateDataPath("FactionFrameworkEconomyArchives/" + EconomyArchiveHash.Of(WorldId));
    internal string ArchiveDirectory => DirectoryPath;
    private string PathFor(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidOperationException("Invalid archive ID.");
        return Path.Combine(DirectoryPath, id + ".json");
    }
    internal static bool IsFinal(EconomyTransaction t)
        => t.State == TransactionState.Rejected || t.State == TransactionState.Posted && (t.Outcome == ""
            || t.Fee != null && t.Outcome is "Gameplay action and fee posted." or "SoI action and ledger fee posted together."
            || t.ParcelSale != null && t.Outcome == "Seller ledger credited."
            || t.Tax != null && (t.Outcome is "Creditor credited." or "Held funds credited to the creditor."
                || t.Outcome?.StartsWith("Held amount settled by transaction ", StringComparison.Ordinal) == true));

    internal static void StampFinalization(EconomyWorldData previous, EconomyWorldData next, DateTimeOffset now)
    {
        var prior = previous.TransactionEvidence.ToDictionary(t => t.Id);
        foreach (var entry in next.Transactions)
        {
            var old = prior.GetValueOrDefault(entry.Id);
            entry.FinalizedUtc = !IsFinal(entry) ? null
                : old != null && IsFinal(old) && old.State == entry.State && old.Outcome == entry.Outcome && old.FinalizedUtc != null
                    ? old.FinalizedUtc : now.ToString("O");
        }
    }
    internal void CheckWorld(EconomyWorldData data)
    {
        if (data.ArchiveBatches.Any(b => b.WorldId != WorldId))
            throw new RecoveryRequiredException("Economy archives belong to another world. Restore matching world data and archives.");
    }
    internal EconomyArchiveBatch Write(EconomyWorldData data, IReadOnlyList<EconomyTransaction> selected, DateTimeOffset now, DateTimeOffset cutoff)
    {
        if (string.IsNullOrWhiteSpace(WorldId) || selected.Count == 0) throw new InvalidOperationException("Archive world identity or records are missing.");
        var file = new EconomyArchiveFile { Id = Guid.NewGuid().ToString("N"), WorldId = WorldId,
            CreatedUtc = now.ToString("O"), CutoffUtc = cutoff.ToString("O"), SourceRevision = data.Revision,
            HoldingsHash = EconomyArchiveHash.Of(data.Ledgers), Transactions = selected.Select(EconomyService.Copy).ToList() };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(file);
        if (bytes.Length > 16 * 1024 * 1024) throw new InvalidOperationException("Archive batch exceeds the 16 MiB safeguard. Live records retained.");
        var batch = new EconomyArchiveBatch { Id = file.Id, WorldId = file.WorldId, CreatedUtc = file.CreatedUtc,
            CutoffUtc = file.CutoffUtc, SourceRevision = file.SourceRevision, HoldingsHash = file.HoldingsHash,
            Count = file.Transactions.Count, Bytes = bytes.Length, Checksum = EconomyArchiveHash.Bytes(bytes) };
        string path = PathFor(file.Id), temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            File.Move(temporary, path, overwrite: false);
            Read(batch); // Read back the immutable published file before any live history can be removed.
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return batch;
    }
    private Dictionary<string, EconomyTransaction> Read(EconomyArchiveBatch batch)
    {
        try
        {
            if (batch.WorldId != WorldId) throw new InvalidOperationException("Archive world identity mismatch.");
            string path = PathFor(batch.Id);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != batch.Bytes || info.Length > 16 * 1024 * 1024)
                throw new InvalidOperationException("Archive is missing or its size differs from the checkpoint.");
            byte[] bytes = File.ReadAllBytes(path);
            if (EconomyArchiveHash.Bytes(bytes) != batch.Checksum) throw new InvalidOperationException("Archive checksum mismatch.");
            var file = JsonSerializer.Deserialize<EconomyArchiveFile>(bytes) ?? throw new InvalidOperationException("Empty archive.");
            if (file.SchemaVersion != 1 || file.Id != batch.Id || file.WorldId != batch.WorldId || file.SourceRevision != batch.SourceRevision
                || file.HoldingsHash != batch.HoldingsHash || file.CreatedUtc != batch.CreatedUtc || file.CutoffUtc != batch.CutoffUtc
                || file.Transactions == null || file.Transactions.Count != batch.Count)
                throw new InvalidOperationException("Archive header differs from its checkpoint.");
            return file.Transactions.ToDictionary(t => t.Id);
        }
        catch (Exception ex) { throw new RecoveryRequiredException("Archive " + batch.Id + " is unavailable or inconsistent: " + ex.Message); }
    }
    internal IReadOnlyList<EconomyTransaction> Resolve(EconomyWorldData data, IEnumerable<string> requested)
    {
        var live = data.Transactions.ToDictionary(t => t.Id);
        var receipts = data.ArchivedTransactions.ToDictionary(r => r.Summary.Id);
        var batches = data.ArchiveBatches.ToDictionary(b => b.Id);
        var loaded = new Dictionary<string, Dictionary<string, EconomyTransaction>>();
        var result = new List<EconomyTransaction>();
        foreach (string id in requested)
        {
            if (live.TryGetValue(id, out var current)) { result.Add(EconomyService.Copy(current)); continue; }
            if (!receipts.TryGetValue(id, out var receipt)) continue;
            if (!loaded.TryGetValue(receipt.BatchId, out var records))
            { records = Read(batches[receipt.BatchId]); loaded.Add(receipt.BatchId, records); }
            if (!records.TryGetValue(id, out var record) || EconomyArchiveHash.Of(record) != receipt.RecordHash
                || EconomyArchiveReceipt.Create(receipt.BatchId, record).ProofHash != receipt.ProofHash)
                throw new RecoveryRequiredException("Archived transaction " + id + " differs from its retained evidence.");
            result.Add(EconomyService.Copy(record));
        }
        return result;
    }
}
