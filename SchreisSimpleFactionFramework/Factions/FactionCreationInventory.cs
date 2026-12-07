using System;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    internal sealed class FactionCreationInventory
    {
        internal CurrencyInventoryPlan Plan { get; private set; } = null!;
        internal CurrencySelection? Payment { get; private set; }

        public static bool TryPrepare(IPlayer player, FactionTypeDefinition type, ItemStack charter,
            CurrencyService currency, string typeId, IWorldAccessor world,
            out FactionCreationInventory plan, out string error, JournalGameplayFees? fees = null, ItemSlot? blankCharterSlot = null)
        {
            plan = new FactionCreationInventory { Plan = new CurrencyInventoryPlan(world) };
            error = "";
            try
            {
                if (fees == null && !currency.IsLoaded) throw new InvalidOperationException("Currency configuration is unavailable. Ask an administrator to run /currency reload.");
                if (fees == null) currency.Journal.EnsureReady(player);
                else fees.RequireInventory(player);
                plan.Plan.Include(player, blankCharterSlot);
                foreach (var requirement in type.Requirements)
                {
                    bool Matches(ItemStack stack) => stack.Item != null && stack.Item.Code.ToString() == requirement.ItemCode;
                    if (plan.Plan.Count(player, Matches, requirement.Consume) < requirement.Quantity)
                        throw new InvalidOperationException("Missing required item: " + requirement.ItemCode);
                    if (requirement.Consume) plan.Plan.Deduct(player, Matches, requirement.Quantity);
                    else plan.Plan.Reserve(player, Matches, requirement.Quantity);
                }
                var cost = fees == null ? currency.FoundingCost(typeId) : fees.FoundingCost(typeId);
                if (cost != null)
                    plan.Payment = fees == null ? currency.Prepare(plan.Plan, player, cost) : fees.PrepareWallet(plan.Plan, player, cost);

                if (blankCharterSlot == null)
                    plan.Plan.Insert(player, charter, 1, hotbarOnly: true);
                else
                {
                    // The held blank pays for the document itself. Other items pay the configured founding costs.
                    plan.Plan.IncludeSlot(player, blankCharterSlot);
                    plan.Plan.DeductSlot(player, blankCharterSlot, 1);
                    plan.Plan.InsertSlot(player, blankCharterSlot, charter, 1);
                }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
        public void Apply() => Plan.Apply();
        public void Restore() => Plan.Restore();
        public void Notify(ICoreServerAPI api) => Plan.Notify(api);
    }
}
