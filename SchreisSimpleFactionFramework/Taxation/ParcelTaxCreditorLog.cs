using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public enum TaxLogScope { Parcel, Membership, Both }

internal sealed partial class ParcelTaxCreditorLog
{
    private const int PageSize = 8;
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly FactionService factions;
    private readonly System.Func<string, long, string> formatAmount;
    private readonly JournalRuntime? journal;

    internal ParcelTaxCreditorLog(ICoreServerAPI api, ParcelService parcels, FactionService factions, CurrencyService currency)
        : this(api, parcels, factions, currency.FormatAmount) { }

    internal ParcelTaxCreditorLog(ICoreServerAPI api, ParcelService parcels, FactionService factions, JournalRuntime journal)
        : this(api, parcels, factions, journal.Billing!.FormatAmount) => this.journal = journal;

    private ParcelTaxCreditorLog(ICoreServerAPI api, ParcelService parcels, FactionService factions, System.Func<string, long, string> formatAmount)
    {
        this.api = api;
        this.parcels = parcels;
        this.factions = factions;
        this.formatAmount = formatAmount;
    }


    internal FactionOperationResult Handle(Caller caller, string reference, string[] options)
    {
        try
        {
            int page = 1;
            var scope = ParseScope(options.FirstOrDefault());
            if (options.FirstOrDefault() is "parcel" or "membership" or "both") options = options[1..];
            if (options.Length > 2 || options.Length > 0 && options[0] is not ("full" or "incoming")
                || options.Length == 2 && (!int.TryParse(options[1], NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1))
                throw new InvalidOperationException("Use /faction taxlog <faction> [parcel|membership|both] [full|incoming] [page].");
            bool administrator = caller.HasPrivilege(Privilege.controlserver);
            var faction = administrator && reference == ParcelTaxData.MaintenanceCreditor ? null
                : factions.GetFactions().FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase));
            if (faction == null && (!administrator || reference != "server" && !ParcelTaxData.IsId(reference)))
                throw new InvalidOperationException("Unknown faction.");
            if (!administrator && (faction == null || caller.Player == null
                || !FactionRanks.Has(faction, caller.Player.PlayerUID, FactionPermission.ViewParcelTaxReceivables)))
                throw new InvalidOperationException("Your direct faction rank cannot view this tax log.");
            return FactionOperationResult.Success(Read(faction?.Id ?? reference, faction?.Name ?? (reference == "server" ? "Server treasury" : reference),
                options.FirstOrDefault() == "incoming", page, scope));
        }
        catch (Exception ex)
        {
            return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
        }
    }

    internal static TaxLogScope ParseScope(string? scope) => scope switch
    {
        "membership" => TaxLogScope.Membership,
        "both" => TaxLogScope.Both,
        _ => TaxLogScope.Parcel
    };

    internal string Read(string creditorId, string name, bool incomingOnly, int page, TaxLogScope scope = TaxLogScope.Parcel)
    {
        var world = parcels.Snapshot();
        var economy = journal == null ? factions.EconomySnapshot() : null;
        var cycles = world.Taxes.Cycles.Where(c => scope != TaxLogScope.Membership && (c.CreditorId == creditorId
            || creditorId == "server" && world.Taxes.CurrentCreditor(c) == creditorId)).ToDictionary(c => c.Id);
        var memberships = scope == TaxLogScope.Parcel ? new Dictionary<string, MembershipTaxCycle>()
            : factions.MembershipTaxSnapshot().Cycles.Where(c => c.FactionId == creditorId).ToDictionary(c => c.Id);
        var upkeep = creditorId == "server" && scope != TaxLogScope.Membership
            ? factions.InfluenceSnapshot().Influence.Upkeep.Cycles.ToDictionary(c => c.Id) : new Dictionary<string, InfluenceUpkeepCycle>();
        var issued = world.Taxes.Obligations.Select(b => b.CycleId).ToHashSet();
        var names = world.Parcels.ToDictionary(p => p.Id, p => p.Name);
        string ParcelLabel(string parcelId) => names.TryGetValue(parcelId, out var parcelName)
            ? $"'{parcelName}' (ID={parcelId})" : $"parcel ID={parcelId}";

        var entries = new List<(long Order, string Text)>();
        string Reference(string id, bool isBill) => isBill ? $"Alias: {BillReference.Alias(id)} | Bill ID={id}" : $"Cycle ID={id}";
        void Add(ParcelTaxCycle cycle, string text, long? order = null)
            => entries.Add((order ?? cycle.DueDay, $"{(scope == TaxLogScope.Both || creditorId == ParcelTaxData.MaintenanceCreditor ? ParcelTaxData.ChargeLabel(cycle.CreditorId) + " | " : "")}{text} | {ParcelLabel(cycle.ParcelId)} | {Reference(cycle.Id, issued.Contains(cycle.Id))}"));
        void AddMembership(MembershipTaxCycle cycle, string text, long? order = null)
            => entries.Add((order ?? cycle.DueDay, $"Membership | {text} | Member: {parcels.OwnerDescription(new() { OwnerKind = "player", OwnerId = cycle.PlayerUid })} | {Reference(cycle.Id, cycle.IssuanceOrder != null)}"));
        void AddUpkeep(InfluenceUpkeepCycle cycle, string text, long? order = null)
            => entries.Add((order ?? cycle.DueDay, $"SoI upkeep | {text} | {cycle.Name} | Faction ID={cycle.FactionId} | {Reference(cycle.Id, cycle.Issued)}"));
        void AddPayment(string bill, string text, long? order = null)
        {
            if (cycles.TryGetValue(bill, out var cycle)) Add(cycle, text, order);
            else if (memberships.TryGetValue(bill, out var membership)) AddMembership(membership, text, order);
            else if (upkeep.TryGetValue(bill, out var fee)) AddUpkeep(fee, text, order);
            else throw new RecoveryRequiredException("A creditor payment has no matching tax cycle.");
        }

        if (journal != null)
        {
            var bills = cycles.Keys.Concat(memberships.Keys).Concat(upkeep.Keys).ToHashSet(StringComparer.Ordinal);
            foreach (var row in JournalTaxLog.Read(journal, creditorId, bills, incomingOnly, Amount, api))
                AddPayment(row.Bill, row.Text, incomingOnly ? row.ReceivedUtc?.UtcTicks : null);
        }
        else AddLegacyPayments(economy!, creditorId, scope, incomingOnly, AddPayment);

        if (!incomingOnly)
        {
            foreach (var cycle in upkeep.Values.Where(c => c.Issued))
                AddUpkeep(cycle, (cycle.Closure ?? "Bill issued") + $" | {Amount(cycle.Currency, cycle.Amount)} | Due day {cycle.DueDay}");
            var fundedMembership = economy?.TaxPayments.Where(p => p.Membership).Select(p => p.CycleId).ToHashSet();
            var journalRead = journal?.Read();
            foreach (var cycle in memberships.Values)
            {
                if (cycle.IssuanceOrder != null)
                    AddMembership(cycle, $"Bill issued | {Amount(cycle.Currency, cycle.Amount)} | Due day {cycle.DueDay}"
                        + $" | Unpaid balance: {Amount(cycle.Currency, cycle.Clearance != null
                            || (journalRead != null ? journalRead.RecurringChargeFunded(cycle.Id) || journalRead.Transaction(cycle.Id)?.Forgiveness != null
                                : fundedMembership!.Contains(cycle.Id)) ? 0 : cycle.Amount)}");
                if (cycle.Closure is { } ended) AddMembership(cycle, $"Cycle ended | {ended.Reason} | Day {ended.GameDay:0.##}");
                if (cycle.Clearance is { } cleared) AddMembership(cycle, $"Bill cleared | {cleared.Reason} | Actor: {PlayerDisplayName.Actor(api, cleared.Actor)} | Day {cleared.GameDay:0.##}");
            }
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
            foreach (var retry in economy?.TaxRetries.Where(r => r.CreditorId == creditorId) ?? [])
                if (cycles.TryGetValue(retry.CycleId, out var cycle))
                    Add(cycle, $"{Retry(retry.Outcome)} | {retry.Attempts} attempt(s) | First day {retry.FirstDay} | Latest day {retry.LastDay}");
                else if (memberships.TryGetValue(retry.CycleId, out var memberCycle))
                    AddMembership(memberCycle, $"{Retry(retry.Outcome)} | {retry.Attempts} attempt(s) | First day {retry.FirstDay} | Latest day {retry.LastDay}");
                else if (upkeep.TryGetValue(retry.CycleId, out var maintenance))
                    AddUpkeep(maintenance, $"{Retry(retry.Outcome)} | {retry.Attempts} attempt(s) | Latest day {retry.LastDay}");
            foreach (var (billId, forgiveness) in world.Taxes.Forgiveness)
                if (cycles.TryGetValue(billId, out var cycle))
                    Add(cycle, $"Bill forgiven | {Amount(cycle.Terms.Currency, forgiveness.Amount)} | Day {forgiveness.GameDay:0.##}"
                        + $" | Actor: {PlayerDisplayName.Actor(api, forgiveness.Actor)} | Reason: {forgiveness.Reason} | Forgiveness ID={forgiveness.Id}");
            foreach (var resolution in journalRead?.TaxReceivableResolutions ?? economy?.TaxReceivableResolutions.Values.AsEnumerable() ?? [])
                foreach (var bill in resolution.Bills)
                    if (cycles.TryGetValue(bill.CycleId, out var cycle))
                        Add(cycle, $"Creditor dissolved | {(resolution.Disposition == TaxReceivableDisposition.Forgive ? "Bill forgiven" : "Bill reassigned to server treasury")}"
                            + $" | {Amount(bill.Currency, bill.Amount)} | Day {resolution.GameDay:0.##} | Actor: {PlayerDisplayName.Actor(api, resolution.Actor)}");
            foreach (var skipped in world.Authority.Events.Where(e => scope != TaxLogScope.Membership && e.Action == "tax-opening-skipped" && e.ReferenceId != null))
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

    private void AddLegacyPayments(EconomyWorldData economy, string creditorId, TaxLogScope scope, bool incomingOnly, Action<string, string, long?> add)
    {
        var transactions = economy.TransactionEvidence.ToDictionary(tx => tx.Id);
        foreach (var payment in economy.TaxPayments.Where(p => p.CreditorId == creditorId
            && (p.Membership ? scope != TaxLogScope.Parcel : scope != TaxLogScope.Membership)))
        {
            var funding = transactions[payment.FundingId];
            string amount = Amount(payment.Currency, payment.Amount);
            if (!incomingOnly && (funding.Tax?.WasHeld ?? payment.FundingId != payment.DeliveryTransactionId))
                add(payment.CycleId, $"Funds held for delivery | {amount} | {Timestamp(funding.Utc)} | Funding ID={funding.Id}", null);
            if (!incomingOnly && payment.Resolution is { } resolution)
            {
                var audit = transactions[resolution.TransactionId];
                string outcome = resolution.Disposition == TaxPaymentDisposition.Treasury ? "Transferred to server treasury"
                    : payment.RefundPending ? "Refund approved, awaiting claim" : "Returned to original funding source";
                add(payment.CycleId, $"{outcome} | {amount} | {Timestamp(audit.Utc)} | Resolution ID={audit.Id}", null);
                if (resolution.RefundTransactionId is string refundId)
                    add(payment.CycleId, $"Inventory refund claimed | {amount} | {Timestamp(transactions[refundId].Utc)} | Transaction ID={refundId}", null);
            }
            if (payment.DeliveryTransactionId is { } deliveryId)
            {
                var delivery = transactions[deliveryId];
                string receivedUtc = delivery.Tax?.DeliveredUtc ?? delivery.Utc;
                add(payment.CycleId, $"Payment received | {amount} | {Timestamp(receivedUtc)} | Transaction ID={delivery.Id}",
                    incomingOnly ? DateTimeOffset.Parse(receivedUtc, CultureInfo.InvariantCulture).UtcTicks : null);
            }
        }
    }

    private string Amount(string tag, long value)
    {
        try { return formatAmount(tag, value); }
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
