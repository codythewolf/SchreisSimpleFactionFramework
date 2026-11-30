using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Config;

namespace FactionFramework
{
    public sealed class FactionRequirementService
    {
        private readonly ICoreServerAPI api;
        public CurrencyService? Currency { get; set; }

        public FactionRequirementService(ICoreServerAPI api)
        {
            this.api = api;
        }

        public bool TryValidateItem(
            string itemCode,
            out string error)
        {
            error = "";

            if (string.IsNullOrWhiteSpace(itemCode)
                || !System.Text.RegularExpressions.Regex.IsMatch(
                    itemCode,
                    @"\A[a-z0-9_-]+:[a-z0-9_./-]+\z"))
            {
                error = "Use a lowercase item code in domain:code format.";
                return false;
            }

            var location = new AssetLocation(itemCode);
            var item = api.World.GetItem(location);

            if (item == null)
            {
                error = $"Item '{itemCode}' was not found. "
                    + "Check the code and whether its providing mod is installed.";

                return false;
            }

            return true;
        }

        public long CountCarriedItem(IPlayer player, AssetLocation itemCode)
        {
            long total = 0;

            string[] inventoryNames =
            {
                GlobalConstants.hotBarInvClassName,
                GlobalConstants.backpackInvClassName
            };

            foreach (string inventoryName in inventoryNames)
            {
                var inventory =
                    player.InventoryManager.GetOwnInventory(inventoryName);

                if (inventory == null)
                {
                    continue;
                }

                for (int index = 0; index < inventory.Count; index++)
                {
                    var slot = inventory[index];

                    if (slot == null || slot.Empty || slot is ItemSlotBackpack)
                    {
                        continue;
                    }

                    var stack = slot.Itemstack;

                    // Requirements currently support items, not blocks.
                    if (stack.Item != null
                        && stack.Item.Code.Equals(itemCode))
                    {
                        total += stack.StackSize;
                    }
                }
            }

            return total;
        }

        public FactionOperationResult CheckConfiguredItems(
            string id, FactionTypeDefinition type)
        {
            if (type.Requirements.Count == 0 && Currency?.FoundingCost(id) == null)
            {
                return FactionOperationResult.Success(
                    $"Faction type '{id}' has no item requirements."
                );
            }

            var lines = new List<string>
            {
                $"Checking requirements for '{id}':"
            };

            int missingCount = 0;

            foreach (var requirement in type.Requirements)
            {
                if (TryValidateItem(
                    requirement.ItemCode, out string error))
                {
                    lines.Add($"OK: {requirement.ItemCode}");
                }
                else
                {
                    missingCount++;
                    lines.Add("ERROR: " + error);
                }
            }

            lines.Add(
                missingCount == 0
                    ? "All required item codes were found."
                    : $"{missingCount} requirement(s) could not be resolved."
            );

            string message = string.Join("\n", lines);

            return missingCount == 0
                ? FactionOperationResult.Success(message)
                : FactionOperationResult.Error(message);
        }

        public FactionOperationResult CheckPlayerRequirements(
            IPlayer player, string id, FactionTypeDefinition type)
            => CheckPlayerRequirements(player, id, type, null);

        internal FactionOperationResult CheckPlayerRequirements(
            IPlayer player, string id, FactionTypeDefinition type, EconomyJournal.JournalGameplayFees? fees)
        {
            if (!type.Enabled)
            {
                return FactionOperationResult.Error(
                    $"Faction type '{id}' is disabled for new creations."
                );
            }

            var cost = fees == null ? Currency?.FoundingCost(id) : fees.FoundingCost(id);
            if (type.Requirements.Count == 0 && cost == null)
            {
                return FactionOperationResult.Success(
                    $"'{type.DisplayName}' has no configured item requirements. "
                    + "No faction was created."
                );
            }

            // Check all configured codes before inspecting quantities.
            foreach (var requirement in type.Requirements)
            {
                if (!TryValidateItem(
                    requirement.ItemCode, out string error))
                {
                    return FactionOperationResult.Error(
                        "This faction type has an invalid requirement: "
                        + error
                        + " Ask an administrator to correct it."
                    );
                }
            }

            var lines = new List<string>
            {
                $"Requirements for {type.DisplayName}:"
            };

            bool allMet = true;

            foreach (var requirement in type.Requirements)
            {
                var itemCode = new AssetLocation(requirement.ItemCode);
                long carried = CountCarriedItem(player, itemCode);
                long missing = Math.Max(0L, requirement.Quantity - carried);

                string mode = requirement.Consume
                    ? "consumed on creation"
                    : "kept";

                if (missing > 0)
                {
                    allMet = false;
                }

                lines.Add(
                    $"{requirement.ItemCode}: "
                    + $"need {requirement.Quantity}, carrying {carried}, "
                    + $"missing {missing} ({mode})"
                );
            }

            if (Currency != null || fees != null)
            {
                try
                {
                    if (fees == null && !Currency!.IsLoaded) throw new InvalidOperationException("Currency configuration is unavailable.");
                    if (cost != null)
                    {
                        var inventory = new CurrencyInventoryPlan(api.World);
                        inventory.Include(player);
                        foreach (var item in type.Requirements)
                            if (item.Consume) inventory.Deduct(player, stack => stack.Item != null && stack.Item.Code.ToString() == item.ItemCode, item.Quantity);
                            else inventory.Reserve(player, stack => stack.Item != null && stack.Item.Code.ToString() == item.ItemCode, item.Quantity);
                        var selection = fees == null ? Currency!.Prepare(inventory, player, cost) : fees.PrepareWallet(inventory, player, cost);
                        string Format(long value) => fees == null ? Currency!.FormatAmount(cost.CurrencyId, value) : fees.FormatAmount(cost.CurrencyId, value);
                        lines.Add($"Currency: {Format(cost.BaseUnits)}; deduct {Format(selection.Paid)}, change {Format(selection.Change)}.");
                    }
                }
                catch (Exception ex) { allMet = false; lines.Add("Currency: " + ex.Message); }
            }

            lines.Add(
                allMet
                    ? "All item requirements are met."
                    : "You are missing required items."
            );

            lines.Add("No items were consumed and no faction was created.");

            string message = string.Join("\n", lines);

            return allMet
                ? FactionOperationResult.Success(message)
                : FactionOperationResult.Error(message);
        }
    }
}
