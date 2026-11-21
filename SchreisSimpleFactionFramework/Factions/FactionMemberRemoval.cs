using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        public FactionOperationResult KickMember(IPlayer actor, string playerName,
            string factionName, bool includeDescendants)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var root = FindFoundingParent(factionName);
            if (root == null) return FactionOperationResult.Error("No such faction.");
            bool fullAuthority = actor.PlayerUID == root.LeaderUid || actor.HasPrivilege(Privilege.controlserver);
            if (!fullAuthority && (includeDescendants || !FactionRanks.Has(root, actor.PlayerUID, FactionPermission.Kick)))
                return FactionOperationResult.Error("Only the target faction's leader or an administrator may remove members.");

            var player = api.PlayerData.GetPlayerDataByLastKnownName(playerName.Trim());
            if (player == null) return FactionOperationResult.Error("That player is not known to this server.");
            string uid = player.PlayerUID;
            if (!fullAuthority && root.MemberUids.Contains(uid)
                && (uid == actor.PlayerUID || FactionRanks.Rank(root, uid).Precedence >= FactionRanks.Rank(root, actor.PlayerUID).Precedence))
                return FactionOperationResult.Error("Delegated removal requires a different, strictly lower-ranked direct member.");

            // Follow actual saved parent links, never merely compatible faction types.
            var scope = new HashSet<string>(StringComparer.Ordinal) { root.Id };
            if (includeDescendants)
            {
                bool grew;
                do
                {
                    grew = false;
                    foreach (var f in factionData.Factions)
                        if (f.ParentResidenceId != null && scope.Contains(f.ParentResidenceId))
                            grew |= scope.Add(f.Id);
                } while (grew);
            }
            var affected = factionData.Factions
                .Where(f => scope.Contains(f.Id) && f.MemberUids.Contains(uid)).ToList();
            if (affected.Count == 0)
                return FactionOperationResult.Error(includeDescendants
                    ? "This player has no direct membership in the selected faction or its descendants."
                    : "This player is not a direct member of the selected faction. Inherited access must be removed at its source, or use /faction kickdown.");

            var led = affected.Where(f => f.LeaderUid == uid).ToList();
            if (led.Count != 0)
                return FactionOperationResult.Error("No memberships removed. Transfer leadership first in: "
                    + string.Join(", ", led.Select(f => f.Name)) + ".");
            if (affected.Any(f => LeadsDirectChild(factionData, f.Id, uid)))
                return FactionOperationResult.Error("No memberships removed. A direct child leader must retain parent membership. Transfer leadership or resolve the relationship first.");
            // Validate the entire selected subtree before changing any member roster.
            var unavailable = factionData.Factions.Where(f => scope.Contains(f.Id)
                && FactionAuthorization.Unavailable(f)).ToList();
            if (unavailable.Count != 0)
                return FactionOperationResult.Error("No memberships removed. Resolve removal or membership recovery first in: "
                    + string.Join(", ", unavailable.Select(f => f.Name)) + ".");

            var candidate = factionData.Copy();
            var affectedIds = affected.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var f in candidate.Factions.Where(f => affectedIds.Contains(f.Id)))
            {
                f.MemberUids.Remove(uid);
                FactionAdmissions.AddKickBlock(f, uid, actor.PlayerUID, FactionAdmissions.Now);
                if (f.LeadershipNomination?.NomineeUid == uid) f.LeadershipNomination = null;
            }
            var model = new FactionMembershipModel(candidate.Factions, types.GetTypes());
            var inherited = candidate.Factions.Where(f => model.Beneficiaries(f.Id)
                .TryGetValue(uid, out var m) && !m.IsDirect).Select(f => f.Name).ToList();
            string details = "Direct memberships removed from: " + string.Join(", ", affected.Select(f => f.Name))
                + ". Remaining inherited access: " + (inherited.Count == 0 ? "none" : string.Join(", ", inherited)) + ".";

            // Save the complete change once; native synchronization can then retry independently.
            var saved = SaveAndActivate(candidate);
            if (!saved.Succeeded) return saved;
            var result = WithSynchronization($"Removed '{player.LastKnownPlayername}'. " + details);
            try
            {
                foreach (IServerPlayer online in api.Server.Players)
                    if (online.PlayerUID == uid && online.ConnectionState == EnumClientState.Playing)
                        online.SendMessage(GlobalConstants.GeneralChatGroup, details, EnumChatType.Notification);
            }
            catch (Exception ex)
            {
                api.Logger.Warning("[FactionFramework] Member removal saved, but notification failed: " + ex.Message);
            }
            return result;
        }
    }
}
