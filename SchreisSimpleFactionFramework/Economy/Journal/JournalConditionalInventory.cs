using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Vintagestory.API.Common;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalItemRequirement(string Code, int Quantity, bool Consume);

internal static class JournalConditionalInventory
{
    internal static ImmutableArray<JournalInventorySlot> Slots(CurrencyInventoryPlan plan)
        => plan.Records().Select(r => new JournalInventorySlot(r.Inventory, r.Index, r.Before, r.After)).ToImmutableArray();

    private static Dictionary<string, long> NetStacks(IWorldAccessor world, IEnumerable<JournalInventorySlot> rows)
    {
        var stacks = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            Add(row.Before, 1);
            Add(row.After, -1);
        }
        return stacks;

        void Add(string? image, int sign)
        {
            if (image == null) return;
            var stack = CurrencyInventoryPlan.Decode(image, world)!;
            Require(stack.StackSize <= stack.Collectible.MaxStackSize, "Conditional inventory contains an oversized stack.");
            long quantity = (long)stack.StackSize * sign;
            stack.StackSize = 1;
            string key = CurrencyInventoryPlan.Encode(stack)!;
            stacks[key] = checked(stacks.GetValueOrDefault(key) + quantity);
        }
    }

    private static IEnumerable<(string Tag, CurrencyItemDefinition Entry)> Matches(CurrencyCatalogue catalogue, ItemStack stack)
        => catalogue.Currencies.Where(p => p.Value.Enabled)
            .SelectMany(p => p.Value.Items.Where(i => i.Enabled && CurrencyService.Matches(i, stack)).Select(i => (p.Key, i)));

    internal static ImmutableSortedDictionary<string, long> ValueDelta(IWorldAccessor world, CurrencyCatalogue catalogue,
        IEnumerable<JournalInventorySlot> rows, bool funding, bool includesItemOutput = false)
    {
        var values = ImmutableSortedDictionary.CreateBuilder<string, long>(StringComparer.Ordinal);
        foreach (var (image, quantity) in NetStacks(world, rows).Where(p => p.Value != 0))
        {
            var stack = CurrencyInventoryPlan.Decode(image, world)!;
            var entry = Matches(catalogue, stack).SingleOrDefault();
            if (entry.Entry == null)
            {
                Require(includesItemOutput || (funding ? quantity > 0 : quantity < 0), "Conditional item evidence moves in the wrong direction.");
                continue;
            }
            values[entry.Tag] = checked(values.GetValueOrDefault(entry.Tag) + quantity * entry.Entry.BaseUnits!.Value * (funding ? 1 : -1));
        }
        foreach (var key in values.Where(p => p.Value == 0).Select(p => p.Key).ToArray()) values.Remove(key);
        foreach (var value in values.Values) Amount(value);
        return values.ToImmutable();
    }

    internal static void ReturnItems(IWorldAccessor world, CurrencyCatalogue catalogue, JournalInventoryOperation debit, IPlayer player, CurrencyInventoryPlan plan)
    {
        foreach (var (image, quantity) in NetStacks(world, debit.Slots).Where(p => p.Value != 0))
        {
            var stack = CurrencyInventoryPlan.Decode(image, world)!;
            if (Matches(catalogue, stack).Any()) continue;
            Require(quantity > 0, "The debit cannot have inserted requirement items.");
            plan.Insert(player, stack, quantity);
        }
    }
}

internal sealed partial class JournalCurrencyPlanner
{
    internal CurrencyInventoryPlan PrepareConditionalInventory(JournalReadView read, IPlayer player,
        ImmutableArray<JournalItemRequirement> requirements, string? tag, long fee)
        => PrepareConditionalInventory(read, player, requirements, tag, fee, out _);

    internal CurrencyInventoryPlan PrepareConditionalInventory(JournalReadView read, IPlayer player,
        ImmutableArray<JournalItemRequirement> requirements, string? tag, long fee, out CurrencySelection? payment)
    {
        var plan = new CurrencyInventoryPlan(world);
        plan.Include(player);
        foreach (var requirement in requirements)
        {
            Require(world.GetItem(new AssetLocation(requirement.Code)) != null, "Unknown requirement item: " + requirement.Code);
            bool MatchesItem(ItemStack stack) => stack.Item?.Code.ToString() == requirement.Code;
            if (requirement.Consume) plan.Deduct(player, MatchesItem, requirement.Quantity);
            else plan.Reserve(player, MatchesItem, requirement.Quantity);
        }
        payment = fee > 0 ? ApplyWallet(read, player, tag!, fee, plan) : null;
        return plan;
    }

    internal ImmutableSortedDictionary<string, long> ConditionalInventoryValues(JournalReadView read, CurrencyInventoryPlan plan)
        => JournalConditionalInventory.ValueDelta(world, Catalogue(read), JournalConditionalInventory.Slots(plan), funding: true);

    internal CurrencyInventoryPlan PrepareConditionalReturn(JournalReadView read, IPlayer player, ConditionalDebit debit, JournalInventoryOperation operation)
    {
        var plan = new CurrencyInventoryPlan(world);
        plan.Include(player);
        JournalConditionalInventory.ReturnItems(world, Catalogue(read), operation, player, plan);
        foreach (var pair in debit.Amounts)
        {
            var entries = Enabled(read, pair.Key);
            var change = CurrencyMath.MakeChange(entries.Select(e => e.BaseUnits!.Value).ToArray(), pair.Value);
            for (int i = 0; i < entries.Length; i++)
                if (change[i] > 0) plan.Insert(player, CurrencyService.CreateStack(world, entries[i]), change[i]);
        }
        return plan;
    }
}
