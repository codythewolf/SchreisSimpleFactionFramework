using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalRuntime;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed class JournalAdministrationCommands(ICoreServerAPI api, JournalRuntime runtime,
    JournalLedgerPolicy policy, System.Func<string, FactionRecord?> findFaction)
{
    private sealed record AuditRecord(string WorldId, TransactionSummary Transaction, JournalCommit[] Commits);
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    internal FactionOperationResult Freeze(Caller caller, string reference, bool frozen, string reason, DateTimeOffset utc)
    {
        RequireAdministrator(caller);
        Reason(reason);
        var ledger = JournalLedgerReference.Resolve(api, findFaction, runtime, policy, caller, reference, EconomyRight.View, utc);
        string id = PreviewConfirmation.NewToken();
        runtime.Ledgers.Freeze(caller, id, id, ledger.Id, frozen, reason, utc);
        return FactionOperationResult.Success($"Ledger {ledger.Id} {(frozen ? "frozen" : "unfrozen")}. Transaction: {id}.");
    }

    internal FactionOperationResult Adjust(Caller caller, string reference, string tag, string action, string entry, long quantity,
        string reason, DateTimeOffset utc)
    {
        RequireAdministrator(caller);
        Reason(reason);
        Amount(quantity);
        Require(action is "add" or "remove", "Use add or remove.");
        var ledger = JournalLedgerReference.Find(runtime.Read(), api, caller, findFaction, reference)
            ?? throw new InvalidOperationException("Unknown ledger. Freeze an open ledger before applying an explicit correction.");
        string id = PreviewConfirmation.NewToken();
        if (action == "add") runtime.Ledgers.Issue(caller, id, id, ledger.Id, tag, entry, quantity, reason, utc);
        else runtime.Ledgers.Remove(caller, id, ledger.Id, tag, entry, quantity, reason, utc);
        return FactionOperationResult.Success($"Ledger correction posted. Transaction: {id}.");
    }

    internal FactionOperationResult Inspect(Caller caller, string id)
    {
        string text = JsonSerializer.Serialize(Record(caller, id), Pretty);
        return FactionOperationResult.Success(text.Length <= 16000 ? text : text[..15000] + "\nRecord truncated for chat. Use /ledger export " + id);
    }

    internal FactionOperationResult Export(Caller caller, string id)
    {
        var record = Record(caller, id);
        string directory = api.GetOrCreateDataPath("FactionFrameworkEconomyAudit/" + JournalPersistence.Hash(record.WorldId));
        string path = Path.Combine(directory, record.Transaction.Id + ".json");
        string temporary = path + "." + PreviewConfirmation.NewToken() + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, record, Pretty);
                output.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return FactionOperationResult.Success("Audit record exported to " + path);
    }

    private AuditRecord Record(Caller caller, string id)
    {
        RequireAdministrator(caller);
        Id(id);
        var view = runtime.Read();
        var transaction = view.Transaction(id) ?? throw new InvalidOperationException("Unknown transaction ID.");
        var commits = runtime.ReadAudit(history => history.OrderBy(c => c.Receipt.FirstSequence).ToArray(), id);
        Require(commits.Length > 0 && commits[0].Events[0].Payload is TransactionOpened, "Transaction history is unavailable.");
        return new(view.WorldId, transaction, commits);
    }

    internal FactionOperationResult Archive(Caller caller, string operation, DateTimeOffset utc)
    {
        bool preview = operation is "info" or "preview";
        var (result, checkpoint) = runtime.Archive(caller, utc, preview);
        if (checkpoint)
            return FactionOperationResult.Success("An incremental checkpoint is running. Run /ledger archive run again when it finishes.");
        if (preview)
        {
            var limits = runtime.ArchiveLimits;
            return FactionOperationResult.Success($"Archive preview | Automatic: {runtime.AutomaticArchives} | Retention: {limits.RetentionDays} real days"
                + $" | Batch limit: {limits.TransactionsPerBatch}\nNext batch from checkpointed history: {result.Transactions} transaction(s), "
                + $"{result.Commits} commit(s), {result.NativeDetailBytes} native detail bytes."
                + (runtime.IsCheckpointing ? " A checkpoint is in progress." : ""));
        }
        return FactionOperationResult.Success(result.File == null ? "No checkpointed transactions are eligible for archival."
            : $"Archived {result.Transactions} transaction(s) in verified batch {result.File.Id}.");
    }

    internal FactionOperationResult Recover(Caller caller, string id, string reason, DateTimeOffset utc)
    {
        RequireAdministrator(caller);
        Reason(reason);
        var target = runtime.RecoveryTarget(id);
        string origin = target.Terms.Origin.Service;
        Require(origin switch
        {
            "inventory" => runtime.Inventory != null,
            "parcelsale" or "parcelpurchase" => runtime.Parcels != null,
            JournalGameplayFees.Origin => runtime.GameplayFees != null,
            "billing" or "billing-refund" => runtime.Billing != null
                && (target.InventoryPlans?.Count > 0 && runtime.BillingInventory != null || target.Currencies.Values.Any(p => p.AvailableHeld > 0)),
            _ => false
        }, "No evidence-based recovery action is available for this transaction.");
        string audit = runtime.Ledgers.RecordRecovery(caller, target.Id, reason, utc);
        FactionOperationResult result;
        try
        {
            result = origin switch
            {
                "inventory" => InventoryResult(runtime.Inventory!.RetryDelivery(caller, target.Id, utc)),
                "parcelsale" or "parcelpurchase" => ParcelResult(runtime.Parcels!.Resume(caller, target.Id, utc)),
                JournalGameplayFees.Origin => runtime.GameplayFees!.RecoverForAdministrator(caller, target.Id, utc),
                _ => RecoverBilling(caller, target, audit, utc)
            };
        }
        catch (Exception error) { result = FactionOperationResult.RecoveryRequired(error.Message); }
        string text = result.Message + $" Transaction: {target.Id}. Recovery audit: {audit}.";
        return result.Succeeded ? FactionOperationResult.Success(text)
            : result.RequiresRecovery ? FactionOperationResult.RecoveryRequired(text) : FactionOperationResult.Error(text);
    }

    private FactionOperationResult RecoverBilling(Caller caller, TransactionSummary target, string audit, DateTimeOffset utc)
    {
        if (target.InventoryPlans?.Count > 0) runtime.BillingInventory!.RecoverForAdministrator(caller, target, utc);
        var result = target.Terms.Kind == JournalTransactionKind.Charge
            ? runtime.Billing!.Deliver(target.Id, JournalInventoryPayments.IdFor(audit, "admin-billing-delivery"), utc)
            : runtime.Read().Transaction(target.Id)!;
        if (result.FinalizedUtc != null)
            return FactionOperationResult.Success("Billing transaction is settled.");
        if (result.Terms.Kind == JournalTransactionKind.Charge && result.Currencies.Values.All(p => p.Collected == 0)
            && !JournalRecurringCharges.HasPendingInventory(result))
            return FactionOperationResult.Success("Native attempt reconciled. The bill is still unpaid.");
        return FactionOperationResult.RecoveryRequired("Billing transaction still awaits recovery or delivery.");
    }

    internal FactionOperationResult ReconcileParcels(Caller caller, DateTimeOffset utc)
    {
        RequireAdministrator(caller);
        runtime.Read();
        var parcels = runtime.Parcels ?? throw new InvalidOperationException("Parcel payment reconciliation is unavailable.");
        var ids = parcels.TakePending(10);
        if (ids.Length == 0) return FactionOperationResult.Success("No pending parcel payments to reconcile.");
        var results = new List<string>();
        bool incomplete = false;
        foreach (var id in ids)
        {
            try
            {
                var result = Recover(caller, id, "Administrator requested parcel payment reconciliation.", utc);
                results.Add(result.Message);
                incomplete |= !result.Succeeded;
            }
            catch (Exception error)
            {
                results.Add($"Parcel transaction {id} still awaits recovery. {error.Message}");
                incomplete = true;
            }
        }
        string text = "Parcel reconciliation attempted for this batch.\n" + string.Join("\n", results);
        return incomplete ? FactionOperationResult.RecoveryRequired(text) : FactionOperationResult.Success(text);
    }

    internal FactionOperationResult Reload(Caller caller)
    {
        runtime.ReloadEconomySettings(caller);
        return FactionOperationResult.Success("Economy settings reloaded for archival and any enabled Coffer acquisition or billing adapters.");
    }

    private static FactionOperationResult InventoryResult(JournalInventoryPaymentResult result)
        => result.Detail != null ? FactionOperationResult.RecoveryRequired(result.Detail) : result.Status switch
        {
            JournalInventoryPaymentStatus.Completed => FactionOperationResult.Success("Inventory transaction is settled."),
            JournalInventoryPaymentStatus.Cancelled => FactionOperationResult.Success("Inventory transaction is cancelled and has no outstanding transfer."),
            _ => FactionOperationResult.RecoveryRequired("Inventory transaction still awaits review or delivery.")
        };

    private static FactionOperationResult ParcelResult(JournalParcelResult result)
        => result.Detail != null ? FactionOperationResult.RecoveryRequired(result.Detail) : result.Status switch
        {
            JournalParcelStatus.Completed => FactionOperationResult.Success("Parcel transaction is settled."),
            JournalParcelStatus.Cancelled => FactionOperationResult.Success("Parcel transaction is cancelled and has no outstanding transfer."),
            JournalParcelStatus.Refunded => FactionOperationResult.Success("Parcel transaction was refunded."),
            _ => FactionOperationResult.RecoveryRequired("Parcel transaction still awaits review or delivery.")
        };
}
