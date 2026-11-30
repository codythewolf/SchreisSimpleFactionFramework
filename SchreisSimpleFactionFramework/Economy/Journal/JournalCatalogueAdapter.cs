using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalCatalogueEdit(string BeforeHash, string AfterJson, string Reason);

internal sealed class JournalCatalogueAdapter(JournalCoordinator bank, JournalLedgerPolicy policy, JournalCurrencyPlanner planner,
    string configuredJson, System.Func<string, bool> isReferenced, Action<int> capacity)
{
    private string desired = configuredJson;
    private string desiredHash = JournalPersistence.CatalogueHash(configuredJson);
    private JournalRequest? authorizedEdit;
    internal bool Pending => bank.Read().CatalogueHash != desiredHash;
    internal bool CanApply => !bank.Snapshot().Transactions.Any(t => JournalState.Pinned(t)
        || t.Currencies.Values.Any(p => p.AvailableHeld > 0 || p.PendingHeldRefunds > 0 || p.PendingRecipientRefunds > 0));

    internal bool ApplyConfigured(DateTimeOffset utc)
    {
        var caller = new Caller { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
        return Apply(caller, desired, "catalogue.startup", "Validated currency configuration loaded at startup.", utc) != null;
    }

    internal RequestReceipt? Apply(Caller caller, string json, string action, string reason, DateTimeOffset utc, Action? prepareFile = null)
    {
        var read = bank.Read();
        string hash = JournalPersistence.CatalogueHash(json);
        if (hash == read.CatalogueHash)
        {
            desired = json;
            desiredHash = hash;
            return null;
        }
        Require(CanApply, "Resolve pending funding before applying the currency configuration.");
        return policy.Run(caller, () =>
        {
            capacity(1);
            string id = Guid.NewGuid().ToString("N");
            var request = new JournalRequest(id, id, EconomyService.Actor(caller), action,
                JournalLedgerAdapter.Json(new JournalCatalogueEdit(read.CatalogueHash, json, reason)));
            var plan = Plan(read, request);
            if (action != "catalogue.startup") authorizedEdit = request;
            try
            {
                prepareFile?.Invoke();
                var receipt = bank.Submit(request, 0, [new TransactionOpened(Terms(id)), plan], utc);
                desired = json;
                desiredHash = hash;
                return receipt;
            }
            finally { authorizedEdit = null; }
        });
    }

    private static TransactionTerms Terms(string id)
        => new(JournalTransactionKind.CatalogueChange, new("catalogue", id), new(PartyKind.System, "valuation"),
            new(PartyKind.System, "valuation"), ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal), null, null);

    internal void Authorize(Caller caller, JournalReadView read, JournalRequest request)
    {
        Require(caller.HasPrivilege(Privilege.controlserver) && request.Id == request.TransactionId, "Administrator privilege required.");
        Require(request.Action == "catalogue.startup" ? caller.Type == EnumCallerType.Console
            : request.Action is "catalogue.edit" or "catalogue.reload" && request == authorizedEdit, "Catalogue changes require their authorized configuration operation.");
        var data = JournalLedgerAdapter.Input<JournalCatalogueEdit>(request);
        Require(data.BeforeHash == read.CatalogueHash && (request.Action != "catalogue.startup" || data.AfterJson == desired)
            && JournalPersistence.CatalogueHash(data.AfterJson) != read.CatalogueHash, "Catalogue request differs from the observed configuration.");
        Text(data.Reason);
    }

    private CatalogueCommitted Plan(JournalReadView read, JournalRequest request)
    {
        var edit = JournalLedgerAdapter.Input<JournalCatalogueEdit>(request);
        var movement = planner.MigrateCatalogue(read, request.Id, edit.AfterJson, isReferenced);
        return new(read.CatalogueHash, JournalPersistence.CatalogueHash(edit.AfterJson), read.CatalogueJson, edit.AfterJson, movement, edit.Reason);
    }

    internal void VerifyCommit(JournalReadView read, JournalCommit commit)
    {
        Require(commit.Events.Length == 2 && commit.Events[0].Payload is TransactionOpened opened && JournalPersistence.Hash(opened.Terms) == JournalPersistence.Hash(Terms(commit.Request.Id))
            && commit.Events[1].Payload is CatalogueCommitted change && JournalPersistence.Hash(change) == JournalPersistence.Hash(Plan(read, commit.Request)),
            "Catalogue commit differs from the verified revaluation.");
    }

    internal void VerifyMovement(JournalReadView read, JournalRequest request, MoneyMovement movement)
        => Require(JournalPersistence.Hash(movement) == JournalPersistence.Hash(Plan(read, request).Movement), "Catalogue movement differs from the verified plan.");
}

internal sealed partial class JournalCurrencyPlanner
{
    internal MoneyMovement MigrateCatalogue(JournalReadView read, string request, string afterJson, System.Func<string, bool> isReferenced)
    {
        var previous = Catalogue(read);
        var after = JsonSerializer.Deserialize<CurrencyCatalogue>(afterJson) ?? throw new InvalidOperationException("Missing currency configuration.");
        after.Validate();
        CurrencyCatalogueMigration.ValidateTransition(previous, after);
        foreach (var currency in after.Currencies.Values.Where(c => c.Enabled))
            foreach (var entry in currency.Items.Where(i => i.Enabled))
                _ = CurrencyService.CreateStack(world, entry);
        foreach (string removed in previous.Currencies.Keys.Except(after.Currencies.Keys))
            Require(!isReferenced(removed) && !read.Coffers.Any(c => !c.Invalidated && c.Currency == removed)
                && !read.Accounts.Any(a => a.Currency == removed && !a.Coins.IsEmpty), "Cannot remove a referenced currency: " + removed);

        var changes = ImmutableArray.CreateBuilder<CoinChange>();
        var postings = ImmutableArray.CreateBuilder<MoneyPosting>();
        var expected = ImmutableArray.CreateBuilder<AccountExpectation>();
        var valuations = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var account in read.Accounts.OrderBy(a => a.LedgerId, StringComparer.Ordinal).ThenBy(a => a.Currency, StringComparer.Ordinal))
        {
            if (account.Coins.IsEmpty) continue;
            var replacement = after.Currencies[account.Currency];
            var next = RevalueAccount(read, request, account, previous.Currencies[account.Currency], replacement, previous.SchemaVersion == 1 && after.SchemaVersion == 2);
            var mutations = Changes(account.LedgerId, account.Currency, account.Coins, next).ToArray();
            if (mutations.Length == 0) continue;
            long value = next.Values.Sum(coin => checked(coin.Quantity * coin.UnitValue));
            Require(value <= CurrencyMath.MaxValue, "Revaluation exceeds the ledger value limit.");
            long delta = checked(value - read.Balance(account.LedgerId, account.Currency));
            if (delta != 0)
            {
                postings.Add(new(new(EndpointKind.Ledger, account.LedgerId), account.Currency, delta));
                valuations[account.Currency] = checked(valuations.GetValueOrDefault(account.Currency) - delta);
            }
            changes.AddRange(mutations);
            expected.Add(Expected(read, account.LedgerId, account.Currency));
        }
        foreach (var pair in valuations.Where(p => p.Value != 0))
            postings.Add(new(new(EndpointKind.System, "valuation"), pair.Key, pair.Value));
        return new(postings.ToImmutable(), changes.ToImmutable(), [], expected.ToImmutable(), read.CatalogueHash);
    }

    private ImmutableSortedDictionary<string, CoinState> RevalueAccount(JournalReadView read, string request, CurrencyAccount account,
        CurrencyDefinition previous, CurrencyDefinition after, bool renumbered)
    {
        var next = Empty();
        long conversion = 0;
        foreach (var group in account.Coins.Values)
        {
            ValidateCoin(read, account.Currency, group);
            var old = previous.Items.Single(i => i.Id == group.EntryId);
            string id = renumbered ? after.LegacyItemIds.GetValueOrDefault(group.EntryId, group.EntryId) : group.EntryId;
            var entry = after.Items.SingleOrDefault(i => i.Id == id);
            if (entry == null)
            {
                conversion = checked(conversion + group.Quantity * group.UnitValue);
                continue;
            }
            Require(entry.BaseUnits is > 0, "A stored denomination still requires a positive value.");
            bool sameIdentity = old.ItemCode == entry.ItemCode && CurrencyCatalogue.SameAttributes(old.IdentityAttributes, entry.IdentityAttributes)
                && CurrencyCatalogue.SameAttributes(old.OutputAttributes, entry.OutputAttributes);
            var coin = group with { EntryId = id, UnitValue = entry.BaseUnits.Value };
            if (!sameIdentity) coin = coin with { Template = CurrencyInventoryPlan.Encode(CurrencyService.CreateStack(world, entry))! };
            next = next.Add(coin.Id, coin);
        }
        var usable = after.OrderedItems().Where(i => i.Enabled).ToArray();
        Require(conversion == 0 || usable.Length > 0, "Removed denomination has no remaining coins for conversion.");
        return Give(read, request, account.LedgerId, account.Currency, next, usable, conversion);
    }
}
