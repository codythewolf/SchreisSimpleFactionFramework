using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed partial class JournalInventoryProvider
{
    private JournalCrashInventoryFence? CaptureCrashFence(JournalRequest request, JournalInventoryInput input)
    {
        var view = read();
        var terms = view.Transaction(request.TransactionId)?.Terms;
        // A deposit or withdrawal affects one player inventory. Wallet transfers
        // and conditional actions need recovery across other participants or records.
        if (savedRoot == null || request.Actor != input.Player || terms?.Origin.Service != "inventory"
            || terms.Kind is not (JournalTransactionKind.Deposit or JournalTransactionKind.Withdrawal))
            return null;
        var root = savedRoot() ?? throw new JournalRecoveryException("The first journal world save is pending.");
        return new(root.Hash, view.Request(request.Id)!.FirstSequence);
    }

    internal void LoadCrashRecovery() => Run(() =>
    {
        var view = read();
        var root = savedRoot?.Invoke();
        LoadWalletRecovery(view, root);
        var unpublished = new List<JournalInventoryRecord>();
        foreach (var record in records.Values)
        {
            var op = record.Operation;
            var transaction = view.Transaction(op.Request.TransactionId);
            if (transaction?.InventoryPlans?.ContainsKey(op.Request.Id) == true)
            {
                Require(!record.UnpublishedRollback, "An inventory rollback conflicts with an accepted journal intent. Restore a matching backup.");
                continue;
            }
            if (IsWalletRecoveryReceipt(record)) continue;
            Require(root != null && transaction == null && view.Request(op.Request.Id) == null && view.CatalogueAt(op.CatalogueHash) != null
                && op.CrashFence is { } fence && (record.UnpublishedRollback
                    || fence.SavedRootHash == root.Hash && fence.AcceptedSequence > root.Sequence),
                $"Inventory receipt {op.Request.Id} has no supported authoritative intent or matching forced-stop recovery evidence. Restore a matching backup.");
            if (!record.UnpublishedRollback) unpublished.Add(record);
        }
        Require(unpublished.Select(record => record.Operation.CrashFence!.AcceptedSequence).Distinct().Count() == unpublished.Count,
            "Unpublished inventory receipts disagree on their journal order. Restore a matching backup.");
        foreach (var record in unpublished)
            Save(record with { UnpublishedRollback = true, Reason = "Unpublished operation queued for rollback against the saved world and player receipt." });
        if (unpublished.Count != 0)
            api.Logger.Warning($"[FactionFramework] {unpublished.Count} unpublished inventory operation(s) will be checked on player login.");
        return true;
    });

    private sealed record CrashSlot(ItemSlot Slot, string? Current, string? Restore);

    internal int RollbackUnpublished(IPlayer player)
    {
        var affected = records.Values.Where(record => record.UnpublishedRollback && record.Operation.Input.Player == player.PlayerUID)
            .Select(record => (Record: record, Sequence: record.Operation.CrashFence!.AcceptedSequence));
        if (walletRefunds.TryGetValue(player.PlayerUID, out var ids))
            affected = affected.Concat(ids.Select(id => (records[wallets[id].Intent.Funding.Id], wallets[id].Intent.OpeningSequence)));
        var pending = affected.Where(item => Receipt(player, item.Record) != Marker(item.Record, false))
            .OrderByDescending(item => item.Sequence).Select(item => item.Record).ToArray();
        int count = pending.Length == 0 ? 0 : Run(() => RollbackUnpublished(player, pending));
        if (ids != null)
            foreach (string id in ids)
                if (walletCancellations.Contains(id) && Receipt(player, records[wallets[id].Intent.Funding.Id]) == Marker(records[wallets[id].Intent.Funding.Id], false))
                    walletRefundsToSave.Add(id);
        return count;
    }

    private int RollbackUnpublished(IPlayer player, JournalInventoryRecord[] affected)
    {
        // Preflight the whole player inventory chain in reverse order. An unknown
        // image or receipt leaves all of this player's slots and markers untouched.
        var slots = new Dictionary<(string Inventory, int Index), CrashSlot>();
        foreach (var record in affected)
        {
            string? receipt = Receipt(player, record);
            bool applied = receipt == Marker(record, true);
            Require(applied || receipt == null, $"Unexpected player receipt for {record.Operation.Request.Id}.");
            foreach (var row in record.Operation.Slots)
            {
                var key = (row.Inventory, row.Index);
                if (!slots.TryGetValue(key, out var state))
                {
                    var slot = Slot(player, row);
                    string? current = CurrencyInventoryPlan.Encode(slot.Itemstack);
                    state = new(slot, current, current);
                }
                Require(state.Restore == (applied ? row.After : row.Before),
                    $"Inventory changed outside the saved operation {record.Operation.Request.Id}. No items were overwritten.");
                slots[key] = state with { Restore = row.Before };
            }
        }

        var changes = slots.Values.Where(state => state.Current != state.Restore)
            .Select(state => (state.Slot, Target: CurrencyInventoryPlan.Decode(state.Restore, api.World))).ToArray();
        foreach (var (slot, target) in changes)
            Require(target == null || target.StackSize <= Math.Min(target.Collectible.MaxStackSize, slot.MaxSlotStackSize)
                && slot.CanHold(new DummySlot(target)), "A recovery slot cannot hold its original stack. No items were overwritten.");
        foreach (var (slot, target) in changes) slot.Itemstack = target;
        foreach (var record in affected) SetReceipt(player, record, false);
        foreach (var (slot, _) in changes)
            try { slot.MarkDirty(); } catch (Exception error) { api.Logger.Warning("[FactionFramework] Inventory refresh pending: " + error.Message); }
        api.Logger.Notification($"[FactionFramework] Rolled back {affected.Length} unpublished inventory operation(s) for {player.PlayerUID}. "
            + string.Join(", ", affected.Select(record => record.Operation.Request.Id)));
        return affected.Length;
    }
}
