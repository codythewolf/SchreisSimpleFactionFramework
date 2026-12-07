using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed class JournalHistoryCommands(ICoreServerAPI api, System.Func<string, FactionRecord?> findFaction,
    JournalRuntime runtime, JournalLedgerPolicy policy)
{
    internal FactionOperationResult Ledger(Caller caller, string reference, int page)
    {
        const int pageSize = 20;
        Require(page >= 1, "Use a positive page number.");
        var read = runtime.Read();
        var ledger = JournalLedgerReference.Find(read, api, caller, findFaction, reference);
        if (ledger == null)
        {
            var owner = JournalLedgerReference.Owner(api, caller, findFaction, reference);
            policy.RequireLedgerRight(caller, new LedgerDefinition("", owner, 0, false, false), EconomyRight.View);
            return FactionOperationResult.Success("No ledger history recorded.");
        }
        if (!caller.HasPrivilege(Privilege.controlserver)) policy.RequireLedgerRight(caller, ledger, EconomyRight.View);

        var rows = runtime.ReadAudit(history => history.Select(commit => LedgerRow(commit, ledger.Id)).OfType<string>()
            .Skip(checked((page - 1) * pageSize)).Take(pageSize + 1).ToArray());
        return FactionOperationResult.Success($"Ledger history for {ledger.Id}, page {page}:\n"
            + (rows.Length == 0 ? "No entries on this page." : string.Join("\n", rows.Take(pageSize)))
            + (rows.Length > pageSize ? $"\nMore entries on page {page + 1}." : ""));
    }

    internal FactionOperationResult CurrencyLedger(Caller caller, string[] arguments)
    {
        bool administrator = caller.HasPrivilege(Privilege.controlserver);
        string? uid = caller.Player?.PlayerUID;
        Require(administrator || !string.IsNullOrWhiteSpace(uid), "Ledger inspection requires an identified player or administrator privilege.");
        Require(arguments.Length <= 1, "Use /currency ledger [transactionId].");
        var read = runtime.Read();
        var factions = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool CanViewParty(Party party)
        {
            if (party.Kind == PartyKind.Player) return party.Id == uid;
            if (party.Kind != PartyKind.Faction || uid == null) return false;
            if (!factions.TryGetValue(party.Id, out bool allowed))
            {
                allowed = findFaction(party.Id) is { } faction && FactionRanks.Has(faction, uid, FactionPermission.LedgerView);
                factions.Add(party.Id, allowed);
            }
            return allowed;
        }
        bool Visible(TransactionSummary tx) => administrator || CanViewParty(tx.Terms.Payer) || CanViewParty(tx.Terms.Payee)
            || tx.Terms.Debits?.Any(debit => CanViewParty(debit.Owner)) == true
            || tx.FundingSource is { Kind: EndpointKind.Ledger } source && read.Ledger(source.Id) is { } ledger && CanViewParty(ledger.Owner)
            || uid != null && tx.Terms.Origin.Service is "parcelsale" or "parcelpurchase" or "gameplay-fee" && read.Request(tx.Id)?.Actor == uid;

        if (arguments is [var id] && id != "list")
        {
            if (RecordAlias.IsAlias(RecordAlias.Transaction, id))
                id = RecordAlias.Resolve(RecordAlias.Transaction, id, read.Transactions.Where(t => CurrencyEntry(t) && Visible(t)).Select(t => t.Id));
            var record = read.Transaction(id) ?? read.Transaction(read.Request(id)?.TransactionId ?? "");
            Require(record != null && CurrencyEntry(record) && Visible(record), "Transaction not found or not available to you.");
            return FactionOperationResult.Success(Describe(record!));
        }
        var rows = read.Transactions.Where(tx => CurrencyEntry(tx) && Visible(tx)).OrderByDescending(t => t.LastSequence).Take(30).Select(Describe).ToArray();
        return FactionOperationResult.Success(rows.Length == 0 ? "No ledger entries available." : "Transaction ledger (latest 30):\n" + string.Join("\n", rows));
    }

    private static bool CurrencyEntry(TransactionSummary tx) => tx.Terms.Origin.Service is
        "inventory" or "parcelsale" or "parcelrefund" or "parcelpurchase" or "gameplay-fee" or "billing-refund"
        || tx.Terms.Origin.Service == "billing" && tx.FundingSource != null;

    private string Describe(TransactionSummary tx)
    {
        var terms = tx.Terms;
        bool sale = terms.Origin.Service == "parcelsale";
        string label = sale ? "Parcel sale" : terms.Origin.Service switch
        {
            "parcelpurchase" => "Parcel acquisition", "parcelrefund" => "Parcel refund", "gameplay-fee" => "Gameplay fee",
            "billing" => "Tax payment", "billing-refund" => "Tax refund", _ => terms.Kind.ToString()
        };
        string status = tx.NeedsReview ? "needs review" : tx.Cancelled ? "cancelled"
            : tx.Currencies.Values.Any(p => p.PendingHeldRefunds > 0 || p.PendingRecipientRefunds > 0) ? "refund pending"
            : tx.Currencies.Values.Any(p => p.Refunded > 0) ? "refunded"
            : tx.Currencies.Values.Any(p => p.AvailableHeld > 0) ? "funded, awaiting delivery"
            : tx.FinalizedUtc == null ? "pending" : sale ? "paid" : "settled";
        string amount = terms.Amounts.Count == 0 ? "no currency component" : string.Join(", ", terms.Amounts.Select(p => Amount(p.Key, p.Value)));
        return $"{tx.Id}: {label} | {(sale ? "Payout: " : "Status: ")}{status} | {amount} | "
            + $"{(sale ? "Parcel" : "Reference")}: {terms.Origin.RecordId}"
            + (tx.FinalizedUtc is { } utc ? " | Finalized: " + Time(utc) : "") + RecordAlias.TransactionHint(tx.Id);
    }

    private string? LedgerRow(JournalCommit commit, string ledger)
    {
        var deltas = commit.Events.Select(e => JournalCoordinator.MovementFor(e.Payload)).OfType<MoneyMovement>()
            .SelectMany(m => m.Postings).Where(p => p.Endpoint == new Endpoint(EndpointKind.Ledger, ledger))
            .GroupBy(p => p.Currency).Select(g => (Currency: g.Key, Delta: g.Sum(p => p.Delta))).Where(p => p.Delta != 0).ToArray();
        if (deltas.Length == 0 && !commit.Events.Any(e => AffectsLedger(e.Payload, ledger))) return null;
        var request = commit.Request;
        string values = string.Join(", ", deltas.Select(p => (p.Delta > 0 ? "+" : "-") + Amount(p.Currency, Math.Abs(p.Delta))));
        string label = request.Action switch
        {
            "ledger.register" => "Ledger opened",
            "ledger.freeze" => commit.Events.Any(e => e.Payload is LedgerStatusChanged { Frozen: true }) ? "Ledger frozen" : "Ledger reopened",
            "ledger.payment-attempt" => "Ledger payment",
            "ledger.issue" or "ledger.remove" => "Ledger correction",
            "dissolution.approve" => "Dissolution approved", "dissolution.release" => "Dissolution approval released",
            "dissolution.settings" => "Disposal settings changed", "dissolution.post" => "Faction dissolution",
            _ => commit.Events[0].Kind.ToString()
        };
        string? reason = commit.Events.Select(e => e.Payload).OfType<LedgerStatusChanged>().FirstOrDefault(s => s.LedgerId == ledger)?.Reason;
        reason ??= commit.Events.Select(e => e.Payload).OfType<AdjustmentCommitted>().FirstOrDefault()?.Reason;
        if (reason?.Length > 240) reason = reason[..240] + "...";
        return $"{request.TransactionId} | {Time(commit.Events[0].Utc)} | {label}"
            + (values.Length == 0 ? "" : " | " + values) + (reason == null ? "" : " | " + reason) + $" | Receipt ID={request.Id}" + RecordAlias.TransactionHint(request.TransactionId);
    }

    private static bool AffectsLedger(JournalPayload action, string ledger) => action switch
    {
        LedgerRegistered registered => registered.Ledger.Id == ledger,
        LedgerStatusChanged status => status.LedgerId == ledger,
        DissolutionApproved approval => approval.Ledger == ledger,
        DissolutionApprovalReleased release => release.Ledger == ledger,
        DissolutionSettingsChanged settings => settings.Ledger == ledger,
        DissolutionPosted disposal => disposal.Ledger == ledger || disposal.NewLedgers.Any(l => l.Id == ledger),
        CofferChanged coffer => coffer.Change.After.Ledger == ledger,
        _ => false
    };

    private string Amount(string tag, long value)
    {
        try { return runtime.Ledgers.FormatAmount(tag, value); }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException) { return $"{value} {tag} base units"; }
    }

    private static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("u", CultureInfo.InvariantCulture);
}
