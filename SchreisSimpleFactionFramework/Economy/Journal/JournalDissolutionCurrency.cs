using System;
using System.Collections.Immutable;
using System.Linq;
using Vintagestory.API.Common;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed partial class JournalCurrencyPlanner
{
    internal DissolutionPosted Dissolve(JournalReadView read, string id, string source, string approval, EconomyDisposal disposal,
        DissolutionAllocation[] allocation)
    {
        var accounts = read.Accounts.Where(a => a.LedgerId == source && !a.Coins.IsEmpty).OrderBy(a => a.Currency, StringComparer.Ordinal).ToArray();
        if (accounts.Length == 0)
        {
            Require(allocation.Length == 0, "No funds to distribute.");
            return new(source, approval, [], null);
        }
        var postings = ImmutableArray.CreateBuilder<MoneyPosting>();
        var mutations = ImmutableArray.CreateBuilder<CoinChange>();
        var expected = ImmutableArray.CreateBuilder<AccountExpectation>();
        var newLedgers = ImmutableArray.CreateBuilder<LedgerDefinition>();
        foreach (var account in accounts)
        {
            long value = JournalState.Value(account);
            postings.Add(new(new(EndpointKind.Ledger, source), account.Currency, -value));
            mutations.AddRange(Changes(source, account.Currency, account.Coins, Empty()));
            expected.Add(Expected(read, source, account.Currency));
            var recipients = allocation.Where(a => a.Currency == account.Currency).ToArray();
            Require(recipients.Sum(a => a.Amount) == value, "Dissolution allocations do not reconcile.");
            foreach (var entry in recipients)
            {
                Amount(entry.Amount);
                if (entry.Recipient.Kind == PartyKind.System)
                {
                    Require(disposal == EconomyDisposal.Destroy && entry.Recipient.Id == "destroyed", "Invalid disposal destination.");
                    postings.Add(new(new(EndpointKind.System, "destroyed"), account.Currency, entry.Amount));
                    continue;
                }
                var recipient = read.Ledger(entry.Recipient) ?? newLedgers.FirstOrDefault(l => l.Owner == entry.Recipient);
                if (recipient == null)
                {
                    string target = JournalInventoryPayments.IdFor(id, entry.Recipient.Kind + "/" + entry.Recipient.Id);
                    recipient = new LedgerDefinition(target, entry.Recipient, 0, false, false);
                    newLedgers.Add(recipient);
                }
                Require(!recipient.Frozen && !recipient.Closed && recipient.Id != source, "Dissolution recipient ledger is unavailable.");
                var holdings = read.Account(recipient.Id, account.Currency);
                var before = holdings?.Coins ?? Empty();
                var after = before;
                if (disposal == EconomyDisposal.Server)
                {
                    Require(entry.Amount == value && entry.Recipient.Kind == PartyKind.Server, "Treasury receives the full stored balance.");
                    foreach (var coin in account.Coins.Values)
                    {
                        ValidateCoin(read, account.Currency, coin);
                        after = Add(id, recipient.Id, account.Currency, after, Entry(read, account.Currency, coin.EntryId),
                            CurrencyInventoryPlan.Decode(coin.Template, world)!, coin.Quantity);
                    }
                }
                else
                    after = Give(read, id, recipient.Id, account.Currency, before, Enabled(read, account.Currency), entry.Amount);
                Require(after.Values.Sum(coin => checked(coin.Quantity * coin.UnitValue)) <= CurrencyMath.MaxValue, "Dissolution recipient exceeds its balance safeguard.");
                postings.Add(new(new(EndpointKind.Ledger, recipient.Id), account.Currency, entry.Amount));
                mutations.AddRange(Changes(recipient.Id, account.Currency, before, after));
                expected.Add(new(recipient.Id, account.Currency, recipient.Revision, holdings?.Revision ?? 0));
            }
        }
        return new(source, approval, newLedgers.ToImmutable(), new(postings.ToImmutable(), mutations.ToImmutable(), [], expected.ToImmutable(), read.CatalogueHash));
    }
}
