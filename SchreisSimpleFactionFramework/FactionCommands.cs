using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionCommands
    {
        //System fields allow text handlers to connect to system services on chat command call
        private readonly ICoreServerAPI api;
        private readonly FactionCreationService creation;
        private readonly FactionService factions;
        private readonly FactionInvitationService invitations;
        private readonly FactionMembershipService membership;
        private readonly FactionRemovalService removal;
        private readonly FactionRequirementService requirements;
        private readonly FactionTypeService types;
        private readonly FactionSynchronizationService synchronization;

        //Contructs FactionCommand service with necessary services loaded from args.
        public FactionCommands(
            ICoreServerAPI api,
            FactionTypeService types,
            FactionService factions,
            FactionRequirementService requirements,
            FactionCreationService creation,
            FactionRemovalService removal,
            FactionInvitationService invitations,
            FactionMembershipService membership,
            FactionSynchronizationService synchronization)
        {
            // Loads services to commands system. 
            this.api = api;
            this.types = types;
            this.factions = factions;
            this.requirements = requirements;
            this.creation = creation;
            this.removal = removal;
            this.invitations = invitations;
            this.membership = membership;
            this.synchronization = synchronization;
        }

        //Chat Command registration service (links called commands to related service).
        public void Register()
        {
            api.ChatCommands
                 .Create("faction")
                 .WithDescription("Player faction commands. Enclose each name or value containing spaces in double quotes.")
                 .RequiresPrivilege(Privilege.chat)
                 .RequiresPlayer()

                 .BeginSubCommand("requirements")
                     .WithAlias("reqs")
                     .WithDescription("Check the items needed to found a faction.")
                     .WithArgs(new FactionQuotedArgumentParser("type", mandatory: true, last: true))
                    .HandleWith(factions.AuditedHandler(OnCheckPlayerRequirements, "faction requirements"))
                 .EndSubCommand()

                 .BeginSubCommand("list")
                     .WithDescription("List factions in this world.")
                     .HandleWith(factions.AuditedHandler(OnListFactions, "faction list"))
                 .EndSubCommand()

                 .BeginSubCommand("create")
                    .WithAlias("found")
                    .WithDescription("Found a faction of the specified type.")
                    .WithArgs(
                        new FactionQuotedArgumentParser("type", mandatory: true, last: false),
                        new FactionQuotedArgumentParser("name", mandatory: true, last: true)
                    )
                    .HandleWith(factions.AuditedHandler(OnCreateFaction, "faction create"))
                .EndSubCommand()

                .BeginSubCommand("createchild")
                    .WithDescription("Found beneath a parent: /faction createchild type \"child name\" \"parent name\".")
                    .WithArgs(new FactionQuotedArgumentParser("type", mandatory: true, last: false), new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("parent name"))
                    .HandleWith(factions.AuditedHandler(OnCreateChildFaction, "faction createchild"))
                .EndSubCommand()

                .BeginSubCommand("approvechild")
                    .WithDescription("Approve one child founding: /faction approvechild [player] [type] [parent name].")
                    .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("type", mandatory: true, last: false), new FactionQuotedArgumentParser("parent name", mandatory: true, last: true))
                    .HandleWith(factions.AuditedHandler(args => ToChat(factions.ApproveChildFounding(args.Caller.Player,
                        (string)args[0], ((string)args[1]).ToLowerInvariant(), (string)args[2])), "faction approvechild"))
                .EndSubCommand()

                .BeginSubCommand("revokechildapproval")
                    .WithDescription("Revoke child founding approval: [player] [type] [parent name].")
                    .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("type", mandatory: true, last: false), new FactionQuotedArgumentParser("parent name", mandatory: true, last: true))
                    .HandleWith(factions.AuditedHandler(args => ToChat(factions.ApproveChildFounding(args.Caller.Player,
                        (string)args[0], ((string)args[1]).ToLowerInvariant(), (string)args[2], true)), "faction revokechildapproval"))
                .EndSubCommand()

                .BeginSubCommand("parent")
                    .WithDescription("Join or transfer to a parent: \"child name\" \"destination parent name\".")
                    .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("parent name"))
                    .HandleWith(factions.AuditedHandler(args => OnParentOperation(args, "change"), "faction parent"))
                .EndSubCommand()
                .BeginSubCommand("separate")
                    .WithDescription("Preview friendly separation after parent approval; repeat with the displayed confirmation token.")
                    .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedOptionsParser("options"))
                    .HandleWith(factions.AuditedHandler(OnFriendlySeparation, "faction separate"))
                .EndSubCommand()
                .BeginSubCommand("approveparent")
                    .WithDescription("Destination leader approval: child name parent name.")
                    .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("parent name"))
                    .HandleWith(factions.AuditedHandler(args => OnParentOperation(args, "approve"), "faction approveparent"))
                .EndSubCommand()
                .BeginSubCommand("revokeparent")
                    .WithDescription("Withdraw admission approval: child name parent name.")
                    .WithArgs(new FactionQuotedArgumentParser("child name", last: false), new FactionQuotedArgumentParser("parent name"))
                    .HandleWith(factions.AuditedHandler(args => OnParentOperation(args, "revoke"), "faction revokeparent"))
                .EndSubCommand()
                .BeginSubCommand("approveaffiliation")
                    .WithDescription("Residence leader approval: association name residence name.")
                    .WithArgs(new FactionQuotedArgumentParser("association name", last: false), new FactionQuotedArgumentParser("residence name"))
                    .HandleWith(factions.AuditedHandler(args => OnAffiliationOperation(args, "approve"), "faction approveaffiliation"))
                .EndSubCommand()
                .BeginSubCommand("affiliate")
                    .WithDescription("Association leader establishes an approved organisational link: association name residence name.")
                    .WithArgs(new FactionQuotedArgumentParser("association name", last: false), new FactionQuotedArgumentParser("residence name"))
                    .HandleWith(factions.AuditedHandler(args => OnAffiliationOperation(args, "affiliate"), "faction affiliate"))
                .EndSubCommand()
                .BeginSubCommand("unaffiliate")
                    .WithDescription("Either leader ends an affiliation: association name residence name.")
                    .WithArgs(new FactionQuotedArgumentParser("association name", last: false), new FactionQuotedArgumentParser("residence name"))
                    .HandleWith(factions.AuditedHandler(args => OnAffiliationOperation(args, "unaffiliate"), "faction unaffiliate"))
                .EndSubCommand()
                .BeginSubCommand("revokeaffiliation")
                    .WithDescription("Either leader withdraws pending affiliation approval: association name residence name.")
                    .WithArgs(new FactionQuotedArgumentParser("association name", last: false), new FactionQuotedArgumentParser("residence name"))
                    .HandleWith(factions.AuditedHandler(args => OnAffiliationOperation(args, "revoke"), "faction revokeaffiliation"))
                .EndSubCommand()
                .BeginSubCommand("nominateleader")
                    .WithDescription("Nominate a different direct member. Optional leave explicitly departs on recipient acceptance.")
                    .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("faction name", mandatory: true, last: false), new FactionQuotedArgumentParser("leave", mandatory: false))
                    .HandleWith(factions.AuditedHandler(args => OnLeaderNomination(args, false), "faction nominateleader"))
                .EndSubCommand()
                .BeginSubCommand("setleader")
                    .WithDescription("Administrator-only leadership transfer to an existing direct member without acceptance.")
                    .RequiresPrivilege(Privilege.controlserver)
                    .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                    .HandleWith(factions.AuditedHandler(args => OnLeaderNomination(args, true), "faction setleader"))
                .EndSubCommand()
                .BeginSubCommand("acceptleader")
                    .WithDescription("Accept your unexpired leadership nomination in the named faction.")
                    .WithArgs(new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                    .HandleWith(factions.AuditedHandler(args => ToChat(factions.TransferLeadership(args.Caller.Player.PlayerUID,
                        args.Caller.Player.HasPrivilege(Privilege.controlserver), (string)args[0])), "faction acceptleader"))
                .EndSubCommand()
                .BeginSubCommand("cancelnomination")
                    .WithDescription("Withdraw or decline a leadership nomination in the named faction.")
                    .WithArgs(new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                    .HandleWith(factions.AuditedHandler(args => ToChat(factions.CancelNomination(args.Caller.Player.PlayerUID,
                        args.Caller.Player.HasPrivilege(Privilege.controlserver), (string)args[0])), "faction cancelnomination"))
                .EndSubCommand()

                .BeginSubCommand("info")
                    .WithAlias("myfaction", "factioninfo")
                    .WithDescription("Show information about your faction.")
                    .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                    .HandleWith(factions.AuditedHandler(OnFactionInfo, "faction info"))
                .EndSubCommand()

                .BeginSubCommand("remove")
                    .WithAlias("delete", "disband")
                    .WithDescription("Remove a faction you lead, or any faction as an administrator.")
                    .WithArgs(
                        new FactionQuotedArgumentParser("name", mandatory: true, last: true)
                    )
                    .HandleWith(factions.AuditedHandler(OnRemoveFaction, "faction remove"))
                .EndSubCommand()

                .BeginSubCommand("invite")
                    .WithDescription("Invite a known player to your faction.")
                    .WithArgs(
                        new FactionQuotedArgumentParser("playername", mandatory: true, last: false),
                        new FactionQuotedArgumentParser("factionname", mandatory: false, last: true)
                    )
                    .HandleWith(factions.AuditedHandler(OnInvitePlayer, "faction invite"))
                .EndSubCommand()
                .BeginSubCommand("invitations")
                    .WithAlias("invites")
                    .WithDescription("List your unexpired faction invitations.")
                    .HandleWith(factions.AuditedHandler(OnListInvitations, "faction invitations"))
                .EndSubCommand()

                .BeginSubCommand("checkinvite")
                    .WithDescription(
                        "Check whether you can accept a faction invitation.")
                    .WithArgs(
                        new FactionQuotedArgumentParser("factionname", mandatory: true, last: true)
                    )
                    .HandleWith(factions.AuditedHandler(OnCheckInvitation, "faction checkinvite"))
                .EndSubCommand().BeginSubCommand("accept")
                    .WithDescription("Accept an invitation to join a faction.")
                    .WithArgs(
                        new FactionQuotedArgumentParser("factionname", mandatory: true, last: true)
                    )
                    .HandleWith(factions.AuditedHandler(OnAcceptInvitation, "faction accept"))
                .EndSubCommand()
                .BeginSubCommand("decline")
                    .WithDescription("Decline an invitation to join a faction.")
                    .WithArgs(
                        new FactionQuotedArgumentParser("factionname", mandatory: true, last: true)
                    )
                    .HandleWith(factions.AuditedHandler(OnDeclineInvitation, "faction decline"))
                .EndSubCommand()

                .BeginSubCommand("revoke")
                    .WithDescription("Withdraw an invitation from your faction.")
                    .WithArgs(
                        new FactionQuotedArgumentParser("playername", mandatory: true, last: false),
                        new FactionQuotedArgumentParser("factionname", mandatory: false, last: true)
                    )
                    .HandleWith(factions.AuditedHandler(OnRevokeInvitation, "faction revoke"))
                .EndSubCommand()
                .BeginSubCommand("invited")
                    .WithDescription(
                        "List your faction's outgoing invitations.")
                    .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                    .HandleWith(factions.AuditedHandler(OnListOutgoingInvitations, "faction invited"))
                .EndSubCommand()

                .BeginSubCommand("recoverinvite")
                    .WithDescription(
                        "Retry native group synchronization.")
                    .HandleWith(factions.AuditedHandler(OnRecoverInvitation, "faction recoverinvite"))
                .EndSubCommand()

                .BeginSubCommand("members")
                    .WithDescription("List direct and inherited members: /faction members [faction name] [page].")
                    .WithArgs(new FactionQuotedArgumentParser("faction name", mandatory: false, last: false), new FactionQuotedArgumentParser("page", mandatory: false))
                    .HandleWith(factions.AuditedHandler(OnListMembers, "faction members"))
                .EndSubCommand()
                .BeginSubCommand("tree")
                    .WithDescription("Show a faction and its descendants: /faction tree [faction name] [page].")
                    .WithArgs(new FactionQuotedArgumentParser("faction name", mandatory: false, last: false), new FactionQuotedArgumentParser("page", mandatory: false))
                    .HandleWith(factions.AuditedHandler(args => OnFactionInspection(args, true), "faction tree"))
                .EndSubCommand()

                .BeginSubCommand("refreshmemberlist")
                    .WithAlias("refreshmembers")
                    .WithDescription(
                        "Reconcile native group membership with current effective faction membership.")
                    .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                    .HandleWith(factions.AuditedHandler(OnRefreshMemberList, "faction refreshmemberlist"))
                .EndSubCommand()

                .BeginSubCommand("checkleave")
                    .WithDescription(
                        "Check whether you can leave your faction.")
                    .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                    .HandleWith(factions.AuditedHandler(OnCheckLeave, "faction checkleave"))
                .EndSubCommand()

                .BeginSubCommand("leave")
                    .WithDescription("Leave your faction.")
                    .WithArgs(new FactionQuotedArgumentParser("factionname", mandatory: false, last: true))
                    .HandleWith(factions.AuditedHandler(OnLeaveFaction, "faction leave"))
                .EndSubCommand()

                .BeginSubCommand("kick")
                    .WithDescription("Remove one direct membership: /faction kick [player] [faction name]. Inherited access may remain.")
                    .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                    .HandleWith(factions.AuditedHandler(args => OnKickMember(args, false), "faction kick"))
                .EndSubCommand()
                .BeginSubCommand("kickdown")
                    .WithDescription("Remove direct memberships throughout a faction's subtree: /faction kickdown [player] [faction name].")
                    .WithArgs(new FactionQuotedArgumentParser("player", mandatory: true, last: false), new FactionQuotedArgumentParser("faction name", mandatory: true, last: true))
                    .HandleWith(factions.AuditedHandler(args => OnKickMember(args, true), "faction kickdown"))
                .EndSubCommand()
                .BeginSubCommand("recoverleave")
                    .WithDescription(
                        "Retry native group synchronization.")
                    .HandleWith(factions.AuditedHandler(OnRecoverDeparture, "faction recoverleave"))
                .EndSubCommand();
            RegisterRankCommands();
            RegisterSeparationCommands();
        }

        //Text command-handling services (Ensure command meets requirements for running, then sends command args to connected service
        private TextCommandResult OnCheckPlayerRequirements(
            TextCommandCallingArgs args)
        {
            //Checks to ensure FactionTypes config is loaded. 
            if (!types.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction configuration is unavailable. "
                    + "Ask an administrator to check it."
                );
            }

            //Checks to ensure command was made by a player and not the server.
            var player = args.Caller.Player;
            if (player == null)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player."
                );
            }

            //checks to ensure the passed FactionType arg is a is a valid FactionType record.
            string id = (string)args[0];
            if (!types.TryGetType(id, out var type))
            {
                return TextCommandResult.Error(
                    $"Faction type '{id}' does not exist."
                );
            }

            //If checks pass, runs faction requirements checker and sends its output to chat.
            return ToChat(requirements.CheckPlayerRequirements(player, id, type));
        }

        private TextCommandResult OnCheckLeave(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            return ToChat(membership.CheckLeave(player, args[0] as string));
        }

        private TextCommandResult OnCreateFaction(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a server player.");
            }

            string typeId = ((string)args[0]).ToLowerInvariant();
            string name = (string)args[1];

            creation.Create(
                args,
                typeId,
                name,
                result =>
                {
                    player.SendMessage(
                        GlobalConstants.GeneralChatGroup,
                        result.Message,
                        EnumChatType.Notification);
                });

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnCreateChildFaction(TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
                return TextCommandResult.Error("This command requires a server player.");
            creation.Create(args, ((string)args[0]).ToLowerInvariant(), ((string)args[1]).Trim(),
                result => player.SendMessage(GlobalConstants.GeneralChatGroup, result.Message,
                    EnumChatType.Notification), ((string)args[2]).Trim());
            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnParentOperation(TextCommandCallingArgs args, string operation)
        {
            var player = args.Caller.Player;
            bool admin = player.HasPrivilege(Privilege.controlserver);
            return ToChat(operation == "change"
                ? factions.ChangeParent(player.PlayerUID, admin, ((string)args[0]).Trim(), ((string)args[1]).Trim())
                : factions.ApproveParent(player.PlayerUID, admin, ((string)args[0]).Trim(), ((string)args[1]).Trim(), operation == "revoke"));
        }

        private TextCommandResult OnAffiliationOperation(TextCommandCallingArgs args, string operation)
        {
            if (args.Caller.Player is not IServerPlayer player)
                return TextCommandResult.Error("This command must be run by a player.");
            return ToChat(factions.ChangeAffiliation(player.PlayerUID, player.HasPrivilege(Privilege.controlserver),
                ((string)args[0]).Trim(), ((string)args[1]).Trim(), operation));
        }

        private TextCommandResult OnLeaderNomination(TextCommandCallingArgs args, bool force)
        {
            var player = args.Caller.Player;
            var target = api.PlayerData.GetPlayerDataByLastKnownName((string)args[0]);
            if (target == null) return TextCommandResult.Error("That player is not known to this server.");
            bool admin = player.HasPrivilege(Privilege.controlserver);
            string? leaveOption = force ? null : args[2] as string;
            if (leaveOption != null && !leaveOption.Equals("leave", StringComparison.OrdinalIgnoreCase))
                return TextCommandResult.Error("Use /faction nominateleader \"player\" \"faction\" [leave].");
            return ToChat(force ? factions.TransferLeadership(player.PlayerUID, admin, (string)args[1], target.PlayerUID)
                : factions.NominateLeader(player.PlayerUID, admin, (string)args[1], target.PlayerUID, leaveOption != null));
        }

        private TextCommandResult OnFactionInfo(
            TextCommandCallingArgs args)
        {
            IPlayer player = args.Caller.Player;

            if (player == null)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            if (!factions.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction world data is unavailable.");
            }

            var selection = factions.SelectInspectionFaction(player, args[0] as string, out var faction);
            if (!selection.Succeeded || faction == null) return ToChat(selection);

            string typeDescription = faction.TypeId;

            if (types.IsLoaded &&
                types.TryGetType(
                    faction.TypeId,
                    out FactionTypeDefinition definition))
            {
                typeDescription =
                    $"{definition.DisplayName} ({faction.TypeId})";
            }

            bool isLeader = faction.LeaderUid == player.PlayerUID;

            string leaderDescription = isLeader
                ? $"{player.PlayerName} (you)"
                : $"Player UID: {faction.LeaderUid}";

            string roleDescription = faction.MemberUids.Contains(player.PlayerUID)
                ? FactionRanks.Rank(faction, player.PlayerUID).Name + (isLeader ? "" : " (direct)")
                : factions.MembershipModel().Beneficiaries(faction.Id).ContainsKey(player.PlayerUID)
                    ? FactionRanks.Required(faction, FactionRankKind.Member).Name + " (inherited)" : "Administrator; no membership";

            string statusDescription = faction.RemovalPending
                ? "Removal pending"
                : "Active";

            return TextCommandResult.Success(
                $"Faction: {faction.Name}\n" +
                $"Status: {statusDescription}\n" +
                $"Description: {System.Security.SecurityElement.Escape(faction.Description)}\n" +
                $"Charter title: {CharterPreview(faction.CharterTitle ?? DefaultCharter(faction, true))}\n" +
                $"Charter text: {CharterPreview(faction.CharterText ?? DefaultCharter(faction, false))}\n" +
                $"Entry rank: {FactionRanks.Resolve(faction, faction.RankData!.EntryRankId)!.Name}\n" +
                $"Child-leader minimum: {FactionService.ChildLeaderMinimum(faction).Name} [{faction.ChildLeaderMinimumRankId}]\n" +
                $"Invitation lifetime: {faction.InvitationLifetimeMinutes ?? types.GetTypes()[faction.TypeId].InvitationLifetimeMinutes} minutes\n" +
                $"Type: {typeDescription}\n" +
                $"Parent: {factions.GetFactions().Find(f => f.Id == faction.ParentResidenceId)?.Name ?? "None"}\n" +
                $"Direct children: {DescribeDirectChildren(factions.GetFactions(), faction.Id)}\n" +
                factions.DescribeSeparation(faction) + "\n" +
                factions.DescribeAffiliations(faction.Id) + "\n" +
                $"Leader: {leaderDescription}\n" +
                $"Direct members: {faction.MemberUids.Count}\n" +
                $"Effective members: {factions.MembershipModel().Effective(faction.Id).Count}\n" +
                $"Principal residence: {factions.MembershipModel().PrincipalResidence(player.PlayerUID)?.Name ?? "None"}\n" +
                $"Your role: {roleDescription}\n" +
                $"Leadership nominee: {(faction.LeadershipNomination == null ? "None" :
                    (api.PlayerData.GetPlayerDataByUid(faction.LeadershipNomination.NomineeUid)?.LastKnownPlayername
                        ?? faction.LeadershipNomination.NomineeUid) + (faction.LeadershipNomination.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? " (expired)" : " (pending acceptance)"))}\n" +
                $"Native ownership recovery: {(faction.OwnershipTransition == null ? "None" : "Pending; use /factionsync")}\n" +
                $"Parent admission approval: {(faction.ParentAdmissionApproval == null ? "None" :
                    factions.GetFactions().Find(f => f.Id == faction.ParentAdmissionApproval.ParentId)?.Name
                        + (faction.ParentAdmissionApproval.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? " (expired)" : " (approved)"))}");
        }

        private string DefaultCharter(FactionRecord faction, bool title) =>
            types.TryGetType(faction.TypeId, out var type) ? title ? type.CharterTitle : type.CharterText : "Unavailable";

        private static string CharterPreview(string text) =>
            System.Security.SecurityElement.Escape(text.Length > 240 ? text.Substring(0, 240) + "…" : text) ?? "";

        private TextCommandResult OnCheckInvitation(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            return ToChat(
                invitations.CheckAcceptance(
                    player,
                    (string)args[0]));
        }

        private TextCommandResult OnInvitePlayer(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            return ToChat(
                invitations.Invite(player, (string)args[0], args[1] as string));
        }

        private TextCommandResult OnDeclineInvitation(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            return ToChat(
                invitations.Decline(
                    player,
                    (string)args[0]));
        }

        private TextCommandResult OnAcceptInvitation(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            return ToChat(
                invitations.Accept(
                    player,
                    (string)args[0]));
        }

        private TextCommandResult OnListInvitations(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            return ToChat(invitations.ListInvitations(player));
        }


        private TextCommandResult OnRefreshMemberList(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            return ToChat(
                synchronization.ReconcileForAuthorizedFaction(
                    player,
                    args[0] as string));
        }

        private TextCommandResult OnListMembers(
            TextCommandCallingArgs args)
            => OnFactionInspection(args, false);

        private TextCommandResult OnFactionInspection(TextCommandCallingArgs args, bool tree)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            var parsed = FactionService.ParseInspectionRequest(args[0] as string, args[1] as string, out var name, out int page);
            if (!parsed.Succeeded) return ToChat(parsed);
            return ToChat(tree ? factions.DescribeTree(player, name, page) : factions.ListMembers(player, name, page));
        }

        private TextCommandResult OnListOutgoingInvitations(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            return ToChat(
                invitations.ListOutgoingInvitations(player, args[0] as string));
        }

        private TextCommandResult OnRecoverInvitation(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            FactionOperationResult result =
                invitations.RecoverAcceptance(player);

            player.SendMessage(
                GlobalConstants.GeneralChatGroup,
                result.Message,
                EnumChatType.Notification);

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnRevokeInvitation(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            return ToChat(
                invitations.Revoke(
                    player,
                    (string)args[0], args[1] as string));
        }

        private TextCommandResult OnKickMember(TextCommandCallingArgs args, bool includeDescendants)
        {
            if (args.Caller.Player is not IServerPlayer player)
                return TextCommandResult.Error("This command must be run by a player.");
            return ToChat(factions.KickMember(player, (string)args[0], (string)args[1], includeDescendants));
        }

        private TextCommandResult OnLeaveFaction(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            FactionOperationResult result = membership.Leave(player, args[0] as string);

            player.SendMessage(
                GlobalConstants.GeneralChatGroup,
                result.Message,
                EnumChatType.Notification);

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnListFactions(
            TextCommandCallingArgs args)
        {
            if (!factions.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction world data is unavailable. Check the server log."
                );
            }

            var records = factions.GetFactions();

            if (records.Count == 0)
            {
                return TextCommandResult.Success(
                    "No factions have been founded in this world."
                );
            }

            var lines = new List<string>();

            foreach (var faction in records)
            {
                lines.Add(
                    $"{faction.Name} | Type: {faction.TypeId}"
                    + $" | Members: {faction.MemberUids.Count}"
                );
            }

            return TextCommandResult.Success(string.Join("\n", lines));
        }

        private TextCommandResult OnRecoverDeparture(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be run by a player.");
            }

            FactionOperationResult result =
                membership.RecoverDeparture(player);

            player.SendMessage(
                GlobalConstants.GeneralChatGroup,
                result.Message,
                EnumChatType.Notification);

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnRemoveFaction(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            string name = (string)args[0];

            removal.Remove(args, name, result =>
            {
                api.Logger.Notification(
                    "[FactionFramework] Removal chat callback reached. "
                    + $"Success: {result.Succeeded} | "
                    + $"Message: {result.Message}");

                player.SendMessage(
                    GlobalConstants.GeneralChatGroup,
                    result.Message,
                    EnumChatType.Notification);

                api.Logger.Notification(
                    "[FactionFramework] Removal SendMessage returned.");
            });

            return TextCommandResult.Deferred;
        }

        internal static string DescribeDirectChildren(IEnumerable<FactionRecord> records, string parentId)
        {
            var names = records.Where(f => f.ParentResidenceId == parentId)
                .Select(f => f.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
            return names.Length == 0 ? "None" : string.Join(", ", names);
        }

        private static TextCommandResult ToChat(
            FactionOperationResult result)
        {
            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }

    }
}

