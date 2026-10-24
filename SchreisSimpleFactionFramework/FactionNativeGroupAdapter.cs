using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Server;

namespace FactionFramework
{
    internal sealed class FactionNativeGroupAdapter
    {
        private readonly ICoreServerAPI api;
        private readonly System.Func<string, FactionRecord?>? factionLookup;
        private readonly HashSet<string> refreshPending = new(StringComparer.Ordinal);

        // Native packet ID used by Vintage Story 1.22.7
        // for the player's complete group list.
        private const int PlayerGroupsPacketId = 49;

        //Extends server api to system.
        internal FactionNativeGroupAdapter(
            ICoreServerAPI api,
            System.Func<string, FactionRecord?>? factionLookup = null)
        {
            this.api = api;
            this.factionLookup = factionLookup;
        }

        //Class allows for membership snapshot while attempting to add member to group. Used for recovery on failure
        internal sealed class AddedMembership
        {
            internal ServerPlayer Player { get; }
            internal PlayerGroup Group { get; }
            internal PlayerGroupMembership Membership { get; }
            internal bool OnlinePlayerAdded { get; set; }

            internal AddedMembership(
                ServerPlayer player,
                PlayerGroup group,
                PlayerGroupMembership membership)
            {
                Player = player;
                Group = group;
                Membership = membership;
            }
        }

        //Class allows for membership snapshot while attempting to remove member from group. Used for recovery on failure
        internal FactionOperationResult CheckCanAddMember(
            IServerPlayer player,
            int groupId)
        {
            if (api.World is not ServerMain
                || player is not ServerPlayer serverPlayer)
            {
                return FactionOperationResult.Error(
                    "Native group membership requires the "
                    + "Vintage Story server implementation.");
            }

            if (player.ConnectionState != EnumClientState.Playing)
            {
                return FactionOperationResult.Error(
                    "You must be fully connected to join a faction.");
            }

            if (!api.Groups.PlayerGroupsById.TryGetValue(
                groupId,
                out var group))
            {
                return FactionOperationResult.Error(
                    "The faction's native group no longer exists.");
            }

            var memberships =
                serverPlayer.serverdata.PlayerGroupMemberShips;

            if (memberships.ContainsKey(groupId))
            {
                return FactionOperationResult.Error(
                    "You already have a native membership entry "
                    + "for this group. No membership was changed.");
            }

            foreach (var onlinePlayer in group.OnlinePlayers)
            {
                if (onlinePlayer.PlayerUID == player.PlayerUID)
                {
                    return FactionOperationResult.Error(
                        "The group's online-player list already contains "
                        + "your player, but your membership is missing. "
                        + "No membership was changed.");
                }
            }

            return FactionOperationResult.Success(
                "The native group membership checks passed.");
        }

        internal FactionOperationResult AddMember(
            IServerPlayer player,
            int groupId,
            out AddedMembership? addedMembership)
        {
            addedMembership = null;

            FactionOperationResult check =
                CheckCanAddMember(player, groupId);

            if (!check.Succeeded)
            {
                return check;
            }

            // The shared check verified these types and the group.
            // This operation runs synchronously on the server thread.
            var server = (ServerMain)api.World;
            var serverPlayer = (ServerPlayer)player;
            PlayerGroup group = api.Groups.PlayerGroupsById[groupId];

            PlayerGroupMembership membership =
                serverPlayer.serverdata.JoinGroup(
                    group,
                    EnumPlayerGroupMemberShip.Member);

            addedMembership = new AddedMembership(
                serverPlayer,
                group,
                membership);

            server.PlayerDataManager.playerDataDirty = true;

            group.OnlinePlayers.Add(player);
            addedMembership.OnlinePlayerAdded = true;

            return FactionOperationResult.Success(
                "Native group membership added.");
        }

        private static Packet_PlayerGroup BuildGroupPacket(
            PlayerGroup group,
            PlayerGroupMembership membership)
        {
            var packet = new Packet_PlayerGroup
            {
                Uid = group.Uid,
                Name = group.Name,
                Owneruid = group.OwnerUID,
                Membership = (int)membership.Level
            };

            var history = new List<Packet_ChatLine>();

            foreach (var line in group.ChatHistory)
            {
                history.Add(new Packet_ChatLine
                {
                    Groupid = group.Uid,
                    ChatType = (int)line.ChatType,
                    Message = line.Message
                });
            }

            packet.SetChathistory(history.ToArray());

            return packet;
        }

        internal void RefreshPlayerGroups(IServerPlayer player)
        {
            if (api.World is not ServerMain server
                || player is not ServerPlayer serverPlayer)
            {
                throw new InvalidOperationException(
                    "Native group synchronization requires the "
                    + "Vintage Story server implementation.");
            }

            var packets = new List<Packet_PlayerGroup>();

            foreach (var entry
                in serverPlayer.serverdata.PlayerGroupMemberShips)
            {
                PlayerGroupMembership membership = entry.Value;

                if (membership.Level == EnumPlayerGroupMemberShip.None)
                {
                    continue;
                }

                if (!api.Groups.PlayerGroupsById.TryGetValue(
                    entry.Key,
                    out var group))
                {
                    continue;
                }

                packets.Add(BuildGroupPacket(group, membership));
            }

            var groupList = new Packet_PlayerGroups();
            groupList.SetGroups(packets.ToArray());

            server.SendPacket(
                player,
                new Packet_Server
                {
                    Id = PlayerGroupsPacketId,
                    PlayerGroups = groupList
                });
        }

        internal FactionOperationResult RollbackAddedMember(
            AddedMembership added)
        {
            if (api.World is not ServerMain server)
            {
                return FactionOperationResult.Error(
                    "Native membership rollback requires the "
                    + "Vintage Story server implementation.");
            }

            if (!api.Groups.PlayerGroupsById.TryGetValue(
                added.Group.Uid,
                out var currentGroup)
                || !ReferenceEquals(currentGroup, added.Group))
            {
                return FactionOperationResult.Error(
                    "The native group changed or disappeared. "
                    + "Membership rollback was not applied.");
            }

            var memberships =
                added.Player.serverdata.PlayerGroupMemberShips;

            if (memberships.TryGetValue(
                added.Group.Uid,
                out var currentMembership))
            {
                if (!ReferenceEquals(
                        currentMembership,
                        added.Membership)
                    || currentMembership.Level
                        != EnumPlayerGroupMemberShip.Member)
                {
                    return FactionOperationResult.Error(
                        "The native membership changed after joining. "
                        + "Membership rollback was not applied.");
                }

                added.Player.serverdata.LeaveGroup(added.Group);

                server.PlayerDataManager.playerDataDirty = true;
            }

            if (added.OnlinePlayerAdded)
            {
                added.Group.OnlinePlayers.Remove(added.Player);
                added.OnlinePlayerAdded = false;
            }

            return FactionOperationResult.Success(
                "The membership created by this attempt was removed.");
        }


        private PlayerGroup VerifiedManagedGroup(string factionId)
        {
            if (factionLookup == null)
            {
                throw new InvalidOperationException(
                    "Managed-group lookup is unavailable for this adapter instance.");
            }

            FactionRecord? faction = factionLookup(factionId);
            if (faction == null)
            {
                throw new InvalidOperationException(
                    $"Faction '{factionId}' is no longer available.");
            }

            if (!faction.NativeGroupId.HasValue
                || !api.Groups.PlayerGroupsById.TryGetValue(
                    faction.NativeGroupId.Value,
                    out var group))
            {
                throw new InvalidOperationException(
                    $"Native group missing for '{faction.Name}'; administrator repair required.");
            }

            if (!NativeOwnershipTransition.AcceptsOwner(faction, group.OwnerUID))
            {
                throw new InvalidOperationException(
                    $"Native group identity mismatch for '{faction.Name}'; no changes made to this group.");
            }

            // The saved numeric link and owner identify the group; its name is presentation.
            FactionNativeGroupNaming.Reconcile(api, faction, group);
            return group;
        }

        internal Dictionary<string, int> ReadManagedMembership(string factionId)
        {
            PlayerGroup group = VerifiedManagedGroup(factionId);
            var result = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var data in api.PlayerData.PlayerDataByUid.Values)
            {
                if (data.PlayerGroupMemberships.TryGetValue(
                    group.Uid,
                    out var membership))
                {
                    result[data.PlayerUID] = (int)membership.Level;
                }
            }

            foreach (var player in api.Server.Players)
            {
                if (player is not ServerPlayer serverPlayer)
                {
                    throw new InvalidOperationException(
                        "Unsupported server player implementation.");
                }

                if (serverPlayer.serverdata.PlayerGroupMemberShips.TryGetValue(
                    group.Uid,
                    out var membership))
                {
                    result[player.PlayerUID] = Math.Max(
                        result.GetValueOrDefault(player.PlayerUID),
                        (int)membership.Level);
                }
            }

            // A stale online cache entry is also a removal that must be repaired.
            foreach (var player in group.OnlinePlayers)
            {
                if (!result.ContainsKey(player.PlayerUID))
                {
                    result[player.PlayerUID] = 0;
                }
            }

            return result;
        }

        internal void SetManagedMembership(
            string factionId,
            string playerUid,
            int? level)
        {
            PlayerGroup group = VerifiedManagedGroup(factionId);

            if (api.World is not ServerMain server)
            {
                throw new InvalidOperationException(
                    "Unsupported server implementation.");
            }

            // A transfer links two different players: failure to demote the old
            // owner must also withhold promotion of the new one.
            var transition = factionLookup?.Invoke(factionId)?.OwnershipTransition;
            if (level == (int)EnumPlayerGroupMemberShip.Owner && transition != null
                && playerUid == transition.ToUid)
            {
                var current = ReadManagedMembership(factionId);
                if (!NativeOwnershipTransition.CanPromoteSuccessor(factionLookup!(factionId)!,
                    playerUid, level, current, (int)EnumPlayerGroupMemberShip.Owner))
                    throw new InvalidOperationException("New owner promotion waits for the former owner's rank reduction.");
            }

            var data = api.PlayerData.GetPlayerDataByUid(playerUid);
            var online = api.Server.Players.FirstOrDefault(
                p => p.PlayerUID == playerUid);

            if (data == null && level.HasValue)
            {
                throw new InvalidOperationException(
                    $"Player data missing for {playerUid}.");
            }

            if (online != null && online is not ServerPlayer)
            {
                throw new InvalidOperationException(
                    "Unsupported player implementation.");
            }

            if (online != null)
            {
                refreshPending.Add(playerUid);
            }

            bool changed = false;

            // Mark dirty before mutations, so a later exception cannot lose a partial update.
            server.PlayerDataManager.playerDataDirty = true;

            void Apply(Dictionary<int, PlayerGroupMembership> memberships)
            {
                if (!level.HasValue)
                {
                    changed |= memberships.Remove(group.Uid);
                    return;
                }

                if (!memberships.TryGetValue(group.Uid, out var member))
                {
                    memberships[group.Uid] = member = new PlayerGroupMembership();
                    changed = true;
                }

                changed |= member.GroupUid != group.Uid
                    || member.GroupName != group.Name
                    || (int)member.Level != level.Value;

                member.GroupUid = group.Uid;
                member.GroupName = group.Name;
                member.Level = (EnumPlayerGroupMemberShip)level.Value;
            }

            if (data != null)
            {
                Apply(data.PlayerGroupMemberships);
            }

            if (online is ServerPlayer sp)
            {
                Apply(sp.serverdata.PlayerGroupMemberShips);
            }

            var listed = group.OnlinePlayers
                .Where(p => p.PlayerUID == playerUid)
                .ToArray();
            bool shouldList = level.HasValue
                && online != null
                && online.ConnectionState == EnumClientState.Playing;

            if (listed.Length != (shouldList ? 1 : 0)
                || (shouldList
                    && !ReferenceEquals(listed.FirstOrDefault(), online)))
            {
                foreach (var entry in listed)
                {
                    group.OnlinePlayers.Remove(entry);
                }

                if (shouldList)
                {
                    group.OnlinePlayers.Add(online!);
                }

                changed = true;
            }

            if (changed && online != null)
            {
                refreshPending.Add(playerUid);
            }

            // Verify both persisted and live records; never report an incomplete removal as complete.
            void Verify(Dictionary<int, PlayerGroupMembership> memberships)
            {
                bool exists = memberships.TryGetValue(
                    group.Uid,
                    out var membership);

                if (exists != level.HasValue
                    || (exists
                        && ((int)membership!.Level != level
                            || membership.GroupUid != group.Uid)))
                {
                    throw new InvalidOperationException(
                        "Native membership postcondition failed.");
                }
            }

            if (data != null)
            {
                Verify(data.PlayerGroupMemberships);
            }

            if (online is ServerPlayer live)
            {
                Verify(live.serverdata.PlayerGroupMemberShips);
            }
        }

        internal bool CommitOwnershipTransition(FactionRecord faction)
        {
            var transition = faction.OwnershipTransition
                ?? throw new InvalidOperationException("No ownership transition exists.");
            var group = VerifiedManagedGroup(faction.Id);
            if (!transition.Matches(faction) || api.World is not ServerMain server)
                throw new InvalidOperationException("Ownership transition or server implementation is invalid.");
            // This runs only after removals, reductions, and desired membership verification.
            var members = ReadManagedMembership(faction.Id);
            if (!members.TryGetValue(transition.ToUid, out var nextLevel)
                || nextLevel != (int)EnumPlayerGroupMemberShip.Owner
                || members.Any(m => m.Key != transition.ToUid && m.Value >= (int)EnumPlayerGroupMemberShip.Owner))
                throw new InvalidOperationException("Native owner ranks are not ready for ownership commit.");
            if (group.OwnerUID != transition.ToUid)
            {
                server.PlayerDataManager.playerGroupsDirty = true;
                group.OwnerUID = transition.ToUid;
            }
            if (group.OwnerUID != faction.LeaderUid)
                throw new InvalidOperationException("Native owner postcondition failed.");
            foreach (var player in api.Server.Players)
                if (player.GetGroup(group.Uid) != null) refreshPending.Add(player.PlayerUID);
            // The game's own writer clears this flag only after writing group data.
            // Keep the saved old/new-owner bridge across a crash before that write.
            return !server.PlayerDataManager.playerGroupsDirty;
        }

        internal void RefreshPendingPlayers(FactionReconciliationResult result)
        {
            foreach (string playerUid in refreshPending.ToArray())
            {
                var player = api.Server.Players.FirstOrDefault(
                    p => p.PlayerUID == playerUid);

                if (player == null
                    || player.ConnectionState != EnumClientState.Playing)
                {
                    refreshPending.Remove(playerUid);
                    continue;
                }

                try
                {
                    RefreshPlayerGroups(player);
                    refreshPending.Remove(playerUid);
                }
                catch (Exception ex)
                {
                    result.Failures.Add(new FactionSyncFailure
                    {
                        PlayerUid = playerUid,
                        Operation = FactionSyncOperation.ClientRefresh,
                        Reason = ex.Message
                    });
                }
            }
        }

        //END METHODS


    }
}