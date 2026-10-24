using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionGroupService
    {
        private readonly ICoreServerAPI api;
        private readonly FactionNativeGroupCommandGuard commandGuard;
        private readonly FactionService factions;
        private readonly HashSet<string> pendingAdminRemovalFailures =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<int, RemovalMembershipSnapshot> pendingMembershipRecoveries = new();
        private readonly HashSet<string> pendingMembershipRestoreFailures =
            new HashSet<string>(StringComparer.Ordinal);

        public FactionGroupService(
            ICoreServerAPI api,
            FactionService factions,
            FactionNativeGroupCommandGuard commandGuard)
        {
            this.api = api;
            this.factions = factions;
            this.commandGuard = commandGuard;
        }

        internal sealed class RemovalMembershipSnapshot
        {
            internal PlayerGroup GroupInstance { get; }
            internal int GroupId { get; }
            internal string GroupName { get; }
            internal string GroupOwnerUid { get; }
            internal string PlayerUid { get; }
            internal EnumPlayerGroupMemberShip? OriginalLevel { get; }
            internal IServerPlayer? AddedOnlinePlayer { get; set; }

            internal RemovalMembershipSnapshot(
                PlayerGroup group,
                string playerUid,
                EnumPlayerGroupMemberShip? originalLevel)
            {
                GroupInstance = group;
                GroupId = group.Uid;
                GroupName = group.Name;
                GroupOwnerUid = group.OwnerUID;
                PlayerUid = playerUid;
                OriginalLevel = originalLevel;
            }
        }

        // METHODS

        internal FactionOperationResult ArmAdminRemovalFailure(
            IServerPlayer player)
        {
            if (!player.HasPrivilege(Privilege.controlserver)
                || !player.HasPrivilege(Privilege.manageotherplayergroups))
            {
                return FactionOperationResult.Error(
                    "This diagnostic requires both controlserver "
                    + "and manageotherplayergroups privileges.");
            }

            if (!pendingAdminRemovalFailures.Add(player.PlayerUID))
            {
                return FactionOperationResult.Error(
                    "An administrator-removal failure is already armed for you.");
            }

            return FactionOperationResult.Success(
                "Your next administrator-removal attempt will fail "
                + "after membership elevation and before native disbanding.");
        }

        internal FactionOperationResult CancelAdminRemovalFailure(
            IServerPlayer player)
        {
            bool removed =
                pendingAdminRemovalFailures.Remove(player.PlayerUID);

            return FactionOperationResult.Success(
                removed
                    ? "Your administrator-removal failure switch was cancelled."
                    : "You did not have an administrator-removal failure armed.");
        }

        internal FactionOperationResult ArmMembershipRestoreFailure(
            IServerPlayer player)
        {
            if (!player.HasPrivilege(Privilege.controlserver)
                || !player.HasPrivilege(Privilege.manageotherplayergroups))
            {
                return FactionOperationResult.Error(
                    "This diagnostic requires both controlserver "
                    + "and manageotherplayergroups privileges.");
            }

            if (!pendingMembershipRestoreFailures.Add(player.PlayerUID))
            {
                return FactionOperationResult.Error(
                    "A membership-restoration failure is already armed for you.");
            }

            return FactionOperationResult.Success(
                "Your next membership-restoration attempt will fail once "
                + "before changing the membership.");
        }

        internal FactionOperationResult CancelMembershipRestoreFailure(
            IServerPlayer player)
        {
            bool removed =
                pendingMembershipRestoreFailures.Remove(player.PlayerUID);

            return FactionOperationResult.Success(
                removed
                    ? "Your membership-restoration failure switch was cancelled."
                    : "No membership-restoration failure was armed for you.");
        }

        private FactionOperationResult ClearCompletedMembershipRecovery(
            int groupId,
            string playerUid)
        {
            FactionOperationResult cleared =
                factions.ClearMembershipRecovery(groupId, playerUid);

            if (!cleared.Succeeded)
            {
                api.Logger.Error(
                    "[FactionFramework] Could not clear saved membership recovery. "
                    + $"Group ID: {groupId} | Player UID: {playerUid} | "
                    + cleared.Message);

                return FactionOperationResult.Error(
                    "Membership restoration or group cleanup completed, "
                    + "but the saved recovery record could not be cleared. "
                    + "Recovery remains pending. Check the server log.");
            }

            pendingMembershipRecoveries.Remove(groupId);

            return FactionOperationResult.Success(
                "Membership recovery record cleared.");
        }

        internal void DisbandGroupAsAdministrator(
            TextCommandCallingArgs request,
            int groupId,
            System.Action<FactionOperationResult> onComplete)
        {
            if (HasPendingMembershipRecovery(groupId))
            {
                onComplete(FactionOperationResult.Error(
                    "This native group has an unresolved membership recovery. "
                    + $"Run /factiongroupdebug recovermembership {groupId} "
                    + "using the account that started the removal."));
                return;
            }

            FactionOperationResult captured =
                CaptureRemovalMembership(
                    request,
                    groupId,
                    out var snapshot);

            if (!captured.Succeeded || snapshot == null)
            {
                onComplete(FactionOperationResult.Error(
                    captured.Succeeded
                        ? "No membership snapshot was returned."
                        : captured.Message));
                return;
            }

            var player = (IServerPlayer)request.Caller.Player;
            var originalGroup = snapshot.GroupInstance;

            var recoveryData = new FactionMembershipRecoveryData
            {
                GroupId = snapshot.GroupId,
                GroupName = snapshot.GroupName,
                GroupOwnerUid = snapshot.GroupOwnerUid,
                PlayerUid = snapshot.PlayerUid,
                OriginalLevel = snapshot.OriginalLevel.HasValue
                    ? (int)snapshot.OriginalLevel.Value
                    : null
            };

            FactionOperationResult stored =
                factions.StoreMembershipRecovery(recoveryData);

            if (!stored.Succeeded)
            {
                onComplete(stored);
                return;
            }

            pendingMembershipRecoveries.Add(groupId, snapshot);

            bool finished = false;
            bool restorationStarted = false;
            bool addedToOnlinePlayers = false;

            void Finish(FactionOperationResult result)
            {
                if (finished)
                {
                    return;
                }

                finished = true;

                api.Logger.Notification(
                    "[FactionFramework] Administrator group removal: "
                    + $"Group ID: {groupId} | "
                    + $"Player UID: {player.PlayerUID} | "
                    + $"Success: {result.Succeeded} | {result.Message}");

                onComplete(result);
            }

            bool GroupMatchesSnapshot()
            {
                return api.Groups.PlayerGroupsById.TryGetValue(
                        groupId, out var currentGroup)
                    && ReferenceEquals(currentGroup, originalGroup)
                    && currentGroup.Name == snapshot.GroupName
                    && currentGroup.OwnerUID == snapshot.GroupOwnerUid;
            }

            void Abort(string reason)
            {
                if (finished || restorationStarted)
                {
                    return;
                }

                restorationStarted = true;

                // A deleted group cannot have its membership restored.
                if (!api.Groups.PlayerGroupsById.ContainsKey(groupId))
                {
                    Finish(FactionOperationResult.Error(
                        reason
                        + " The group is already absent. "
                        + "Remaining membership cleanup must be checked."));
                    return;
                }

                try
                {
                    RestoreRemovalMembership(
                        request,
                        snapshot,
                        restored =>
                        {
                            if (!restored.Succeeded)
                            {
                                Finish(FactionOperationResult.Error(
                                    reason
                                    + " Membership restoration also failed: "
                                    + restored.Message
                                    + " The original recovery data was retained."));
                                return;
                            }

                            if (addedToOnlinePlayers)
                            {
                                originalGroup.OnlinePlayers.Remove(player);
                            }

                            FactionOperationResult cleared =
                                ClearCompletedMembershipRecovery(
                                    groupId,
                                    snapshot.PlayerUid);

                            if (!cleared.Succeeded)
                            {
                                Finish(FactionOperationResult.Error(
                                    reason + " " + cleared.Message));
                                return;
                            }

                            Finish(FactionOperationResult.Error(
                                reason + " Your original membership was restored."));
                        });
                }
                catch (Exception exception)
                {
                    api.Logger.Error(
                        "[FactionFramework] Membership restoration threw "
                        + $"for group {groupId}: {exception}");

                    Finish(FactionOperationResult.Error(
                        reason
                        + " An exception interrupted membership restoration. "
                        + "Check the server log and native group membership."));
                }
            }

            void RunSafely(System.Action action)
            {
                if (finished || restorationStarted)
                {
                    return;
                }

                try
                {
                    action();
                }
                catch (Exception exception)
                {
                    api.Logger.Error(
                        "[FactionFramework] Administrator group removal threw "
                        + $"for group {groupId}: {exception}");

                    Abort("An unexpected error interrupted group removal.");
                }
            }

            void ExecuteDisbandStep(
                string operation,
                System.Action onSuccess)
            {
                if (!GroupMatchesSnapshot())
                {
                    Abort("The native group changed during removal.");
                    return;
                }

                if (player.ConnectionState != EnumClientState.Playing)
                {
                    Abort("You disconnected before group removal completed.");
                    return;
                }

                if (!player.HasPrivilege(Privilege.controlserver)
                    || !player.HasPrivilege(Privilege.manageotherplayergroups))
                {
                    Abort("Administrator privileges changed during removal.");
                    return;
                }

                var nativeArgs = new TextCommandCallingArgs
                {
                    Caller = request.Caller,
                    LanguageCode = request.LanguageCode
                };

                commandGuard.ExecuteFrameworkCommand(
                    $"/group {operation} {snapshot.GroupName}",
                    nativeArgs,
                    nativeResult => RunSafely(() =>
                    {
                        api.Logger.Notification(
                            "[FactionFramework] Administrator native disband: "
                            + $"{operation} | {nativeResult.Status} | "
                            + $"{nativeResult.StatusMessage} | "
                            + $"Group ID: {groupId}");

                        if (nativeResult.Status != EnumCommandStatus.Success)
                        {
                            Abort(
                                "The native disband command reported failure. "
                                + "Check the server log.");
                            return;
                        }

                        onSuccess();
                    }));
            }

            RunSafely(() =>
            {
                SetRemovalCallerMembership(
                    request,
                    groupId,
                    EnumPlayerGroupMemberShip.Owner,
                    elevated => RunSafely(() =>
                    {
                        if (!elevated.Succeeded)
                        {
                            Abort(elevated.Message);
                            return;
                        }

                        if (!GroupMatchesSnapshot())
                        {
                            Abort("The native group changed during elevation.");
                            return;
                        }

                        // Native addplayer does not maintain this collection.
                        // Native disband uses it to remove online memberships
                        // and send updated group information to clients.
                        if (!originalGroup.OnlinePlayers.Contains(player))
                        {
                            originalGroup.OnlinePlayers.Add(player);
                            addedToOnlinePlayers = true;
                            snapshot.AddedOnlinePlayer = player;
                        }

                        //Test code block to simulate an admin-executed group removal failure
                        if (pendingAdminRemovalFailures.Remove(player.PlayerUID))
                        {
                            api.Logger.Notification(
                                "[FactionFramework] Injected administrator-removal failure "
                                + $"after membership elevation. Group ID: {groupId} | "
                                + $"Player UID: {player.PlayerUID}");

                            Abort(
                                "Deliberate test failure after membership elevation.");
                            return;
                        }

                        ExecuteDisbandStep("disband", () =>
                        {
                            ExecuteDisbandStep("confirmdisband", () =>
                            {
                                bool groupStillExists =
                                    api.Groups.PlayerGroupsById.ContainsKey(groupId);

                                bool membershipStillExists =
                                    player.GetGroup(groupId) != null;

                                if (groupStillExists || membershipStillExists)
                                {
                                    Abort(
                                        "Native disband finished, but the group "
                                        + "or your membership still exists.");
                                    return;
                                }

                                //removes the group from the recoveries list after successful removal
                                FactionOperationResult cleared =
                                    ClearCompletedMembershipRecovery(
                                        groupId,
                                        snapshot.PlayerUid);

                                if (!cleared.Succeeded)
                                {
                                    Finish(cleared);
                                    return;
                                }

                                Finish(FactionOperationResult.Success(
                                    "The native group and your temporary "
                                    + "membership were removed."));
                            });
                        });
                    }));
            });
        }

        internal FactionOperationResult CaptureRemovalMembership(
            TextCommandCallingArgs request,
            int groupId,
            out RemovalMembershipSnapshot? snapshot)
        {
            snapshot = null;

            if (request.Caller.Player is not IServerPlayer player)
            {
                return FactionOperationResult.Error(
                    "Membership capture requires a server player.");
            }

            if (!player.HasPrivilege(Privilege.controlserver)
                || !player.HasPrivilege(Privilege.manageotherplayergroups))
            {
                return FactionOperationResult.Error(
                    "This operation requires both controlserver "
                    + "and manageotherplayergroups privileges.");
            }

            if (!api.Groups.PlayerGroupsById.TryGetValue(
                groupId, out var group))
            {
                return FactionOperationResult.Error(
                    $"Native group ID {groupId} does not exist.");
            }

            var membership = player.GetGroup(groupId);

            if (membership != null
                && (membership.GroupUid != groupId
                    || (int)membership.Level < 0
                    || (int)membership.Level > 3))
            {
                return FactionOperationResult.Error(
                    "The existing native membership is inconsistent. "
                    + "Capture was stopped.");
            }

            snapshot = new RemovalMembershipSnapshot(
                group,
                player.PlayerUID,
                membership?.Level);

            string description = snapshot.OriginalLevel.HasValue
                ? snapshot.OriginalLevel.Value.ToString()
                : "absent";

            return FactionOperationResult.Success(
                $"Captured original membership: {description}.");
        }

        internal void RestoreRemovalMembership(
            TextCommandCallingArgs request,
            RemovalMembershipSnapshot snapshot,
            System.Action<FactionOperationResult> onComplete)
        {
            if (request.Caller.Player is not IServerPlayer player
                || player.PlayerUID != snapshot.PlayerUid)
            {
                onComplete(FactionOperationResult.Error(
                    "Only the player whose membership was captured "
                    + "can use this restoration operation."));
                return;
            }

            if (!api.Groups.PlayerGroupsById.TryGetValue(
                    snapshot.GroupId, out var group))
            {
                onComplete(FactionOperationResult.Error(
                    "The native group no longer exists. "
                    + "Membership restoration cannot run; "
                    + "remaining membership cleanup must be checked separately."));
                return;
            }

            if (!ReferenceEquals(group, snapshot.GroupInstance)
                || group.Name != snapshot.GroupName
                || group.OwnerUID != snapshot.GroupOwnerUid)
            {
                onComplete(FactionOperationResult.Error(
                    "The native group's identity changed after capture. "
                    + "Automatic membership restoration was stopped."));
                return;
            }

            if (pendingMembershipRestoreFailures.Remove(player.PlayerUID))
            {
                api.Logger.Notification(
                    "[FactionFramework] Injected membership-restoration failure. "
                    + $"Group ID: {snapshot.GroupId} | "
                    + $"Player UID: {snapshot.PlayerUid}");

                onComplete(FactionOperationResult.Error(
                    "Deliberate test failure before membership restoration."));
                return;
            }

            SetRemovalCallerMembership(
                request,
                snapshot.GroupId,
                snapshot.OriginalLevel,
                onComplete);
        }

        public void CreateOwnedGroup(
            TextCommandCallingArgs request,
            string groupName,
            System.Action<FactionOperationResult, int?> onComplete)
        {
            if (request.Caller.Player is not IServerPlayer player)
            {
                onComplete(
                    FactionOperationResult.Error(
                        "Group creation requires a server player."),
                    null);

                return;
            }

            if (string.IsNullOrWhiteSpace(groupName)
                || !Regex.IsMatch(
                    groupName,
                    @"\A[A-Za-z][A-Za-z0-9_]{0,31}\z"))
            {
                onComplete(
                    FactionOperationResult.Error(
                        "For this prototype, use a group name of 1–32 "
                        + "letters, numbers, or underscores, starting "
                        + "with a letter."),
                    null);

                return;
            }

            foreach (var existing in api.Groups.PlayerGroupsById.Values)
            {
                if (string.Equals(
                    existing.Name,
                    groupName,
                    StringComparison.OrdinalIgnoreCase))
                {
                    onComplete(
                        FactionOperationResult.Error(
                            $"Native group '{groupName}' already exists."),
                        null);

                    return;
                }
            }

            var nativeArgs = new TextCommandCallingArgs
            {
                Caller = request.Caller,
                LanguageCode = request.LanguageCode
            };

            api.ChatCommands.ExecuteUnparsed(
                "/group create " + groupName,
                nativeArgs,
                nativeResult =>
                {
                    var group =
                        api.Groups.GetPlayerGroupByName(groupName);

                    if (nativeResult.Status != EnumCommandStatus.Success
                        || group == null)
                    {
                        api.Logger.Error(
                            "[FactionFramework] Native group creation failed: "
                            + $"{nativeResult.Status} | "
                            + $"{nativeResult.StatusMessage} | "
                            + $"Group: {groupName} | ID: {group?.Uid}");

                        onComplete(
                            FactionOperationResult.Error(
                                "Native group creation did not complete successfully. "
                                + "Check the server log and /factiongroupdebug."),
                            group?.Uid);

                        return;
                    }

                    var membership = player.GetGroup(group.Uid);

                    if (group.Uid <= 0
                        || group.OwnerUID != player.PlayerUID
                        || membership == null
                        || membership.Level != EnumPlayerGroupMemberShip.Owner)
                    {
                        api.Logger.Error(
                            "[FactionFramework] Native group exists, "
                            + "but owner verification failed. "
                            + $"Group: {groupName} | ID: {group.Uid}");

                        onComplete(
                            FactionOperationResult.Error(
                                "The native group exists, but its owner membership "
                                + "could not be verified. Check /factiongroupdebug."),
                            group.Uid);

                        return;
                    }

                    onComplete(
                        FactionOperationResult.Success(
                            $"Created native group '{group.Name}' "
                            + $"with verified owner membership. ID: {group.Uid}."),
                        group.Uid);
                });
        }

        public void DisbandOwnedGroup(
            TextCommandCallingArgs request,
            int groupId,
            bool confirm,
            System.Action<FactionOperationResult> onComplete)
        {
            if (request.Caller.Player is not IServerPlayer player)
            {
                onComplete(FactionOperationResult.Error(
                    "Group removal requires a server player."));

                return;
            }

            if (!api.Groups.PlayerGroupsById.TryGetValue(
                groupId,
                out var group))
            {
                onComplete(FactionOperationResult.Error(
                    $"Native group ID {groupId} does not exist."));

                return;
            }

            if (group.OwnerUID != player.PlayerUID)
            {
                onComplete(FactionOperationResult.Error(
                    "Only the native group's owner can perform this operation."));

                return;
            }

            string groupName = group.Name;

            if (!Regex.IsMatch(
                groupName,
                @"\A[A-Za-z][A-Za-z0-9_]{0,31}\z"))
            {
                onComplete(FactionOperationResult.Error(
                    "This prototype supports only simple group names."));

                return;
            }

            var nativeArgs = new TextCommandCallingArgs
            {
                Caller = request.Caller,
                LanguageCode = request.LanguageCode
            };

            string operation = confirm
                ? "confirmdisband"
                : "disband";

            commandGuard.ExecuteFrameworkCommand(
                "/group " + operation + " " + groupName,
                nativeArgs,
                nativeResult =>
                {
                    api.Logger.Notification(
                        $"[FactionFramework] Native group {operation}: "
                        + $"{nativeResult.Status} | "
                        + $"{nativeResult.StatusMessage} | "
                        + $"Group: {groupName} | ID: {groupId}");

                    if (nativeResult.Status != EnumCommandStatus.Success)
                    {
                        onComplete(FactionOperationResult.Error(
                            "The native disband command did not report success. "
                            + "Check the server log for its response."));

                        return;
                    }

                    if (!confirm)
                    {
                        onComplete(FactionOperationResult.Success(
                            "Disband request submitted. "
                            + "Use /factiongroupdebug confirmremove to confirm."));

                        return;
                    }

                    bool groupStillExists =
                        api.Groups.PlayerGroupsById.ContainsKey(groupId);

                    bool membershipStillExists =
                        player.GetGroup(groupId) != null;

                    if (groupStillExists || membershipStillExists)
                    {
                        onComplete(FactionOperationResult.Error(
                            "The native command completed, but the group "
                            + "or your membership still exists. "
                            + "Run /factiongroupdebug and check the log."));

                        return;
                    }

                    onComplete(FactionOperationResult.Success(
                        $"Removed native group '{groupName}' "
                        + "and verified removal of your membership."));
                });
        }

        internal bool HasPendingMembershipRecovery(int groupId)
        {
            return pendingMembershipRecoveries.ContainsKey(groupId)
                || factions.GetMembershipRecovery(groupId) != null;
        }

        internal void SetRemovalCallerMembership(
            TextCommandCallingArgs request,
            int groupId,
            EnumPlayerGroupMemberShip? requestedLevel,
            System.Action<FactionOperationResult> onComplete)
        {
            if (request.Caller.Player is not IServerPlayer player)
            {
                onComplete(FactionOperationResult.Error(
                    "Membership changes require a server player."));
                return;
            }

            if (!player.HasPrivilege(Privilege.controlserver)
                || !player.HasPrivilege(Privilege.manageotherplayergroups))
            {
                onComplete(FactionOperationResult.Error(
                    "This operation requires both controlserver "
                    + "and manageotherplayergroups privileges."));
                return;
            }

            if (requestedLevel.HasValue
                && ((int)requestedLevel.Value < 0
                    || (int)requestedLevel.Value > 3))
            {
                onComplete(FactionOperationResult.Error(
                    "The requested membership level is invalid."));
                return;
            }

            if (!api.Groups.PlayerGroupsById.TryGetValue(
                groupId, out var originalGroup))
            {
                onComplete(FactionOperationResult.Error(
                    $"Native group ID {groupId} does not exist."));
                return;
            }

            string groupName = originalGroup.Name;
            string originalOwnerUid = originalGroup.OwnerUID;
            string playerName = player.PlayerName;

            // These values will become individual native command arguments.
            if (!Regex.IsMatch(
                    groupName,
                    @"\A[A-Za-z][A-Za-z0-9_]{0,31}\z")
                || !Regex.IsMatch(
                    playerName,
                    @"\A[A-Za-z0-9_-]+\z"))
            {
                onComplete(FactionOperationResult.Error(
                    "The group or player name cannot be safely passed "
                    + "to this helper's native command."));
                return;
            }

            string command = requestedLevel.HasValue
                ? $"/group addplayer {groupName} {playerName} "
                    + $"{(int)requestedLevel.Value}"
                : $"/group removeplayer {groupName} {playerName}";

            var nativeArgs = new TextCommandCallingArgs
            {
                Caller = request.Caller,
                LanguageCode = request.LanguageCode
            };

            commandGuard.ExecuteFrameworkCommand(
                command,
                nativeArgs,
                nativeResult =>
                {
                    api.Logger.Notification(
                        "[FactionFramework] Native membership change: "
                        + $"{nativeResult.Status} | "
                        + $"{nativeResult.StatusMessage} | "
                        + $"Group ID: {groupId} | "
                        + $"Player UID: {player.PlayerUID}");

                    if (!api.Groups.PlayerGroupsById.TryGetValue(
                            groupId, out var currentGroup)
                        || !ReferenceEquals(originalGroup, currentGroup)
                        || currentGroup.Name != groupName
                        || currentGroup.OwnerUID != originalOwnerUid)
                    {
                        onComplete(FactionOperationResult.Error(
                            "The native group changed during the operation. "
                            + "Its membership state needs inspection."));
                        return;
                    }

                    var membership = player.GetGroup(groupId);

                    bool matchesRequestedState = requestedLevel.HasValue
                        ? membership != null
                            && membership.GroupUid == groupId
                            && membership.Level == requestedLevel.Value
                        : membership == null;

                    if (nativeResult.Status != EnumCommandStatus.Success
                        || !matchesRequestedState)
                    {
                        onComplete(FactionOperationResult.Error(
                            "The requested membership change could not "
                            + "be verified. Check the server log."));
                        return;
                    }

                    string description = requestedLevel.HasValue
                        ? requestedLevel.Value.ToString()
                        : "absent";

                    onComplete(FactionOperationResult.Success(
                        $"Verified native membership: {description}. "
                        + "The recorded group owner is unchanged."));
                });
        }

        internal void RecoverRemovalMembership(
            TextCommandCallingArgs request,
            int groupId,
            System.Action<FactionOperationResult> onComplete)
        {
            if (request.Caller.Player is not IServerPlayer player)
            {
                onComplete(FactionOperationResult.Error(
                    "Membership recovery requires a server player."));
                return;
            }

            if (!factions.IsLoaded)
            {
                onComplete(FactionOperationResult.Error(
                    "Faction world data is unavailable."));
                return;
            }

            if (!player.HasPrivilege(Privilege.controlserver)
                || !player.HasPrivilege(Privilege.manageotherplayergroups))
            {
                onComplete(FactionOperationResult.Error(
                    "Recovery requires both controlserver "
                    + "and manageotherplayergroups privileges."));
                return;
            }

            FactionMembershipRecoveryData? saved =
                factions.GetMembershipRecovery(groupId);

            if (saved == null)
            {
                onComplete(FactionOperationResult.Error(
                    "There is no saved membership recovery for this group."));
                return;
            }

            if (saved.PlayerUid != player.PlayerUID)
            {
                onComplete(FactionOperationResult.Error(
                    "This recovery belongs to another player. "
                    + "Use the account that started the removal."));
                return;
            }

            if (!api.Groups.PlayerGroupsById.TryGetValue(
                groupId, out var group))
            {
                if (player.GetGroup(groupId) != null)
                {
                    onComplete(FactionOperationResult.Error(
                        "The group is absent, but your membership still exists. "
                        + "Recovery remains pending; reconnect and check again."));
                    return;
                }

                FactionOperationResult cleared =
                    ClearCompletedMembershipRecovery(
                        groupId,
                        saved.PlayerUid);

                if (!cleared.Succeeded)
                {
                    onComplete(cleared);
                    return;
                }

                onComplete(FactionOperationResult.Success(
                    "The group and your membership are already absent. "
                    + "Saved recovery data was cleared. "
                    + "Retry /faction remove to finish faction cleanup."));
                return;
            }

            if (group.Name != saved.GroupName
                || group.OwnerUID != saved.GroupOwnerUid)
            {
                onComplete(FactionOperationResult.Error(
                    "The native group does not match the saved recovery record. "
                    + "Recovery was stopped and its data was retained."));
                return;
            }

            if (!pendingMembershipRecoveries.TryGetValue(
                groupId, out var snapshot))
            {
                EnumPlayerGroupMemberShip? originalLevel =
                    saved.OriginalLevel.HasValue
                        ? (EnumPlayerGroupMemberShip)saved.OriginalLevel.Value
                        : null;

                snapshot = new RemovalMembershipSnapshot(
                    group,
                    saved.PlayerUid,
                    originalLevel);

                // After reconnecting, the temporary Owner membership may have
                // placed the player in OnlinePlayers. Remove that entry when
                // restoring an originally absent or None-level membership.
                if (!originalLevel.HasValue
                    || originalLevel.Value == EnumPlayerGroupMemberShip.None)
                {
                    snapshot.AddedOnlinePlayer = player;
                }

                pendingMembershipRecoveries.Add(groupId, snapshot);
            }

            RestoreRemovalMembership(
                request,
                snapshot,
                result =>
                {
                    if (!result.Succeeded)
                    {
                        onComplete(FactionOperationResult.Error(
                            result.Message
                            + " The saved original membership was retained."));
                        return;
                    }

                    if (snapshot.AddedOnlinePlayer != null)
                    {
                        snapshot.GroupInstance.OnlinePlayers.Remove(
                            snapshot.AddedOnlinePlayer);
                    }

                    FactionOperationResult cleared =
                        ClearCompletedMembershipRecovery(
                            groupId,
                            saved.PlayerUid);

                    if (!cleared.Succeeded)
                    {
                        onComplete(cleared);
                        return;
                    }

                    onComplete(FactionOperationResult.Success(
                        "Your original membership was restored. "
                        + "Saved recovery data was cleared. "
                        + "You can retry faction removal."));
                });
        }


        //END METHODS
    }
}