using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalTaxCommandQuote(string Token, string Bill, string? Ledger, string? Basis, string Source);
internal sealed record JournalTaxDisplay(long Amount, string Status);

internal sealed class JournalTaxCommands(ICoreServerAPI api, FactionService factions, ParcelService parcels, JournalRuntime runtime)
{
    private sealed record UpkeepQuote(InfluenceUpkeepCycle Bill, JournalTaxCommandQuote Payment, BillPaymentConfirmation Confirmation, DateTimeOffset Expires);
    private readonly PreviewStore<UpkeepQuote> upkeepQuotes = new(q => q.Expires);
    private JournalRecurringCharges Charges => runtime.Billing!;
    private JournalBillingInventory Inventory => runtime.BillingInventory ?? throw new InvalidOperationException("Carried bill payments are unavailable.");
    private JournalBillingResolution Resolution => runtime.BillingResolution!;
    private JournalBillingCalendar Calendar => runtime.BillingCalendar!;

    internal string Amount(string tag, long value)
    {
        try { return Charges.FormatAmount(tag, value); }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException) { return $"{value} {tag} base units"; }
    }

    internal JournalTaxDisplay? Display(string id)
    {
        var charge = Charges.Read(id);
        if (charge?.Terms.Origin.Service != "billing") return null;
        var value = charge.Currencies.Values.Single();
        string? status = charge.Forgiveness != null ? "Forgiven"
            : charge.TreasuryResolutionReason != null ? "Settled, transferred to server treasury"
            : value.PendingHeldRefunds > 0 ? "Settled, refund awaiting claim"
            : value.RefundedFromHeld > 0 ? "Settled, payment refunded"
            : value.AvailableHeld > 0 ? "Funded, awaiting delivery"
            : value.Delivered > 0 ? "Paid" : Charges.InventoryPending(id) ? "Carried payment awaiting recovery" : null;
        return status == null ? null : new(value.Assessed, status);
    }

    internal JournalTaxCommandQuote Preview(Caller caller, ParcelTaxCollectionBill bill, string? source, DateTimeOffset utc)
    {
        if (source == null)
        {
            var quote = Inventory.Preview(caller, bill.CycleId, utc);
            return new(quote.Id, bill.CycleId, null, null,
                $"carried currency | Deduct: {Amount(bill.Currency, quote.Deducted)} | Change: {Amount(bill.Currency, quote.Change)}");
        }
        var ledger = Ledger(caller, source);
        string token = PreviewConfirmation.NewToken();
        string basis = Charges.PreviewLedger(caller, bill.CycleId, token, ledger.Id, utc);
        string kind = ledger.Owner.Kind.ToString().ToLowerInvariant();
        string owner = ledger.Owner.Kind == PartyKind.Faction ? parcels.OwnerDescription(kind, ledger.Owner.Id)
            : PlayerDisplayName.OwnerLabel(api, kind, ledger.Owner.Id);
        return new(token, bill.CycleId, ledger.Id, basis, $"ledger {owner} (ID={ledger.Id})");
    }

    internal FactionOperationResult Confirm(Caller caller, JournalTaxCommandQuote quote, DateTimeOffset utc)
    {
        var posted = quote.Ledger == null ? Inventory.Confirm(caller, quote.Token, utc)
            : Charges.CollectFromLedger(caller, quote.Bill, quote.Token, quote.Ledger, quote.Basis!, utc);
        var value = posted.Currencies.Values.Single();
        if (value.Collected == 0)
            return FactionOperationResult.Error("Payment could not be collected. Check the funding source and request a new preview.");
        if (value.AvailableHeld > 0 && quote.Ledger != null)
        {
            try
            {
                posted = Charges.Deliver(quote.Bill, JournalInventoryPayments.IdFor(quote.Token, "billing-command-deliver"), utc);
                value = posted.Currencies.Values.Single();
            }
            catch (Exception error) when (error is InvalidOperationException or System.IO.InvalidDataException) { }
        }
        return FactionOperationResult.Success(value.AvailableHeld > 0
            ? "Tax payment funded and held for delivery." : "Tax payment credited to the creditor ledger.");
    }

    internal FactionOperationResult LedgerCommand(Caller caller, string[] args)
    {
        try
        {
            if (args is ["billing", var action]) return Billing(caller, action);
            if (args.FirstOrDefault() == "taxresolve") return Resolve(caller, args[1..], DateTimeOffset.UtcNow);
            if (args.FirstOrDefault() == "taxrefund") return Refund(caller, args[1..], DateTimeOffset.UtcNow);
            string usage = LedgerHelp(caller);
            return args is [] or ["help"] ? FactionOperationResult.Success(usage) : FactionOperationResult.Error(usage);
        }
        catch (Exception error) { return Failed(error); }
    }

    internal static string LedgerHelp(Caller caller)
        => "Use /ledger billing status|pause|resume or /ledger taxrefund [billIdOrAlias]."
            + (caller.HasPrivilege(Privilege.controlserver)
                ? " Held payments: /ledger taxresolve list|info|confirm, or <billIdOrAlias> treasury|refund <reason>." : "");

    internal FactionOperationResult Upkeep(Caller caller, string reference, string[] args)
    {
        try
        {
            var faction = FindFaction(reference);
            if (args is not ["upkeep", ..]) throw new InvalidOperationException("Use /faction soi <faction> upkeep info or upkeep pay <billIdOrAlias> [ledger <source>].");
            if (args is ["upkeep"] or ["upkeep", "info"])
            {
                FactionAuthorization.RequirePermission(faction, caller, FactionPermission.LedgerView, changing: false);
                var rows = factions.OutstandingUpkeep(faction.Id).Select(b => $"{b.Id} | {b.Name} | {Amount(b.Currency, b.Amount)} | Due day {b.DueDay} | Alias: {BillReference.Alias(b.Id)}").ToArray();
                return FactionOperationResult.Success("Unpaid SoI upkeep\n" + (rows.Length > 0 ? string.Join("\n", rows) : "None."));
            }
            FactionAuthorization.RequirePermission(faction, caller, FactionPermission.LedgerPay);
            string actor = EconomyService.Actor(caller);
            var now = DateTimeOffset.UtcNow;
            upkeepQuotes.Prune(now);
            if (args is ["upkeep", "confirm", _] or ["upkeep", "confirm", _, _])
            {
                if (!upkeepQuotes.TryGetValue(actor, out var quote) || quote.Bill.FactionId != faction.Id)
                    throw new InvalidOperationException("Upkeep payment preview is missing or expired. Request a new preview.");
                if (!quote.Confirmation.Matches(args[1..]))
                    throw new InvalidOperationException("The bill and quote code or full token must match your current upkeep payment preview.");
                upkeepQuotes.Remove(actor);
                factions.RequireQuotedUpkeep(quote.Bill);
                return Confirm(caller, quote.Payment, now);
            }
            if (args is not ["upkeep", "pay", _, ..] || args.Length is not (3 or 5) || args.Length == 5 && args[3] != "ledger")
                throw new InvalidOperationException("Use /faction soi <faction> upkeep pay <billIdOrAlias> [ledger <source>], then follow the printed confirmation.");
            string billId = BillReference.Resolve(args[2], factions, parcels);
            var fee = factions.OutstandingUpkeep(faction.Id).SingleOrDefault(b => b.Id == billId)
                ?? throw new InvalidOperationException("Choose an unpaid upkeep bill for this faction.");
            var payment = Preview(caller, EconomyService.UpkeepBill(fee), args.Length == 5 ? args[4] : "faction:" + faction.Id, now);
            var confirmation = new BillPaymentConfirmation(parcels, fee.Id, payment.Token);
            upkeepQuotes[actor] = new(fee, payment, confirmation, now.AddSeconds(60));
            return FactionOperationResult.Success($"Pay SoI upkeep for '{fee.Name}' | Faction: {faction.Name} | Bill: {BillReference.Alias(fee.Id)}\n"
                + $"Amount: {Amount(fee.Currency, fee.Amount)} | Source: {payment.Source}"
                + confirmation.Prompt($"/faction soi {FactionCommandArguments.Quote(faction.Name)} upkeep"));
        }
        catch (Exception error) { return Failed(error); }
    }

    private FactionOperationResult Billing(Caller caller, string action)
    {
        if (action == "status")
            return FactionOperationResult.Success(Calendar.PendingBilling is { } run ? TransactionService.BillingMessage(run)
                : Calendar.PendingCutoff is { } cutoff ? $"Billing day {cutoff.Day}: preparing the next batch" + (cutoff.Paused ? " (administrator paused)." : ".")
                : "No billing batch is pending.");
        RequireAdministrator(caller);
        if (action is not ("pause" or "resume")) throw new InvalidOperationException("Use /ledger billing status|pause|resume.");
        if (Calendar.PendingBilling == null && Calendar.PendingCutoff == null) return FactionOperationResult.Success("No billing batch is pending.");
        Calendar.SetPaused(action == "pause");
        return FactionOperationResult.Success(action == "pause" ? "Billing paused." : "Billing resumed.");
    }

    private FactionOperationResult Resolve(Caller caller, string[] args, DateTimeOffset utc)
    {
        RequireAdministrator(caller);
        if (args is ["confirm", _] or ["confirm", _, _, _])
        {
            var receipt = Resolution.Confirm(caller, args.Length == 2 ? args[1] : Resolution.ConfirmCode(caller, args, utc), utc);
            var result = runtime.Read().Transaction(receipt.TransactionId)!;
            return FactionOperationResult.Success(result.Terms.Kind != JournalTransactionKind.Refund ? "Held tax payment transferred to the server treasury."
                : result.FinalizedUtc != null ? "Held tax payment returned to the original funding ledger."
                : "Tax refund approved for the original payer to claim.");
        }
        var charges = runtime.Read().RecurringCharges;
        var held = charges.Where(t => t.Currencies.Values.Any(p => p.AvailableHeld > 0));
        if (args is ["list"])
        {
            var rows = held.OrderBy(t => t.LastSequence).ThenBy(t => t.Id, StringComparer.Ordinal).Take(20).Select(DescribeHeld).ToArray();
            return FactionOperationResult.Success(rows.Length == 0 ? "No held tax payments." : "Held tax payments (up to 20)\n" + string.Join("\n", rows));
        }
        if (args is ["info", var reference])
        {
            string id = BillReference.Resolve(reference, factions, parcels, charges.Select(t => t.Id));
            return FactionOperationResult.Success(DescribeHeld(held.SingleOrDefault(t => t.Id == id) ?? throw new InvalidOperationException("Unknown held payment.")));
        }
        if (args is not [var billReference, var action, var reason] || action is not ("treasury" or "refund"))
            throw new InvalidOperationException("Use /ledger taxresolve list, info <billIdOrAlias>, or <billIdOrAlias> treasury|refund <reason>.");
        string bill = BillReference.Resolve(billReference, factions, parcels, charges.Select(t => t.Id));
        var quote = Resolution.Preview(caller, bill, action == "treasury" ? TaxPaymentDisposition.Treasury : TaxPaymentDisposition.Refund, reason, utc);
        var charge = Charges.Read(bill)!;
        string destination = action == "treasury" ? "server treasury"
            : charge.FundingSource is { Kind: EndpointKind.Ledger } ledger ? $"original ledger {ledger.Id}"
            : $"original payer {charge.FundingSource!.Id}, who can claim the refund with /ledger taxrefund {BillReference.Alias(bill)}";
        return FactionOperationResult.Success(DescribeHeld(charge) + $"\nDisposition: {destination}\nReason: {reason}\nThe bill stays settled."
            + PreviewConfirmation.Prompt("/ledger taxresolve confirm ", quote.Id, $"{BillReference.Alias(bill)} {action}"));
    }

    private FactionOperationResult Refund(Caller caller, string[] args, DateTimeOffset utc)
    {
        var uid = caller.Player?.PlayerUID ?? throw new InvalidOperationException("Tax refunds require the original player's inventory.");
        var read = runtime.Read();
        var pending = read.RecurringRefunds.Where(t => t.Terms.Payee == new Party(PartyKind.Player, uid) && t.FinalizedUtc == null
            && read.Transaction(t.Terms.OriginalTransactionId!)?.FundingSource == new Endpoint(EndpointKind.Inventory, uid));
        if (args.Length == 0)
        {
            var rows = pending.OrderBy(t => t.LastSequence).Select(t => $"{t.Terms.OriginalTransactionId} | {t.Terms.Amounts.Select(p => Amount(p.Key, p.Value)).Single()} | Alias: {BillReference.Alias(t.Terms.OriginalTransactionId!)}").ToArray();
            return FactionOperationResult.Success(rows.Length == 0 ? "No pending inventory tax refunds." : "Pending inventory tax refunds\n" + string.Join("\n", rows));
        }
        if (args.Length != 1) throw new InvalidOperationException("Use /ledger taxrefund [billIdOrAlias].");
        string bill = BillReference.Resolve(args[0], factions, parcels, read.RecurringCharges.Select(t => t.Id));
        var refund = pending.SingleOrDefault(t => t.Terms.OriginalTransactionId == bill)
            ?? throw new InvalidOperationException("No pending inventory tax refund with that ID belongs to you.");
        var result = Inventory.ClaimRefund(caller, refund.Id, utc);
        return result.FinalizedUtc == null ? FactionOperationResult.RecoveryRequired("Tax refund is awaiting inventory recovery.")
            : FactionOperationResult.Success("Tax refund added to your inventory.");
    }

    private string DescribeHeld(TransactionSummary charge)
        => $"Bill {charge.Id} | {charge.Currencies.Select(p => Amount(p.Key, p.Value.AvailableHeld)).Single()} | Creditor {charge.Terms.Payee.Id} | Alias: {BillReference.Alias(charge.Id)}";

    private LedgerDefinition Ledger(Caller caller, string reference)
    {
        var read = runtime.Read();
        if (read.Ledger(reference) is { } byId) return byId;
        Party owner = JournalLedgerReference.Owner(api, caller, factions.ReadEconomy().FactionSnapshot, reference);
        return read.Ledger(owner) ?? throw new InvalidOperationException("The selected funding ledger does not exist.");
    }

    private FactionRecord FindFaction(string reference) => factions.GetFactions().FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException("Unknown faction.");
    private static void RequireAdministrator(Caller caller)
    { if (!caller.HasPrivilege(Privilege.controlserver)) throw new UnauthorizedAccessException("Administrator privilege required."); }
    private static FactionOperationResult Failed(Exception error) => RecoveryRequiredException.Contains(error)
        ? FactionOperationResult.RecoveryRequired(error.Message) : FactionOperationResult.Error(error.Message);
}
