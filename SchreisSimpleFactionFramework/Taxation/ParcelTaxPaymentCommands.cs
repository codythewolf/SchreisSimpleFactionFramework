using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed class ParcelTaxPaymentCommands
{
    private sealed record Quote(string ParcelId, int OwnershipEvents, ParcelTaxCollectionBill Bill, string? LedgerId,
        string? Catalogue, long? CarriedValue, DateTimeOffset Expires, string Token, EconomyJournal.JournalTaxCommandQuote? Journal = null);

    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly FactionService factions;
    private readonly EconomyService? economy;
    private readonly CurrencyService? currency;
    private readonly EconomyJournal.JournalTaxCommands? journal;
    private readonly PreviewStore<Quote> quotes = new(q => q.Expires, q => q.Token);

    internal ParcelTaxPaymentCommands(ICoreServerAPI api, ParcelService parcels, FactionService factions, EconomyService economy, CurrencyService currency)
    {
        this.api = api;
        this.parcels = parcels;
        this.factions = factions;
        this.economy = economy;
        this.currency = currency;
    }

    internal ParcelTaxPaymentCommands(ICoreServerAPI api, ParcelService parcels, FactionService factions, EconomyJournal.JournalTaxCommands journal)
    {
        this.api = api; this.parcels = parcels; this.factions = factions; this.journal = journal;
    }

    private void Authorize(Caller caller, ParcelRecord parcel, FactionPermission permission)
    {
        if (parcel.OwnerKind == "faction" && factions.ParcelOwnerRecord(parcel.OwnerId) is { } faction)
        {
            FactionAuthorization.RequirePermission(faction, caller, permission, changing: permission == FactionPermission.PayParcelTaxes);
            return;
        }
        if (caller.HasPrivilege(Privilege.controlserver)) return;
        string? uid = caller.Player?.PlayerUID;
        if (uid != null && parcel.OwnerKind == "player" && parcel.OwnerId == uid) return;
        throw new InvalidOperationException("You do not have permission for this parcel tax operation.");
    }

    private string Amount(string tag, long amount)
    {
        try { return journal == null ? currency!.FormatAmount(tag, amount) : journal.Amount(tag, amount); }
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
            var payments = journal == null ? factions.TaxPaymentsSnapshot().ToDictionary(p => p.CycleId) : null;
            var lines = parcels.TaxBills(parcel.Id).Select(entry =>
            {
                var (cycle, bill) = entry;
                long balance = taxes.OutstandingAmount(bill);
                var payment = payments?.GetValueOrDefault(cycle.Id);
                var recorded = journal?.Display(cycle.Id);
                string status = recorded?.Status ?? TaxStatus(payment, taxes.Forgiveness.ContainsKey(cycle.Id)
                    || taxes.DissolvedBills?.GetValueOrDefault(cycle.Id) == TaxReceivableDisposition.Forgive
                    ? "Forgiven" : balance == 0 ? "Cleared" : "Unpaid");
                long displayed = recorded?.Amount ?? payment?.Amount ?? (balance == 0 ? bill.Amount : balance);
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

    internal FactionOperationResult InspectMembership(Caller caller, string[] args)
    {
        try
        {
            string uid = caller.Player?.PlayerUID ?? throw new InvalidOperationException("Membership tax inspection requires a player.");
            if (args.Length > 1) throw new InvalidOperationException("Use /faction membertaxbills [faction].");
            string? filter = null;
            if (args.Length == 1)
                filter = factions.GetFactions().FirstOrDefault(f => f.Id == args[0] || f.Name.Equals(args[0], StringComparison.OrdinalIgnoreCase))?.Id
                    ?? (ParcelTaxData.IsId(args[0]) ? args[0] : throw new InvalidOperationException("Unknown faction."));
            var payments = journal == null ? factions.TaxPaymentsSnapshot().Where(p => p.Membership).ToDictionary(p => p.CycleId) : null;
            var bills = factions.MembershipTaxSnapshot().Cycles.Where(c => c.PlayerUid == uid && c.IssuanceOrder != null
                && (filter == null || c.FactionId == filter)).OrderByDescending(c => c.IssuanceOrder);
            var lines = bills.Select(cycle =>
            {
                var payment = payments?.GetValueOrDefault(cycle.Id);
                var status = journal?.Display(cycle.Id)?.Status ?? TaxStatus(payment, cycle.Clearance == null ? "Unpaid" : "Cleared: " + cycle.Clearance.Reason);
                return $"{cycle.Id} | {status}"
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
            quotes.Prune(now);
            if (args is ["confirm", var token])
            {
                if (!quotes.TryMatch(player.PlayerUID, token, player.PlayerUID, now, out var quote) || quote.Bill.Membership != membership)
                    throw new InvalidOperationException("Tax payment preview is missing or expired.");
                quotes.Remove(player.PlayerUID);
                void Revalidate()
                {
                    var (_, ownershipEvents, bill) = ReadPayment(caller, quote.ParcelId, quote.Bill.CycleId, membership);
                    if (ownershipEvents != quote.OwnershipEvents || bill != quote.Bill || currency?.Fingerprint != quote.Catalogue)
                        throw new InvalidOperationException("Tax bill, payer or currency changed. Request a new preview.");
                }

                if (quote.Journal != null)
                {
                    Revalidate();
                    return journal!.Confirm(caller, quote.Journal, now);
                }
                if (quote.LedgerId != null) return economy!.PayTaxFromLedger(caller, quote.LedgerId, quote.Bill, Revalidate);
                Revalidate();
                economy!.RequireTaxPaymentAvailable(quote.Bill.CycleId);
                var inventory = new CurrencyInventoryPlan(api.World);
                var cost = new CurrencyCost { CurrencyId = quote.Bill.Currency, BaseUnits = quote.Bill.Amount };
                if (currency!.Prepare(inventory, player, cost).Paid != quote.CarriedValue)
                    throw new InvalidOperationException("Carried payment or change differs from the preview. Request a new preview.");
                return currency.Journal.Execute(token, "economy", quote.Bill.CycleId, player, null, cost, inventory, () =>
                {
                    Revalidate();
                    return economy.PayTaxFromInventory(quote.Bill, player.PlayerUID, token);
                }, referenceId: quote.Bill.CycleId, evidenceOnly: true);
            }

            var options = ParcelPaymentService.Options(args);
            string command = membership ? "/faction membertaxpay" : "/parcel taxpay";
            if (options.Arguments.Length != (membership ? 1 : 2) || !ParcelTaxData.IsId(options.Arguments[^1]))
                throw new InvalidOperationException($"Use {command} {(membership ? "" : "<parcel> ")}<billId> [inventory | ledger <ledger>], then {command} confirm <token>.");
            string billId = options.Arguments[^1];
            var (subject, events, payable) = ReadPayment(caller, options.Arguments[0], billId, membership);
            string? ledgerId = null;
            long? carriedValue = null;
            string source;
            EconomyJournal.JournalTaxCommandQuote? journalQuote = null;
            if (journal != null)
            {
                journalQuote = journal.Preview(caller, payable, options.Source, now);
                source = journalQuote.Source;
            }
            else if (options.Source != null)
            {
                economy!.RequireTaxPaymentAvailable(billId);
                var ledger = economy.Resolve(caller, options.Source, EconomyRight.Pay);
                if ((ledger.Currencies.SingleOrDefault(h => h.Tag == payable.Currency)?.Value ?? 0) < payable.Amount)
                    throw new InvalidOperationException("The selected ledger cannot cover this bill in full.");
                currency!.Resolve(payable.Currency);
                ledgerId = ledger.Id;
                source = $"ledger {ledger.OwnerKind}:{ledger.OwnerId} (ID={ledger.Id})";
            }
            else
            {
                economy!.RequireTaxPaymentAvailable(billId);
                var cost = new CurrencyCost { CurrencyId = payable.Currency, BaseUnits = payable.Amount };
                var selection = currency!.Prepare(new CurrencyInventoryPlan(api.World), player, cost);
                carriedValue = selection.Paid;
                source = $"carried currency | Deduct: {Amount(payable.Currency, selection.Paid)} | Change: {Amount(payable.Currency, selection.Change)}";
            }
            string confirmation = journalQuote?.Token ?? PreviewConfirmation.NewToken();
            quotes[player.PlayerUID] = new(subject, events, payable, ledgerId, currency?.Fingerprint, carriedValue, now.AddSeconds(60), confirmation, journalQuote);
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
