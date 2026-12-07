using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionNativeGroupCommandGuard : IDisposable
    {
        private readonly ICoreServerAPI api;
        private readonly FactionService factions;
        private readonly List<FrameworkCommandPermit> activePermits = new();

        private bool registered;
        private bool disposed;
        private readonly NativeCommandPreconditions preconditions = new();

        public FactionNativeGroupCommandGuard(
            ICoreServerAPI api,
            FactionService factions)
        {
            this.api = api;
            this.factions = factions;
        }

        private sealed class FrameworkCommandPermit
        {
            internal TextCommandCallingArgs Request { get; }
            internal Caller OriginalCaller { get; }
            internal string Operation { get; }
            internal string Arguments { get; }

            internal FrameworkCommandPermit(
                TextCommandCallingArgs request,
                string operation,
                string arguments)
            {
                Request = request;
                OriginalCaller = request.Caller;
                Operation = operation;
                Arguments = arguments;
            }
        }

        public void Register()
        {
            if (registered || disposed)
            {
                return;
            }

            IChatCommand? groupCommand = null;

            foreach (var entry in api.ChatCommands)
            {
                if (entry.Key == "group")
                {
                    groupCommand = entry.Value;
                    break;
                }
            }

            if (groupCommand == null)
            {
                throw new InvalidOperationException(
                    "FactionFramework could not find the native /group command.");
            }

            // list of native group command strings service must guard faction-assoc'd natGroups from.
            string[] requiredNames =
            {
                "leave",
                "join",
                "acceptinvite",
                "invite",
                "kick",
                "op",
                "deop",
                "rename",
                "joinpolicy",
                "disband",
                "confirmdisband",
                "addplayer",
                "removeplayer"
            };

            var commands = new List<IChatCommand>();

            // Locate every required command before installing any guards.
            foreach (string name in requiredNames)
            {
                IChatCommand? found = null;

                foreach (var command in groupCommand.Subcommands)
                {
                    if (command.Name == name)
                    {
                        found = command;
                        break;
                    }
                }

                if (found == null)
                {
                    throw new InvalidOperationException(
                        $"FactionFramework could not find /group {name}. "
                        + "Native group guards were not installed.");
                }

                commands.Add(found);
            }

            foreach (var command in commands)
            {
                switch (command.Name)
                {
                    case "leave":
                        preconditions.Add(command, CheckLeave);
                        break;

                    case "join":
                        preconditions.Add(command, args => CheckEntry(args, false));
                        break;

                    case "acceptinvite":
                        preconditions.Add(command, args => CheckEntry(args, true));
                        break;

                    case "invite":
                    case "kick":
                    case "op":
                    case "deop":
                    case "rename":
                        preconditions.Add(command, CheckNamedOrCurrentGroup);
                        break;

                    case "joinpolicy":
                        preconditions.Add(command, CheckJoinPolicy);
                        break;

                    case "disband":
                    case "confirmdisband":
                    case "addplayer":
                    case "removeplayer":
                        preconditions.Add(command, CheckFrameworkControlledChange);
                        break;
                }
            }

            registered = true;

            api.Logger.Notification(
                "[FactionFramework] Native group guards installed: "
                + string.Join(", ", requiredNames)
                + " (including native aliases).");
        }

        private TextCommandResult CheckLeave(
            TextCommandCallingArgs args)
        {
            if (disposed)
            {
                return TextCommandResult.Success();
            }

            if (!factions.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction world data is unavailable. "
                    + "Native group departure cannot be checked.");
            }

            if (args.RawArgs == null)
            {
                return TextCommandResult.Error(
                    "The native group departure arguments "
                    + "could not be inspected.");
            }

            // Read a copy so the native parser receives
            // the original arguments unchanged.
            CmdArgs remaining = args.RawArgs.Clone();

            int groupId;

            if (remaining.Length == 0)
            {
                // /group leave with no name targets the
                // channel from which the command was sent.
                groupId = args.Caller.FromChatGroupId;
            }
            else
            {
                string requestedName = remaining.PopWord();
                groupId = 0;

                foreach (var group in api.Groups.PlayerGroupsById.Values)
                {
                    // Match the comparison used by the
                    // native group-name lookup in 1.22.7.
                    if (string.Equals(
                        group.Name,
                        requestedName,
                        StringComparison.CurrentCultureIgnoreCase))
                    {
                        groupId = group.Uid;
                        break;
                    }
                }
            }

            if (groupId <= 0)
            {
                // Let the native command report invalid names
                // or attempts made outside a group channel.
                return TextCommandResult.Success();
            }

            FactionOperationResult check =
                factions.CheckDirectNativeGroupChange(groupId);

            return check.Succeeded
                ? TextCommandResult.Success()
                : TextCommandResult.Error(check.Message);
        }

        private TextCommandResult CheckEntry(
            TextCommandCallingArgs args,
            bool acceptingInvitation)
        {
            if (disposed)
            {
                return TextCommandResult.Success();
            }

            if (!factions.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction world data is unavailable. "
                    + "Native group entry cannot be checked.");
            }

            if (args.RawArgs == null)
            {
                return TextCommandResult.Error(
                    "The native group entry arguments "
                    + "could not be inspected.");
            }

            CmdArgs remaining = args.RawArgs.Clone();

            if (remaining.Length == 0)
            {
                // Both native commands require a target.
                // Let their argument parser report the missing argument.
                return TextCommandResult.Success();
            }

            string requestedTarget = remaining.PopWord();

            int groupId = ResolveEntryGroupId(
                requestedTarget,
                acceptingInvitation);

            if (groupId <= 0)
            {
                // Let the native handler report an invalid target.
                return TextCommandResult.Success();
            }

            FactionOperationResult check =
                factions.CheckDirectNativeGroupChange(groupId);

            return check.Succeeded
                ? TextCommandResult.Success()
                : TextCommandResult.Error(check.Message);
        }
        private TextCommandResult CheckNamedOrCurrentGroup(
            TextCommandCallingArgs args)
        {
            if (disposed)
            {
                return TextCommandResult.Success();
            }

            if (!factions.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction world data is unavailable. "
                    + "Native group changes cannot be checked.");
            }

            if (args.RawArgs == null)
            {
                return TextCommandResult.Error(
                    "The native group command arguments "
                    + "could not be inspected.");
            }

            CmdArgs remaining = args.RawArgs.Clone();

            if (remaining.Length == 0)
            {
                // Let the native parser report the missing argument.
                return TextCommandResult.Success();
            }

            string firstArgument = remaining.PopWord();

            int groupId;

            if (remaining.Length == 0)
            {
                // One argument: the current chat channel supplies the group.
                groupId = args.Caller.FromChatGroupId;
            }
            else
            {
                // Two or more arguments: the first identifies the group.
                // The native parser will reject excess arguments.
                groupId = 0;

                foreach (var group in api.Groups.PlayerGroupsById.Values)
                {
                    if (string.Equals(
                        group.Name,
                        firstArgument,
                        StringComparison.CurrentCultureIgnoreCase))
                    {
                        groupId = group.Uid;
                        break;
                    }
                }
            }

            if (groupId <= 0)
            {
                // Let the native command report an invalid group target.
                return TextCommandResult.Success();
            }

            FactionOperationResult check =
                factions.CheckDirectNativeGroupChange(groupId);

            return check.Succeeded
                ? TextCommandResult.Success()
                : TextCommandResult.Error(check.Message);
        }

        private int ResolveEntryGroupId(
            string requestedTarget,
            bool acceptingInvitation)
        {
            if (acceptingInvitation)
            {
                // Native acceptinvite interprets a number as an ID first.
                if (int.TryParse(requestedTarget, out int numericId))
                {
                    return numericId;
                }

                foreach (var group in api.Groups.PlayerGroupsById.Values)
                {
                    if (string.Equals(
                        group.Name,
                        requestedTarget,
                        StringComparison.CurrentCultureIgnoreCase))
                    {
                        return group.Uid;
                    }
                }

                return 0;
            }

            // Native join first searches for an open group
            // whose name matches exactly.
            foreach (var group in api.Groups.PlayerGroupsById.Values)
            {
                if (group.JoinPolicy == "everyone"
                    && string.Equals(
                        group.Name,
                        requestedTarget,
                        StringComparison.Ordinal))
                {
                    return group.Uid;
                }
            }

            // Use the same conversion helper as native join.
            return Vintagestory.API.Util.StringUtil.ToInt(
                requestedTarget,
                0);
        }

        private TextCommandResult CheckJoinPolicy(
            TextCommandCallingArgs args)
        {
            if (disposed)
            {
                return TextCommandResult.Success();
            }

            if (args.RawArgs == null)
            {
                return TextCommandResult.Error(
                    "The native join-policy arguments "
                    + "could not be inspected.");
            }

            if (args.RawArgs.Length == 0)
            {
                // No policy argument means read-only inspection.
                return TextCommandResult.Success();
            }

            if (!factions.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction world data is unavailable. "
                    + "Native join-policy changes cannot be checked.");
            }

            // Native joinpolicy always targets the current chat group.
            int groupId = args.Caller.FromChatGroupId;

            if (groupId <= 0)
            {
                // Let the native handler explain that the command
                // must be used inside a group chat channel.
                return TextCommandResult.Success();
            }

            FactionOperationResult check =
                factions.CheckDirectNativeGroupChange(groupId);

            return check.Succeeded
                ? TextCommandResult.Success()
                : TextCommandResult.Error(check.Message);
        }

        internal void ExecuteFrameworkCommand(
            string command,
            TextCommandCallingArgs request,
            System.Action<TextCommandResult> onComplete)
        {
            if (disposed)
            {
                onComplete(TextCommandResult.Error(
                    "The native group command guard is unavailable."));
                return;
            }

            var words = new CmdArgs(command);

            string root = words.PopWord();
            string operation = words.PopWord();

            bool supportedOperation =
                operation == "disband"
                || operation == "confirmdisband"
                || operation == "addplayer"
                || operation == "removeplayer";

            if (root != "/group"
                || !supportedOperation
                || words.Length == 0)
            {
                onComplete(TextCommandResult.Error(
                    "Unsupported internal native group command."));
                return;
            }

            var permit = new FrameworkCommandPermit(
                request,
                operation,
                words.PopAll());

            activePermits.Add(permit);

            try
            {
                api.ChatCommands.ExecuteUnparsed(
                    command,
                    request,
                    result =>
                    {
                        // Release before invoking our caller's callback.
                        // That callback may start another native operation.
                        activePermits.Remove(permit);

                        onComplete(result);
                    });
            }
            finally
            {
                // Also release when execution throws or returns
                // without invoking its completion callback.
                activePermits.Remove(permit);
            }
        }

        private bool TryConsumeFrameworkPermit(
            TextCommandCallingArgs args)
        {
            if (disposed
                || args.Command == null
                || args.RawArgs == null)
            {
                return false;
            }

            string operation = args.Command.Name;
            string arguments = args.RawArgs.Clone().PopAll();

            for (int index = activePermits.Count - 1; index >= 0; index--)
            {
                FrameworkCommandPermit permit = activePermits[index];

                if (!ReferenceEquals(permit.Request, args)
                    || !ReferenceEquals(permit.OriginalCaller, args.Caller)
                    || !string.Equals(
                        permit.Operation,
                        operation,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        permit.Arguments,
                        arguments,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                // Consume before allowing the native handler to run.
                activePermits.RemoveAt(index);

                api.Logger.Notification(
                    "[FactionFramework] Internal native group permit consumed: "
                    + $"/group {operation}.");

                return true;
            }

            return false;
        }

        private TextCommandResult CheckFrameworkControlledChange(
            TextCommandCallingArgs args)
        {
            if (disposed)
            {
                return TextCommandResult.Success();
            }

            if (!factions.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction world data is unavailable. "
                    + "Native group changes cannot be checked.");
            }

            if (args.RawArgs == null)
            {
                return TextCommandResult.Error(
                    "The native group command arguments "
                    + "could not be inspected.");
            }

            if (TryConsumeFrameworkPermit(args))
            {
                // This exact request was issued by our internal wrapper.
                // Native argument and privilege checks still apply.
                return TextCommandResult.Success();
            }

            CmdArgs remaining = args.RawArgs.Clone();

            int groupId;

            if (remaining.Length == 0)
            {
                bool acceptsCurrentChannel =
                    args.Command.Name == "disband"
                    || args.Command.Name == "confirmdisband";

                if (!acceptsCurrentChannel)
                {
                    // addplayer and removeplayer require an explicit group.
                    // Let the native parser report missing arguments.
                    return TextCommandResult.Success();
                }

                groupId = args.Caller.FromChatGroupId;
            }
            else
            {
                string requestedName = remaining.PopWord();
                groupId = 0;

                foreach (var group in api.Groups.PlayerGroupsById.Values)
                {
                    if (string.Equals(
                        group.Name,
                        requestedName,
                        StringComparison.CurrentCultureIgnoreCase))
                    {
                        groupId = group.Uid;
                        break;
                    }
                }
            }

            if (groupId <= 0)
            {
                return TextCommandResult.Success();
            }

            FactionOperationResult check =
                factions.CheckDirectNativeGroupChange(groupId);

            return check.Succeeded
                ? TextCommandResult.Success()
                : TextCommandResult.Error(check.Message);
        }

        public void Dispose()
        {
            disposed = true;
            preconditions.Dispose();
            activePermits.Clear();
        }
    }
}