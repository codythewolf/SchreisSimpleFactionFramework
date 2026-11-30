using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed partial class TransactionService(ICoreServerAPI api, FactionService factions, CurrencyJournal inventory)
{
    private readonly HashSet<string> active = new(StringComparer.Ordinal);
    internal bool IsRunning(string id) => active.Contains(id);

    // A held tax record already proves that its payer's debit committed.
    internal bool HasPosted(string id)
        => factions.ReadEconomy().HasPosted(id);

    internal static void RequireSettledInventory(EconomyWorldData data, string ledgerId)
        => RequireSettledInventory(data.Transactions, ledgerId);

    internal static void RequireSettledInventory(IEnumerable<EconomyTransaction> transactions, string ledgerId)
    {
        var unresolved = transactions.FirstOrDefault(t => t.InventoryPlayerUid != null && t.LedgerIds.Contains(ledgerId)
            && (t.State is TransactionState.Pending or TransactionState.Review || t.State == TransactionState.Posted && t.Outcome.Length > 0));
        if (unresolved != null)
            throw new RecoveryRequiredException("Ledger has an unresolved inventory transaction: " + unresolved.Id);
    }

    internal FactionOperationResult Post(EconomyWorldData next, string operation, string actor,
        IEnumerable<string> ledgerIds, string reason, string? id = null, CurrencyCost? consumed = null)
    {
        var previous = factions.EconomySnapshot();
        if (next.Revision != previous.Revision)
            return FactionOperationResult.Error("Economy changed while this operation was prepared. Retry against current holdings.");
        RequireBillingSpending(previous, next, operation == "administrator-adjustment");
        var existing = previous.TransactionEvidence.SingleOrDefault(t => t.Id == id);
        if (existing != null && (existing.State != TransactionState.Pending || !active.Contains(existing.Id)))
            return FactionOperationResult.Error("Transaction was already recorded and was not repeated.");

        next.Revision = checked(previous.Revision + 1);
        var audit = AppendPosted(previous, next, operation, actor, ledgerIds, reason, id, replacePending: existing != null);
        if (consumed != null)
        {
            audit.Legs.Add(new("inventory:" + audit.InventoryPlayerUid, consumed.CurrencyId, -consumed.BaseUnits));
            audit.Legs.Add(new("system:fee", consumed.CurrencyId, consumed.BaseUnits));
        }
        var saved = factions.CommitEconomy(next);
        if (saved.Succeeded)
            try { api.Logger.Notification("{0}", $"[FactionFramework] Economy {operation}: transaction={audit.Id}; actor={actor}; ledgers={string.Join(",", audit.LedgerIds)}; reason={reason}"); }
            catch { /* The world save already contains the transaction and holdings. */ }
        return saved;
    }

    internal FactionOperationResult ExecuteInventory(EconomyWorldData next, string operation, string actor,
        IReadOnlyList<string> ledgerIds, string reason, IPlayer player, CurrencyInventoryPlan plan,
        string reference, CurrencyCost? cost = null)
    {
        inventory.EnsureReady(player);
        if (factions.PendingBilling != null) RequireBillingSpending(factions.EconomySnapshot(), next);
        string id = Guid.NewGuid().ToString("N");
        return Execute(next.Revision, id, operation, actor, ledgerIds, reason, player.PlayerUID, null, prepared =>
        {
            next.Transactions = prepared.Transactions;
            next.Revision = prepared.Revision;
            return inventory.Execute(id, "economy", id, player, null, cost, plan,
                () => Post(next, operation, actor, ledgerIds, reason, id, cost), referenceId: reference, evidenceOnly: true);
        });
    }

    internal FactionOperationResult PrepareCatalogue(EconomyWorldData next)
    {
        RequireBillingComplete(factions.BillingRestrictions);
        var intent = next.CatalogueIntent!;
        if (next.Revision != factions.EconomySnapshot().Revision)
            return FactionOperationResult.Error("Economy changed while preparing the catalogue change.");
        next.Transactions.Add(new EconomyTransaction
        {
            Id = intent.TransactionId, Operation = "catalogue-prepared", Actor = intent.Actor,
            Reason = "Catalogue configuration and holdings update prepared.", State = TransactionState.Pending
        });
        next.Revision = checked(next.Revision + 1);
        return factions.CommitEconomy(next);
    }

    internal FactionOperationResult FinishCatalogue(EconomyWorldData next, EconomyCatalogueIntent intent, bool accepted)
    {
        if (!active.Add(intent.TransactionId))
            return FactionOperationResult.Error("Catalogue transaction already running.");
        try
        {
            if (accepted)
                return Post(next, "catalogue-committed", intent.Actor, [],
                    "Coin identity/value changes and denomination conversions.", intent.TransactionId);
            if (next.Revision != factions.EconomySnapshot().Revision)
                return FactionOperationResult.Error("Economy changed while recovering the catalogue change.");
            var entry = next.Transactions.Single(t => t.Id == intent.TransactionId && t.State == TransactionState.Pending);
            entry.State = TransactionState.Rejected;
            entry.Outcome = "Configuration write did not commit. Holdings retained.";
            next.Revision = checked(next.Revision + 1);
            return factions.CommitEconomy(next);
        }
        finally { active.Remove(intent.TransactionId); }
    }

    internal FactionOperationResult ExecuteLedgerPayment(string id, string actor, string[] ledgerIds,
        string request, string reason, Action<EconomyWorldData> prepare)
    {
        var read = factions.ReadEconomy();
        var existing = read.TransactionReplay(id);
        if (existing != null)
        {
            if (existing.Operation != "payment" || existing.Actor != actor || existing.Request != request)
                return FactionOperationResult.Error("Transaction ID already belongs to another request.");
            return existing.State switch
            {
                TransactionState.Posted => FactionOperationResult.Success("Payment was already posted."),
                TransactionState.Rejected => FactionOperationResult.Error(existing.Outcome),
                _ => FactionOperationResult.RecoveryRequired("Transaction is pending or requires review. It was not repeated.")
            };
        }
        return Execute(read.Revision, id, "payment", actor, ledgerIds, reason, null, request, next =>
        {
            prepare(next);
            return Post(next, "payment", actor, ledgerIds, reason, id);
        });
    }

    private FactionOperationResult Execute(long expectedRevision, string id, string operation, string actor,
        IReadOnlyList<string> ledgerIds, string reason, string? player, string? request,
        System.Func<EconomyWorldData, FactionOperationResult> execute, WalletPaymentTerms? walletPayment = null)
    {
        if (!Guid.TryParseExact(id, "N", out _) || !active.Add(id))
            return FactionOperationResult.Error("Invalid or already running transaction ID.");
        try
        {
            var prepared = factions.EconomySnapshot();
            if (prepared.Revision != expectedRevision)
                return FactionOperationResult.Error("Economy changed while preparing the transaction. Retry against current holdings.");
            prepared.Transactions.Add(new EconomyTransaction
            {
                Id = id, Operation = operation, Actor = actor, LedgerIds = ledgerIds.ToList(), Reason = reason,
                State = TransactionState.Pending, InventoryPlayerUid = player, Request = request, WalletPayment = walletPayment
            });
            prepared.Revision = checked(prepared.Revision + 1);
            var opened = factions.CommitEconomy(prepared);
            if (!opened.Succeeded) return opened;
            FactionOperationResult result;
            try { result = execute(prepared); }
            catch (Exception ex)
            {
                result = RecoveryRequiredException.Contains(ex)
                    ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
            }
            if (result.Succeeded) return result;
            return RecordFailure(id, result);
        }
        finally { active.Remove(id); }
    }

    private FactionOperationResult RecordFailure(string id, FactionOperationResult result)
    {
        try
        {
            var next = factions.EconomySnapshot();
            var transaction = next.Transactions.Single(t => t.Id == id);
            if (transaction.State == TransactionState.Posted)
            {
                transaction.Outcome = "Funds posted. Inventory recovery requires review. " + result.Message;
                result = FactionOperationResult.RecoveryRequired(transaction.Outcome + " Transaction: " + id);
            }
            else
            {
                transaction.State = result.RequiresRecovery ? TransactionState.Review : TransactionState.Rejected;
                transaction.Outcome = result.Message;
            }
            next.Revision = checked(next.Revision + 1);
            var saved = factions.CommitEconomy(next);
            if (saved.Succeeded) return result;
        }
        catch (Exception ex) { api.Logger.Warning("[FactionFramework] Transaction outcome update pending: " + ex.Message); }
        return FactionOperationResult.RecoveryRequired(result.Message + " Transaction outcome requires reconciliation: " + id);
    }

    internal void ReconcileInterrupted(string? player = null)
    {
        var next = factions.EconomySnapshot();
        var receipts = inventory.IsAvailable ? inventory.Transactions
            .Where(t => t.EvidenceOnly && (player == null || t.PayerUid == player || t.RecipientUid == player))
            .ToDictionary(t => t.Id) : null;
        bool changed = false;
        if (receipts != null)
            foreach (var archived in next.ArchivedTransactions.Where(r => r.Summary.InventoryPlayerUid != null
                && (player == null || player == r.Summary.InventoryPlayerUid || player == r.Summary.WalletPayment?.RecipientUid)).ToArray())
            {
                var receipt = receipts.GetValueOrDefault(archived.Summary.Id);
                bool settled = archived.Summary.State == TransactionState.Posted ? receipt?.State == "committed" : receipt?.State == "rolledback";
                if (settled) continue;
                var restored = new TransactionArchiveStore(api).Resolve(next, new[] { archived.Summary.Id }).Single();
                next.ArchivedTransactions.Remove(archived); next.Transactions.Add(restored); changed = true;
            }
        foreach (var entry in next.Transactions.Where(t => !active.Contains(t.Id)
            && (t.State is TransactionState.Pending or TransactionState.Review
                || t.State == TransactionState.Posted && t.InventoryPlayerUid != null)
            && (player == null || player == t.InventoryPlayerUid || player == t.WalletPayment?.RecipientUid)))
        {
            if (entry.InventoryPlayerUid != null && receipts == null) continue;
            if (entry.InventoryPlayerUid == null && entry.Request == null) continue;
            var receipt = entry.InventoryPlayerUid == null ? null : receipts!.GetValueOrDefault(entry.Id);
            if (entry.State == TransactionState.Posted)
            {
                string outcome = receipt?.State switch
                {
                    "review" or "rolledback" => "Inventory receipt requires review. " + receipt.Message,
                    null => "Inventory receipt is missing and requires review.",
                    "committed" when entry.Outcome.Length > 0 => "",
                    _ => entry.Outcome
                };
                if (entry.Outcome != outcome) { entry.Outcome = outcome; changed = true; }
                continue;
            }
            var state = receipt?.State switch
            {
                "committed" or "review" => TransactionState.Review,
                "prepared" => entry.State,
                _ => TransactionState.Rejected
            };
            if (state == entry.State) continue;
            entry.State = state;
            entry.Outcome = receipt?.Message is { Length: > 0 } message ? message
                : state == TransactionState.Rejected ? "Interrupted before any ledger changes posted." : "Inventory and transaction evidence require review.";
            changed = true;
        }
        if (!changed) return;
        next.Revision = checked(next.Revision + 1);
        EconomyService.Require(factions.CommitEconomy(next));
    }

    private static EconomyTransaction AppendPosted(EconomyWorldData previous, EconomyWorldData next, string operation,
        string actor, IEnumerable<string> ledgerIds, string reason, string? id, bool replacePending = false)
    {
        var existing = previous.TransactionEvidence.SingleOrDefault(t => t.Id == id);
        if (existing != null && (!replacePending || existing.State != TransactionState.Pending))
            throw new InvalidOperationException("Transaction was already recorded and was not repeated.");
        var audit = new EconomyTransaction
        {
            Id = id ?? Guid.NewGuid().ToString("N"), Utc = existing?.Utc ?? DateTimeOffset.UtcNow.ToString("O"),
            Actor = actor, Operation = operation, Reason = reason, LedgerIds = ledgerIds.Distinct().ToList(),
            InventoryPlayerUid = existing?.InventoryPlayerUid, Request = existing?.Request
        };
        CaptureLedgerChanges(previous, next, audit);
        int index = next.Transactions.FindIndex(t => t.Id == audit.Id);
        if (index == -1) next.Transactions.Add(audit);
        else next.Transactions[index] = audit;
        next.Validate();
        return audit;
    }

    private FactionOperationResult SaveTransition(EconomyWorldData next, EconomyWorldData previous, bool billingSettlement = false)
    {
        if (previous.Revision != factions.EconomySnapshot().Revision)
            return FactionOperationResult.Error("Economy changed while the transaction was being settled. Retry settlement.");
        RequireBillingSpending(previous, next, billingSettlement);
        next.Revision = checked(previous.Revision + 1);
        return factions.CommitEconomy(next);
    }

    internal void RecordConditionalFailure(string id, string message)
    {
        var previous = factions.EconomySnapshot();
        var next = previous.Copy();
        var entry = next.Transactions.SingleOrDefault(t => t.Id == id && (t.ParcelSale != null || t.Fee != null));
        if (entry == null || entry.State is not (TransactionState.Pending or TransactionState.Held) || entry.Outcome == message) return;
        entry.Outcome = message;
        EconomyService.Require(SaveTransition(next, previous));
    }

    private static void CaptureLedgerChanges(EconomyWorldData previous, EconomyWorldData next, EconomyTransaction audit)
    {
        string operation = audit.Operation;
        var priorLedgers = previous.Ledgers.ToDictionary(l => l.Id);
        foreach (var ledger in next.Ledgers)
        {
            var beforeCurrencies = priorLedgers.GetValueOrDefault(ledger.Id)?.Currencies.ToDictionary(c => c.Tag) ?? new();
            var afterCurrencies = ledger.Currencies.ToDictionary(c => c.Tag);
            foreach (string tag in beforeCurrencies.Keys.Union(afterCurrencies.Keys))
            {
                var before = beforeCurrencies.GetValueOrDefault(tag);
                var after = afterCurrencies.GetValueOrDefault(tag);
                var oldCoins = before?.Coins.ToDictionary(g => g.Id) ?? new();
                var newCoins = after?.Coins.ToDictionary(g => g.Id) ?? new();
                foreach (string groupId in oldCoins.Keys.Union(newCoins.Keys))
                {
                    var a = oldCoins.GetValueOrDefault(groupId);
                    var b = newCoins.GetValueOrDefault(groupId);
                    if (a?.Quantity == b?.Quantity && a?.Template == b?.Template && a?.UnitValue == b?.UnitValue && a?.EntryId == b?.EntryId) continue;
                    var group = b ?? a!;
                    audit.Changes.Add(new() { LedgerId = ledger.Id, Currency = tag, GroupId = groupId, EntryId = group.EntryId,
                        BeforeEntryId = a?.EntryId, Template = group.Template, Before = a?.Quantity ?? 0, After = b?.Quantity ?? 0,
                        UnitValue = group.UnitValue, BeforeUnitValue = a?.UnitValue ?? 0, BeforeTemplate = a?.Template });
                    if (!audit.LedgerIds.Contains(ledger.Id)) audit.LedgerIds.Add(ledger.Id);
                }
                long delta = (after?.Value ?? 0) - (before?.Value ?? 0);
                if (delta == 0) continue;
                audit.Legs.Add(new("ledger:" + ledger.Id, tag, delta));
                if (audit.InventoryPlayerUid != null)
                    audit.Legs.Add(new("inventory:" + audit.InventoryPlayerUid, tag, -delta));
                else if (operation is "administrator-adjustment" or "server-fee")
                    audit.Legs.Add(new(operation == "administrator-adjustment" ? "system:adjustment" : "system:fee", tag, -delta));
                else if (operation is "catalogue-committed" or "catalogue-startup")
                    audit.Legs.Add(new("system:catalogue", tag, -delta));
            }
        }
    }
}
