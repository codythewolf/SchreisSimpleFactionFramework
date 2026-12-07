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
        public bool WriteAttempted;
    }
    private readonly List<Entry> entries = new();
    private readonly IWorldAccessor world;
    private bool applicationStarted;
    public CurrencyInventoryPlan(IWorldAccessor world) { this.world = world; }

    public void Include(IPlayer player) => Include(player, null);

    internal void Include(IPlayer player, ItemSlot? excludedSlot)
    {
        if (entries.Any(e => e.Player.PlayerUID == player.PlayerUID)) return;
        foreach (string name in new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName })
        {
            var inventory = player.InventoryManager.GetOwnInventory(name)
                ?? throw new InvalidOperationException("Carried inventories are not ready.");
            for (int i = 0; i < inventory.Count; i++)
            {
                var slot = inventory[i];
                if (slot == null || slot is ItemSlotBackpack || ReferenceEquals(slot, excludedSlot)) continue;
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
    public void DeductSlot(IPlayer player, ItemSlot slot, long quantity)
    {
        var entry = entries.SingleOrDefault(e => e.Player.PlayerUID == player.PlayerUID && ReferenceEquals(e.Slot, slot))
            ?? throw new InvalidOperationException("Selected slot is outside the prepared carried inventory.");
        if (quantity < 1 || entry.After == null || !slot.CanTake() || quantity > entry.After.StackSize - entry.Reserved)
            throw new InvalidOperationException("Selected stack has insufficient removable items.");
        entry.After.StackSize -= (int)quantity; if (entry.After.StackSize == 0) entry.After = null;
    }
    public void IncludeSlot(IPlayer player, ItemSlot slot)
    {
        if (entries.Any(e => ReferenceEquals(e.Slot, slot) && e.Player.PlayerUID == player.PlayerUID)) return;
        var inventory = slot.Inventory ?? throw new InvalidOperationException("Slot has no inventory.");
        if (!ReferenceEquals(player.InventoryManager.GetOwnInventory(inventory.ClassName), inventory)) throw new InvalidOperationException("Slot is not owned by this player.");
        int index = inventory.GetSlotId(slot); if (index < 0 || slot is ItemSlotBackpack) throw new InvalidOperationException("Invalid owned slot.");
        entries.Add(new Entry { Player = player, Inventory = inventory.ClassName, Index = index, Slot = slot, Before = slot.Itemstack?.Clone(), After = slot.Itemstack?.Clone() });
    }
    internal void Replace(IPlayer player, ItemSlot slot, string? expected, string? replacement)
    {
        IncludeSlot(player, slot);
        var entry = entries.Single(e => ReferenceEquals(e.Slot, slot));
        if (Encode(entry.Before) != expected) throw new RecoveryRequiredException("The fee outcome cannot be reversed without overwriting a changed inventory slot.");
        var target = Decode(replacement, world);
        if (target != null && (target.StackSize > Math.Min(target.Collectible.MaxStackSize, slot.MaxSlotStackSize)
            || !slot.CanHold(new DummySlot(target))))
            throw new RecoveryRequiredException("The original fee stack no longer fits its recorded slot.");
        entry.After = target;
    }
    public long InsertCapacity(IPlayer player, ItemStack template)
    {
        var source = new DummySlot(template);
        return entries.Where(e => e.Player.PlayerUID == player.PlayerUID && e.Slot.CanHold(source) && (e.After == null || e.After.Equals(world, template, Array.Empty<string>())))
            .Sum(e => (long)Math.Max(0, Math.Min(template.Collectible.MaxStackSize, e.Slot.MaxSlotStackSize) - (e.After?.StackSize ?? 0)));
    }
    public void InsertSlot(IPlayer player, ItemSlot slot, ItemStack template, long quantity)
    {
        IncludeSlot(player, slot); var entry = entries.Single(e => ReferenceEquals(e.Slot, slot));
        if (quantity < 1 || quantity > int.MaxValue || !slot.CanHold(new DummySlot(template)) || (entry.After != null && !entry.After.Equals(world, template, Array.Empty<string>()))) throw new InvalidOperationException("Cursor cannot accept these coins.");
        int room = Math.Min(template.Collectible.MaxStackSize, slot.MaxSlotStackSize) - (entry.After?.StackSize ?? 0);
        if (quantity > room) throw new InvalidOperationException("Insufficient cursor capacity.");
        if (entry.After == null) { entry.After = template.Clone(); entry.After.StackSize = 0; }
        entry.After.StackSize += (int)quantity;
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
            if (!SameSlot(entry) || Encode(entry.Slot.Itemstack) != Encode(entry.Before))
                throw new InvalidOperationException("Inventory changed while preparing payment. Retry the command.");
    }
    private static bool Changed(Entry entry) => Encode(entry.Before) != Encode(entry.After);
    private static bool SameSlot(Entry entry)
    {
        var inventory = entry.Player.InventoryManager.GetOwnInventory(entry.Inventory);
        return inventory != null && entry.Index < inventory.Count && ReferenceEquals(inventory[entry.Index], entry.Slot);
    }
    public void Apply()
    {
        if (applicationStarted) throw new InvalidOperationException("An inventory plan cannot be applied twice.");
        ValidateUnchanged();
        var writes = entries.Where(Changed).Select(e => (Entry: e, Target: e.After?.Clone())).ToArray();
        applicationStarted = true;
        foreach (var write in writes)
        {
            var entry = write.Entry;
            if (!SameSlot(entry) || Encode(entry.Slot.Itemstack) != Encode(entry.Before))
                throw new InvalidOperationException("Inventory changed while applying payment.");
            // A setter may throw after accepting the stack. Restore checks its exact before/after image.
            entry.WriteAttempted = true;
            entry.Slot.Itemstack = write.Target;
        }
    }
    public void Restore()
    {
        var writes = entries.Where(e => e.WriteAttempted).ToArray();
        foreach (var entry in writes)
        {
            string? current = Encode(entry.Slot.Itemstack);
            if (!SameSlot(entry) || (current != Encode(entry.Before) && current != Encode(entry.After)))
                throw new RecoveryRequiredException("Inventory restoration found an unexpected slot image or layout. Nothing was overwritten; administrator review required.");
        }
        var targets = writes.Select(e => (Entry: e, Target: e.Before?.Clone())).ToArray();
        foreach (var target in targets)
        {
            if (Encode(target.Entry.Slot.Itemstack) == Encode(target.Entry.Before)) continue;
            if (!SameSlot(target.Entry) || Encode(target.Entry.Slot.Itemstack) != Encode(target.Entry.After))
                throw new RecoveryRequiredException("Inventory changed during restoration; administrator review required.");
            target.Entry.Slot.Itemstack = target.Target;
        }
    }
    public void Notify(ICoreServerAPI api)
    {
        foreach (var e in entries.Where(e => e.WriteAttempted))
            try { e.Slot.MarkDirty(); }
            catch (Exception ex) { api.Logger.Error("[FactionFramework] Inventory notification failed: " + ex); }
    }
}

