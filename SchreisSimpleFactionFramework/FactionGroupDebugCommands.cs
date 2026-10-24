using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionGroupDebugCommands
    {
        private readonly ICoreServerAPI api;
        private readonly FactionService factions;
        private readonly FactionGroupService groups;
        private readonly FactionInvitationService invitations;
        private readonly FactionMembershipService membership;

        private readonly Dictionary<
            string,
            FactionGroupService.RemovalMembershipSnapshot>
        membershipSnapshots = new();

        private readonly Dictionary<
            string,
            FactionNativeGroupAdapter.AddedMembership>
        invitationTestMemberships = new(StringComparer.Ordinal);

        public FactionGroupDebugCommands(
            ICoreServerAPI api,
            FactionGroupService groups,
            FactionService factions,
            FactionInvitationService invitations,
            FactionMembershipService membership)
        {
            this.api = api;
            this.groups = groups;
            this.factions = factions;
            this.invitations = invitations;
            this.membership = membership;
        }

        // Registers command strings to game API
        public void Register()
        {
            api.ChatCommands
                .Create("factiongroupdebug")
                    .WithAlias("fgd", "fgdebug")
                    .WithDescription("Inspect and test native group integration.")
                    .RequiresPrivilege(Privilege.controlserver)
                    .RequiresPlayer()
                    .HandleWith(OnInspectGroups)

                .BeginSubCommand("testfactionaccess")
                    .WithDescription(
                        "Set your native access in the disposable FFAdminRemovalTest faction.")
                    .WithArgs(
                        api.ChatCommands.Parsers.IntRange("access", -1, 3)
                    )
                    .HandleWith(OnTestFactionAccess)
                .EndSubCommand()

                .BeginSubCommand("create")
                    .WithDescription("Create the disposable native test group.")
                    .HandleWith(OnCreateTestGroup)
                .EndSubCommand()

                .BeginSubCommand("remove")
                    .WithDescription("Request removal of FFServiceTest.")
                    .HandleWith(args => OnRemoveTestGroup(args, false))
                .EndSubCommand()

                .BeginSubCommand("confirmremove")
                    .WithDescription("Confirm removal of FFServiceTest.")
                    .HandleWith(args => OnRemoveTestGroup(args, true))
                .EndSubCommand()

                .BeginSubCommand("failnextcreation")
                    .WithDescription("Reject your next linked-faction addition for testing.")
                    .HandleWith(args =>
                    {
                        FactionOperationResult result =
                            factions.ArmCreationFailureTest(
                                args.Caller.Player.PlayerUID);

                        return result.Succeeded
                            ? TextCommandResult.Success(result.Message)
                            : TextCommandResult.Error(result.Message);
                    })
                .EndSubCommand()

                .BeginSubCommand("cancelfailure")
                    .WithDescription("Cancel your pending faction creation failure test.")
                    .HandleWith(args =>
                        TextCommandResult.Success(
                            factions.CancelCreationFailureTest(
                                args.Caller.Player.PlayerUID).Message))
                .EndSubCommand()

                .BeginSubCommand("testmembership")
                    .WithAlias("testmemb")
                    .WithDescription("Change your membership in the disposable FFMembershipTest group.")
                    .WithArgs(
                        api.ChatCommands.Parsers.IntRange("access", -1, 3)
                    )
                    .HandleWith(OnTestMembership)
                .EndSubCommand()

                .BeginSubCommand("capturemembership")
                    .WithDescription(
                        "Capture your membership in FFMembershipTest.")
                    .HandleWith(OnCaptureMembership)
                .EndSubCommand()

                .BeginSubCommand("restoremembership")
                    .WithDescription(
                        "Restore your captured membership in FFMembershipTest.")
                    .HandleWith(OnRestoreMembership)
                .EndSubCommand()

                .BeginSubCommand("failnextadminremove")
                    .WithDescription(
                        "Fail your next administrator removal after membership elevation.")
                    .HandleWith(OnArmAdminRemovalFailure)
                .EndSubCommand()

                .BeginSubCommand("canceladminremovefailure")
                    .WithDescription(
                        "Cancel your administrator-removal failure switch.")
                    .HandleWith(OnCancelAdminRemovalFailure)
                .EndSubCommand()

                .BeginSubCommand("testofflinecleanup")
                    .WithDescription(
                        "Test membership cleanup using temporary in-memory data.")
                    .HandleWith(OnTestOfflineCleanup)
                .EndSubCommand()

                .BeginSubCommand("failnextremovalcompletion")
                    .WithDescription(
                        "Fail once before deleting the selected faction record.")
                    .WithArgs(
                        api.ChatCommands.Parsers.All("name")
                    )
                    .HandleWith(args =>
                        OnSetRemovalCompletionFailure(args, true))
                .EndSubCommand()

                .BeginSubCommand("cancelremovalcompletionfailure")
                    .WithDescription(
                        "Cancel the selected faction's removal-completion failure.")
                    .WithArgs(
                        api.ChatCommands.Parsers.All("name")
                    )
                    .HandleWith(args =>
                        OnSetRemovalCompletionFailure(args, false))
                .EndSubCommand()

                .BeginSubCommand("recovermembership")
                    .WithDescription(
                        "Retry an unresolved administrator membership restoration.")
                    .WithArgs(
                        api.ChatCommands.Parsers.IntRange(
                            "groupId", 1, int.MaxValue)
                    )
                    .HandleWith(OnRecoverRemovalMembership)
                .EndSubCommand()

                .BeginSubCommand("failnextmembershiprestore")
                    .WithDescription(
                        "Fail your next membership-restoration attempt once.")
                    .HandleWith(OnArmMembershipRestoreFailure)
                .EndSubCommand()

                .BeginSubCommand("cancelmembershiprestorefailure")
                    .WithDescription(
                        "Cancel your membership-restoration failure switch.")
                    .HandleWith(OnCancelMembershipRestoreFailure)
                .EndSubCommand()

                .BeginSubCommand("testinvitejoin")
                    .WithDescription(
                        "Test joining the disposable FFMembershipTest group.")
                    .HandleWith(OnTestInvitationJoin)
                .EndSubCommand()

                .BeginSubCommand("testinviterollback")
                    .WithDescription(
                        "Undo the membership created by testinvitejoin.")
                    .HandleWith(OnTestInvitationRollback)
                .EndSubCommand()

                .BeginSubCommand("testinviterecovery")
                    .WithDescription(
                        "Simulate failed acceptance rollback in FFMembershipTest.")
                    .HandleWith(OnTestAcceptanceRecovery)
                .EndSubCommand()

                .BeginSubCommand("testleaverollback")
                    .WithDescription(
                        "Test departure rollback in FFMembershipTest.")
                    .HandleWith(OnTestDepartureRollback)
                .EndSubCommand()

                .BeginSubCommand("testleaverecovery")
                    .WithDescription(
                        "Simulate failed departure restoration in FFMembershipTest.")
                    .HandleWith(OnTestDepartureRecovery)
                .EndSubCommand()

                .BeginSubCommand("checkremovalrecovery")
                    .WithDescription(
                        "Check whether player recovery blocks group-linked faction removal.")
                    .WithArgs(
                        api.ChatCommands.Parsers.IntRange(
                            "groupid",
                            1,
                            int.MaxValue)
                    )
                    .HandleWith(args =>
                    {
                        FactionOperationResult result =
                            factions.CheckPlayerMembershipRecoveries(
                                (int)args[0]);

                        return result.Succeeded
                            ? TextCommandResult.Success(result.Message)
                            : TextCommandResult.Error(result.Message);
                    })
                .EndSubCommand()

                .BeginSubCommand("checknativechange")
                    .WithDescription(
                        "Check framework restrictions on direct native group changes.")
                    .WithArgs(
                        api.ChatCommands.Parsers.IntRange(
                            "groupId", 1, int.MaxValue)
                    )
                    .HandleWith(OnCheckNativeGroupChange)
                .EndSubCommand();

        }

        // METHODS

        private TextCommandResult OnArmAdminRemovalFailure(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            FactionOperationResult result =
                groups.ArmAdminRemovalFailure(player);

            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }

        private TextCommandResult OnCancelAdminRemovalFailure(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            FactionOperationResult result =
                groups.CancelAdminRemovalFailure(player);

            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }

        private TextCommandResult OnArmMembershipRestoreFailure(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            FactionOperationResult result =
                groups.ArmMembershipRestoreFailure(player);

            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }

        private TextCommandResult OnCancelMembershipRestoreFailure(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            FactionOperationResult result =
                groups.CancelMembershipRestoreFailure(player);

            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }

        private TextCommandResult OnCaptureMembership(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            if (membershipSnapshots.ContainsKey(player.PlayerUID))
            {
                return TextCommandResult.Error(
                    "You already have a captured membership. "
                    + "Restore it before capturing another.");
            }

            var group = api.Groups.GetPlayerGroupByName(
                "FFMembershipTest");

            if (group == null || group.OwnerUID != player.PlayerUID)
            {
                return TextCommandResult.Error(
                    "Create FFMembershipTest with your account first. "
                    + "This diagnostic requires you to be its recorded owner.");
            }

            FactionOperationResult result =
                groups.CaptureRemovalMembership(
                    args,
                    group.Uid,
                    out var snapshot);

            if (!result.Succeeded)
            {
                return TextCommandResult.Error(result.Message);
            }

            if (snapshot == null)
            {
                return TextCommandResult.Error(
                    "No membership snapshot was returned.");
            }

            membershipSnapshots.Add(player.PlayerUID, snapshot);

            return TextCommandResult.Success(result.Message);
        }

        private TextCommandResult OnInspectGroups(
            TextCommandCallingArgs args)
        {
            IPlayer player = args.Caller.Player;

            if (player == null)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            var groups = api.Groups.PlayerGroupsById;
            var memberships = player.GetGroups();

            var lines = new List<string>
    {
        $"Registered native groups: {groups.Count}",
        $"Your native memberships: {memberships.Length}"
    };

            foreach (var membership in memberships)
            {
                lines.Add(
                    $"Membership: {membership.GroupName}"
                    + $" | ID: {membership.GroupUid}"
                    + $" | Level: {membership.Level}");

                if (!groups.TryGetValue(
                    membership.GroupUid,
                    out var group))
                {
                    lines.Add(
                        "  No matching group record was found.");

                    continue;
                }

                bool callerIsOwner =
                    group.OwnerUID == player.PlayerUID;

                lines.Add(
                    $"  Registered name: {group.Name}"
                    + $" | Owner is you: {callerIsOwner}"
                    + $" | Join policy: {group.JoinPolicy}");
            }

            return TextCommandResult.Success(
                string.Join("\n", lines));
        }

        private TextCommandResult OnCreateTestGroup(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a server player.");
            }

            groups.CreateOwnedGroup(
                args,
                "FFServiceTest",
                (result, groupId) =>
                {
                    string status = result.Succeeded
                        ? "SUCCESS"
                        : "ERROR";

                    player.SendMessage(
                        GlobalConstants.GeneralChatGroup,
                        $"{status}: {result.Message}",
                        EnumChatType.Notification);
                });

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnCheckNativeGroupChange(
            TextCommandCallingArgs args)
        {
            int groupId = (int)args[0];

            if (!api.Groups.PlayerGroupsById.ContainsKey(groupId))
            {
                return TextCommandResult.Error(
                    $"Native group {groupId} does not exist.");
            }

            FactionOperationResult result =
                factions.CheckDirectNativeGroupChange(groupId);

            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }

        private TextCommandResult OnRecoverRemovalMembership(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            int groupId = (int)args[0];

            groups.RecoverRemovalMembership(
                args,
                groupId,
                result =>
                {
                    player.SendMessage(
                        GlobalConstants.GeneralChatGroup,
                        result.Message,
                        EnumChatType.Notification);
                });

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnRemoveTestGroup(
            TextCommandCallingArgs args,
            bool confirm)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a server player.");
            }

            var group =
                api.Groups.GetPlayerGroupByName("FFServiceTest");

            if (group == null)
            {
                return TextCommandResult.Error(
                    "The disposable group FFServiceTest does not exist.");
            }

            groups.DisbandOwnedGroup(
                args,
                group.Uid,
                confirm,
                result =>
                {
                    string status = result.Succeeded
                        ? "SUCCESS"
                        : "ERROR";

                    player.SendMessage(
                        GlobalConstants.GeneralChatGroup,
                        $"{status}: {result.Message}",
                        EnumChatType.Notification);
                });

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnRestoreMembership(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            if (!membershipSnapshots.TryGetValue(
                player.PlayerUID, out var snapshot))
            {
                return TextCommandResult.Error(
                    "You do not have a captured membership.");
            }

            groups.RestoreRemovalMembership(
                args,
                snapshot,
                result =>
                {
                    if (result.Succeeded)
                    {
                        membershipSnapshots.Remove(player.PlayerUID);
                    }

                    player.SendMessage(
                        GlobalConstants.GeneralChatGroup,
                        result.Message,
                        EnumChatType.Notification);
                });

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnSetRemovalCompletionFailure(
            TextCommandCallingArgs args,
            bool enabled)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            if (!player.HasPrivilege(Privilege.controlserver))
            {
                return TextCommandResult.Error(
                    "This diagnostic requires administrator privileges.");
            }

            string name = (string)args[0];

            FactionOperationResult result =
                factions.SetRemovalCompletionFailureTest(name, enabled);

            return result.Succeeded
                ? TextCommandResult.Success(result.Message)
                : TextCommandResult.Error(result.Message);
        }

        private TextCommandResult OnTestAcceptanceRecovery(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            FactionOperationResult result =
                invitations.TestAcceptanceRecovery(player);

            player.SendMessage(
                GlobalConstants.GeneralChatGroup,
                result.Message,
                EnumChatType.Notification);

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnTestDepartureRecovery(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            FactionOperationResult result =
                membership.TestDepartureRollback(
                    player,
                    simulateRestorationFailure: true);

            player.SendMessage(
                GlobalConstants.GeneralChatGroup,
                result.Message,
                EnumChatType.Notification);

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnTestDepartureRollback(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            FactionOperationResult result =
                membership.TestDepartureRollback(player);

            player.SendMessage(
                GlobalConstants.GeneralChatGroup,
                result.Message,
                EnumChatType.Notification);

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnTestFactionAccess(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This diagnostic requires a server player.");
            }

            if (!player.HasPrivilege(Privilege.controlserver)
                || !player.HasPrivilege(Privilege.manageotherplayergroups))
            {
                return TextCommandResult.Error(
                    "This diagnostic requires controlserver "
                    + "and manageotherplayergroups privileges.");
            }

            if (!factions.IsLoaded
                || player.ConnectionState != EnumClientState.Playing)
            {
                return TextCommandResult.Error(
                    "Faction data must be loaded and you must be fully connected.");
            }

            int access = (int)args[0];

            if (access != -1 && access != 1 && access != 3)
            {
                return TextCommandResult.Error(
                    "Use -1 for no native membership, "
                    + "1 for Member, or 3 for Owner.");
            }

            FactionRecord? faction =
                factions.GetPlayerFaction(player.PlayerUID);

            if (faction == null
                || faction.Name != "FFAdminRemovalTest"
                || faction.LeaderUid != player.PlayerUID
                || faction.MemberUids.Count != 1
                || !faction.MemberUids.Contains(player.PlayerUID))
            {
                return TextCommandResult.Error(
                    "This diagnostic requires a faction named "
                    + "'FFAdminRemovalTest' with you as its leader "
                    + "and only member.");
            }

            if (faction.RemovalPending || faction.MembershipRecovery != null)
            {
                return TextCommandResult.Error(
                    "Resolve the faction's pending removal or recovery first.");
            }

            if (!faction.NativeGroupId.HasValue
                || !api.Groups.PlayerGroupsById.TryGetValue(
                    faction.NativeGroupId.Value,
                    out var group))
            {
                return TextCommandResult.Error(
                    "The test faction's native group is missing.");
            }

            if (!Guid.TryParse(faction.Id, out Guid factionId))
            {
                return TextCommandResult.Error(
                    "The test faction identifier is invalid.");
            }

            string expectedName =
                FactionNativeGroupNaming.Build(group.Uid, faction.Name);

            if (group.Name != expectedName
                || group.OwnerUID != player.PlayerUID)
            {
                return TextCommandResult.Error(
                    "The native group does not match the test faction.");
            }

            FactionOperationResult recoveryCheck =
                factions.CheckPlayerMembershipRecoveries(group.Uid);

            if (!recoveryCheck.Succeeded)
            {
                return TextCommandResult.Error(recoveryCheck.Message);
            }

            if (groups.HasPendingMembershipRecovery(group.Uid))
            {
                return TextCommandResult.Error(
                    "Resolve the group's administrator membership recovery first.");
            }

            var currentMembership = player.GetGroup(group.Uid);

            if (currentMembership != null
                && (currentMembership.GroupUid != group.Uid
                    || (currentMembership.Level != EnumPlayerGroupMemberShip.Member
                        && currentMembership.Level != EnumPlayerGroupMemberShip.Owner)))
            {
                return TextCommandResult.Error(
                    "The existing native membership has unexpected identity or access. "
                    + "No membership was changed.");
            }

            EnumPlayerGroupMemberShip? requestedLevel =
                access == -1
                    ? null
                    : (EnumPlayerGroupMemberShip)access;

            groups.SetRemovalCallerMembership(
                args,
                group.Uid,
                requestedLevel,
                result =>
                {
                    player.SendMessage(
                        GlobalConstants.GeneralChatGroup,
                        result.Message,
                        EnumChatType.Notification);
                });

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnTestInvitationJoin(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            if (invitationTestMemberships.ContainsKey(player.PlayerUID))
            {
                return TextCommandResult.Error(
                    "You already have a test membership awaiting rollback. "
                    + "Run /factiongroupdebug testinviterollback.");
            }

            if (!factions.IsLoaded)
            {
                return TextCommandResult.Error(
                    "Faction data must be loaded before running this test.");
            }

            var group = api.Groups.GetPlayerGroupByName(
                "FFMembershipTest");

            if (group == null || group.OwnerUID != player.PlayerUID)
            {
                return TextCommandResult.Error(
                    "This test requires FFMembershipTest "
                    + "with your player as its recorded owner.");
            }

            foreach (var faction in factions.GetFactions())
            {
                if (faction.NativeGroupId == group.Uid)
                {
                    return TextCommandResult.Error(
                        "The test group is linked to a faction. "
                        + "This diagnostic will not change it.");
                }
            }

            var adapter = new FactionNativeGroupAdapter(api);

            FactionNativeGroupAdapter.AddedMembership? added = null;

            try
            {
                FactionOperationResult result =
                    adapter.AddMember(player, group.Uid, out added);

                if (added != null)
                {
                    invitationTestMemberships[player.PlayerUID] = added;
                }

                if (!result.Succeeded)
                {
                    return TextCommandResult.Error(result.Message);
                }

                adapter.RefreshPlayerGroups(player);

                return TextCommandResult.Success(
                    "Test membership added. Check the FFMembershipTest "
                    + "chat channel, then return to General and run "
                    + "/factiongroupdebug testinviterollback.");
            }
            catch (Exception exception)
            {
                // Preserve the rollback record even if a later step throws.
                if (added != null)
                {
                    invitationTestMemberships[player.PlayerUID] = added;
                }

                api.Logger.Error(
                    "[FactionFramework] Invitation join diagnostic failed: "
                    + exception);

                return TextCommandResult.Error(
                    "The join diagnostic encountered an error. "
                    + "Check the server log."
                    + (added != null
                        ? " Run /factiongroupdebug testinviterollback "
                            + "to clean up the attempted membership."
                        : ""));
            }
        }

        private TextCommandResult OnTestInvitationRollback(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            if (!invitationTestMemberships.TryGetValue(
                player.PlayerUID,
                out var added))
            {
                return TextCommandResult.Error(
                    "You have no invitation-test membership "
                    + "awaiting rollback in this session.");
            }

            var adapter = new FactionNativeGroupAdapter(api);

            try
            {
                FactionOperationResult result =
                    adapter.RollbackAddedMember(added);

                if (!result.Succeeded)
                {
                    return TextCommandResult.Error(result.Message);
                }

                adapter.RefreshPlayerGroups(player);

                invitationTestMemberships.Remove(player.PlayerUID);

                return TextCommandResult.Success(
                    "Test membership rolled back. "
                    + "The FFMembershipTest group still exists, "
                    + "but your membership and its chat channel "
                    + "should now be absent.");
            }
            catch (Exception exception)
            {
                api.Logger.Error(
                    "[FactionFramework] Invitation rollback diagnostic "
                    + "failed: " + exception);

                return TextCommandResult.Error(
                    "The rollback diagnostic encountered an error. "
                    + "Its rollback record has been retained. "
                    + "Check the server log before retrying.");
            }
        }

        private TextCommandResult OnTestMembership(
            TextCommandCallingArgs args)
        {
            if (args.Caller.Player is not IServerPlayer player)
            {
                return TextCommandResult.Error(
                    "This command must be used by a player.");
            }

            const string testGroupName = "FFMembershipTest";

            var group = api.Groups.GetPlayerGroupByName(testGroupName);

            if (group == null)
            {
                return TextCommandResult.Error(
                    "First create the disposable group with "
                    + "/group create FFMembershipTest.");
            }

            if (group.OwnerUID != player.PlayerUID)
            {
                return TextCommandResult.Error(
                    "This diagnostic only operates on a test group "
                    + "whose recorded owner is you.");
            }

            int access = (int)args[0];

            EnumPlayerGroupMemberShip? requestedLevel = access == -1
                ? null
                : (EnumPlayerGroupMemberShip)access;

            groups.SetRemovalCallerMembership(
                args,
                group.Uid,
                requestedLevel,
                result =>
                {
                    player.SendMessage(
                        GlobalConstants.GeneralChatGroup,
                        result.Message,
                        EnumChatType.Notification);
                });

            return TextCommandResult.Deferred;
        }

        private TextCommandResult OnTestOfflineCleanup(
            TextCommandCallingArgs args)
        {
            const int targetGroupId = 501;
            const int unrelatedGroupId = 502;

            PlayerGroupMembership MakeMembership(int groupId)
            {
                return new PlayerGroupMembership
                {
                    GroupUid = groupId,
                    GroupName = $"DiagnosticGroup{groupId}",
                    Level = EnumPlayerGroupMemberShip.Member
                };
            }

            var offlineMemberships =
                new Dictionary<int, PlayerGroupMembership>
                {
                    [targetGroupId] = MakeMembership(targetGroupId),
                    [unrelatedGroupId] = MakeMembership(unrelatedGroupId)
                };

            var connectedMemberships =
                new Dictionary<int, PlayerGroupMembership>
                {
                    [targetGroupId] = MakeMembership(targetGroupId)
                };

            var membershipsByPlayer =
                new Dictionary<string, Dictionary<int, PlayerGroupMembership>>
                {
                    ["test-offline"] = offlineMemberships,
                    ["test-connected"] = connectedMemberships
                };

            var connectedPlayerUids = new HashSet<string>
    {
        "test-connected"
    };

            // Test 1: A connected player's reference blocks all cleanup.
            var blocked = FactionMembershipCleanup.RemoveOfflineReferences(
                targetGroupId,
                membershipsByPlayer,
                connectedPlayerUids,
                out int blockedCount);

            if (blocked.Succeeded
                || blockedCount != 0
                || offlineMemberships.Count != 2
                || !offlineMemberships.ContainsKey(targetGroupId)
                || !offlineMemberships.ContainsKey(unrelatedGroupId)
                || connectedMemberships.Count != 1
                || !connectedMemberships.ContainsKey(targetGroupId))
            {
                return TextCommandResult.Error(
                    "FAIL: Connected-player protection changed data "
                    + "or failed to reject cleanup.");
            }

            // Test 2: With both players offline, remove both target references.
            connectedPlayerUids.Clear();

            var cleaned = FactionMembershipCleanup.RemoveOfflineReferences(
                targetGroupId,
                membershipsByPlayer,
                connectedPlayerUids,
                out int cleanedCount);

            if (!cleaned.Succeeded
                || cleanedCount != 2
                || offlineMemberships.Count != 1
                || !offlineMemberships.ContainsKey(unrelatedGroupId)
                || offlineMemberships.ContainsKey(targetGroupId)
                || connectedMemberships.Count != 0)
            {
                return TextCommandResult.Error(
                    "FAIL: Offline cleanup did not remove exactly "
                    + "the two target references.");
            }

            // Test 3: Running cleanup again must be harmless.
            var repeated = FactionMembershipCleanup.RemoveOfflineReferences(
                targetGroupId,
                membershipsByPlayer,
                connectedPlayerUids,
                out int repeatedCount);

            if (!repeated.Succeeded
                || repeatedCount != 0
                || offlineMemberships.Count != 1
                || !offlineMemberships.ContainsKey(unrelatedGroupId)
                || connectedMemberships.Count != 0)
            {
                return TextCommandResult.Error(
                    "FAIL: Repeated cleanup was not harmless.");
            }

            // Test 4: A connected player without the target reference
            // must not prevent cleanup of someone else's offline reference.
            offlineMemberships[targetGroupId] =
                MakeMembership(targetGroupId);

            connectedPlayerUids.Add("test-connected");

            var unrelatedConnection =
                FactionMembershipCleanup.RemoveOfflineReferences(
                    targetGroupId,
                    membershipsByPlayer,
                    connectedPlayerUids,
                    out int finalCount);

            if (!unrelatedConnection.Succeeded
                || finalCount != 1
                || offlineMemberships.Count != 1
                || !offlineMemberships.ContainsKey(unrelatedGroupId)
                || connectedMemberships.Count != 0)
            {
                return TextCommandResult.Error(
                    "FAIL: An unrelated connected player blocked cleanup "
                    + "or cleanup changed unrelated memberships.");
            }

            return TextCommandResult.Success(
                "PASS: All four in-memory cleanup tests succeeded. "
                + "No game player records were used or changed.");
        }

        //END METHODS
    }
}
