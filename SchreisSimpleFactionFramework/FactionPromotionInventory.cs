using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

// Promotion requirements use the same guarded changed-slot plan as other inventory operations.
internal sealed class FactionPromotionInventory
{
    internal CurrencyInventoryPlan Plan { get; }
    private FactionPromotionInventory(IPlayer player) { Plan = new CurrencyInventoryPlan(player.Entity.World); }
    internal static bool Prepare(IPlayer player, List<FactionItemRequirement> items,
        out FactionPromotionInventory plan, out string error)
    {
        plan = new(player); error = "";
        try
        {
            plan.Plan.Include(player);
            foreach (var requirement in items)
            {
                bool Matches(ItemStack stack) => stack.Item?.Code.Equals(new AssetLocation(requirement.ItemCode)) == true;
                if (plan.Plan.Count(player, Matches, requirement.Consume) < requirement.Quantity)
                    throw new InvalidOperationException($"Missing required items: {requirement.Quantity} x {requirement.ItemCode}. Nothing was consumed.");
                if (requirement.Consume) plan.Plan.Deduct(player, Matches, requirement.Quantity);
                else plan.Plan.Reserve(player, Matches, requirement.Quantity);
            }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
    internal void Apply() => Plan.Apply();
    internal void Restore() => Plan.Restore();
    internal void Notify(ICoreServerAPI api) => Plan.Notify(api);
}
