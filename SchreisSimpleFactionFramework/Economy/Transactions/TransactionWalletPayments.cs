using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

internal sealed partial class TransactionService
{
    internal FactionOperationResult? RecordedWalletPayment(string id, string payer, WalletPaymentTerms? terms = null)
    {
        var entry = factions.TransactionEvidenceSnapshot(id);
        if (entry == null) return null;
        if (entry.WalletPayment == null || entry.Actor != payer || terms != null && entry.WalletPayment != terms)
            return FactionOperationResult.Error("Payment confirmation does not match your request.");
        return entry.State switch
        {
            TransactionState.Posted when entry.Outcome.Length == 0 => FactionOperationResult.Success(entry.Reason.Length > 0
                ? entry.Reason : "Payment was already posted. Transaction: " + id),
            TransactionState.Rejected => FactionOperationResult.Error(entry.Outcome),
            _ => FactionOperationResult.RecoveryRequired("Payment is awaiting reconciliation. Transaction: " + id)
        };
    }

    internal FactionOperationResult ExecuteWalletPayment(string id, IPlayer payer, IPlayer recipient, CurrencyCost cost,
        CurrencyInventoryPlan plan, string message)
    {
        var terms = new WalletPaymentTerms(recipient.PlayerUID, cost.CurrencyId, cost.BaseUnits);
        var prior = RecordedWalletPayment(id, payer.PlayerUID, terms);
        if (prior != null) return prior;
        return Execute(factions.EconomySnapshot().Revision, id, "wallet-payment", payer.PlayerUID, [], message,
            payer.PlayerUID, null, prepared => inventory.Execute(id, "economy", id, payer, recipient, cost, plan, () =>
            {
                var previous = factions.EconomySnapshot();
                if (previous.Revision != prepared.Revision)
                    return FactionOperationResult.Error("Economy changed while the payment was being settled.");
                var entry = prepared.Transactions.Single(t => t.Id == id);
                entry.Legs = WalletPaymentLegs(entry);
                entry.State = TransactionState.Posted;
                var result = SaveTransition(prepared, previous);
                return result.Succeeded ? FactionOperationResult.Success(message) : result;
            }, evidenceOnly: true), terms);
    }

    internal bool HasWalletPosting(CurrencyTransaction receipt)
    {
        var entry = factions.TransactionEvidenceSnapshot(receipt.ActionId);
        if (entry == null) return false;
        var terms = entry.WalletPayment;
        if (!receipt.EvidenceOnly || receipt.Kind != "economy" || receipt.Id != receipt.ActionId
            || terms == null || entry.Actor != receipt.PayerUid || terms.RecipientUid != receipt.RecipientUid
            || terms.Currency != receipt.Cost?.CurrencyId || terms.Amount != receipt.Cost.BaseUnits
            || receipt.PreviousReceipts.Count != 2 || !receipt.PreviousReceipts.ContainsKey(entry.Actor)
            || !receipt.PreviousReceipts.ContainsKey(terms.RecipientUid))
            throw new RecoveryRequiredException("Carried payment and inventory receipts disagree.");
        return entry.State == TransactionState.Posted;
    }

    internal static void ValidateWalletPayment(EconomyTransaction entry)
    {
        var terms = entry.WalletPayment;
        if (entry.Operation != "wallet-payment" || terms == null || string.IsNullOrWhiteSpace(terms.RecipientUid)
            || terms.RecipientUid == entry.Actor || entry.InventoryPlayerUid != entry.Actor
            || !CurrencyCatalogue.IsId(terms.Currency) || terms.Amount is < 1 or > CurrencyMath.MaxValue
            || entry.LedgerIds.Count != 0 || entry.Changes.Count != 0 || entry.State == TransactionState.Held
            || entry.Fee != null || entry.Tax != null || entry.ParcelSale != null || entry.ChargeHistory != null
            || (entry.State == TransactionState.Posted ? !entry.Legs.SequenceEqual(WalletPaymentLegs(entry)) : entry.Legs.Count != 0))
            throw new InvalidOperationException("Invalid carried payment transaction.");
    }

    private static List<TransactionLeg> WalletPaymentLegs(EconomyTransaction entry)
    {
        var terms = entry.WalletPayment!;
        return [new("inventory:" + entry.Actor, terms.Currency, -terms.Amount),
            new("inventory:" + terms.RecipientUid, terms.Currency, terms.Amount)];
    }
}

public sealed partial class EconomyService
{
    internal FactionOperationResult? RecordedWalletPayment(string id, string payer, WalletPaymentTerms? terms = null)
        => transactions.RecordedWalletPayment(id, payer, terms);

    internal FactionOperationResult PayFromInventory(string id, IPlayer payer, IPlayer recipient, CurrencyCost cost,
        CurrencyInventoryPlan plan, string message)
    {
        Ready();
        return transactions.ExecuteWalletPayment(id, payer, recipient, cost, plan, message);
    }

    internal bool HasWalletPosting(CurrencyTransaction receipt) => transactions.HasWalletPosting(receipt);

    internal void RequireWalletReceipts(string player)
    {
        if (!factions.IsLoaded) return;
        var posted = factions.PostedWalletPaymentIds(player);
        if (posted.Count == 0) return;
        var receipts = currency.Journal.Transactions.Where(t => t.EvidenceOnly && t.Kind == "economy"
            && t.Id == t.ActionId && t.RecipientUid != null && t.PreviousReceipts.ContainsKey(player))
            .Select(t => t.Id).ToHashSet();
        string? missing = posted.FirstOrDefault(id => !receipts.Contains(id));
        if (missing != null)
            throw new RecoveryRequiredException("A carried payment receipt is missing. Transaction: " + missing);
    }
}
