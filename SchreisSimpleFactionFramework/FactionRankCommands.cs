using System;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework
{
    public sealed partial class FactionCommands
    {
        private void RegisterRankCommands()
        {
            var root = api.ChatCommands.Get("faction");
            foreach (string command in new[] { "rank", "ranks", "setrank", "config", "access", "audit", "promotion", "submitpromotion", "childleader", "approvechildleader", "revokechildleader" })
            {
                string operation = command;
                string description = command switch
                {
                    "ranks" => "List ranks, precedence, entry rank and delegated permissions: faction name.",
                    "childleader" => "Configure direct child leaders' parent rank: parent preview rank; then set rank preview token.",
                    "approvechildleader" => "Approve a nominated child successor's exact parent rank: child faction name.",
                    "revokechildleader" => "Withdraw a child successor's parent-rank approval: child faction name.",
                    "rank" => "Configure ranks: faction action rank or name options. Actions: create, rename, precedence, permission, assignable, entry, previewdelete, delete.",
                    "setrank" => "Assign a direct member's rank: faction player rank name or ID.",
                    "config" => "Configure a faction: faction Name/Description/CharterTitle/CharterText/InvitationLifetimeMinutes value.",
                    "access" => "Explain your access: faction. Leaders/admins may add player.",
                    "promotion" => "Inspect or configure automatic promotion: faction enabled/membershipminutes/serverminutes/item/removeitem/clearitems options.",
                    "submitpromotion" => "Fulfil your promotion requirements: faction. Items are consumed only if all conditions pass and promotion completes.",
                    _ => "Inspect faction administrative history: faction optional page. Server admins may use * for global history."
                };
                ICommandArgumentParser[] arguments = command switch
                {
                    "setrank" => new ICommandArgumentParser[] { new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedArgumentParser("player", last: false), new FactionQuotedArgumentParser("rank") },
                    "config" => new ICommandArgumentParser[] { new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedArgumentParser("setting", last: false), new FactionQuotedArgumentParser("value") },
                    "access" => new ICommandArgumentParser[] { new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedArgumentParser("player", mandatory: false) },
                    "audit" => new ICommandArgumentParser[] { new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedArgumentParser("page", mandatory: false) },
                    "rank" or "promotion" or "childleader" => new ICommandArgumentParser[] { new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("options") },
                    _ => new ICommandArgumentParser[] { new FactionQuotedArgumentParser("faction") }
                };
                root.BeginSubCommand(command)
                    .WithDescription(description)
                    .WithArgs(arguments)
                    .HandleWith(factions.AuditedHandler(args => OnRankOperation(args, operation), "faction " + operation))
                    .EndSubCommand();
            }
        }

        private TextCommandResult OnRankOperation(TextCommandCallingArgs args, string operation)
        {
            string[] parts = operation switch
            {
                "rank" or "promotion" or "childleader" => new[] { (string)args[0] }.Concat(args[1] as string[] ?? Array.Empty<string>()).ToArray(),
                "setrank" or "config" => new[] { (string)args[0], (string)args[1], (string)args[2] },
                "access" or "audit" => args[1] is string option ? new[] { (string)args[0], option } : new[] { (string)args[0] },
                _ => new[] { (string)args[0] }
            };
            if (parts.Any(p => string.IsNullOrWhiteSpace(p))) return TextCommandResult.Error("Faction names and options must be nonempty. Enclose values containing spaces in double quotes.");
            var actor = args.Caller.Player;
            FactionOperationResult result;
            switch (operation)
            {
                case "ranks" when parts.Length == 1: result = factions.DescribeRanks(actor, parts[0]); break;
                case "childleader": result = factions.ChildLeaderPolicy(actor, parts[0], parts.Skip(1).ToArray()); break;
                case "approvechildleader" when parts.Length == 1: result = factions.ApproveChildLeader(actor, parts[0], false); break;
                case "revokechildleader" when parts.Length == 1: result = factions.ApproveChildLeader(actor, parts[0], true); break;
                case "rank" when parts.Length >= 2: result = factions.ConfigureRanks(actor, parts[0], parts.Skip(1).ToArray()); break;
                case "setrank" when parts.Length == 3: result = factions.AssignRank(actor, parts[0], parts[1], parts[2]); break;
                case "config" when parts.Length == 3: result = factions.ConfigureFaction(actor, parts[0], parts[1], parts[2]); break;
                case "access" when parts.Length <= 2: result = factions.DescribeAccess(actor, parts[0], parts.Length == 2 ? parts[1] : null); break;
                case "promotion": result = parts.Length == 1 ? factions.InspectPromotion(actor, parts[0])
                    : factions.ConfigurePromotion(actor, parts[0], parts.Skip(1).ToArray()); break;
                case "submitpromotion" when parts.Length == 1 && actor is Vintagestory.API.Server.IServerPlayer player:
                    result = factions.SubmitPromotion(player, parts[0]); break;
                case "audit" when parts.Length <= 2:
                    int page = 1;
                    if (parts.Length == 2 && (!int.TryParse(parts[1], out page) || page < 1)) return TextCommandResult.Error("Page must be positive.");
                    result = factions.ReadAudit(actor, parts[0], page); break;
                default: return TextCommandResult.Error($"Invalid arguments for /faction {operation}. Quote each name or value containing spaces and use the documented argument order.");
            }
            return ToChat(result);
        }
    }
}
