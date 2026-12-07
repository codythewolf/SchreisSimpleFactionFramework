using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal readonly record struct AccountKey(string Ledger, string Currency);
internal readonly record struct GroupKey(string Ledger, string Currency, string Group);

// Immutable roots are owned by the coordinator. Derived indexes are built once on
// cold load and updated with the affected records; live requests never copy history.
internal sealed record JournalState
{
    internal string WorldId { get; init; } = "";
    internal string CatalogueJson { get; init; } = "";
    internal string CatalogueHash { get; init; } = "";
    internal ImmutableSortedDictionary<string, string> CatalogueHistory { get; init; } = ImmutableSortedDictionary<string, string>.Empty.WithComparers(StringComparer.Ordinal);
    internal long Sequence { get; init; }
    internal ImmutableDictionary<string, LedgerDefinition> Ledgers { get; init; } = ImmutableDictionary<string, LedgerDefinition>.Empty;
    internal ImmutableDictionary<Party, string> Owners { get; init; } = ImmutableDictionary<Party, string>.Empty;
    internal ImmutableDictionary<AccountKey, CurrencyAccount> Accounts { get; init; } = ImmutableDictionary<AccountKey, CurrencyAccount>.Empty;
    internal ImmutableDictionary<AccountKey, long> Balances { get; init; } = ImmutableDictionary<AccountKey, long>.Empty;
    internal ImmutableDictionary<(string Ledger, string Group), string> Groups { get; init; } = ImmutableDictionary<(string, string), string>.Empty;
    internal ImmutableDictionary<string, TransactionSummary> Transactions { get; init; } = ImmutableDictionary<string, TransactionSummary>.Empty;
    internal ImmutableDictionary<string, RequestReceipt> Requests { get; init; } = ImmutableDictionary<string, RequestReceipt>.Empty;
    internal ImmutableHashSet<ArchiveReference> Archives { get; init; } = ImmutableHashSet<ArchiveReference>.Empty;
    internal ImmutableDictionary<GroupKey, long> Reserved { get; init; } = ImmutableDictionary<GroupKey, long>.Empty;
    internal int PinnedTransactions { get; init; }
    internal ImmutableHashSet<string> PendingBillingInventory { get; init; } = ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal);
    internal ImmutableSortedDictionary<string, JournalCofferDefinition> Coffers { get; init; } = ImmutableSortedDictionary<string, JournalCofferDefinition>.Empty.WithComparers(StringComparer.Ordinal);
    internal ImmutableDictionary<string, TaxReceivableResolution> TaxReceivableResolutions { get; init; } = ImmutableDictionary<string, TaxReceivableResolution>.Empty;
    internal ImmutableDictionary<string, TaxReceivableDisposition> TaxReceivableDispositions { get; init; } = ImmutableDictionary<string, TaxReceivableDisposition>.Empty;

    internal static JournalState Load(EconomyCheckpoint checkpoint)
    {
        JournalCheckpointValidation.Validate(checkpoint);
        var state = new JournalState { WorldId = checkpoint.WorldId, Sequence = checkpoint.Sequence,
            CatalogueJson = checkpoint.CatalogueJson, CatalogueHash = JournalPersistence.CatalogueHash(checkpoint.CatalogueJson),
            CatalogueHistory = checkpoint.CatalogueHistory ?? ImmutableSortedDictionary<string, string>.Empty.WithComparers(StringComparer.Ordinal),
            Ledgers = checkpoint.Ledgers.ToImmutableDictionary(l => l.Id, StringComparer.Ordinal),
            Owners = checkpoint.Ledgers.ToImmutableDictionary(l => l.Owner, l => l.Id),
            Accounts = checkpoint.Accounts.ToImmutableDictionary(a => new AccountKey(a.LedgerId, a.Currency)),
            Balances = checkpoint.Accounts.ToImmutableDictionary(a => new AccountKey(a.LedgerId, a.Currency), a => Value(a)),
            Groups = checkpoint.Accounts.SelectMany(a => a.Coins.Values.Select(c => KeyValuePair.Create((a.LedgerId, c.Id), a.Currency))).ToImmutableDictionary(),
            Transactions = checkpoint.Transactions.ToImmutableDictionary(t => t.Id, StringComparer.Ordinal),
            Requests = checkpoint.Requests.ToImmutableDictionary(r => r.Id, StringComparer.Ordinal), Archives = checkpoint.Archives.ToImmutableHashSet(),
            PinnedTransactions = checkpoint.Transactions.Count(Pinned),
            PendingBillingInventory = checkpoint.Transactions.Where(JournalRecurringCharges.HasPendingInventory).Select(t => t.Id).ToImmutableHashSet(StringComparer.Ordinal),
            Coffers = checkpoint.Coffers ?? ImmutableSortedDictionary<string, JournalCofferDefinition>.Empty.WithComparers(StringComparer.Ordinal) };
        var reserved = state.Reserved;
        foreach (var transaction in checkpoint.Transactions.Where(t => t.Reservation != null))
            foreach (var coin in transaction.Reservation!.Coins)
            { var key = new GroupKey(coin.LedgerId, coin.Currency, coin.GroupId); reserved = reserved.SetItem(key, checked(reserved.GetValueOrDefault(key) + coin.Quantity)); }
        state = state with { Reserved = reserved };
        foreach (var transaction in checkpoint.Transactions)
            if (JournalDissolutionAdapter.PostedTaxResolution(transaction) is { } resolution)
                state = state.AddTaxReceivableResolution(resolution);
        return state;
    }

    internal JournalState AddTaxReceivableResolution(TaxReceivableResolution resolution)
        => this with
        {
            TaxReceivableResolutions = TaxReceivableResolutions.Add(resolution.CreditorId, resolution),
            TaxReceivableDispositions = TaxReceivableDispositions.AddRange(resolution.Bills.Select(b => KeyValuePair.Create(b.CycleId, resolution.Disposition)))
        };
    internal static long Value(CurrencyAccount account) => account.Coins.Values.Aggregate(0L, (sum, c) => checked(sum + checked(c.Quantity * c.UnitValue)));
    internal static bool Pinned(TransactionSummary transaction) => transaction.NeedsReview || transaction.Reservation != null
        || transaction.Terms.Debits != null && !transaction.Cancelled && transaction.FinalizedUtc == null
        || transaction.InventoryPlans != null && transaction.InventoryPlans.Values.Any(p => !p.Cancelled && !transaction.Evidence.Any(e => e.Id == p.Id && e.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted))
        || transaction.Evidence.Any(e => e.Outcome is OperationOutcome.Prepared or OperationOutcome.Uncertain)
        || transaction.Terms.Amounts.Count > 0 && transaction.Operation?.Outcome is OperationOutcome.Prepared or OperationOutcome.Uncertain;
    internal JournalState Put(TransactionSummary transaction)
    {
        int pins = PinnedTransactions - (Transactions.TryGetValue(transaction.Id, out var before) && Pinned(before) ? 1 : 0) + (Pinned(transaction) ? 1 : 0);
        var pending = transaction.Terms.Origin.Service == "billing"
            ? JournalRecurringCharges.HasPendingInventory(transaction) ? PendingBillingInventory.Add(transaction.Id) : PendingBillingInventory.Remove(transaction.Id)
            : PendingBillingInventory;
        return this with { Transactions = Transactions.SetItem(transaction.Id, transaction), PinnedTransactions = pins, PendingBillingInventory = pending };
    }
    internal Party Owner(Endpoint endpoint) => endpoint.Kind switch {
        EndpointKind.Ledger => Ledgers[endpoint.Id].Owner,
        EndpointKind.Inventory => new(PartyKind.Player, endpoint.Id),
        EndpointKind.Held => Transactions[endpoint.Id].Terms.Payee,
        EndpointKind.System => new(PartyKind.System, endpoint.Id),
        _ => throw new InvalidOperationException("Unknown endpoint.") };
    internal EconomyCheckpoint Snapshot() => new(WorldId, Sequence, CatalogueJson, Ledgers.Values.ToImmutableArray(),
        Accounts.Values.ToImmutableArray(), Transactions.Values.ToImmutableArray(), Requests.Values.ToImmutableArray(), Archives.ToImmutableArray())
        { Coffers = Coffers.IsEmpty ? null : Coffers, CatalogueHistory = CatalogueHistory.IsEmpty ? null : CatalogueHistory };
}

internal sealed class JournalReadView
{
    private readonly JournalState state;
    internal JournalReadView(JournalState state) { this.state = state; }
    internal string WorldId => state.WorldId;
    internal long Sequence => state.Sequence;
    internal string CatalogueHash => state.CatalogueHash;
    internal string CatalogueJson => state.CatalogueJson;
    internal string? CatalogueAt(string hash) => hash == CatalogueHash ? CatalogueJson : state.CatalogueHistory.GetValueOrDefault(hash);
    internal IEnumerable<CurrencyAccount> Accounts => state.Accounts.Values;
    internal LedgerDefinition? Ledger(string id) => state.Ledgers.GetValueOrDefault(id);
    internal LedgerDefinition? Ledger(Party owner) => state.Owners.TryGetValue(owner, out var id) ? Ledger(id) : null;
    internal IEnumerable<LedgerDefinition> Ledgers => state.Ledgers.Values;
    internal CurrencyAccount? Account(string ledger, string currency) => state.Accounts.GetValueOrDefault(new(ledger, currency));
    internal long Balance(string ledger, string currency) => state.Balances.GetValueOrDefault(new(ledger, currency));
    internal long Reserved(string ledger, string currency, string group) => state.Reserved.GetValueOrDefault(new(ledger, currency, group));
    internal bool HasReservations(string ledger) => state.Reserved.Keys.Any(k => k.Ledger == ledger);
    internal bool HasPendingInventory(Party owner) => state.Transactions.Values.Any(t => t.Terms.Origin.Service == "inventory"
        && t.FinalizedUtc == null && !t.Cancelled && (t.Terms.Kind == JournalTransactionKind.Deposit && t.Terms.Payee == owner
            || t.Terms.Kind == JournalTransactionKind.Withdrawal && t.Terms.Payer == owner));
    internal bool HasUnsettledFor(Party owner) => state.Transactions.Values.Any(t =>
        (t.Terms.Payer == owner || t.Terms.Payee == owner || t.Terms.Debits?.Any(d => d.Owner == owner) == true)
        && (JournalState.Pinned(t) || t.Currencies.Values.Any(p => p.AvailableHeld > 0 || p.PendingHeldRefunds > 0 || p.PendingRecipientRefunds > 0)));
    internal bool HasOpenRecurringCharge(string currency) => state.Transactions.Values.Any(t =>
        t.Terms.Origin.Service == "billing" && t.FinalizedUtc == null && t.Terms.Amounts.ContainsKey(currency)
        && state.TaxReceivableDispositions.GetValueOrDefault(t.Id) != TaxReceivableDisposition.Forgive);
    internal IEnumerable<TransactionSummary> RecurringCharges => state.Transactions.Values.Where(t =>
        t.Terms.Origin.Service == "billing" && t.Terms.Kind == JournalTransactionKind.Charge);
    internal IEnumerable<TransactionSummary> RecurringRefunds => state.Transactions.Values.Where(t =>
        t.Terms.Origin.Service == "billing-refund" && t.Terms.Kind == JournalTransactionKind.Refund);
    internal IReadOnlySet<string> PendingBillDebits => state.PendingBillingInventory;
    internal IEnumerable<TaxReceivableResolution> TaxReceivableResolutions
        => state.TaxReceivableResolutions.Values.Select(r => r with { Bills = r.Bills.ToArray() });
    internal IReadOnlyDictionary<string, TaxReceivableDisposition> TaxReceivableDispositions => state.TaxReceivableDispositions;
    internal bool RecurringChargeFunded(string id) => Transaction(id) is { Terms.Kind: JournalTransactionKind.Charge } charge
        && charge.Terms.Origin == new FeatureReference("billing", id) && charge.Currencies.Values.Any(p => p.Collected > 0);
    internal TransactionSummary? Transaction(string id) => state.Transactions.GetValueOrDefault(id);
    internal string ResolveTransactionReference(string reference)
        => RecordAlias.Resolve(RecordAlias.Transaction, reference, state.Transactions.Keys);
    internal IEnumerable<TransactionSummary> Transactions => state.Transactions.Values;
    internal IEnumerable<TransactionSummary> RecentCurrencyTransactions => state.Transactions.Values
        .Where(t => t.Terms.Origin.Service is "catalogue" or "gameplay-fee" or "parcelsale" or "parcelpurchase"
            || t.Terms.Origin.Service == "inventory" && t.Terms.Kind == JournalTransactionKind.Transfer)
        .OrderByDescending(t => t.LastSequence).Take(20);
    internal RequestReceipt? Request(string id) => state.Requests.GetValueOrDefault(id);
    internal JournalCofferDefinition? Coffer(string id) => state.Coffers.GetValueOrDefault(id);
    internal IEnumerable<JournalCofferDefinition> Coffers => state.Coffers.Values;
}

internal interface IJournalPolicy
{
    void AuthorizeMaintenance(JournalReadView state, string actor, string action);
    // Feature/provider recovery evidence must be settled too; age alone is insufficient.
    bool CanArchive(JournalReadView state, TransactionSummary transaction);
    // Implementations must bind Actor to the actual server caller and perform only
    // checks here: no inventory deduction, ownership change or other external effect.
    void AuthorizeRequest(JournalReadView state, JournalRequest request);
    void AuthorizeCommit(JournalReadView state, JournalCommit commit);
    // Bind templates/denominations and generated change to the applicable catalogue
    // through the shared currency planner; opaque stack templates are not interpreted here.
    void ValidateMovement(JournalReadView state, JournalEvent entry, MoneyMovement movement);
    void VerifyEvidence(JournalReadView state, JournalEvent entry, OperationEvidence evidence);
}
