using System;
using System.Linq;
using System.Text.RegularExpressions;
using Vintagestory.API.Server;
using Vintagestory.Server;

namespace FactionFramework
{
    internal static class FactionNativeGroupNaming
    {
        internal static string Build(int groupId, string factionName)
        {
            if (groupId <= 0) throw new ArgumentOutOfRangeException(nameof(groupId));
            string prefix = $"F{groupId}_";
            string suffix = Regex.Replace(factionName ?? "", @"\s+", "_");
            suffix = Regex.Replace(suffix, "[^A-Za-z0-9_]", "");
            if (suffix.Length == 0) suffix = "Faction";
            return prefix + suffix.Substring(0, Math.Min(suffix.Length, 32 - prefix.Length));
        }

        internal static void Reconcile(ICoreServerAPI api, FactionRecord faction, PlayerGroup group)
        {
            if (faction.NativeGroupId != group.Uid || !NativeOwnershipTransition.AcceptsOwner(faction, group.OwnerUID))
                throw new InvalidOperationException("Native group link or owner mismatch.");
            // Recovery uses an exact captured name; do not rename under an active removal.
            if (faction.RemovalPending || faction.MembershipRecovery != null) return;
            string name = Build(group.Uid, faction.Name);
            if (group.Name == name) return;
            if (api.Groups.PlayerGroupsById.Values.Any(g => g.Uid != group.Uid
                && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Native group name '{name}' is already in use.");
            if (api.World is not ServerMain server)
                throw new InvalidOperationException("Unsupported server implementation.");

            server.PlayerDataManager.playerGroupsDirty = true;
            group.Name = name;
            // Keep player membership names consistent with the registered group.
            server.PlayerDataManager.playerDataDirty = true;
            foreach (var data in api.PlayerData.PlayerDataByUid.Values)
                if (data.PlayerGroupMemberships.TryGetValue(group.Uid, out var member))
                    member.GroupName = name;
            foreach (var player in api.Server.Players)
                if (player is ServerPlayer live
                    && live.serverdata.PlayerGroupMemberShips.TryGetValue(group.Uid, out var member))
                    member.GroupName = name;
        }
    }
}

