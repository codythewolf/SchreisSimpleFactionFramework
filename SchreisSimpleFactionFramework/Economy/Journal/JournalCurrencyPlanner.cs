using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// Uses the existing native stack codec/matcher/output factory and currency math.
// It only prepares immutable mutations; it never writes an inventory or balance.
internal sealed partial class JournalCurrencyPlanner(IWorldAccessor world)
{
    private string? cachedHash;
    private CurrencyCatalogue catalogue = null!;
    internal CurrencyCatalogue Catalogue(JournalReadView state)
    {
        if (cachedHash != state.CatalogueHash)
        {
            var parsed = JsonSerializer.Deserialize<CurrencyCatalogue>(state.CatalogueJson) ?? throw new InvalidOperationException("Missing currency catalogue.");
            parsed.Validate(); catalogue = parsed; cachedHash = state.CatalogueHash;
        }
        return catalogue;
    }
    internal void ValidateOpening(EconomyCheckpoint checkpoint)
    {
        var state = new JournalReadView(JournalState.Load(checkpoint));
        foreach (var account in checkpoint.Accounts) foreach (var coin in account.Coins.Values) ValidateCoin(state, account.Currency, coin);
    }
    internal CurrencyItemDefinition Entry(JournalReadView state, string tag, string id)
        => Catalogue(state).Currencies.GetValueOrDefault(tag)?.Items.SingleOrDefault(i => i.Id == id && i.BaseUnits > 0)
            ?? throw new InvalidOperationException("Unknown valued currency entry.");
    internal void ValidateCoin(JournalReadView state, string tag, CoinState coin)
    {
        var entry = Entry(state, tag, coin.EntryId); var stack = CurrencyInventoryPlan.Decode(coin.Template, world)!;
        Require(stack.StackSize == 1 && CurrencyService.Matches(entry, stack) && coin.UnitValue == entry.BaseUnits,
            "Stored coin identity/value differs from the accepted catalogue.");
    }
    private CurrencyItemDefinition[] Enabled(JournalReadView state, string tag)
    {
        var currency = Catalogue(state).Currencies.GetValueOrDefault(tag);
        Require(currency?.Enabled == true, "Currency is unknown or disabled.");
        var entries = currency.OrderedItems().Where(i => i.Enabled).ToArray();
        foreach (var entry in entries) _ = CurrencyService.CreateStack(world, entry);
        return entries;
    }
    internal void RequireCurrency(JournalReadView state, string tag) => _ = Enabled(state, tag);
    internal void RequireKnownCurrency(JournalReadView state, string tag)
        => Require(Catalogue(state).Currencies.ContainsKey(tag), "Unknown currency.");
    internal string FormatAmount(JournalReadView state, string tag, long amount)
        => CurrencyAmountFormatter.BaseUnits(tag, Catalogue(state).Currencies[tag], amount);
    internal MoneyMovement Transfer(JournalReadView state, string requestId, string source, string target, string tag, long amount)
    {
        Require(source != target, "Source and recipient must differ.");
        var debit = Debit(state, requestId, source, new(EndpointKind.Ledger, target), tag, amount);
        return AddCredit(state, debit, requestId, target, tag, amount);
    }
    internal MoneyMovement Debit(JournalReadView state, string requestId, string source, Endpoint destination, string tag, long amount)
    {
        Amount(amount); Id(requestId); RequireMovable(state, source);
        var entries = Enabled(state, tag); var sourceCoins = state.Account(source, tag)?.Coins ?? Empty();
        var selection = SelectDebit(state, source, tag, amount, entries, sourceCoins);
        var nextSource = sourceCoins;
        foreach (var (coin, take) in selection.Taken)
            nextSource = take == coin.Quantity ? nextSource.Remove(coin.Id)
                : nextSource.SetItem(coin.Id, coin with { Quantity = coin.Quantity - take });
        nextSource = Give(state, requestId, source, tag, nextSource, entries, selection.Change);
        return new([new(new(EndpointKind.Ledger, source), tag, -amount), new(destination, tag, amount)],
            Changes(source, tag, sourceCoins, nextSource).ToImmutableArray(), [], [Expected(state, source, tag)], state.CatalogueHash);
    }

    // Immediate payments and reservations must choose the same groups. Catalogue order
    // breaks denomination ties and the sorted account supplies the order within each entry.
    private (List<(CoinState Coin, long Quantity)> Taken, long Change) SelectDebit(
        JournalReadView state, string ledger, string tag, long amount, CurrencyItemDefinition[] entries,
        ImmutableSortedDictionary<string, CoinState> coins)
    {
        foreach (var coin in coins.Values) ValidateCoin(state, tag, coin);
        var groups = coins.Values.ToLookup(c => c.EntryId,
            c => (Coin: c, Available: checked(c.Quantity - state.Reserved(ledger, tag, c.Id))), StringComparer.Ordinal);
        var selection = CurrencyMath.Select(entries.Select(e => e.BaseUnits!.Value).ToArray(),
            entries.Select(e => groups[e.Id].Sum(g => g.Available)).ToArray(), amount);
        var taken = new List<(CoinState, long)>();
        for (int i = 0; i < entries.Length; i++)
        {
            long remaining = selection.Counts[i];
            if (remaining == 0) continue;
            foreach (var (coin, available) in groups[entries[i].Id])
            {
                long take = Math.Min(remaining, available);
                if (take == 0) continue;
                taken.Add((coin, take));
                remaining -= take;
                if (remaining == 0) break;
            }
            Require(remaining == 0, "Selected currency is no longer available.");
        }
        return (taken, selection.Change);
    }

    internal MoneyMovement CreditHeld(JournalReadView state, string requestId, string root, string target, string tag, long amount)
        => AddCredit(state, new([new(new(EndpointKind.Held, root), tag, -amount), new(new(EndpointKind.Ledger, target), tag, amount)],
            [], [], [], state.CatalogueHash), requestId, target, tag, amount);

    private MoneyMovement AddCredit(JournalReadView state, MoneyMovement movement, string requestId, string target, string tag, long amount)
    {
        Amount(amount); RequireMovable(state, target);
        var before = state.Account(target, tag)?.Coins ?? Empty();
        foreach (var coin in before.Values) ValidateCoin(state, tag, coin);
        var after = Give(state, requestId, target, tag, before, Enabled(state, tag), amount);
        Require(after.Values.Sum(c => checked(c.Quantity * c.UnitValue)) <= CurrencyMath.MaxValue, "Recipient balance exceeds its safeguard.");
        return movement with { Coins = movement.Coins.AddRange(Changes(target, tag, before, after)),
            ExpectedAccounts = movement.ExpectedAccounts.Add(Expected(state, target, tag)) };
    }

    private static void RequireMovable(JournalReadView state, string ledgerId)
    {
        var ledger = state.Ledger(ledgerId) ?? throw new InvalidOperationException("Unknown ledger.");
        Require(!ledger.Frozen && !ledger.Closed, "Payment ledger is frozen or closed.");
    }
    internal MoneyMovement Issue(JournalReadView state, string requestId, string ledger, string tag, string entryId, long quantity)
    {
        Amount(quantity); var entry = Entry(state, tag, entryId); var before = state.Account(ledger, tag)?.Coins ?? Empty();
        long value = checked(quantity * entry.BaseUnits!.Value); Amount(value);
        var after = Add(requestId, ledger, tag, before, entry, CurrencyService.CreateStack(world, entry), quantity);
        return new([new(new(EndpointKind.System, "adjustment"), tag, -value), new(new(EndpointKind.Ledger, ledger), tag, value)],
            Changes(ledger, tag, before, after).ToImmutableArray(), [], [Expected(state, ledger, tag)], state.CatalogueHash);
    }
    internal long UnitValue(JournalReadView state, string tag, string entry) => Entry(state, tag, entry).BaseUnits!.Value;

    internal CoinState CorrectionCoin(JournalReadView state, string ledger, string tag, string group)
        => state.Account(ledger, tag)?.Coins.GetValueOrDefault(group) ?? throw new InvalidOperationException("Unknown coin group.");

    internal MoneyMovement Remove(JournalReadView state, string ledger, string tag, string group, long quantity)
    {
        Amount(quantity); Id(group);
        var coin = CorrectionCoin(state, ledger, tag, group);
        ValidateCoin(state, tag, coin);
        Require(quantity <= coin.Quantity, "An adjustment cannot create a negative quantity.");
        long amount = checked(coin.UnitValue * quantity);
        var after = quantity == coin.Quantity ? null : coin with { Quantity = coin.Quantity - quantity };
        return new([new(new(EndpointKind.Ledger, ledger), tag, -amount), new(new(EndpointKind.System, "adjustment"), tag, amount)],
            [new(ledger, tag, group, coin, after)], [], [Expected(state, ledger, tag)], state.CatalogueHash);
    }
    internal CurrencyInventoryPlan Wallet(JournalReadView state, IPlayer payer, string tag, long amount)
        => Wallet(state, payer, tag, amount, out _);
    internal CurrencyInventoryPlan Wallet(JournalReadView state, IPlayer payer, string tag, long amount, out CurrencySelection selection)
    {
        var plan = new CurrencyInventoryPlan(world); plan.Include(payer);
        selection = ApplyWallet(state, payer, tag, amount, plan);
        return plan;
    }
    internal CurrencySelection ApplyWallet(JournalReadView state, IPlayer payer, string tag, long amount, CurrencyInventoryPlan plan)
    {
        Amount(amount); var entries = Enabled(state, tag);
        var values = entries.Select(e => e.BaseUnits!.Value).ToArray();
        var selection = CurrencyMath.Select(values, entries.Select(e => plan.Count(payer, s => CurrencyService.Matches(e, s))).ToArray(), amount);
        for (int i = 0; i < entries.Length; i++) plan.Deduct(payer, s => CurrencyService.Matches(entries[i], s), selection.Counts[i]);
        var change = CurrencyMath.MakeChange(values, selection.Change);
        for (int i = 0; i < entries.Length; i++) if (change[i] > 0) plan.Insert(payer, CurrencyService.CreateStack(world, entries[i]), change[i]);
        return selection;
    }
    internal CurrencyInventoryPlan InventoryCredit(JournalReadView state, IPlayer player, string tag, long amount, CoinState? exact = null, bool cursor = false)
    {
        var plan = new CurrencyInventoryPlan(world); plan.Include(player);
        if (exact != null)
        {
            ValidateCoin(state, tag, exact); Require(checked(exact.Quantity * exact.UnitValue) == amount, "Withdrawal value differs.");
            if (cursor) plan.InsertSlot(player, player.InventoryManager.MouseItemSlot, CurrencyInventoryPlan.Decode(exact.Template, world)!, exact.Quantity);
            else plan.Insert(player, CurrencyInventoryPlan.Decode(exact.Template, world)!, exact.Quantity);
        }
        else
        {
            var entries = Enabled(state, tag);
            var quantities = CurrencyMath.MakeChange(entries.Select(e => e.BaseUnits!.Value).ToArray(), amount);
            for (int i = 0; i < entries.Length; i++) if (quantities[i] > 0) plan.Insert(player, CurrencyService.CreateStack(world, entries[i]), quantities[i]);
        }
        return plan;
    }
    internal MoneyMovement WithdrawToHeld(JournalReadView state, string ledger, string transaction, string tag, CoinState coin)
    {
        var definition = state.Ledger(ledger) ?? throw new InvalidOperationException("Unknown withdrawal ledger.");
        Require(!definition.Frozen && !definition.Closed, "Withdrawal ledger is frozen or closed."); ValidateCoin(state, tag, coin);
        var before = state.Account(ledger, tag)?.Coins.GetValueOrDefault(coin.Id) ?? throw new InvalidOperationException("Unknown withdrawal coin group.");
        Require(before.EntryId == coin.EntryId && before.Template == coin.Template && before.UnitValue == coin.UnitValue
            && before.Quantity - state.Reserved(ledger, tag, coin.Id) >= coin.Quantity, "Withdrawal group changed or is reserved.");
        var after = before.Quantity == coin.Quantity ? null : before with { Quantity = before.Quantity - coin.Quantity };
        long amount = checked(coin.Quantity * coin.UnitValue);
        return new([new(new(EndpointKind.Ledger, ledger), tag, -amount), new(new(EndpointKind.Held, transaction), tag, amount)],
            [new(ledger, tag, coin.Id, before, after)], [], [Expected(state, ledger, tag)], state.CatalogueHash);
    }
    internal MoneyMovement RefundWithdrawal(JournalReadView state, string root, JournalInventoryOrder order)
    {
        Require(order.Kind == JournalInventoryOrderKind.Withdrawal && order.Coin != null, "Only exact withdrawals use this refund path.");
        var ledger = state.Ledger(order.Target) ?? throw new InvalidOperationException("Missing refund destination.");
        Require(!ledger.Frozen && !ledger.Closed, "Refund ledger is frozen or closed; funds remain held.");
        ValidateCoin(state, order.Currency, order.Coin);
        var before = state.Account(order.Target, order.Currency)?.Coins.GetValueOrDefault(order.Coin.Id);
        Require(before == null || before.EntryId == order.Coin.EntryId && before.Template == order.Coin.Template && before.UnitValue == order.Coin.UnitValue, "Original coin group identity changed; refund requires review.");
        var after = order.Coin with { Quantity = checked(order.Coin.Quantity + (before?.Quantity ?? 0)) };
        return new([new(new(EndpointKind.Held, root), order.Currency, -order.Amount), new(new(EndpointKind.Ledger, order.Target), order.Currency, order.Amount)],
            [new(order.Target, order.Currency, after.Id, before, after)], [], [Expected(state, order.Target, order.Currency)], state.CatalogueHash);
    }
    internal CoinState CaptureDeposit(JournalReadView state, string id, IPlayer player, string tag, long? quantity, bool cursor)
    {
        var slot = cursor ? player.InventoryManager.MouseItemSlot : player.InventoryManager.ActiveHotbarSlot;
        var stack = slot.Itemstack ?? throw new InvalidOperationException("Select currency to deposit.");
        var entry = Enabled(state, tag).SingleOrDefault(e => CurrencyService.Matches(e, stack)) ?? throw new InvalidOperationException("Selected stack is not enabled currency of this type.");
        long count = quantity ?? stack.StackSize; Amount(count); Require(count <= stack.StackSize, "Deposit quantity exceeds selected stack.");
        var template = stack.Clone(); template.StackSize = 1;
        return new(JournalInventoryPayments.IdFor(id, "deposit-group"), entry.Id, CurrencyInventoryPlan.Encode(template)!, count, entry.BaseUnits!.Value);
    }
    internal CurrencyInventoryPlan Deposit(JournalReadView state, IPlayer player, JournalInventoryOrder order)
    {
        var ledger = state.Ledger(order.Target) ?? throw new InvalidOperationException("Unknown deposit ledger."); Require(!ledger.Frozen && !ledger.Closed, "Deposit ledger is frozen or closed.");
        var slot = order.Cursor ? player.InventoryManager.MouseItemSlot : player.InventoryManager.ActiveHotbarSlot;
        Require(slot.Itemstack != null && slot.Itemstack.Equals(world, CurrencyInventoryPlan.Decode(order.Coin!.Template, world), Array.Empty<string>())
            && slot.StackSize >= order.Coin.Quantity, "Selected deposit stack changed before preparation.");
        var plan = new CurrencyInventoryPlan(world); plan.IncludeSlot(player, slot); plan.DeductSlot(player, slot, order.Coin!.Quantity); return plan;
    }
    internal void VerifyDepositDebit(JournalInventoryOperation operation, JournalInventoryOrder order)
    {
        Require(operation.Slots.Length == 1, "An exact deposit must debit one selected stack."); var row = operation.Slots[0];
        Require(row.Inventory == (order.Cursor ? "mouse" : "hotbar"), "Deposit source differs from its recorded selection.");
        var before = CurrencyInventoryPlan.Decode(row.Before, world) ?? throw new InvalidOperationException("Missing deposit pre-image.");
        var after = CurrencyInventoryPlan.Decode(row.After, world); var template = CurrencyInventoryPlan.Decode(order.Coin!.Template, world)!;
        Require(before.Equals(world, template, Array.Empty<string>()) && (after == null || after.Equals(world, template, Array.Empty<string>()))
            && before.StackSize - (after?.StackSize ?? 0) == order.Coin.Quantity, "Native deposit differs from its exact stored coin template/quantity.");
    }
    internal MoneyMovement DepositHeld(JournalReadView state, string root, JournalInventoryOrder order)
    {
        Require(order.Kind == JournalInventoryOrderKind.Deposit && order.Coin != null, "Not an exact deposit.");
        var ledger = state.Ledger(order.Target) ?? throw new InvalidOperationException("Deposit ledger missing."); Require(!ledger.Frozen && !ledger.Closed, "Deposit destination is frozen or closed; funds remain held.");
        var entries = Enabled(state, order.Currency); var entry = entries.Single(e => e.Id == order.Coin.EntryId); ValidateCoin(state, order.Currency, order.Coin);
        var before = state.Account(order.Target, order.Currency)?.Coins ?? Empty();
        var after = Add(root, order.Target, order.Currency, before, entry, CurrencyInventoryPlan.Decode(order.Coin.Template, world)!, order.Coin.Quantity);
        return new([new(new(EndpointKind.Held, root), order.Currency, -order.Amount), new(new(EndpointKind.Ledger, order.Target), order.Currency, order.Amount)],
            Changes(order.Target, order.Currency, before, after).ToImmutableArray(), [], [Expected(state, order.Target, order.Currency)], state.CatalogueHash);
    }
    private ImmutableSortedDictionary<string, CoinState> Give(JournalReadView state, string request, string ledger, string tag,
        ImmutableSortedDictionary<string, CoinState> coins, CurrencyItemDefinition[] entries, long value)
    {
        if (value == 0) return coins;
        var counts = CurrencyMath.MakeChange(entries.Select(e => e.BaseUnits!.Value).ToArray(), value);
        for (int i = 0; i < entries.Length; i++) if (counts[i] > 0) coins = Add(request, ledger, tag, coins, entries[i], CurrencyService.CreateStack(world, entries[i]), counts[i]);
        return coins;
    }
    private ImmutableSortedDictionary<string, CoinState> Add(string request, string ledger, string tag, ImmutableSortedDictionary<string, CoinState> coins,
        CurrencyItemDefinition entry, ItemStack template, long quantity)
    {
        template.StackSize = 1; string encoded = CurrencyInventoryPlan.Encode(template)!;
        var existing = coins.Values.FirstOrDefault(c => c.EntryId == entry.Id && CurrencyInventoryPlan.Decode(c.Template, world)!.Equals(world, template, Array.Empty<string>()));
        if (existing != null) return coins.SetItem(existing.Id, existing with { Quantity = checked(existing.Quantity + quantity) });
        string id = JournalPersistence.Hash(new { request, ledger, tag, entry = entry.Id, template = encoded })[..32].ToLowerInvariant();
        Require(!coins.ContainsKey(id), "Generated coin identity collided; no funds changed.");
        return coins.Add(id, new(id, entry.Id, encoded, quantity, entry.BaseUnits!.Value));
    }
    private static AccountExpectation Expected(JournalReadView state, string ledger, string tag) => new(ledger, tag,
        (state.Ledger(ledger) ?? throw new InvalidOperationException("Unknown ledger.")).Revision, state.Account(ledger, tag)?.Revision ?? 0);
    private static IEnumerable<CoinChange> Changes(string ledger, string tag, ImmutableSortedDictionary<string, CoinState> before, ImmutableSortedDictionary<string, CoinState> after)
    {
        foreach (string id in before.Keys.Union(after.Keys).OrderBy(k => k, StringComparer.Ordinal))
        { var old = before.GetValueOrDefault(id); var next = after.GetValueOrDefault(id); if (old != next) yield return new(ledger, tag, id, old, next); }
    }
    private static ImmutableSortedDictionary<string, CoinState> Empty() => ImmutableSortedDictionary<string, CoinState>.Empty.WithComparers(StringComparer.Ordinal);
}
