using System;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    internal sealed class FactionCreationInventory
    {
        internal CurrencyInventoryPlan Plan { get; private set; } = null!;
        public static bool TryPrepare(IPlayer player, FactionTypeDefinition type, ItemStack charter,
            CurrencyService currency, string typeId, IWorldAccessor world,
            out FactionCreationInventory plan, out string error)
        {
            plan = new FactionCreationInventory { Plan = new CurrencyInventoryPlan(world) };
            error = "";
            try
            {
                if (!currency.IsLoaded) throw new InvalidOperationException("Currency configuration is unavailable. Ask an administrator to run /currency reload.");
                currency.Journal.EnsureReady(player);
                plan.Plan.Include(player);
                foreach (var requirement in type.Requirements)
                {
                    bool Matches(ItemStack stack) => stack.Item != null && stack.Item.Code.ToString() == requirement.ItemCode;
                    if (plan.Plan.Count(player, Matches, requirement.Consume) < requirement.Quantity)
                        throw new InvalidOperationException("Missing required item: " + requirement.ItemCode);
                    if (requirement.Consume) plan.Plan.Deduct(player, Matches, requirement.Quantity);
                    else plan.Plan.Reserve(player, Matches, requirement.Quantity);
                }
                var cost = currency.FoundingCost(typeId);
                if (cost != null) currency.Prepare(plan.Plan, player, cost);
                plan.Plan.Insert(player, charter, 1, hotbarOnly: true);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
        public void Apply() => Plan.Apply();
        public void Restore() => Plan.Restore();
        public void Notify(ICoreServerAPI api) => Plan.Notify(api);
    }
}
