using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed partial class ParcelTaxCreditorLog
{
    private const int PageSize = 8;
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly FactionService factions;
    private readonly CurrencyService currency;

    internal ParcelTaxCreditorLog(ICoreServerAPI api, ParcelService parcels, FactionService factions, CurrencyService currency)
    {
        this.api = api;
        this.parcels = parcels;
        this.factions = factions;
        this.currency = currency;
    }

    internal void Register(EconomyService economy)
    {
        var root = api.ChatCommands.First(c => c.Key == "faction").Value;
        root.BeginSubCommand("taxlog")
            .WithDescription("Read a faction's parcel tax receivables and incoming payments.")
            .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("scope and page"))
            .HandleWith(args =>
            {
                var result = Handle(args.Caller, (string)args[0], (string[])args[1]);
                string message = NativeChatText.Escape(result.Message);
                return result.Succeeded ? TextCommandResult.Success(message) : TextCommandResult.Error(message);
            }).EndSubCommand();
        root.BeginSubCommand("taxforgive").WithDescription("Preview and confirm forgiveness of an unpaid parcel tax bill.")
            .WithArgs(new FactionQuotedOptionsParser("bill and reason, or confirmation"))
            .HandleWith(args =>
            {
                var result = Forgive(args.Caller, (string[])args[0], economy);
                string message = NativeChatText.Escape(result.Message);
                return result.Succeeded ? TextCommandResult.Success(message) : TextCommandResult.Error(message);
            }).EndSubCommand();
    }

    internal FactionOperationResult Handle(Caller caller, string reference, string[] options)
    {
        try
        {
            int page = 1;
            if (options.Length > 2 || options.Length > 0 && options[0] is not ("full" or "incoming")
                || options.Length == 2 && (!int.TryParse(options[1], NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1))
                throw new InvalidOperationException("Use /faction taxlog <faction> [full|incoming] [page].");
            bool administrator = caller.HasPrivilege(Privilege.controlserver);
            var faction = factions.GetFactions().FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase));
            if (faction == null && (!administrator || reference != "server" && !ParcelTaxData.IsId(reference)))
                throw new InvalidOperationException("Unknown faction.");
            if (!administrator && (faction == null || caller.Player == null
                || !FactionRanks.Has(faction, caller.Player.PlayerUID, FactionPermission.ViewParcelTaxReceivables)))
                throw new InvalidOperationException("Your direct faction rank cannot view this tax log.");
            return FactionOperationResult.Success(Read(faction?.Id ?? reference, faction?.Name ?? (reference == "server" ? "Server treasury" : reference),
                options.FirstOrDefault() == "incoming", page));
        }
        catch (Exception ex)
        {
            return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
        }
    }

    internal string Read(string creditorId, string name, bool incomingOnly, int page)
    {
        var world = parcels.Snapshot();
        var economy = factions.EconomySnapshot();
        var cycles = world.Taxes.Cycles.Where(c => c.CreditorId == creditorId
            || creditorId == "server" && world.Taxes.CurrentCreditor(c) == creditorId).ToDictionary(c => c.Id);
        var issued = world.Taxes.Obligations.Select(b => b.CycleId).ToHashSet();
        var names = world.Parcels.ToDictionary(p => p.Id, p => p.Name);
        var transactions = economy.Transactions.Select((tx, index) => (tx, index)).ToDictionary(e => e.tx.Id);
        string ParcelLabel(string parcelId) => names.TryGetValue(parcelId, out var parcelName)
            ? $"'{parcelName}' (ID={parcelId})" : $"parcel ID={parcelId}";

        var entries = new List<(long Order, string Text)>();
        void Add(ParcelTaxCycle cycle, string text, long? order = null)
            => entries.Add((order ?? cycle.DueDay, $"{text} | {ParcelLabel(cycle.ParcelId)} | {(issued.Contains(cycle.Id) ? "Bill" : "Cycle")} ID={cycle.Id}"));

        foreach (var payment in economy.TaxPayments.Where(p => p.CreditorId == creditorId))
        {
            if (!cycles.TryGetValue(payment.CycleId, out var cycle))
                throw new RecoveryRequiredException("A creditor payment has no matching parcel tax cycle.");
            var funding = transactions[payment.FundingId].tx;
            string amount = Amount(payment.Currency, payment.Amount);
            if (!incomingOnly && payment.FundingId != payment.DeliveryTransactionId)
                Add(cycle, $"Funds held for delivery | {amount} | {Timestamp(funding.Utc)} | Funding ID={funding.Id}");
            if (!incomingOnly && payment.Resolution is { } resolution)
            {
                var audit = transactions[resolution.TransactionId].tx;
                string outcome = resolution.Disposition == TaxPaymentDisposition.Treasury ? "Transferred to server treasury"
                    : payment.RefundPending ? "Refund approved, awaiting claim" : "Returned to original funding source";
                Add(cycle, $"{outcome} | {amount} | {Timestamp(audit.Utc)} | Resolution ID={audit.Id}");
                if (resolution.RefundTransactionId is string refundId)
                    Add(cycle, $"Inventory refund claimed | {amount} | {Timestamp(transactions[refundId].tx.Utc)} | Transaction ID={refundId}");
            }
            if (payment.DeliveryTransactionId != null)
            {
                var delivery = transactions[payment.DeliveryTransactionId!];
                Add(cycle, $"Payment received | {amount} | {Timestamp(delivery.tx.Utc)} | Transaction ID={delivery.tx.Id}",
                    incomingOnly ? delivery.index : null);
            }
        }

        if (!incomingOnly)
        {
            foreach (var bill in world.Taxes.Obligations)
                if (cycles.TryGetValue(bill.CycleId, out var cycle))
                {
                    string payer = bill.OwnerAtIssue is { } owner
                        ? $" | Payer at issuance: {parcels.OwnerDescription(new() { OwnerKind = owner.Kind, OwnerId = owner.Id })}" : "";
                    long outstanding = world.Taxes.OutstandingAmount(bill);
                    Add(cycle, $"Bill issued | {Amount(cycle.Terms.Currency, bill.Amount)} | Due day {cycle.DueDay}"
                        + $" | Unpaid balance: {Amount(cycle.Terms.Currency, outstanding)}" + payer);
                }
            foreach (string id in world.Taxes.ZeroChargeCycles)
                if (cycles.TryGetValue(id, out var cycle)) Add(cycle, $"Cycle completed with no charge | Due day {cycle.DueDay}");
            foreach (var closure in world.Taxes.ClosedCycles)
                if (cycles.TryGetValue(closure.CycleId, out var cycle))
                    Add(cycle, $"Cycle ended | {Closure(closure.Reason)} | Day {closure.RecordedDay:0.##}");
            foreach (var release in world.Taxes.Releases)
                foreach (var change in release.Adjustments)
                    if (cycles.TryGetValue(change.CycleId, out var cycle))
                        Add(cycle, (change.RemainingFootprint == null ? "Waived on release" : "Adjusted on release")
                            + $" | {Amount(cycle.Terms.Currency, change.Before)} to {Amount(cycle.Terms.Currency, change.After)} | Day {release.GameDay:0.##}");
            foreach (var transfer in world.Taxes.Transfers.Where(t => t.RecipientKind == "unowned"))
                foreach (var bill in transfer.Disclosure.Bills)
                    if (cycles.TryGetValue(bill.CycleId, out var cycle))
                        Add(cycle, $"Cleared on administrator unassignment | {Amount(bill.Currency, bill.Amount)} | Day {transfer.GameDay:0.##}");
            foreach (var retry in economy.TaxRetries.Where(r => r.CreditorId == creditorId))
                if (cycles.TryGetValue(retry.CycleId, out var cycle))
                    Add(cycle, $"{Retry(retry.Outcome)} | {retry.Attempts} attempt(s) | First day {retry.FirstDay} | Latest day {retry.LastDay}");
            foreach (var (billId, forgiveness) in world.Taxes.Forgiveness)
                if (cycles.TryGetValue(billId, out var cycle))
                    Add(cycle, $"Bill forgiven | {Amount(cycle.Terms.Currency, forgiveness.Amount)} | Day {forgiveness.GameDay:0.##}"
                        + $" | Actor: {forgiveness.Actor} | Reason: {forgiveness.Reason} | Forgiveness ID={forgiveness.Id}");
            foreach (var resolution in economy.TaxReceivableResolutions.Values)
                foreach (var bill in resolution.Bills)
                    if (cycles.TryGetValue(bill.CycleId, out var cycle))
                        Add(cycle, $"Creditor dissolved | {(resolution.Disposition == TaxReceivableDisposition.Forgive ? "Bill forgiven" : "Bill reassigned to server treasury")}"
                            + $" | {Amount(bill.Currency, bill.Amount)} | Day {resolution.GameDay:0.##} | Actor: {resolution.Actor}");
            foreach (var skipped in world.Authority.Events.Where(e => e.Action == "tax-opening-skipped" && e.ReferenceId != null))
            {
                using var detail = JsonDocument.Parse(skipped.Details);
                if (detail.RootElement.GetProperty("FactionId").GetString() == creditorId)
                    entries.Add(((long)skipped.GameDays, $"Cycle opening skipped | {detail.RootElement.GetProperty("Reason").GetString()}"
                        + $" | Day {skipped.GameDays:0.##} | {ParcelLabel(skipped.ReferenceId!)}"));
            }
        }

        int pages = Math.Max(1, (entries.Count + PageSize - 1) / PageSize);
        if (page > pages) throw new InvalidOperationException($"This tax log has {pages} page(s).");
        string header = $"Tax log for '{name}' | {(incomingOnly ? "Incoming payments" : "Full history by billing period")} | Page {page}/{pages}";
        return header + "\n" + (entries.Count == 0 ? "No entries." : string.Join("\n", entries.OrderByDescending(e => e.Order)
            .Skip((page - 1) * PageSize).Take(PageSize).Select(e => e.Text)));
    }

    private string Amount(string tag, long value)
    {
        try { return currency.FormatAmount(tag, value); }
        catch (InvalidOperationException) { return $"{value} {tag} base units"; }
    }

    private static string Timestamp(string utc) => DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture).UtcDateTime.ToString("u", CultureInfo.InvariantCulture);

    private static string Retry(TaxRetryOutcome outcome) => outcome switch
    {
        TaxRetryOutcome.PayerLedgerMissing => "Collection deferred: payer ledger missing",
        TaxRetryOutcome.InsufficientFunds => "Collection deferred: insufficient funds",
        TaxRetryOutcome.PayerLedgerUnavailable => "Collection deferred: payer ledger or currency unavailable",
        TaxRetryOutcome.InventoryRecoveryPending => "Collection deferred: inventory journal needs recovery",
        _ => "Delivery deferred: creditor ledger or currency unavailable"
    };

    private static string Closure(ParcelTaxClosureReason reason) => reason switch
    {
        ParcelTaxClosureReason.LostEligibility => "Parcel lost eligibility",
        ParcelTaxClosureReason.IncompleteHistory => "Incomplete billing history",
        ParcelTaxClosureReason.ForwardJump => "Calendar jumped forward",
        ParcelTaxClosureReason.Rewind => "Calendar rewound",
        ParcelTaxClosureReason.ParcelReleased => "Parcel released",
        ParcelTaxClosureReason.Restructured => "Cycle carried through parcel restructuring",
        ParcelTaxClosureReason.OwnerUnassigned => "Administrator removed ownership",
        _ => "Tax policy disabled"
    };
}
