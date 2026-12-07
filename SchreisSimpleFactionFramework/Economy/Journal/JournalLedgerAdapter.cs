using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalLedgerPayment(string Source, string Target, string Currency, long Amount);
internal sealed record JournalLedgerRegistration(string Ledger, Party Owner)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public EconomyRight? Right { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PayingLedger { get; init; }
}
internal sealed record JournalLedgerFreeze(string Ledger, bool Frozen, string Reason);
internal sealed record JournalLedgerIssue(string Ledger, string Currency, string Entry, long Quantity, string Reason);
internal sealed record JournalLedgerRemoval(string Ledger, string Currency, string Group, long Quantity, string Reason);
internal sealed record JournalPaymentResult(string TransactionId, RequestReceipt Opened, RequestReceipt Attempt, bool Paid, string? Detail = null);

// Caller authority is bound only for this synchronous
// operation; no shared implicit "server" actor is accepted by the policy.
internal sealed class JournalLedgerAdapter(JournalCoordinator bank, JournalLedgerPolicy policy, JournalCurrencyPlanner planner, Action changed, Action<int> capacity)
{
    internal Action<Party>? Unfrozen { get; set; }
    internal static readonly JsonSerializerOptions InputOptions = new() { RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    internal static string Json<T>(T value) => JsonSerializer.Serialize(value, InputOptions);
    internal static T Input<T>(JournalRequest request) => JsonSerializer.Deserialize<T>(request.PayloadJson, InputOptions) ?? throw new InvalidOperationException("Missing ledger request.");
    internal static string AttemptId(string requestId) => JournalPersistence.Hash(new { requestId, purpose = "ledger-payment-attempt" })[..32].ToLowerInvariant();
    private T Run<T>(Caller caller, System.Func<T> action)
    {
        long before = bank.Read().Sequence;
        try { return policy.Run(caller, action); }
        finally { if (bank.Read().Sequence != before) changed(); }
    }
    internal RequestReceipt Register(Caller caller, string requestId, string transactionId, string ledger, Party owner, DateTimeOffset utc,
        EconomyRight? right = null, string? payingLedger = null)
        => Run(caller, () => {
            var registration = new JournalLedgerRegistration(ledger, owner) { Right = right, PayingLedger = payingLedger };
            var request = new JournalRequest(requestId, transactionId, EconomyService.Actor(caller), "ledger.register", Json(registration));
            policy.AuthorizeRequest(bank.Read(), request);
            if (bank.Read().Request(requestId) == null) capacity(1);
            return bank.Submit(request, 0,
                [new TransactionOpened(Terms(JournalTransactionKind.LedgerAdministration, ledger, owner, owner)), new LedgerRegistered(new(ledger, owner, 0, false, false))], utc);
        });

    internal string FormatAmount(string tag, long amount) => planner.FormatAmount(bank.Read(), tag, amount);
    internal CurrencyDefinition? ReadCurrencyDefinition(string tag) => planner.Catalogue(bank.Read()).Currencies.GetValueOrDefault(tag);

    internal string ResolveCoinGroup(string ledger, string tag, string reference)
        => RecordAlias.Resolve(RecordAlias.CoinGroup, reference, bank.Read().Account(ledger, tag)?.Coins.Keys ?? []);

    internal string Describe(LedgerDefinition ledger, ICoreServerAPI api, int page)
    {
        const int pageSize = 20;
        var read = bank.Read();
        var accounts = planner.Catalogue(read).Currencies.Keys.OrderBy(tag => tag, StringComparer.Ordinal)
            .Select(tag => read.Account(ledger.Id, tag)).OfType<CurrencyAccount>().ToArray();
        long count = accounts.Sum(a => (long)a.Coins.Count);
        var rows = accounts.SelectMany(a => a.Coins.Values.Select(coin => (a.Currency, Coin: coin)))
            .Skip(checked((page - 1) * pageSize)).Take(pageSize).ToArray();
        var balances = rows.Select(row => row.Currency).Distinct()
            .Select(tag => tag + ": " + planner.FormatAmount(read, tag, read.Balance(ledger.Id, tag)));
        var groups = rows.Select(row =>
        {
            var item = CurrencyInventoryPlan.Decode(row.Coin.Template, api.World)!;
            string attributes = item.Attributes.ToJsonToken();
            if (attributes.Length > 240) attributes = attributes[..240] + "...";
            long reserved = read.Reserved(ledger.Id, row.Currency, row.Coin.Id);
            return $"Group {row.Coin.Id} | Alias: {RecordAlias.Format(RecordAlias.CoinGroup, row.Coin.Id)} | Currency: {row.Currency} | Entry: {row.Coin.EntryId} | Quantity: {row.Coin.Quantity}"
                + (reserved > 0 ? $" | Reserved: {reserved}" : "")
                + $" | Item: {item.GetName()} | Attributes: {attributes}";
        });
        string owner = PlayerDisplayName.OwnerLabel(api, ledger.Owner.Kind.ToString().ToLowerInvariant(), ledger.Owner.Id);
        return $"Ledger {ledger.Id} | Owner: {owner} | Frozen: {ledger.Frozen} | Closed: {ledger.Closed}\n"
            + $"Page {page}/{Math.Max(1, (count + pageSize - 1) / pageSize)} | Coin groups: {count}\n"
            + (count == 0 ? "No stored coins." : string.Join("\n", balances.Concat(groups)));
    }
    internal RequestReceipt Freeze(Caller caller, string requestId, string transactionId, string ledger, bool frozen, string reason, DateTimeOffset utc)
    {
        bool wasFrozen = false;
        var receipt = Run(caller, () => {
            var request = new JournalRequest(requestId, transactionId, EconomyService.Actor(caller), "ledger.freeze", Json(new JournalLedgerFreeze(ledger, frozen, reason)));
            if (bank.Read().Request(requestId) == null) capacity(1);
            var old = bank.Read().Ledger(ledger) ?? throw new InvalidOperationException("Unknown ledger.");
            wasFrozen = old.Frozen;
            return bank.Submit(request, 0, [new TransactionOpened(Terms(JournalTransactionKind.LedgerAdministration, ledger, old.Owner, old.Owner)),
                new LedgerStatusChanged(ledger, old.Revision, frozen, old.Closed, reason)], utc);
        });
        if (wasFrozen && !frozen && bank.Read().Ledger(ledger) is { Frozen: false, Closed: false } unfrozen) Unfrozen?.Invoke(unfrozen.Owner);
        return receipt;
    }
    internal RequestReceipt Issue(Caller caller, string requestId, string transactionId, string ledger, string tag, string entry, long quantity, string reason, DateTimeOffset utc)
        => Run(caller, () => {
            var request = new JournalRequest(requestId, transactionId, EconomyService.Actor(caller), "ledger.issue", Json(new JournalLedgerIssue(ledger, tag, entry, quantity, reason)));
            var read = bank.Read();
            policy.AuthorizeRequest(read, request);
            if (read.Request(requestId) != null) return bank.Submit(request, 0, [], utc);
            capacity(1);
            var owner = (read.Ledger(ledger) ?? throw new InvalidOperationException("Unknown ledger.")).Owner;
            long amount = checked(quantity * planner.UnitValue(read, tag, entry));
            return bank.Submit(request, 0, [new TransactionOpened(Terms(JournalTransactionKind.Adjustment, ledger, new(PartyKind.System, "adjustment"), owner, tag, amount)),
                new AdjustmentCommitted(planner.Issue(read, requestId, ledger, tag, entry, quantity), reason)], utc);
        });
    internal RequestReceipt Remove(Caller caller, string id, string ledger, string tag, string group, long quantity, string reason, DateTimeOffset utc)
        => Run(caller, () =>
        {
            var request = new JournalRequest(id, id, EconomyService.Actor(caller), "ledger.remove", Json(new JournalLedgerRemoval(ledger, tag, group, quantity, reason)));
            var read = bank.Read();
            policy.AuthorizeRequest(read, request);
            if (read.Request(id) != null) return bank.Submit(request, 0, [], utc);
            var movement = planner.Remove(read, ledger, tag, group, quantity);
            long amount = movement.Postings.Single(p => p.Delta > 0).Delta;
            capacity(1);
            var owner = read.Ledger(ledger)!.Owner;
            return bank.Submit(request, 0, [new TransactionOpened(Terms(JournalTransactionKind.Adjustment, ledger, owner, new(PartyKind.System, "adjustment"), tag, amount)),
                new AdjustmentCommitted(movement, reason)], utc);
        });

    internal string RecordRecovery(Caller caller, string target, string reason, DateTimeOffset utc)
        => Run(caller, () =>
        {
            string id = PreviewConfirmation.NewToken();
            var input = new LedgerRecoveryRequested(target, reason);
            var request = new JournalRequest(id, id, EconomyService.Actor(caller), "ledger.recover", Json(input));
            var read = bank.Read();
            policy.AuthorizeRequest(read, request);
            capacity(1);
            bank.Submit(request, 0, [new TransactionOpened(RecoveryTerms(read.Transaction(target)!)), input], utc);
            return id;
        });

    internal static TransactionTerms RecoveryTerms(TransactionSummary target)
        => Terms(JournalTransactionKind.LedgerAdministration, target.Id, target.Terms.Payer, target.Terms.Payee)
            with { Origin = new("ledger-recovery", target.Id) };
    internal JournalPaymentResult Pay(Caller caller, string requestId, string transactionId, string source, string target, string tag, long amount, DateTimeOffset utc)
        => Run<JournalPaymentResult>(caller, () => {
            var data = new JournalLedgerPayment(source, target, tag, amount); var read = bank.Read();
            capacity((read.Request(requestId) == null ? 1 : 0) + (read.Request(AttemptId(requestId)) == null ? 1 : 0));
            var payer = (read.Ledger(source) ?? throw new InvalidOperationException("Unknown source ledger.")).Owner;
            var payee = (read.Ledger(target) ?? throw new InvalidOperationException("Unknown recipient ledger.")).Owner;
            var opening = new JournalRequest(requestId, transactionId, EconomyService.Actor(caller), "ledger.payment-open", Json(data));
            var opened = bank.Submit(opening, 0, [new TransactionOpened(Terms(JournalTransactionKind.Transfer, transactionId, payer, payee, tag, amount))], utc);
            var attempt = opening with { Id = AttemptId(requestId), Action = "ledger.payment-attempt" }; read = bank.Read();
            RequestReceipt receipt;
            if (read.Request(attempt.Id) != null) receipt = bank.Submit(attempt, 0, [], utc);
            else
            {
                MoneyMovement movement;
                try { movement = planner.Transfer(read, attempt.Id, source, target, tag, amount); }
                catch (Exception ex) when (ex is InvalidOperationException or System.IO.InvalidDataException)
                {
                    // Expected preparation failure is an audited attempt, never a waiver.
                    receipt = bank.Submit(attempt, read.Transaction(transactionId)!.Revision,
                        [new AttemptRejected("preparation", ex.Message)], utc, RequestOutcome.Rejected);
                    return new(transactionId, opened, receipt, false, ex.Message);
                }
                receipt = bank.Submit(attempt, read.Transaction(transactionId)!.Revision, [new FundingCommitted(movement, false, null)], utc);
            }
            return new(transactionId, opened, receipt, receipt.Outcome == RequestOutcome.Accepted && bank.Read().Transaction(transactionId)!.Currencies[tag].Collected == amount);
        });
    internal RequestReceipt RetryPayment(Caller caller, string requestId, string transactionId, DateTimeOffset utc)
        => Run(caller, () => {
            var read = bank.Read(); var transaction = read.Transaction(transactionId) ?? throw new InvalidOperationException("Unknown payment.");
            Require(transaction.Terms.Kind == JournalTransactionKind.Transfer && transaction.Terms.Origin == new FeatureReference("ledger", transactionId), "Not a ledger payment.");
            var amount = System.Linq.Enumerable.Single(transaction.Terms.Amounts);
            string source = read.Ledger(transaction.Terms.Payer)!.Id, target = read.Ledger(transaction.Terms.Payee)!.Id;
            var request = new JournalRequest(requestId, transactionId, EconomyService.Actor(caller), "ledger.payment-attempt", Json(new JournalLedgerPayment(source, target, amount.Key, amount.Value)));
            policy.AuthorizeRequest(read, request);
            if (read.Request(requestId) != null) return bank.Submit(request, 0, [], utc);
            Require(!transaction.Cancelled && transaction.Currencies[amount.Key].Collected == 0, "Payment is already funded or cancelled."); capacity(1);
            MoneyMovement movement;
            try { movement = planner.Transfer(read, requestId, source, target, amount.Key, amount.Value); }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.InvalidDataException)
            { return bank.Submit(request, transaction.Revision, [new AttemptRejected("preparation", ex.Message)], utc, RequestOutcome.Rejected); }
            return bank.Submit(request, transaction.Revision, [new FundingCommitted(movement, false, null)], utc);
        });
    internal static TransactionTerms Terms(JournalTransactionKind kind, string origin, Party payer, Party payee, string? tag = null, long amount = 0)
        => new(kind, new("ledger", origin), payer, payee, tag == null ? ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal)
            : ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal).Add(tag, amount), null, null);
}
