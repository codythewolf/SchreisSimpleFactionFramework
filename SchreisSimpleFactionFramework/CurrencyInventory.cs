using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class CurrencySlotRecord
{
    public string PlayerUid { get; set; } = "";
    public string Inventory { get; set; } = "";
    public int Index { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
}

// All requirements, currency, change, recipient output and charter share one virtual inventory.
// Nothing is written to native slots until the entire operation has been prepared.
public sealed class CurrencyInventoryPlan
{
    private sealed class Entry
    {
        public IPlayer Player = null!;
        public string Inventory = "";
        public int Index;
        public ItemSlot Slot = null!;
        public ItemStack? Before;
        public ItemStack? After;
        public int Reserved;
    }
    private readonly List<Entry> entries = new();
    private readonly IWorldAccessor world;
    public CurrencyInventoryPlan(IWorldAccessor world) { this.world = world; }

    public void Include(IPlayer player)
    {
        if (entries.Any(e => e.Player.PlayerUID == player.PlayerUID)) return;
        foreach (string name in new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName })
        {
            var inventory = player.InventoryManager.GetOwnInventory(name)
                ?? throw new InvalidOperationException("Carried inventories are not ready.");
            for (int i = 0; i < inventory.Count; i++)
            {
                var slot = inventory[i];
                if (slot == null || slot is ItemSlotBackpack) continue;
                entries.Add(new Entry { Player = player, Inventory = name, Index = i, Slot = slot,
                    Before = slot.Itemstack?.Clone(), After = slot.Itemstack?.Clone() });
            }
        }
    }

    public long Count(IPlayer player, System.Func<ItemStack, bool> matches, bool removable = true) =>
        entries.Where(e => e.Player.PlayerUID == player.PlayerUID && e.After != null
            && (!removable || e.Slot.CanTake()) && matches(e.After)).Sum(e => (long)e.After!.StackSize - (removable ? e.Reserved : 0));

    public void Reserve(IPlayer player, System.Func<ItemStack, bool> matches, long quantity)
    {
        foreach (var entry in entries.Where(e => e.Player.PlayerUID == player.PlayerUID))
        {
            if (quantity == 0) break;
            if (entry.After == null || !matches(entry.After)) continue;
            int reserve = (int)Math.Min(quantity, entry.After.StackSize - entry.Reserved);
            entry.Reserved += reserve; quantity -= reserve;
        }
        if (quantity != 0) throw new InvalidOperationException("Missing retained requirement items.");
    }

    public void Deduct(IPlayer player, System.Func<ItemStack, bool> matches, long quantity)
    {
        foreach (var entry in entries.Where(e => e.Player.PlayerUID == player.PlayerUID))
        {
            if (quantity == 0) break;
            if (entry.After == null || !entry.Slot.CanTake() || !matches(entry.After)) continue;
            int take = (int)Math.Min(quantity, entry.After.StackSize - entry.Reserved);
            entry.After.StackSize -= take; quantity -= take;
            if (entry.After.StackSize == 0) entry.After = null;
        }
        if (quantity != 0) throw new InvalidOperationException("Not enough removable payment items.");
    }

    public void Insert(IPlayer player, ItemStack template, long quantity, bool hotbarOnly = false)
    {
        if (quantity < 0) throw new InvalidOperationException("Invalid output quantity.");
        var source = new DummySlot(template);
        for (int pass = 0; pass < 2 && quantity > 0; pass++)
        foreach (var entry in entries.Where(e => e.Player.PlayerUID == player.PlayerUID
            && (!hotbarOnly || e.Inventory == GlobalConstants.hotBarInvClassName)))
        {
            var current = entry.After;
            if ((pass == 0 && current == null) || (pass == 1 && current != null)) continue;
            if (!entry.Slot.CanHold(source) || (current != null && !current.Equals(world, template, Array.Empty<string>()))) continue;
            int maximum = Math.Min(template.Collectible.MaxStackSize, entry.Slot.MaxSlotStackSize);
            int room = maximum - (current?.StackSize ?? 0);
            if (room <= 0) continue;
            int add = (int)Math.Min(quantity, room);
            if (current == null) { current = template.Clone(); current.StackSize = 0; entry.After = current; }
            current.StackSize += add; quantity -= add;
            if (quantity == 0) return;
        }
        if (quantity != 0) throw new InvalidOperationException(hotbarOnly
            ? "Leave room in your hotbar for the charter. Nothing was consumed."
            : "Insufficient inventory space for change or recipient payment. Nothing was consumed.");
    }

    private sealed class StackSnapshot
    {
        public StackSnapshot() { }
        public string Code { get; set; } = "";
        public bool IsItem { get; set; }
        public int Quantity { get; set; }
        public string Attributes { get; set; } = "";
    }

    // Store stable asset codes rather than runtime item IDs, which can change after a mod update.
    public static string? Encode(ItemStack? stack)
    {
        if (stack == null) return null;
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, true)) stack.Attributes.ToBytes(writer);
        return JsonSerializer.Serialize(new StackSnapshot { Code = stack.Collectible.Code.ToString(),
            IsItem = stack.Item != null, Quantity = stack.StackSize, Attributes = Convert.ToBase64String(buffer.ToArray()) });
    }
    public static ItemStack? Decode(string? data, IWorldAccessor world)
    {
        if (data == null) return null;
        var snapshot = JsonSerializer.Deserialize<StackSnapshot>(data) ?? throw new InvalidOperationException("Invalid journal stack.");
        CollectibleObject? collectible = snapshot.IsItem ? world.GetItem(new AssetLocation(snapshot.Code)) : world.GetBlock(new AssetLocation(snapshot.Code));
        if (collectible == null || snapshot.Quantity < 1) throw new InvalidOperationException("A journal item no longer resolves.");
        var stack = new ItemStack(collectible, snapshot.Quantity);
        stack.Attributes = TreeAttribute.CreateFromBytes(Convert.FromBase64String(snapshot.Attributes));
        return stack;
    }

    public List<CurrencySlotRecord> Records() => entries.Where(e => Encode(e.Before) != Encode(e.After))
        .Select(e => new CurrencySlotRecord { PlayerUid = e.Player.PlayerUID, Inventory = e.Inventory,
            Index = e.Index, Before = Encode(e.Before), After = Encode(e.After) }).ToList();

    public void ValidateUnchanged()
    {
        foreach (var entry in entries)
            if (Encode(entry.Slot.Itemstack) != Encode(entry.Before))
                throw new InvalidOperationException("Inventory changed while preparing payment. Retry the command.");
    }
    public void Apply() { ValidateUnchanged(); foreach (var e in entries) e.Slot.Itemstack = e.After?.Clone(); }
    public void Restore() { foreach (var e in entries) e.Slot.Itemstack = e.Before?.Clone(); }
    public void Notify(ICoreServerAPI api)
    {
        foreach (var e in entries.Where(e => Encode(e.Before) != Encode(e.After)))
            try { e.Slot.MarkDirty(); }
            catch (Exception ex) { api.Logger.Error("[FactionFramework] Inventory notification failed: " + ex); }
    }
}

