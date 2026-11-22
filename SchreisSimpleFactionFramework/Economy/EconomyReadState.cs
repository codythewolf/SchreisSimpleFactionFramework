using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

// Server-thread read context for one published faction-world state. Mutable records stay private;
// callers receive detached records or immutable currency projections. No journal is copied/indexed here.
internal sealed class EconomyReadState
{
    private readonly Dictionary<string, EconomyLedger> ledgers;
    private readonly Dictionary<(string Kind, string Owner), string> owners;
    private readonly Dictionary<string, EconomyCoffer> coffers;
    private readonly Dictionary<string, FactionRecord> factions;
    private readonly Dictionary<string, FactionRecord> factionNames;
    private readonly Dictionary<string, string[]> reservations;
    private readonly IReadOnlyList<EconomyTransaction> transactions;
    private readonly IReadOnlyList<EconomyArchiveReceipt> archivedTransactions;
    private readonly Dictionary<(string Ledger, string Currency), EconomyCurrencyRead?> currencies = new();

    internal string Catalogue { get; }
    internal bool HasCatalogueIntent { get; }
    internal long Revision { get; }

    internal EconomyReadState(FactionWorldData world)
    {
        var data = world.Economy;
        Revision = data.Revision;
        transactions = data.Transactions;
        archivedTransactions = data.ArchivedTransactions;
        Catalogue = data.Catalogue;
        HasCatalogueIntent = data.CatalogueIntent != null;
        ledgers = data.Ledgers.ToDictionary(l => l.Id, StringComparer.Ordinal);
        owners = data.Ledgers.ToDictionary(l => (l.OwnerKind, l.OwnerId), l => l.Id);
        coffers = data.Coffers.ToDictionary(c => c.Id, StringComparer.Ordinal);
        factions = world.Factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
        factionNames = world.Factions.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        reservations = data.ParcelPayments.Where(p => p.State == "pending").GroupBy(p => p.LedgerId)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToArray(), StringComparer.Ordinal);
    }

    internal string? LedgerId(string kind, string owner) => owners.GetValueOrDefault((kind, owner));
    internal EconomyLedgerRead? Ledger(string id) => ledgers.TryGetValue(id, out var l)
        ? new(l.Id, l.OwnerKind, l.OwnerId, l.Frozen, l.Closed) : null;
    internal EconomyLedger? LedgerSnapshot(string id) => ledgers.TryGetValue(id, out var l) ? EconomyService.Copy(l) : null;
    internal FactionRecord? FactionSnapshot(string reference)
        => (factions.GetValueOrDefault(reference) ?? factionNames.GetValueOrDefault(reference))?.Copy();
    internal IReadOnlyList<string> ParcelReservations(string ledger)
        => Array.AsReadOnly(reservations.GetValueOrDefault(ledger) ?? Array.Empty<string>());
    // Query the private published source without copying or indexing its historical journal.
    internal void RequireSettledInventory(string ledger)
        => TransactionService.RequireSettledInventory(transactions, ledger);
    private IEnumerable<EconomyTransaction> Evidence => transactions.Concat(archivedTransactions.Select(r => r.Summary));
    internal EconomyTransactionReplayRead? TransactionReplay(string id)
    {
        var record = Evidence.SingleOrDefault(t => t.Id == id);
        return record == null ? null : new(record.Operation, record.Actor, record.Request, record.State, record.Outcome);
    }
    internal bool HasPosted(string id)
        => Evidence.Any(t => t.Id == id
            && (t.State == TransactionState.Posted || t.State == TransactionState.Held && t.Operation == "tax-collected" && t.Tax != null));
    internal EconomyCoffer CofferSnapshot(string id)
    {
        if (!coffers.TryGetValue(id, out var c) || c.Invalidated)
            throw new InvalidOperationException("Coffer assignment is missing or invalidated.");
        return new()
        {
            Id = c.Id,
            LedgerId = c.LedgerId,
            Currency = c.Currency,
            Invalidated = c.Invalidated,
            X = c.X,
            Y = c.Y,
            Z = c.Z,
            Dimension = c.Dimension
        };
    }
    internal EconomyCurrencyRead? Currency(string ledger, string tag)
    {
        var key = (ledger, tag);
        if (currencies.TryGetValue(key, out var known)) return known;
        var holdings = ledgers.GetValueOrDefault(ledger)?.Currencies.FirstOrDefault(c => c.Tag == tag);
        var result = holdings == null ? null : new EconomyCurrencyRead(holdings.Tag,
            Array.AsReadOnly(holdings.Coins.Select(c => new EconomyCoinRead(c.Id, c.EntryId, c.Template, c.Quantity, c.UnitValue)).ToArray()));
        currencies.Add(key, result);
        return result;
    }
}

internal sealed record EconomyLedgerRead(string Id, string OwnerKind, string OwnerId, bool Frozen, bool Closed);
internal sealed record EconomyTransactionReplayRead(string Operation, string Actor, string? Request, TransactionState State, string Outcome);
internal sealed record EconomyCoinRead(string Id, string EntryId, string Template, long Quantity, long UnitValue);
internal sealed class EconomyCurrencyRead
{
    internal string Tag { get; }
    internal ReadOnlyCollection<EconomyCoinRead> Coins { get; }
    internal long Value { get; }
    internal string Fingerprint { get; }
    internal EconomyCurrencyRead(string tag, ReadOnlyCollection<EconomyCoinRead> coins)
    {
        Tag = tag; Coins = coins;
        Value = coins.Aggregate(0L, (sum, coin) => checked(sum + checked(coin.Quantity * coin.UnitValue)));
        Fingerprint = JsonSerializer.Serialize(new { Tag, Coins });
    }
}
