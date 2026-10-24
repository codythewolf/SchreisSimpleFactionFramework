using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework
{
    // A synchronous main-thread plan: validate all requirements before touching any slot.
    internal sealed class FactionPromotionInventory
    {
        private readonly List<(ItemSlot Slot, ItemStack Before, ItemStack? After)> changes = new();
        internal static bool Prepare(IPlayer player, List<FactionItemRequirement> items,
            out FactionPromotionInventory plan, out string error)
        {
            plan = new();
            error = "";
            var slots = new List<ItemSlot>();
            foreach (string name in new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName })
            {
                var inventory = player.InventoryManager.GetOwnInventory(name);
                if (inventory == null) { error = "Your carried inventories are not ready."; return false; }
                foreach (var slot in inventory)
                    if (slot != null && slot is not ItemSlotBackpack && !slot.Empty) slots.Add(slot);
            }
            foreach (var requirement in items)
            {
                var location = new AssetLocation(requirement.ItemCode);
                var matching = slots.Where(s => s.Itemstack?.Item?.Code.Equals(location) == true).ToList();
                if (matching.Sum(s => (long)s.Itemstack!.StackSize) < requirement.Quantity)
                { error = $"Missing required items: {requirement.Quantity} × {requirement.ItemCode}. Nothing was consumed."; return false; }
                if (!requirement.Consume) continue;
                int remaining = requirement.Quantity;
                foreach (var slot in matching)
                {
                    if (remaining == 0) break;
                    var before = slot.Itemstack!.Clone();
                    int take = Math.Min(remaining, before.StackSize);
                    var after = before.Clone();
                    after.StackSize -= take;
                    plan.changes.Add((slot, before, after.StackSize == 0 ? null : after));
                    remaining -= take;
                }
            }
            return true;
        }
        internal void Apply()
        {
            foreach (var c in changes) c.Slot.Itemstack = c.After?.Clone();
        }
        internal void Restore()
        {
            foreach (var c in changes) c.Slot.Itemstack = c.Before.Clone();
        }
        internal void Notify(ICoreServerAPI api)
        {
            foreach (var c in changes)
                try { c.Slot.MarkDirty(); }
                catch (Exception ex) { api.Logger.Warning("[FactionFramework] Could not refresh promotion inventory: " + ex.Message); }
        }
    }
}
