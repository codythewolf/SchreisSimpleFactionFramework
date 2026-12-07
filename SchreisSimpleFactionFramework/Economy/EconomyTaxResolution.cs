using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public enum TaxPaymentDisposition { Treasury, Refund }

public sealed record TaxPaymentResolution(
    [property: JsonRequired] TaxPaymentDisposition Disposition,
    [property: JsonRequired] string TransactionId,
    [property: JsonRequired] string Reason,
    string? LedgerId = null,
    string? RefundTransactionId = null);

public sealed partial record EconomyTaxPayment
{
    internal bool RefundPending => Resolution is { Disposition: TaxPaymentDisposition.Refund, LedgerId: null, RefundTransactionId: null };
    internal bool HasUndisbursedFunds => Held || RefundPending;
}

public sealed partial class EconomyWorldData
{
    private static void ValidateTaxResolution(EconomyTaxPayment payment, Dictionary<string, EconomyLedger> ledgers,
        Dictionary<string, EconomyTransaction> transactions, HashSet<string> outcomes)
    {
        var resolution = payment.Resolution!;
        if (payment.DeliveryTransactionId != null || !Enum.IsDefined(resolution.Disposition)
            || string.IsNullOrWhiteSpace(resolution.Reason) || resolution.Reason.Length > 1000 || resolution.Reason.Any(char.IsControl)
            || !ParcelTaxData.IsId(resolution.TransactionId) || !outcomes.Add(resolution.TransactionId)
            || !transactions.TryGetValue(resolution.TransactionId, out var audit)
            || audit.Operation != "tax-hold-resolved")
            throw new InvalidOperationException("Invalid held tax payment resolution.");
        if (resolution.LedgerId is string id)
        {
            if (!ledgers.TryGetValue(id, out var ledger) || resolution.RefundTransactionId != null
                || (resolution.Disposition == TaxPaymentDisposition.Treasury ? ledger.OwnerKind != "server" : id != payment.PayerLedgerId)
                || !audit.LedgerIds.Contains(id) || TaxLedgerChange(audit, id, payment.Currency) != payment.Amount)
                throw new InvalidOperationException("Tax resolution does not match its ledger credit.");
            TransactionService.ValidateTaxResolutionLink(audit, payment, "ledger:" + id);
            return;
        }
        if (resolution.Disposition != TaxPaymentDisposition.Refund || payment.InventoryPayerUid == null || audit.Changes.Count != 0)
            throw new InvalidOperationException("Invalid tax inventory refund.");
        if (resolution.RefundTransactionId is string refund
            && (!ParcelTaxData.IsId(refund) || !outcomes.Add(refund) || !transactions.TryGetValue(refund, out var credit)
                || credit.Operation != "tax-inventory-refunded" || credit.Actor != payment.InventoryPayerUid || credit.Changes.Count != 0))
            throw new InvalidOperationException("Invalid tax inventory refund evidence.");
        TransactionService.ValidateTaxResolutionLink(audit, payment, null);
        if (resolution.RefundTransactionId is string refunded)
            TransactionService.ValidateTaxResolutionLink(transactions[refunded], payment, "inventory:" + payment.InventoryPayerUid);
    }
}

public sealed partial class EconomyService
{
    private sealed record TaxResolutionPreview(string Token, EconomyTaxPayment Payment, TaxPaymentDisposition Disposition, string Reason, DateTimeOffset Expires)
    {
        internal bool Matches(string[] arguments) => BillReference.MatchesResolution(arguments, Token, Payment.CycleId, Disposition);
    }
    private readonly PreviewStore<TaxResolutionPreview> taxResolutionPreviews = new(q => q.Expires, q => q.Token);

    internal FactionOperationResult ResolveHeldTax(Caller caller, string[] arguments)
    {
        try
        {
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
            Ready();
            string actor = Actor(caller);
            var now = DateTimeOffset.UtcNow;
            taxResolutionPreviews.Prune(now);

            if (arguments is ["confirm", _] or ["confirm", _, _, _])
            {
                if (!taxResolutionPreviews.TryGetValue(actor, out var preview)
                    || !preview.Matches(arguments))
                    throw new InvalidOperationException("Confirmation must match the held bill, disposition and current quote. Request a fresh preview.");
                taxResolutionPreviews.Remove(actor);
                return CommitTaxResolution(actor, preview);
            }

            var data = Data();
            string BillId(string reference) => BillReference.Resolve(reference, factions, TaxParcels, data.TaxPayments.Select(p => p.CycleId));
            if (arguments is ["list"])
            {
                var held = data.TaxPayments.Where(p => p.Held).Take(20).Select(DescribeHeldTax).ToArray();
                return FactionOperationResult.Success(held.Length == 0 ? "No held tax payments." : "Held tax payments (up to 20)\n" + string.Join("\n", held));
            }
            if (arguments is ["info", var id])
                return FactionOperationResult.Success(DescribeHeldTax(FindHeldTax(data, BillId(id))));
            if (arguments is not [var bill, var action, var reason] || action is not ("treasury" or "refund")
                || string.IsNullOrWhiteSpace(reason) || reason.Length > 1000 || reason.Any(char.IsControl))
                throw new InvalidOperationException("Use /ledger taxresolve list, info <billId>, or <billId> treasury|refund <reason>. Quote reasons containing spaces.");

            var payment = FindHeldTax(data, BillId(bill));
            var disposition = action == "treasury" ? TaxPaymentDisposition.Treasury : TaxPaymentDisposition.Refund;
            var pending = new TaxResolutionPreview(PreviewConfirmation.NewToken(), payment, disposition, reason, now.AddSeconds(60));
            taxResolutionPreviews[actor] = pending;
            string destination = disposition == TaxPaymentDisposition.Treasury ? "server treasury"
                : payment.PayerLedgerId is string ledgerId ? $"original ledger {ledgerId}"
                : $"original payer {payment.InventoryPayerUid}, who can claim the refund with /ledger taxrefund {BillReference.Alias(payment.CycleId)}";
            return FactionOperationResult.Success(DescribeHeldTax(payment) + $"\nDisposition: {destination}\nReason: {reason}"
                + "\nThe original bill stays settled."
                + PreviewConfirmation.Prompt("/ledger taxresolve confirm ", pending.Token, $"{BillReference.Alias(payment.CycleId)} {action}"));
        }
        catch (Exception ex) { return TaxResolutionFailure(ex); }
    }

    private FactionOperationResult CommitTaxResolution(string actor, TaxResolutionPreview preview)
    {
        var next = Data();
        var payment = FindHeldTax(next, preview.Payment.CycleId);
        if (payment != preview.Payment) throw new InvalidOperationException("Held payment changed. Request a fresh preview.");
        RequireTaxFundingVerified(payment);
        var resolution = new TaxPaymentResolution(preview.Disposition, preview.Token, preview.Reason);
        EconomyLedger? ledger = null;
        if (preview.Disposition == TaxPaymentDisposition.Treasury)
        {
            ledger = next.Ledgers.SingleOrDefault(l => l.OwnerKind == "server");
            if (ledger == null)
            {
                ledger = new EconomyLedger { OwnerKind = "server", OwnerId = "server" };
                next.Ledgers.Add(ledger);
            }
        }
        else if (payment.PayerLedgerId != null)
            ledger = next.Ledgers.Single(l => l.Id == payment.PayerLedgerId);

        if (ledger != null)
        {
            Movable(ledger);
            GiveValue(ledger, payment.Currency, payment.Amount);
            resolution = resolution with { LedgerId = ledger.Id };
        }
        next.TaxPayments[next.TaxPayments.IndexOf(payment)] = payment with { Resolution = resolution };
        Require(transactions.ResolveTax(next, payment, "tax-hold-resolved", preview.Token, actor,
            $"{DescribeHeldTax(payment)} | {preview.Disposition} | {preview.Reason}", ledger == null ? null : "ledger:" + ledger.Id));
        return FactionOperationResult.Success(ledger == null ? "Tax refund approved for the original payer to claim."
            : $"Held tax payment resolved to ledger {ledger.Id}.");
    }

    internal FactionOperationResult CollectTaxRefund(Caller caller, string[] arguments)
    {
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Tax refunds require the original player's inventory.");
            Ready();
            var payments = Data().TaxPayments;
            var pending = payments.Where(p => p.RefundPending && p.InventoryPayerUid == player.PlayerUID).ToArray();
            if (arguments.Length == 0)
                return FactionOperationResult.Success(pending.Length == 0 ? "No pending inventory tax refunds." :
                    "Pending inventory tax refunds\n" + string.Join("\n", pending.Select(p =>
                    $"{p.CycleId} | {p.Amount} {p.Currency} base units | Alias: {BillReference.Alias(p.CycleId)}")) + "\nUse /ledger taxrefund <billIdOrAlias> to claim a refund.");
            if (arguments.Length != 1) throw new InvalidOperationException("Use /ledger taxrefund [billId].");
            string billId = BillReference.Resolve(arguments[0], factions, TaxParcels, payments.Select(p => p.CycleId));
            var payment = pending.SingleOrDefault(p => p.CycleId == billId)
                ?? throw new InvalidOperationException("No pending inventory tax refund with that ID belongs to you.");
            RequireTaxFundingVerified(payment);
            currency.Journal.EnsureReady(player);
            var inventory = new CurrencyInventoryPlan(api.World);
            var cost = new CurrencyCost { CurrencyId = payment.Currency, BaseUnits = payment.Amount };
            currency.PrepareCredit(inventory, player, cost);
            string transaction = Guid.NewGuid().ToString("N");
            return currency.Journal.Execute(transaction, "economy", transaction, player, null, cost, inventory, () =>
            {
                var next = Data();
                int index = next.TaxPayments.IndexOf(payment);
                if (index < 0) return FactionOperationResult.Error("This tax refund has changed.");
                next.TaxPayments[index] = payment with { Resolution = payment.Resolution! with { RefundTransactionId = transaction } };
                var result = transactions.ResolveTax(next, payment, "tax-inventory-refunded", transaction,
                    player.PlayerUID, $"Refund for bill {payment.CycleId}.", "inventory:" + player.PlayerUID);
                return result.Succeeded ? FactionOperationResult.Success("Tax refund added to your inventory.") : result;
            }, referenceId: payment.CycleId, evidenceOnly: true);
        }
        catch (Exception ex) { return TaxResolutionFailure(ex); }
    }

    private void RequireTaxFundingVerified(EconomyTaxPayment payment)
    {
        if (payment.InventoryPayerUid == null) return;
        var funding = currency.Journal.Transactions.SingleOrDefault(t => t.Id == payment.FundingTransactionId);
        if (funding == null || funding.Kind != "economy" || funding.ActionId != payment.FundingId
            || funding.ReferenceId != payment.CycleId || funding.PayerUid != payment.InventoryPayerUid
            || funding.Cost?.CurrencyId != payment.Currency || funding.Cost.BaseUnits != payment.Amount)
            throw new RecoveryRequiredException("Tax payment does not match its original inventory journal.");
        currency.Journal.ConfirmWorldCommit(funding.Id);
    }

    private static EconomyTaxPayment FindHeldTax(EconomyWorldData data, string id)
        => data.TaxPayments.SingleOrDefault(p => p.Held && p.CycleId == id)
            ?? throw new InvalidOperationException("No held tax payment with that bill ID remains available.");

    private static string DescribeHeldTax(EconomyTaxPayment payment)
        => $"Bill {payment.CycleId} | {payment.Amount} {payment.Currency} base units | Intended creditor: {payment.CreditorId}"
            + $" | Original source: {payment.PayerLedgerId ?? payment.InventoryPayerUid} | Funding ID: {payment.FundingId} | Alias: {BillReference.Alias(payment.CycleId)}";

    private static FactionOperationResult TaxResolutionFailure(Exception ex) => RecoveryRequiredException.Contains(ex)
        ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
}
