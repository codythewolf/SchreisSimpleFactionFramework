using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class EconomyService
{
    private long historyArchiveTick;
    private DateTimeOffset nextHistoryArchive;
    private bool archivingHistory;
    private bool historyArchiveBacklog;
    private void StartHistoryMaintenance()
    {
        if (historyArchiveTick != 0) return;
        historyArchiveTick = api.Event.RegisterGameTickListener(_ =>
        {
            var result = MaintainHistory(DateTimeOffset.UtcNow);
            if (result is { Succeeded: false }) api.Logger.Warning("[FactionFramework] History archival deferred; live evidence retained: " + result.Message);
        }, 60000);
    }
    internal FactionOperationResult? MaintainHistory(DateTimeOffset now)
    {
        if (!initialized || !factions.IsLoaded || !config.HistoryArchiveEnabled || now < nextHistoryArchive) return null;
        nextHistoryArchive = now.AddDays(1);
        var result = ArchiveHistory(new Caller { Type = EnumCallerType.Console, CallerPrivileges = new[] { Privilege.controlserver } }, at: now);
        if (result.Succeeded && historyArchiveBacklog) nextHistoryArchive = now.AddMinutes(1);
        return result;
    }
    internal EconomyTransaction? Transaction(string id)
        => factions.TransactionSnapshot(RecordAlias.IsAlias(RecordAlias.Transaction, id)
            ? RecordAlias.Resolve(RecordAlias.Transaction, id, Data().TransactionEvidence.Select(t => t.Id)) : id);
    internal IReadOnlyList<EconomyTransaction> History(EconomyWorldData data, IEnumerable<string> ids)
        => new TransactionArchiveStore(api).Resolve(data, ids);
    private static bool VisiblePosting(EconomyTransaction t, bool administrator, string? uid)
        => t.Fee != null && (administrator || t.Actor == uid)
            || t.WalletPayment != null && (administrator || t.Actor == uid || t.WalletPayment.RecipientUid == uid);

    internal IEnumerable<string> VisiblePostingIds(bool administrator, string? uid)
        => Data().TransactionEvidence.Where(t => VisiblePosting(t, administrator, uid)).Select(t => t.Id);

    internal IReadOnlyList<EconomyTransaction> PostingHistory(bool administrator, string? uid, string? id = null)
    {
        var data = Data();
        return History(data, data.TransactionEvidence.Where(t => (id == null || t.Id == id) && VisiblePosting(t, administrator, uid))
            .OrderByDescending(t => t.Utc).Take(30).Select(t => t.Id));
    }
    private IEnumerable<EconomyTransaction> ArchiveCandidates(EconomyWorldData data, DateTimeOffset cutoff)
    {
        var pinned = data.ParcelPayments.Where(p => p.State == "pending").Select(p => p.Id).ToHashSet();
        if (TaxParcels != null)
            foreach (var credit in TaxParcels.Credits().Where(c => c.PayoutState != "paid")) pinned.Add(credit.Id);
        if (data.CatalogueIntent != null) pinned.Add(data.CatalogueIntent.TransactionId);
        foreach (var payment in data.TaxPayments.Where(p => p.HasUndisbursedFunds))
            foreach (string? id in new[] { payment.FundingId, payment.DeliveryTransactionId,
                payment.Resolution?.TransactionId, payment.Resolution?.RefundTransactionId })
                if (id != null) pinned.Add(id);
        var inventoryTaxes = data.TaxPayments.Where(p => p.InventoryPayerUid != null).Select(p => p.FundingId).ToHashSet();
        var journal = currency.Journal.Transactions.SelectMany(t => new[] { t.Id, t.ActionId, t.ReferenceId }
            .Where(id => id != null).Distinct().Select(id => (Id: id!, Receipt: t)))
            .ToLookup(p => p.Id, p => p.Receipt);
        foreach (var entry in data.Transactions)
        {
            if (!TransactionArchiveStore.IsFinal(entry) || entry.Operation == "tax-charge"
                || entry.ParcelSale != null && TaxParcels == null
                || !DateTimeOffset.TryParse(entry.FinalizedUtc, out var final) || final > cutoff
                || transactions.IsRunning(entry.Id) || pinned.Contains(entry.Id)) continue;
            var linked = journal[entry.Id];
            if ((entry.InventoryPlayerUid != null || entry.Fee != null || entry.ParcelSale != null || inventoryTaxes.Contains(entry.Id))
                && !linked.Any()) continue;
            if (linked.All(t => t.State == (entry.State == TransactionState.Posted ? "committed" : "rolledback")))
                yield return entry;
        }
    }
    internal FactionOperationResult ArchiveHistory(Caller caller, bool preview = false, DateTimeOffset? at = null)
    {
        if (!caller.HasPrivilege(Privilege.controlserver)) return FactionOperationResult.Error("Administrator privilege required.");
        if (archivingHistory) return FactionOperationResult.Error("History archival is already running.");
        archivingHistory = true;
        historyArchiveBacklog = false;
        try
        {
            Ready();
            if (!currency.Journal.IsAvailable) throw new RecoveryRequiredException("Inventory recovery evidence is unavailable; archival deferred.");
            var now = at ?? DateTimeOffset.UtcNow; var cutoff = now.AddDays(-config.HistoryRetentionDays);
            var next = Data(); new TransactionArchiveStore(api).CheckWorld(next);
            var eligible = ArchiveCandidates(next, cutoff).OrderBy(t => t.FinalizedUtc).ThenBy(t => t.Id).ToArray();
            var selected = new List<EconomyTransaction>(); long bytes = 0;
            foreach (var entry in eligible)
            {
                if (selected.Count == config.HistoryArchiveBatchSize) break;
                long size = JsonSerializer.SerializeToUtf8Bytes(entry).Length;
                if (size > 8 * 1024 * 1024) continue;
                if (bytes + size > 8 * 1024 * 1024) break;
                selected.Add(entry); bytes += size;
            }
            if (preview || selected.Count == 0) return FactionOperationResult.Success($"History retention: {config.HistoryRetentionDays} real days since finalization. Automatic archival: {config.HistoryArchiveEnabled}. Eligible: {eligible.Length}; next batch: {selected.Count}; approximate record bytes: {bytes}; existing batches: {next.ArchiveBatches.Count}; retained receipts: {next.ArchivedTransactions.Count}. Archive directory: {new TransactionArchiveStore(api).ArchiveDirectory}. No balances change.");
            var batch = new TransactionArchiveStore(api).Write(next, selected, now, cutoff);
            var ids = selected.Select(t => t.Id).ToHashSet();
            next.ArchiveBatches.Add(batch);
            next.ArchivedTransactions.AddRange(selected.Select(t => EconomyArchiveReceipt.Create(batch.Id, t)));
            next.Transactions.RemoveAll(t => ids.Contains(t.Id));
            Require(Commit(next, "history-archived", Actor(caller), Array.Empty<string>(),
                $"Verified archive {batch.Id}; records={selected.Count}; checksum={batch.Checksum}; sourceRevision={batch.SourceRevision}; holdings={batch.HoldingsHash}"));
            historyArchiveBacklog = selected.Count < eligible.Length;
            return FactionOperationResult.Success($"Archived {selected.Count} finalized records to batch {batch.Id}. Operational receipts and current balances remain in world-save data. Include archive files with audit backups.");
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message); }
        finally { archivingHistory = false; }
    }
}
