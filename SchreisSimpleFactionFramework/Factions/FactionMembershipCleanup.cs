using System.Collections.Generic;
using Vintagestory.API.Common;

namespace FactionFramework
{
    internal static class FactionMembershipCleanup
    {
        internal static FactionOperationResult RemoveOfflineReferences(
            int groupId,
            IReadOnlyDictionary<
                string,
                Dictionary<int, PlayerGroupMembership>> membershipsByPlayer,
            ISet<string> connectedPlayerUids,
            out int removedCount)
        {
            removedCount = 0;

            if (groupId <= 0)
            {
                return FactionOperationResult.Error(
                    "A valid native group ID is required.");
            }

            var affectedMemberships =
                new List<Dictionary<int, PlayerGroupMembership>>();

            // Validate the entire operation before changing anything.
            foreach (var entry in membershipsByPlayer)
            {
                if (!entry.Value.ContainsKey(groupId))
                {
                    continue;
                }

                if (connectedPlayerUids.Contains(entry.Key))
                {
                    return FactionOperationResult.Error(
                        "A connected player still has a membership "
                        + "referencing the removed native group. "
                        + "No membership references were removed.");
                }

                affectedMemberships.Add(entry.Value);
            }

            foreach (var memberships in affectedMemberships)
            {
                if (memberships.Remove(groupId))
                {
                    removedCount++;
                }
            }

            foreach (var memberships in membershipsByPlayer.Values)
            {
                if (memberships.ContainsKey(groupId))
                {
                    return FactionOperationResult.Error(
                        "A membership reference remains after cleanup.");
                }
            }

            return FactionOperationResult.Success(
                $"Removed {removedCount} offline membership reference(s).");
        }
    }
}