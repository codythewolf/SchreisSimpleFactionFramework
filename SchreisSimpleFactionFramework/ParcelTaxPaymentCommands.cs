using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed class ParcelTaxPaymentCommands
{
    private sealed record Quote(string ParcelId, int OwnershipEvents, ParcelTaxCollectionBill Bill, string? LedgerId,
        string Catalogue, long? CarriedValue, DateTimeOffset Expires, string Token);

    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly FactionService factions;
    private readonly EconomyService economy;
    private readonly CurrencyService currency;
    private readonly Dictionary<string, Quote> quotes = new();

    internal ParcelTaxPaymentCommands(ICoreServerAPI api, ParcelService parcels, FactionService factions, EconomyService economy, CurrencyService currency)
    {
        this.api = api;
        this.parcels = parcels;
        this.factions = factions;
        this.economy = economy;
        this.currency = currency;
    }

    internal void Register()
    {
        var root = api.ChatCommands.First(c => c.Key == "parcel").Value;
        root.BeginSubCommand("taxbills").WithDescription("View a parcel's issued tax bills and their payment status.")
            .WithArgs(new FactionQuotedOptionsParser("parcel"))
            .HandleWith(args => Text(Inspect(args.Caller, (string[])args[0]))).EndSubCommand();
        root.BeginSubCommand("taxpay").WithDescription("Preview and confirm full payment of a selected parcel tax bill.")
            .WithArgs(new FactionQuotedOptionsParser("parcel and bill, or confirmation"))
            .HandleWith(args => Text(Pay(args.Caller, (string[])args[0]))).EndSubCommand();
        var faction = api.ChatCommands.First(c => c.Key == "faction").Value;
        faction.BeginSubCommand("membertaxbills").WithDescription("View your issued membership dues.")
            .WithArgs(new FactionQuotedOptionsParser("optional faction"))
            .HandleWith(args => Text(InspectMembership(args.Caller, (string[])args[0]))).EndSubCommand();
        faction.BeginSubCommand("membertaxpay").WithDescription("Preview and confirm full payment of one of your membership bills.")
            .WithArgs(new FactionQuotedOptionsParser("bill or confirmation"))
            .HandleWith(args => Text(Pay(args.Caller, (string[])args[0], membership: true))).EndSubCommand();
    }

    private static TextCommandResult Text(FactionOperationResult result) => result.Succeeded
        ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));

    private void Authorize(Caller caller, ParcelRecord parcel, FactionPermission permission)
    {
        if (caller.HasPrivilege(Privilege.controlserver)) return;
        string? uid = caller.Player?.PlayerUID;
        if (uid != null && parcel.OwnerKind == "player" && parcel.OwnerId == uid) return;
        if (uid != null && parcel.OwnerKind == "faction" && factions.ParcelOwnerRecord(parcel.OwnerId) is { RemovalPending: false } faction
            && faction.OwnershipTransition == null && FactionRanks.Has(faction, uid, permission)) return;
        throw new InvalidOperationException("You do not have permission for this parcel tax operation.");
    }

    private string Amount(string tag, long amount)
    {
        try { return currency.FormatAmount(tag, amount); }
        catch (InvalidOperationException) { return $"{amount} {tag} base units"; }
    }

    private string Creditor(string id) => id == "server" ? "Server treasury" : factions.ParcelOwnerRecord(id)?.Name ?? id;

    internal FactionOperationResult Inspect(Caller caller, string[] args)
    {
        try
        {
            if (args.Length != 1) throw new InvalidOperationException("Use /parcel taxbills <parcel>.");
            var parcel = parcels.Find(caller, args[0]);
            Authorize(caller, parcel, FactionPermission.ViewParcelTaxBills);
            var taxes = parcels.Snapshot().Taxes;
            var payments = factions.TaxPaymentsSnapshot().ToDictionary(p => p.CycleId);
            var lines = parcels.TaxBills(parcel.Id).Select(entry =>
            {
                var (cycle, bill) = entry;
                long balance = taxes.OutstandingAmount(bill);
                payments.TryGetValue(cycle.Id, out var payment);
                string status = TaxStatus(payment, taxes.Forgiveness.ContainsKey(cycle.Id)
                    || taxes.DissolvedBills?.GetValueOrDefault(cycle.Id) == TaxReceivableDisposition.Forgive
                    ? "Forgiven" : balance == 0 ? "Cleared" : "Unpaid");
                long displayed = payment?.Amount ?? (balance == 0 ? bill.Amount : balance);
                return $"{cycle.Id} | {ParcelTaxData.ChargeLabel(cycle.CreditorId)} | {status} | {Amount(cycle.Terms.Currency, displayed)} | Creditor: {Creditor(taxes.CurrentCreditor(cycle))} | Due: elapsed game day {cycle.DueDay}";
            }).ToArray();
            return FactionOperationResult.Success(lines.Length == 0 ? $"No issued tax bills for '{parcel.Name}'."
                : $"Tax bills for '{parcel.Name}'\n" + string.Join("\n", lines));
        }
        catch (Exception ex) { return Failed(ex); }
    }

    private (ParcelRecord Parcel, ParcelTaxCollectionBill Bill) ReadPayable(Caller caller, string reference, string billId)
    {
        var parcel = parcels.Find(caller, reference);
        Authorize(caller, parcel, FactionPermission.PayParcelTaxes);
        if (!parcels.TaxBills(parcel.Id).Any(entry => entry.Cycle.Id == billId))
            throw new InvalidOperationException("This parcel has no issued bill with that ID.");
        var bill = parcels.CurrentTaxCollectionBill(billId, (long)Math.Floor(api.World.Calendar.TotalDays))
            ?? throw new InvalidOperationException("This bill is not payable. It may already be funded or cleared.");
        return (parcel, bill);
    }

    private FactionOperationResult InspectMembership(Caller caller, string[] args)
    {
        try
        {
            string uid = caller.Player?.PlayerUID ?? throw new InvalidOperationException("Membership tax inspection requires a player.");
            if (args.Length > 1) throw new InvalidOperationException("Use /faction membertaxbills [faction].");
            string? filter = null;
            if (args.Length == 1)
                filter = factions.GetFactions().FirstOrDefault(f => f.Id == args[0] || f.Name.Equals(args[0], StringComparison.OrdinalIgnoreCase))?.Id
                    ?? (ParcelTaxData.IsId(args[0]) ? args[0] : throw new InvalidOperationException("Unknown faction."));
            var payments = factions.TaxPaymentsSnapshot().Where(p => p.Membership).ToDictionary(p => p.CycleId);
            var bills = factions.MembershipTaxSnapshot().Cycles.Where(c => c.PlayerUid == uid && c.IssuanceOrder != null
                && (filter == null || c.FactionId == filter)).OrderByDescending(c => c.IssuanceOrder);
            var lines = bills.Select(cycle =>
            {
                payments.TryGetValue(cycle.Id, out var payment);
                return $"{cycle.Id} | {TaxStatus(payment, cycle.Clearance == null ? "Unpaid" : "Cleared: " + cycle.Clearance.Reason)}"
                    + $" | {Amount(cycle.Currency, cycle.Amount)} | Creditor: {Creditor(cycle.FactionId)} | Due: elapsed game day {cycle.DueDay}";
            }).ToArray();
            return FactionOperationResult.Success(lines.Length == 0 ? "No issued membership tax bills." : "Membership tax bills\n" + string.Join("\n", lines));
        }
        catch (Exception ex) { return Failed(ex); }
    }

    private static string TaxStatus(EconomyTaxPayment? payment, string unpaidStatus) => payment switch
    {
        null => unpaidStatus,
        { Resolution.Disposition: TaxPaymentDisposition.Treasury } => "Settled, transferred to server treasury",
        { RefundPending: true } => "Settled, refund awaiting claim",
        { Resolution: not null } => "Settled, payment refunded",
        { Held: true } => "Funded, awaiting delivery",
        _ => "Paid"
    };

    private (string Subject, int OwnershipEvents, ParcelTaxCollectionBill Bill) ReadPayment(
        Caller caller, string reference, string billId, bool membership)
    {
        if (!membership)
        {
            var (parcel, bill) = ReadPayable(caller, reference, billId);
            return (parcel.Id, parcel.OwnershipHistory.Count, bill);
        }
        var due = factions.CurrentMembershipTaxBill(billId, (long)Math.Floor(api.World.Calendar.TotalDays));
        if (due == null || due.PayerId != caller.Player?.PlayerUID)
            throw new InvalidOperationException("No payable membership bill with this ID belongs to you.");
        return (due.CreditorId, 0, due);
    }

    internal FactionOperationResult Pay(Caller caller, string[] args, bool membership = false)
    {
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Manual tax payment requires a player.");
            var now = DateTimeOffset.UtcNow;
            foreach (var expired in quotes.Where(q => q.Value.Expires <= now).ToArray()) quotes.Remove(expired.Key);
            if (args is ["confirm", var token])
            {
                if (!quotes.TryGetValue(player.PlayerUID, out var quote) || quote.Token != token || quote.Bill.Membership != membership)
                    throw new InvalidOperationException("Tax payment preview is missing or expired.");
                quotes.Remove(player.PlayerUID);
                void Revalidate()
                {
                    var (_, ownershipEvents, bill) = ReadPayment(caller, quote.ParcelId, quote.Bill.CycleId, membership);
                    if (ownershipEvents != quote.OwnershipEvents || bill != quote.Bill || currency.Fingerprint != quote.Catalogue)
                        throw new InvalidOperationException("Tax bill, payer or currency changed. Request a new preview.");
                }

                if (quote.LedgerId != null) return economy.PayTaxFromLedger(caller, quote.LedgerId, quote.Bill, Revalidate);
                Revalidate();
                economy.RequireTaxPaymentAvailable(quote.Bill.CycleId);
                var inventory = new CurrencyInventoryPlan(api.World);
                var cost = new CurrencyCost { CurrencyId = quote.Bill.Currency, BaseUnits = quote.Bill.Amount };
                if (currency.Prepare(inventory, player, cost).Paid != quote.CarriedValue)
                    throw new InvalidOperationException("Carried payment or change differs from the preview. Request a new preview.");
                return currency.Journal.Execute(token, "economy", token, player, null, cost, inventory, () =>
                {
                    Revalidate();
                    return economy.PayTaxFromInventory(quote.Bill, player.PlayerUID, token);
                }, referenceId: quote.Bill.CycleId);
            }

            var options = ParcelPaymentService.Options(args);
            string command = membership ? "/faction membertaxpay" : "/parcel taxpay";
            if (options.Arguments.Length != (membership ? 1 : 2) || !ParcelTaxData.IsId(options.Arguments[^1]))
                throw new InvalidOperationException($"Use {command} {(membership ? "" : "<parcel> ")}<billId> [inventory | ledger <ledger>], then {command} confirm <token>.");
            string billId = options.Arguments[^1];
            var (subject, events, payable) = ReadPayment(caller, options.Arguments[0], billId, membership);
            economy.RequireTaxPaymentAvailable(billId);
            string? ledgerId = null;
            long? carriedValue = null;
            string source;
            if (options.Source != null)
            {
                var ledger = economy.Resolve(caller, options.Source, EconomyRight.Pay);
                if ((ledger.Currencies.SingleOrDefault(h => h.Tag == payable.Currency)?.Value ?? 0) < payable.Amount)
                    throw new InvalidOperationException("The selected ledger cannot cover this bill in full.");
                currency.Resolve(payable.Currency);
                ledgerId = ledger.Id;
                source = $"ledger {ledger.OwnerKind}:{ledger.OwnerId} (ID={ledger.Id})";
            }
            else
            {
                var cost = new CurrencyCost { CurrencyId = payable.Currency, BaseUnits = payable.Amount };
                var selection = currency.Prepare(new CurrencyInventoryPlan(api.World), player, cost);
                carriedValue = selection.Paid;
                source = $"carried currency | Deduct: {Amount(payable.Currency, selection.Paid)} | Change: {Amount(payable.Currency, selection.Change)}";
            }
            string confirmation = Guid.NewGuid().ToString("N");
            quotes[player.PlayerUID] = new(subject, events, payable, ledgerId, currency.Fingerprint, carriedValue, now.AddSeconds(60), confirmation);
            string label = membership ? "Membership tax payment"
                : $"{ParcelTaxData.ChargeLabel(parcels.TaxBills(subject).Single(entry => entry.Cycle.Id == billId).Cycle.CreditorId)} payment for '{parcels.Find(subject).Name}'";
            return FactionOperationResult.Success($"{label} | Bill: {billId}\n"
                + $"Amount: {Amount(payable.Currency, payable.Amount)} | Creditor: {Creditor(payable.CreditorId)}\n"
                + $"Source: {source}\nFunds will be held for delivery if the creditor ledger is unavailable.\nConfirm within 60 seconds.\n{command} confirm {confirmation}");
        }
        catch (Exception ex) { return Failed(ex); }
    }

    private static FactionOperationResult Failed(Exception ex) => RecoveryRequiredException.Contains(ex)
        ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
}
