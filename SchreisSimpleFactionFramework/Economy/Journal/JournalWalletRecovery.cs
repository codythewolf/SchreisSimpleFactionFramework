using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal enum JournalWalletRecoveryStatus { Prepared, RefundPending, NoDebit, RedeliverHeld, CreditRollbackPending, CompleteFromReceipts }

internal sealed record JournalWalletIntent(string World, JournalSavedRoot Base, long OpeningSequence, string Catalogue,
    JournalRequest Opening, JournalRequest Funding, JournalRequest Delivery, string? PayerRow, string? RecipientRow);

internal sealed record JournalWalletRecovery(JournalWalletIntent Intent, JournalWalletRecoveryStatus Status, string Hash)
{
    [JsonIgnore] public JournalInventoryOrder Order => JournalLedgerAdapter.Input<JournalInventoryOrder>(Intent.Opening);
    [JsonIgnore] public (JournalRequest Leg, string Player)? Rollback => Status switch
    {
        JournalWalletRecoveryStatus.RefundPending => (Intent.Funding, Order.Player),
        JournalWalletRecoveryStatus.CreditRollbackPending => (Intent.Delivery, Order.Target),
        _ => null
    };
    internal static JournalWalletRecovery Create(JournalWalletIntent intent, JournalWalletRecoveryStatus status)
        => new(intent, status, JournalPersistence.Hash(new { intent, status }));
}

internal sealed partial class JournalInventoryProvider
{
    private readonly Dictionary<string, JournalWalletRecovery> wallets = new(StringComparer.Ordinal);
    private readonly HashSet<string> walletCompletions = new(StringComparer.Ordinal);
    private readonly HashSet<string> walletCancellations = new(StringComparer.Ordinal);
    private readonly HashSet<string> walletRollbacksToSave = new(StringComparer.Ordinal);
    private readonly HashSet<string> walletRollbacksSaved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> walletRollbacks = new(StringComparer.Ordinal);

    private static string? RowHash(byte[]? row) => row == null ? null : JournalPersistence.HashBytes(row);

    internal void PrepareWallet(JournalRequest opening, IPlayer payer, CurrencyInventoryPlan debit, IPlayer recipient, CurrencyInventoryPlan credit)
    {
        if (walletFiles == null) return;
        Run(() =>
        {
            debit.ValidateUnchanged(); credit.ValidateUnchanged();
            var state = read(); var order = JournalLedgerAdapter.Input<JournalInventoryOrder>(opening);
            string id = opening.Id;
            Require(!wallets.ContainsKey(id), "This carried payment already has a saved intent.");
            var root = savedRoot!() ?? throw new JournalRecoveryException("The first journal world save is pending.");
            var funding = JournalInventoryPayments.Intent(JournalInventoryPayments.IdFor(id, "funding"), id, order.Player, payer,
                order.Currency, order.Amount, EvidenceKind.InventoryFunding, debit);
            var delivery = JournalInventoryPayments.Intent(JournalInventoryPayments.IdFor(id, "delivery"), id, order.Player, recipient,
                order.Currency, order.Amount, EvidenceKind.InventoryDelivery, credit);
            SaveWallet(JournalWalletRecovery.Create(new(world, root, state.Request(id)!.FirstSequence, state.CatalogueHash,
                opening, funding, delivery, RowHash(readPersistedPlayer!(payer.PlayerUID)), RowHash(readPersistedPlayer(recipient.PlayerUID))),
                JournalWalletRecoveryStatus.Prepared));
            return true;
        });
    }

    private void VerifyWallet(JournalWalletRecovery wallet, string id)
    {
        var intent = wallet.Intent; var order = wallet.Order;
        Require(intent.World == world && intent.Opening.Id == id && intent.Opening == JournalInventoryPayments.RootRequest(id, order)
            && order.Kind == JournalInventoryOrderKind.Wallet && order.Player != order.Target && order.Coin == null && !order.Cursor
            && order.CofferId == null && order.QuantityArgument == null && Enum.IsDefined(wallet.Status)
            && wallet.Hash == JournalWalletRecovery.Create(intent, wallet.Status).Hash && intent.OpeningSequence > intent.Base.Sequence && intent.Base.Sequence >= 0,
            "Invalid carried-payment recovery intent.");
        Amount(order.Amount); Currency(order.Currency); Hash(intent.Base.Hash); Hash(intent.Catalogue);
        if (intent.PayerRow != null) Hash(intent.PayerRow);
        if (intent.RecipientRow != null) Hash(intent.RecipientRow);
        void VerifyLeg(JournalRequest leg, string purpose, string player, EvidenceKind kind)
        {
            var input = JournalLedgerAdapter.Input<JournalInventoryInput>(leg);
            Require(leg.Id == JournalInventoryPayments.IdFor(id, purpose) && leg.TransactionId == id && leg.Actor == order.Player
                && leg.Action == "inventory.prepare" && input == new JournalInventoryInput(player, order.Currency, order.Amount, kind, input.SlotsHash),
                "Carried-payment recovery leg differs from its intent.");
            Hash(input.SlotsHash);
            if (records.TryGetValue(leg.Id, out var file))
                Require(!file.UnpublishedRollback && file.Operation.Request == leg && file.Operation.CatalogueHash == intent.Catalogue,
                    "Carried-payment recovery receipt differs from its saved intent.");
        }
        VerifyLeg(intent.Funding, "funding", order.Player, EvidenceKind.InventoryFunding);
        VerifyLeg(intent.Delivery, "delivery", order.Target, EvidenceKind.InventoryDelivery);
    }

    private void SaveWallet(JournalWalletRecovery wallet)
    {
        string id = wallet.Intent.Opening.Id;
        VerifyWallet(wallet, id);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(wallet, JournalInventoryCodec.Options);
        byte[]? expected = wallets.TryGetValue(id, out var before) ? JsonSerializer.SerializeToUtf8Bytes(before, JournalInventoryCodec.Options) : null;
        try { walletFiles!.Write(id, expected, bytes); }
        catch (Exception error) { failure = error; throw new JournalRecoveryException("Carried-payment intent publication failed.", error); }
        wallets[id] = wallet;
    }

    private static bool SavedReceipt(byte[]? row, JournalInventoryRecord record, bool applied)
    {
        if (row == null) return false;
        var attribute = new StringAttribute(Marker(record, applied));
        using var image = new MemoryStream();
        using (var writer = new BinaryWriter(image, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(checked((byte)attribute.GetAttributeId()));
            writer.Write(ReceiptPrefix + record.Operation.Request.Id);
            attribute.ToBytes(writer);
        }
        return row.AsSpan().IndexOf(image.ToArray()) >= 0;
    }

    private void LoadWalletRecovery(JournalReadView view, JournalSavedRoot? root)
    {
        if (walletFiles == null) return;
        foreach (string id in walletFiles.Ids())
        {
            var wallet = JsonSerializer.Deserialize<JournalWalletRecovery>(walletFiles.Read(id), JournalInventoryCodec.Options)
                ?? throw new InvalidDataException("Missing carried-payment intent.");
            VerifyWallet(wallet, id); wallets.Add(id, wallet);
            var intent = wallet.Intent; var order = wallet.Order;
            var transaction = view.Transaction(id);
            var funding = records.GetValueOrDefault(intent.Funding.Id);
            var delivery = records.GetValueOrDefault(intent.Delivery.Id);
            if (transaction != null)
                Require(JournalInventoryPayments.Order(view, id) == order, $"Carried payment {id} differs from its saved journal transaction.");
            bool held = transaction?.Currencies.GetValueOrDefault(order.Currency)?.AvailableHeld == order.Amount;
            bool unmatchedDelivery = delivery != null && transaction?.InventoryPlans?.ContainsKey(intent.Delivery.Id) != true;
            if (wallet.Status == JournalWalletRecoveryStatus.Prepared && transaction != null && !(held && unmatchedDelivery)) continue;
            var recipient = readPersistedPlayer!(order.Target);
            bool creditSaved = delivery != null && SavedReceipt(recipient, delivery, applied: true);
            if (wallet.Status == JournalWalletRecoveryStatus.RedeliverHeld)
            {
                Require(!creditSaved, $"Carried payment {id} has a saved recipient credit. Administrator review required.");
                Require(held || transaction?.Currencies.GetValueOrDefault(order.Currency)?.Delivered == order.Amount,
                    $"Carried payment {id} has lost its held funds. Restore a matching backup.");
                Require(funding != null && SavedReceipt(readPersistedPlayer(order.Player), funding, applied: true),
                    $"Carried payment {id} is missing its saved payer debit receipt. Administrator review required.");
                continue;
            }
            Require(root != null && (transaction == null || wallet.Status == JournalWalletRecoveryStatus.Prepared && held
                || wallet.Status == JournalWalletRecoveryStatus.CompleteFromReceipts
                    && funding != null && delivery != null && HasRecordedWalletCompletion(funding, transaction) && HasRecordedWalletCompletion(delivery, transaction)
                || transaction.Cancelled && view.Request(id)?.Actor == "server"),
                $"Carried payment {id} conflicts with its saved journal state. Administrator review required.");
            if (wallet.Status == JournalWalletRecoveryStatus.Prepared)
            {
                Require((held || root.Hash == intent.Base.Hash && intent.OpeningSequence > root.Sequence)
                    && view.CatalogueAt(intent.Catalogue) != null,
                    $"Carried payment {id} does not match the prior journal save. Administrator review required.");
                var payer = readPersistedPlayer(order.Player);
                bool debitSaved = funding != null && SavedReceipt(payer, funding, applied: true);
                bool noDebit = !debitSaved && RowHash(payer) == intent.PayerRow;
                JournalWalletRecoveryStatus status;
                if (creditSaved)
                {
                    Require(transaction == null && funding != null && (debitSaved || noDebit),
                        $"Carried payment {id} has a saved recipient credit without conclusive payer evidence. Administrator review required.");
                    if (debitSaved)
                    {
                        VerifySavedWalletLeg(funding, payer);
                        VerifySavedWalletLeg(delivery!, recipient);
                        status = JournalWalletRecoveryStatus.CompleteFromReceipts;
                    }
                    else status = JournalWalletRecoveryStatus.CreditRollbackPending;
                }
                else
                {
                    Require(RowHash(recipient) == intent.RecipientRow && (!held && noDebit || debitSaved),
                        $"Carried payment {id} does not match the prior player saves and receipts. Administrator review required.");
                    status = held ? JournalWalletRecoveryStatus.RedeliverHeld
                        : noDebit ? JournalWalletRecoveryStatus.NoDebit : JournalWalletRecoveryStatus.RefundPending;
                }
                wallet = JournalWalletRecovery.Create(intent, status);
                SaveWallet(wallet);
            }
            if (wallet.Status == JournalWalletRecoveryStatus.CompleteFromReceipts)
            {
                Require(funding != null && delivery != null, $"Carried payment {id} is missing its paired receipts. Administrator review required.");
                VerifySavedWalletLeg(funding, readPersistedPlayer(order.Player));
                VerifySavedWalletLeg(delivery, recipient);
                if (transaction == null) walletCompletions.Add(id);
                continue;
            }
            if (wallet.Status == JournalWalletRecoveryStatus.RedeliverHeld) continue;
            if (wallet.Status == JournalWalletRecoveryStatus.CreditRollbackPending)
                Require(funding != null && !SavedReceipt(readPersistedPlayer(order.Player), funding, applied: true),
                    $"Carried payment {id} has a saved payer debit alongside its recipient rollback decision. Administrator review required.");
            else
                Require(!creditSaved, $"Carried payment {id} has a saved recipient credit. Administrator review required.");
            if (wallet.Rollback is { } rollback)
            {
                var evidence = records.GetValueOrDefault(rollback.Leg.Id);
                Require(evidence != null, $"Carried payment {id} is missing its rollback slot evidence. Administrator review required.");
                var row = rollback.Player == order.Target ? recipient : readPersistedPlayer(order.Player);
                bool restored = SavedReceipt(row, evidence, applied: false);
                if (transaction != null)
                {
                    Require(restored, $"Carried payment {id} was cancelled but its saved rollback receipt is missing. Administrator review required.");
                    continue;
                }
                Require(restored || SavedReceipt(row, evidence, applied: true),
                    $"Carried payment {id} is missing its saved inventory receipt. Administrator review required.");
                if (restored) walletRollbacksSaved.Add(id);
                if (!walletRollbacks.TryGetValue(rollback.Player, out var ids)) walletRollbacks.Add(rollback.Player, ids = new(StringComparer.Ordinal));
                ids.Add(id);
            }
            if (transaction == null) walletCancellations.Add(id);
        }
    }

    private bool IsWalletRecoveryReceipt(JournalInventoryRecord record)
    {
        if (!wallets.TryGetValue(record.Operation.Request.TransactionId, out var wallet)) return false;
        return wallet.Rollback != null || wallet.Status is JournalWalletRecoveryStatus.NoDebit or JournalWalletRecoveryStatus.CompleteFromReceipts
            ? record.Operation.Request == wallet.Intent.Funding || record.Operation.Request == wallet.Intent.Delivery
            : wallet.Status == JournalWalletRecoveryStatus.RedeliverHeld && record.Operation.Request == wallet.Intent.Delivery;
    }

    internal bool HasWalletRecovery(string id, string payer) => wallets.TryGetValue(id, out var wallet)
        && (walletCancellations.Contains(id) || walletCompletions.Contains(id)) && wallet.Order.Player == payer;

    internal bool CanCompleteWallet(JournalRequest request) => walletCompletions.Contains(request.Id)
        && request == JournalInventoryPayments.WalletCompletionRequest(request.Id, wallets[request.Id].Order);

    internal System.Collections.Immutable.ImmutableArray<OperationEvidence> WalletCompletionProofs(string id)
    {
        var intent = wallets[id].Intent;
        return [WalletCompletionProof(Record(intent.Funding.Id)), WalletCompletionProof(Record(intent.Delivery.Id))];
    }

    private static OperationEvidence WalletCompletionProof(JournalInventoryRecord record)
        => Proof(record) with { RequestId = record.Operation.Request.TransactionId };

    private void VerifySavedWalletLeg(JournalInventoryRecord record, byte[]? row)
    {
        Require(record.Stage == JournalInventoryStage.Applied && SavedReceipt(row, record, applied: true)
            && !SavedReceipt(row, record, applied: false),
            $"Carried payment {record.Operation.Request.TransactionId} has conflicting or missing applied inventory evidence. Administrator review required.");
        ValidateCurrency(record);
    }

    internal void VerifyWalletCompletionEvidence(string id, OperationEvidence evidence)
    {
        Require(walletCompletions.Contains(id), "Wallet completion requires a verified recovery decision.");
        var record = Record(evidence.Id);
        var intent = wallets[id].Intent;
        Require((record.Operation.Request == intent.Funding || record.Operation.Request == intent.Delivery)
            && evidence == WalletCompletionProof(record), "Wallet completion lacks its original paired receipt.");
        VerifySavedWalletLeg(record, readPersistedPlayer!(record.Operation.Input.Player));
    }

    private bool HasRecordedWalletCompletion(JournalInventoryRecord record, TransactionSummary transaction)
    {
        var input = record.Operation.Input;
        var state = read();
        if (record.Stage != JournalInventoryStage.Applied || transaction.Id != record.Operation.Request.TransactionId
            || transaction.Cancelled || transaction.NeedsReview || transaction.FinalizedUtc == null
            || state.Request(transaction.Id)?.Actor != "server" || !transaction.Evidence.Contains(WalletCompletionProof(record)))
            return false;
        var order = JournalInventoryPayments.Order(state, transaction.Id);
        return order.Kind == JournalInventoryOrderKind.Wallet && order.Currency == input.Currency && order.Amount == input.Amount
            && (input.Kind == EvidenceKind.InventoryFunding ? order.Player : order.Target) == input.Player
            && transaction.Currencies.GetValueOrDefault(input.Currency) is { } totals
            && totals.Collected == input.Amount && totals.Delivered == input.Amount;
    }

    internal void SettleWalletCompletions(Action<string, JournalInventoryOrder> complete)
    {
        foreach (string id in walletCompletions.ToArray())
        {
            complete(id, wallets[id].Order);
            walletCompletions.Remove(id);
        }
    }

    internal bool CanCancelWallet(JournalRequest request)
        => walletCancellations.Contains(request.Id) && wallets.TryGetValue(request.Id, out var wallet)
            && request == JournalInventoryPayments.WalletRollbackRequest(request.Id, wallet.Order)
            && WalletRollbackSaved(wallet);

    internal string WalletCancellationReason(string id) => wallets[id].Status switch
    {
        JournalWalletRecoveryStatus.CreditRollbackPending => "Payment cancelled. The saved recipient credit was rolled back.",
        JournalWalletRecoveryStatus.RefundPending => "Payment cancelled. The saved payer debit was refunded.",
        _ => "Payment cancelled. Neither inventory change was saved."
    };

    private bool WalletRollbackSaved(JournalWalletRecovery wallet) => wallet.Status == JournalWalletRecoveryStatus.NoDebit
        || walletRollbacksSaved.Contains(wallet.Intent.Opening.Id);

    internal void SettleWalletRecoveries(Action<string, JournalInventoryOrder> cancel)
    {
        foreach (string id in walletCancellations.ToArray())
        {
            var wallet = wallets[id];
            var rollback = wallet.Rollback;
            // Offline players still waiting for a rollback need no periodic SQLite reads.
            if (!WalletRollbackSaved(wallet))
            {
                if (!walletRollbacksToSave.Contains(id) || rollback == null
                    || !SavedReceipt(readPersistedPlayer!(rollback.Value.Player), Record(rollback.Value.Leg.Id), applied: false)) continue;
                walletRollbacksSaved.Add(id);
            }
            cancel(id, wallet.Order);
            walletCancellations.Remove(id);
            walletRollbacksToSave.Remove(id);
            walletRollbacksSaved.Remove(id);
            if (rollback is { } undone && walletRollbacks.TryGetValue(undone.Player, out var rollbacks))
            {
                rollbacks.Remove(id);
                if (rollbacks.Count == 0) walletRollbacks.Remove(undone.Player);
            }
        }
    }

    private JournalInventoryRecord WalletRollbackRecord(string id) => Record(wallets[id].Rollback!.Value.Leg.Id);

    internal bool WalletRollbackNeedsSave => walletRollbacksToSave.Count != 0;
}
