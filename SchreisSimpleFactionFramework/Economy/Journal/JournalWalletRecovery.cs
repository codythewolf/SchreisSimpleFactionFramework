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

internal enum JournalWalletRecoveryStatus { Prepared, RefundPending, NoDebit, RedeliverHeld }

internal sealed record JournalWalletIntent(string World, JournalSavedRoot Base, long OpeningSequence, string Catalogue,
    JournalRequest Opening, JournalRequest Funding, JournalRequest Delivery, string? PayerRow, string? RecipientRow);

internal sealed record JournalWalletRecovery(JournalWalletIntent Intent, JournalWalletRecoveryStatus Status, string Hash)
{
    [JsonIgnore] public JournalInventoryOrder Order => JournalLedgerAdapter.Input<JournalInventoryOrder>(Intent.Opening);
    internal static JournalWalletRecovery Create(JournalWalletIntent intent, JournalWalletRecoveryStatus status)
        => new(intent, status, JournalPersistence.Hash(new { intent, status }));
}

internal sealed partial class JournalInventoryProvider
{
    private readonly Dictionary<string, JournalWalletRecovery> wallets = new(StringComparer.Ordinal);
    private readonly HashSet<string> walletCancellations = new(StringComparer.Ordinal);
    private readonly HashSet<string> walletRefundsToSave = new(StringComparer.Ordinal);
    private readonly HashSet<string> walletRefundsSaved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> walletRefunds = new(StringComparer.Ordinal);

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
            Require(delivery == null || !SavedReceipt(recipient, delivery, applied: true),
                $"Carried payment {id} has a saved recipient credit. Administrator review required.");
            if (wallet.Status == JournalWalletRecoveryStatus.RedeliverHeld)
            {
                Require(held || transaction?.Currencies.GetValueOrDefault(order.Currency)?.Delivered == order.Amount,
                    $"Carried payment {id} has lost its held funds. Restore a matching backup.");
                Require(funding != null && SavedReceipt(readPersistedPlayer(order.Player), funding, applied: true),
                    $"Carried payment {id} is missing its saved payer debit receipt. Administrator review required.");
                continue;
            }
            Require(root != null && (transaction == null || wallet.Status == JournalWalletRecoveryStatus.Prepared && held
                || transaction.Cancelled && view.Request(id)?.Actor == "server"),
                $"Carried payment {id} conflicts with its saved journal state.");
            if (wallet.Status == JournalWalletRecoveryStatus.Prepared)
            {
                Require((held || root.Hash == intent.Base.Hash && intent.OpeningSequence > root.Sequence)
                    && RowHash(recipient) == intent.RecipientRow && view.CatalogueAt(intent.Catalogue) != null,
                    $"Carried payment {id} does not match the prior save and recipient inventory. Administrator review required.");
                var payer = readPersistedPlayer(order.Player);
                bool noDebit = RowHash(payer) == intent.PayerRow;
                Require(!held && noDebit || funding != null && SavedReceipt(payer, funding, applied: true),
                    $"Carried payment {id} is missing its saved payer debit receipt. Administrator review required.");
                wallet = JournalWalletRecovery.Create(intent, held ? JournalWalletRecoveryStatus.RedeliverHeld
                    : noDebit ? JournalWalletRecoveryStatus.NoDebit : JournalWalletRecoveryStatus.RefundPending);
                SaveWallet(wallet);
            }
            if (wallet.Status == JournalWalletRecoveryStatus.RedeliverHeld) continue;
            if (wallet.Status == JournalWalletRecoveryStatus.RefundPending)
            {
                Require(funding != null, $"Carried payment {id} is missing its refund slot evidence.");
                bool restored = SavedReceipt(readPersistedPlayer(order.Player), funding, applied: false);
                if (transaction != null)
                {
                    Require(restored, $"Carried payment {id} was cancelled but its saved refund receipt is missing.");
                    continue;
                }
                if (restored) walletRefundsSaved.Add(id);
                if (!walletRefunds.TryGetValue(order.Player, out var ids)) walletRefunds.Add(order.Player, ids = new(StringComparer.Ordinal));
                ids.Add(id);
            }
            if (transaction == null) walletCancellations.Add(id);
        }
    }

    private bool IsWalletRecoveryReceipt(JournalInventoryRecord record)
    {
        if (!wallets.TryGetValue(record.Operation.Request.TransactionId, out var wallet)) return false;
        return wallet.Status is JournalWalletRecoveryStatus.RefundPending or JournalWalletRecoveryStatus.NoDebit
            ? record.Operation.Request == wallet.Intent.Funding || record.Operation.Request == wallet.Intent.Delivery
            : wallet.Status == JournalWalletRecoveryStatus.RedeliverHeld && record.Operation.Request == wallet.Intent.Delivery;
    }

    internal bool HasWalletRecovery(string id, string payer) => wallets.TryGetValue(id, out var wallet)
        && (wallet.Status is JournalWalletRecoveryStatus.NoDebit or JournalWalletRecoveryStatus.RefundPending) && wallet.Order.Player == payer;

    internal bool CanCancelWallet(JournalRequest request)
        => walletCancellations.Contains(request.Id) && wallets.TryGetValue(request.Id, out var wallet)
            && request == JournalInventoryPayments.WalletRollbackRequest(request.Id, wallet.Order)
            && WalletRefundSaved(wallet);

    private bool WalletRefundSaved(JournalWalletRecovery wallet) => wallet.Status == JournalWalletRecoveryStatus.NoDebit
        || walletRefundsSaved.Contains(wallet.Intent.Opening.Id);

    internal void SettleWalletRecoveries(Action<string, JournalInventoryOrder> cancel)
    {
        foreach (string id in walletCancellations.ToArray())
        {
            var wallet = wallets[id];
            // Offline payers still waiting for a rollback need no periodic SQLite reads.
            if (!WalletRefundSaved(wallet))
            {
                if (!walletRefundsToSave.Contains(id)
                    || !SavedReceipt(readPersistedPlayer!(wallet.Order.Player), Record(wallet.Intent.Funding.Id), applied: false)) continue;
                walletRefundsSaved.Add(id);
            }
            cancel(id, wallet.Order);
            walletCancellations.Remove(id);
            walletRefundsToSave.Remove(id);
            walletRefundsSaved.Remove(id);
            if (walletRefunds.TryGetValue(wallet.Order.Player, out var refunds))
            {
                refunds.Remove(id);
                if (refunds.Count == 0) walletRefunds.Remove(wallet.Order.Player);
            }
        }
    }

    internal bool WalletRefundNeedsSave => walletRefundsToSave.Count != 0;
}
