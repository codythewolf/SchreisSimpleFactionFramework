using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionRemovalService
    {
        private readonly ICoreServerAPI api;
        private readonly FactionService factions;
        private readonly FactionGroupService groups;
        internal System.Func<TextCommandCallingArgs, FactionRecord, System.Action<FactionOperationResult>, bool>? InfluencePreview { get; set; }

        private readonly HashSet<string> pendingFactionIds =
            new HashSet<string>(StringComparer.Ordinal);

        public FactionRemovalService(
            ICoreServerAPI api,
            FactionService factions,
            FactionGroupService groups)
        {
            this.api = api;
            this.factions = factions;
            this.groups = groups;
        }

        // METHODS

        private FactionOperationResult CheckRemoval(
            IServerPlayer player,
            FactionRecord faction)
        {
            bool isLeader = faction.LeaderUid == player.PlayerUID;
            bool isAdmin = player.HasPrivilege(Privilege.controlserver);

            if (!isLeader && !isAdmin)
            {
                return FactionOperationResult.Error(
                    "Only the faction leader or an administrator "
                    + "can remove this faction.");
            }

            var external = factions.CheckExternalRemoval?.Invoke(faction.Id);
            if (external != null && !external.Succeeded) return external;

            if (faction.OwnershipTransition != null)
                return FactionOperationResult.Error("Resolve native ownership recovery with /factionsync before dissolution.");

            // Older factions might not have a native group.
            if (!faction.NativeGroupId.HasValue)
            {
                return FactionOperationResult.Success(
                    "Faction removal is allowed.");
            }

            int groupId = faction.NativeGroupId.Value;

            FactionOperationResult recoveryCheck =
                factions.CheckPlayerMembershipRecoveries(groupId);

            if (!recoveryCheck.Succeeded)
            {
                return recoveryCheck;
            }

            //Throws error if group is listed as pending recovery
            if (groups.HasPendingMembershipRecovery(groupId))
            {
                return FactionOperationResult.Error(
                    "This faction has an unresolved administrator membership recovery. "
                    + "The account that started removal must run "
                    + $"/factiongroupdebug recovermembership {groupId} "
                    + "before faction removal can continue.");
            }

            if (!api.Groups.PlayerGroupsById.TryGetValue(
                groupId, out var group))
            {
                // A previous attempt may have removed the group
                // but failed to finish removing the faction record.
                if (faction.RemovalPending)
                {
                    return FactionOperationResult.Success(
                        "Pending removal can continue.");
                }

                return FactionOperationResult.Error(
                    "The linked native group is missing, but this faction "
                    + "is not pending removal. Its link needs investigation.");
            }

            if (!Guid.TryParse(faction.Id, out Guid factionId))
            {
                return FactionOperationResult.Error(
                    "The faction has an invalid identifier.");
            }

            if (group.OwnerUID != faction.LeaderUid)
            {
                return FactionOperationResult.Error(
                    "The linked native group's owner "
                    + "does not match the faction. Removal was stopped.");
            }

            var membership = player.GetGroup(groupId);

            bool canUseOwnerRoute =
                group.OwnerUID == player.PlayerUID
                && membership != null
                && membership.Level == EnumPlayerGroupMemberShip.Owner;

            if (canUseOwnerRoute)
            {
                return FactionOperationResult.Success(
                    "Faction removal is allowed through native ownership.");
            }

            if (!isAdmin)
            {
                return FactionOperationResult.Error(
                    "Your native Owner membership could not be verified. "
                    + "An administrator must inspect the group.");
            }

            if (!player.HasPrivilege(Privilege.manageotherplayergroups))
            {
                return FactionOperationResult.Error(
                    "Administrator removal of this native group also requires "
                    + "the manageotherplayergroups privilege.");
            }

            return FactionOperationResult.Success(
                "Faction removal is allowed through administrator access.");

        }

        public void Remove(
            TextCommandCallingArgs request,
            string requestedName,
            System.Action<FactionOperationResult> onComplete)
        {
            if (request.Caller.Player is not IServerPlayer player)
            {
                onComplete(FactionOperationResult.Error(
                    "This command must be used by a player."));
                return;
            }

            if (!factions.IsLoaded)
            {
                onComplete(FactionOperationResult.Error(
                    "Faction world data is unavailable."));
                return;
            }

            string name = Regex.Replace(
                (requestedName ?? "").Trim(),
                @" +",
                " ");

            FactionRecord? faction = factions.GetFactions().Find(
                entry => string.Equals(
                    entry.Name,
                    name,
                    StringComparison.OrdinalIgnoreCase));

            if (faction == null)
            {
                onComplete(FactionOperationResult.Error(
                    $"Faction '{name}' does not exist."));
                return;
            }

            FactionOperationResult check = CheckRemoval(player, faction);

            if (!check.Succeeded)
            {
                onComplete(check);
                return;
            }

            if (InfluencePreview?.Invoke(request, faction, onComplete) == true) return;

            if (!pendingFactionIds.Add(faction.Id))
            {
                onComplete(FactionOperationResult.Error(
                    "A removal request for this faction "
                    + "is already being processed."));
                return;
            }

            bool finished = false;

            void Finish(FactionOperationResult result)
            {
                if (finished)
                {
                    return;
                }

                finished = true;
                pendingFactionIds.Remove(faction.Id);
                onComplete(result);
            }

            void RunSafely(System.Action action)
            {
                if (finished)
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
                        "[FactionFramework] Unexpected faction removal error "
                        + $"for '{faction.Name}' ({faction.Id}): {exception}");

                    Finish(FactionOperationResult.Error(
                        "An unexpected error interrupted faction removal. "
                        + "Check /faction info and the server log "
                        + "before trying again."));
                }
            }

            void StopPending(string reason)
            {
                api.Logger.Warning(
                    "[FactionFramework] Faction removal remains pending "
                    + $"for '{faction.Name}' ({faction.Id}): {reason}");

                Finish(FactionOperationResult.Error(
                    reason + " The faction remains pending removal."));
            }

            void CompleteRemoval()
            {
                Finish(factions.CompleteFactionRemoval(faction.Id));
            }

            RunSafely(() =>
            {
                FactionOperationResult started =
                    factions.BeginFactionRemoval(
                        player,
                        faction.Name,
                        out FactionRecord? removalRecord);

                if (!started.Succeeded)
                {
                    Finish(started);
                    return;
                }

                if (removalRecord == null)
                {
                    StopPending(
                        "The pending faction record could not be retrieved.");
                    return;
                }

                if (!removalRecord.NativeGroupId.HasValue)
                {
                    CompleteRemoval();
                    return;
                }

                int groupId = removalRecord.NativeGroupId.Value;

                if (!api.Groups.PlayerGroupsById.TryGetValue(
                    groupId, out var originalGroup))
                {
                    CompleteRemoval();
                    return;
                }

                var callerMembership = player.GetGroup(groupId);

                bool needsAdministratorRoute =
                    originalGroup.OwnerUID != player.PlayerUID
                    || callerMembership == null
                    || callerMembership.Level != EnumPlayerGroupMemberShip.Owner;

                if (needsAdministratorRoute)
                {
                    groups.DisbandGroupAsAdministrator(
                        request,
                        groupId,
                        result => RunSafely(() =>
                        {
                            if (!result.Succeeded)
                            {
                                StopPending(result.Message);
                                return;
                            }

                            CompleteRemoval();
                        }));

                    return;
                }

                // Start the native disband process.
                groups.DisbandOwnedGroup(
                    request,
                    groupId,
                    false,
                    firstResult => RunSafely(() =>
                    {
                        if (!firstResult.Succeeded)
                        {
                            StopPending(firstResult.Message);
                            return;
                        }

                        // Recheck the association before confirmation.
                        FactionOperationResult recheck =
                            CheckRemoval(player, removalRecord);

                        if (!recheck.Succeeded)
                        {
                            StopPending(recheck.Message);
                            return;
                        }

                        if (!api.Groups.PlayerGroupsById.TryGetValue(
                                groupId, out var currentGroup)
                            || !ReferenceEquals(originalGroup, currentGroup))
                        {
                            StopPending(
                                "The native group changed during removal.");
                            return;
                        }

                        // Confirm the native disband operation.
                        groups.DisbandOwnedGroup(
                            request,
                            groupId,
                            true,
                            finalResult => RunSafely(() =>
                            {
                                if (!finalResult.Succeeded)
                                {
                                    StopPending(finalResult.Message);
                                    return;
                                }

                                CompleteRemoval();
                            }));
                    }));
            });
        }

        // END METHODS
    }
}