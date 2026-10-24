using Vintagestory.API.Common;

namespace FactionFramework
{
    public sealed partial class FactionCommands
    {
        private TextCommandResult OnFriendlySeparation(TextCommandCallingArgs args)
        {
            var options = args[1] as string[] ?? System.Array.Empty<string>();
            bool leave = options.Length > 0 && options[0].Equals("leaveparents", System.StringComparison.OrdinalIgnoreCase);
            if (options.Length > (leave ? 2 : 1)) return TextCommandResult.Error("Use /faction separate \"child\" [leaveparents] [confirmation-token].");
            string? token = options.Length > (leave ? 1 : 0) ? options[leave ? 1 : 0] : null;
            return ToChat(factions.SeparateFaction(args.Caller.Player, (string)args[0], false, token, leave));
        }
        private void RegisterSeparationCommands()
        {
            var root = api.ChatCommands.Get("faction");
            root.BeginSubCommand("secede")
                .WithDescription("Preview unilateral secession, membership removals, Mutiny and penalties. Confirm with the displayed token.")
                .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("confirmation token", mandatory: false))
                .HandleWith(factions.AuditedHandler(args => ToChat(factions.SeparateFaction(args.Caller.Player,
                    (string)args[0], true, args[1] as string)), "faction secede")).EndSubCommand();
            foreach (string operation in new[] { "approveseparation", "revokeseparation", "traitor", "cleartraitor" })
            {
                string command = operation;
                root.BeginSubCommand(command)
                    .WithDescription(command is "traitor" or "cleartraitor" ? "Server administrator: inspect or clear an originating traitor tag." : "Immediate parent Leader: approve or revoke friendly separation.")
                    .WithArgs(new FactionQuotedArgumentParser("faction"))
                    .HandleWith(factions.AuditedHandler(args => ToChat(command is "traitor" or "cleartraitor"
                        ? factions.ManageTraitor(args.Caller.Player, (string)args[0], command == "cleartraitor")
                        : factions.ApproveSeparation(args.Caller.Player, (string)args[0], command == "revokeseparation")), "faction " + command))
                    .EndSubCommand();
            }
            root.BeginSubCommand("secessionpolicy")
                .WithDescription("Server administrator: inspect policy, reload its file, or set enabled duration-hours block-admission.")
                .WithArgs(new FactionQuotedOptionsParser("options"))
                .HandleWith(factions.AuditedHandler(args => ToChat(factions.ConfigureSeparation(args.Caller.Player,
                    args[0] as string[] ?? System.Array.Empty<string>())), "faction secessionpolicy")).EndSubCommand();
        }
    }
}
