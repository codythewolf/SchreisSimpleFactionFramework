using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed partial class JournalCurrencyPlanner
{
    private static void SaleMovable(JournalReadView read, string id)
    {
        var ledger = read.Ledger(id) ?? throw new InvalidOperationException("Unknown payment ledger.");
        Require(!ledger.Frozen && !ledger.Closed, "Payment ledger is frozen or closed.");
    }
    internal FundingReservation ParcelReservation(JournalReadView read, string root, string ledger, string tag, long amount)
        => ReserveCurrency(read, root, ledger, tag, amount);

    internal FundingReservation ReserveFee(JournalReadView read, string root, string ledger, ImmutableSortedDictionary<string, long> amounts)
    {
        var portions = amounts.Select(amount => ReserveCurrency(read, root, ledger, amount.Key, amount.Value)).ToArray();
        var change = portions.Where(part => part.Change != null).SelectMany(part => part.Change!)
            .ToImmutableSortedDictionary(StringComparer.Ordinal);
        return new(JournalInventoryPayments.IdFor(root, "fee-reservation"), portions.SelectMany(part => part.Coins).ToImmutableArray())
            { Change = change.IsEmpty ? null : change };
    }

    private FundingReservation ReserveCurrency(JournalReadView read, string root, string ledger, string tag, long amount)
    {
        SaleMovable(read, ledger); Amount(amount); var entries = Enabled(read, tag); var coins = read.Account(ledger, tag)?.Coins ?? Empty();
        Require(read.Ledger(ledger)!.DissolutionApproval == null, "Ledger is reserved for dissolution.");
        foreach (var coin in coins.Values) ValidateCoin(read, tag, coin);
        var selection = CurrencyMath.Select(entries.Select(e => e.BaseUnits!.Value).ToArray(), entries.Select(e => coins.Values.Where(c => c.EntryId == e.Id)
            .Sum(c => checked(c.Quantity - read.Reserved(ledger, tag, c.Id)))).ToArray(), amount);
        var reserved = ImmutableArray.CreateBuilder<ReservedCoin>();
        for (int i = 0; i < entries.Length; i++)
        {
            long remaining = selection.Counts[i];
            foreach (var coin in coins.Values.Where(c => c.EntryId == entries[i].Id))
            {
                long take = Math.Min(remaining, coin.Quantity - read.Reserved(ledger, tag, coin.Id)); if (take == 0) continue;
                remaining -= take; reserved.Add(new(ledger, tag, coin.Id, take, coin.UnitValue, JournalPersistence.Hash(coin.Template), read.Account(ledger, tag)!.Revision));
            }
        }
        return new(JournalInventoryPayments.IdFor(root, "parcel-reservation"), reserved.ToImmutable()) {
            Change = selection.Change == 0 ? null : ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal).Add(tag, selection.Change) };
    }
    internal MoneyMovement CollectReservation(JournalReadView read, string root)
    {
        var transaction = read.Transaction(root)!; var reservation = transaction.Reservation ?? throw new InvalidOperationException("Missing purchase reservation.");
        var amounts = JournalConditionalDebits.Ledger(transaction.Terms)?.Amounts ?? transaction.Terms.Amounts;
        string ledger = reservation.Coins[0].LedgerId; SaleMovable(read, ledger);
        var postings = ImmutableArray.CreateBuilder<MoneyPosting>();
        var changes = ImmutableArray.CreateBuilder<CoinChange>();
        var expectations = ImmutableArray.CreateBuilder<AccountExpectation>();
        foreach (var (tag, amount) in amounts)
        {
            var entries = Enabled(read, tag); var before = read.Account(ledger, tag)!.Coins; var after = before;
            foreach (var held in reservation.Coins.Where(coin => coin.Currency == tag))
            {
                var coin = before.GetValueOrDefault(held.GroupId) ?? throw new InvalidOperationException("Reserved coin is missing.");
                ValidateCoin(read, tag, coin);
                Require(coin.Quantity >= held.Quantity && coin.UnitValue == held.UnitValue && JournalPersistence.Hash(coin.Template) == held.TemplateHash, "Reserved coin changed.");
                after = coin.Quantity == held.Quantity ? after.Remove(coin.Id) : after.SetItem(coin.Id, coin with { Quantity = coin.Quantity - held.Quantity });
            }
            after = Give(read, JournalInventoryPayments.IdFor(root, "parcel-change"), ledger, tag, after, entries, reservation.Change?.GetValueOrDefault(tag) ?? 0);
            postings.Add(new(new(EndpointKind.Ledger, ledger), tag, -amount));
            postings.Add(new(new(EndpointKind.Held, root), tag, amount));
            changes.AddRange(Changes(ledger, tag, before, after));
            expectations.Add(Expected(read, ledger, tag));
        }
        return new(postings.ToImmutable(), changes.ToImmutable(), [], expectations.ToImmutable(), read.CatalogueHash);
    }
    internal MoneyMovement ParcelDelivery(JournalReadView read, string root, string ledger, string tag, long amount)
    {
        SaleMovable(read, ledger); var before = read.Account(ledger, tag)?.Coins ?? Empty(); var entries = Enabled(read, tag);
        var after = Give(read, JournalInventoryPayments.IdFor(root, "parcel-delivery"), ledger, tag, before, entries, amount);
        return new([new(new(EndpointKind.Held, root), tag, -amount), new(new(EndpointKind.Ledger, ledger), tag, amount)],
            Changes(ledger, tag, before, after).ToImmutableArray(), [], [Expected(read, ledger, tag)], read.CatalogueHash);
    }
}
