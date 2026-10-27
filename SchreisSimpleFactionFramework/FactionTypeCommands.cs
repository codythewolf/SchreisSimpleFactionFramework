using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionTypeCommands
    {
        private readonly ICoreServerAPI api;
        private readonly FactionTypeService types;
        private readonly FactionRequirementService requirements;

        public FactionTypeCommands(ICoreServerAPI api, FactionTypeService types,
            FactionRequirementService requirements)
        {
            this.api = api;
            this.types = types;
            this.requirements = requirements;
        }

        public void Register()
        {
            api.ChatCommands

                /* /factiontype */
                .Create("factiontype")
                .WithAlias("ftype")
                .WithDescription("Manage faction type definitions.")
                .RequiresPrivilege(Privilege.controlserver)
                
                /* /factiontype list */
                .BeginSubCommand("list")
                    .WithDescription("List configured faction types.")
                    .HandleWith(OnListTypes)
                .EndSubCommand()

                /* /factiontype reload */
                .BeginSubCommand("reload")
                    .WithDescription("Reload faction types from the config file.")
                    .HandleWith(args => ToChat(types.Reload()))
                .EndSubCommand()

                /* /factiontype create */
                .BeginSubCommand("create")
                    .WithDescription("Create a faction type with default settings.")
                    .WithArgs(api.ChatCommands.Parsers.Word("id"))
                    .HandleWith(args => ToChat(types.CreateType((string)args[0])))
                .EndSubCommand()

                /* /factiontype set */
                .BeginSubCommand("set")
                    .WithDescription("Change a faction type property.")
                    .WithArgs(
                        api.ChatCommands.Parsers.Word("id"),
                        api.ChatCommands.Parsers.Word("property"),
                        api.ChatCommands.Parsers.All("value")
                    )
                    .HandleWith(args => ToChat(types.SetProperty((string)args[0], (string)args[1], (string)args[2])))
                .EndSubCommand()

                /* /factiontype show */
                .BeginSubCommand("show")
                    .WithDescription("Show all settings for a faction type.")
                    .WithArgs(api.ChatCommands.Parsers.Word("id"))
                    .HandleWith(OnShowType)
                .EndSubCommand()

                /* /factiontype requirement */
                .BeginSubCommand("requirement")
                    .WithAlias("req")
                    .WithDescription("Manage faction creation requirements.")

                    /* /factiontype requirement set */
                    .BeginSubCommand("set")
                        .WithAlias("add", "update")
                        .WithDescription("Add or update an item requirement.")
                        .WithArgs(
                            api.ChatCommands.Parsers.Word("type"),
                            api.ChatCommands.Parsers.Word("itemcode"),
                            api.ChatCommands.Parsers.Int("quantity"),
                            api.ChatCommands.Parsers.WordRange(
                                "mode", "consume", "keep"
                            )
                        )
                        .HandleWith(args => ToChat(types.SetRequirement((string)args[0], (string)args[1], (int)args[2], (string)args[3] == "consume")))
                    .EndSubCommand()

                    /* /factiontype requirement remove */
                    .BeginSubCommand("remove")
                        .WithAlias("delete")
                        .WithDescription("Remove an item requirement.")
                        .WithArgs(
                            api.ChatCommands.Parsers.Word("type"),
                            api.ChatCommands.Parsers.Word("itemcode")
                        )
                        .HandleWith(args => ToChat(types.RemoveRequirement((string)args[0], (string)args[1])))
                    .EndSubCommand()

                    /* /factiontype requirement check */
                    .BeginSubCommand("check")
                        .WithAlias("checkreqs", "checkcosts")
                        .WithDescription("Check that required items exist.")
                        .WithArgs(api.ChatCommands.Parsers.Word("type"))
                        .HandleWith(OnCheckRequirements)
                    .EndSubCommand()

                .EndSubCommand();
        }

        private TextCommandResult OnListTypes(TextCommandCallingArgs args)
        {
            if (!types.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction configuration failed to load. Check the server log."
                );
            }

            var definitions = types.GetTypes();

            if (definitions.Count == 0)
            {
                return TextCommandResult.Success(
                    "No faction types are configured."
                );
            }

            var lines = new List<string>();

            foreach (var entry in definitions)
            {
                FactionTypeDefinition type = entry.Value;
                string status = type.Enabled ? "enabled" : "disabled";

                lines.Add(
                    $"{entry.Key}: {type.DisplayName}"
                    + $" | Max members: {type.MaxMembers}"
                    + $" | {status}"
                );
            }

            return TextCommandResult.Success(string.Join("\n", lines));
        }

        private TextCommandResult OnShowType(TextCommandCallingArgs args)
        {
            if (!types.IsLoaded)
            {
                return TextCommandResult.Error(
                    "No valid configuration is loaded. "
                    + "Fix the config file and run /factiontype reload first."
                );
            }

            string id = (string)args[0];

            if (!types.TryGetType(id, out var type))
            {
                return TextCommandResult.Error(
                    $"Faction type '{id}' does not exist. "
                    + "Use /factiontype list to see available IDs."
                );
            }

            var lines = new List<string>
            {
                $"Faction type: {id}",
                $"Display name: {type.DisplayName}",
                $"Enabled: {type.Enabled}",
                $"Category: {type.Category}",
                $"AllowedParentTypeIds: {string.Join(", ", type.AllowedParentTypeIds)}",
                $"ChildFoundingApprovalLifetimeMinutes: {type.ChildFoundingApprovalLifetimeMinutes}",
                $"ParentAdmissionApprovalLifetimeMinutes: {type.ParentAdmissionApprovalLifetimeMinutes}",
                $"AffiliationApprovalLifetimeMinutes: {type.AffiliationApprovalLifetimeMinutes}",
                $"LeadershipNominationLifetimeMinutes: {type.LeadershipNominationLifetimeMinutes}",
                $"Maximum direct members: {type.MaxMembers}",
                $"InvitationLifetimeMinutes: {type.InvitationLifetimeMinutes}",
                $"Charter title: {type.CharterTitle}",
                $"Charter text: {type.CharterText}"
            };

            if (type.Requirements.Count == 0)
            {
                lines.Add("Creation requirements: none");
            }
            else
            {
                lines.Add("Creation requirements:");

                foreach (var requirement in type.Requirements)
                {
                    string action = requirement.Consume
                        ? "consumed"
                        : "required but kept";

                    lines.Add(
                        $"- {requirement.Quantity} x {requirement.ItemCode}"
                        + $" ({action})"
                    );
                }
            }

            var currencyCost = requirements.Currency?.FoundingCost(id);
            if (currencyCost != null) lines.Add($"Currency founding cost: {requirements.Currency!.FormatAmount(currencyCost.CurrencyId, currencyCost.BaseUnits)} (consumed).");
            return TextCommandResult.Success(string.Join("\n", lines));
        }

        private TextCommandResult OnCheckRequirements(
            TextCommandCallingArgs args)
        {
            if (!types.IsLoaded)
            {
                return TextCommandResult.Error(
                    "No valid configuration is loaded. "
                    + "Fix the config file and run /factiontype reload first."
                );
            }

            string id = (string)args[0];

            if (!types.TryGetType(id, out var type))
            {
                return TextCommandResult.Error(
                    $"Faction type '{id}' does not exist."
                );
            }

            return ToChat(requirements.CheckConfiguredItems(id, type));
        }

        private static TextCommandResult ToChat(FactionOperationResult result)
        {
            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }
    }
}

