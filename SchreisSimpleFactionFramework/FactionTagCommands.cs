using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionTagCommands
    {
        private readonly ICoreServerAPI api;
        private readonly FactionTypeService types;

        public FactionTagCommands(
            ICoreServerAPI api,
            FactionTypeService types)
        {
            this.api = api;
            this.types = types;
        }

        // METHODS
        public void Register()
        {
            api.ChatCommands
                .Create("factiontag")
                .WithDescription("Manage charter replacement tags.")
                .RequiresPrivilege(Privilege.controlserver)

                .BeginSubCommand("list")
                    .WithDescription("List configured charter tags.")
                    .HandleWith(OnListTags)
                .EndSubCommand()

                .BeginSubCommand("set")
                    .WithDescription("Add or replace a literal text tag.")
                    .WithArgs(
                        api.ChatCommands.Parsers.Word("name"),
                        api.ChatCommands.Parsers.All("text")
                    )
                    .HandleWith(args => ToChat(
                        types.SetCharterTagText(
                            (string)args[0],
                            (string)args[1])))
                .EndSubCommand()

                .BeginSubCommand("bind")
                    .WithDescription("Bind a tag to a supported dynamic source.")
                    .WithArgs(
                        api.ChatCommands.Parsers.Word("name"),
                        api.ChatCommands.Parsers.Word("source")
                    )
                    .HandleWith(args => ToChat(
                        types.BindCharterTagSource(
                            (string)args[0],
                            (string)args[1])))
                .EndSubCommand()

                .BeginSubCommand("remove")
                    .WithDescription("Remove a charter tag definition.")
                    .WithArgs(
                        api.ChatCommands.Parsers.Word("name")
                    )
                    .HandleWith(args => ToChat(
                        types.RemoveCharterTag(
                            (string)args[0])))
                .EndSubCommand();
        }

        private TextCommandResult OnListTags(TextCommandCallingArgs args)
        {
            if (!types.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction configuration is unavailable.");
            }

            var tags = types.GetCharterTags();

            if (tags.Count == 0)
            {
                return TextCommandResult.Success(
                    "No charter tags are configured.");
            }

            var lines = new List<string>
    {
        "Configured charter tags:"
    };

            foreach (var entry in tags)
            {
                string placeholder = "{" + entry.Key + "}";
                CharterTagDefinition definition = entry.Value;

                if (definition.Text != null)
                {
                    lines.Add(
                        $"{placeholder} | Text: \"{definition.Text}\"");
                }
                else
                {
                    lines.Add(
                        $"{placeholder} | Source: {definition.Source}");
                }
            }

            return TextCommandResult.Success(
                string.Join("\n", lines));
        }

        private static TextCommandResult ToChat(
            FactionOperationResult result)
        {
            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }
        //END METHODS
    }
}