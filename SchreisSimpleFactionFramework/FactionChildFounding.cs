using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        private FactionRecord? FindFoundingParent(string requestedName)
        {
            string name = Regex.Replace(requestedName.Trim(), @" +", " ");
            return factionData.Factions.Find(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        internal FactionOperationResult CheckChildFounding(string founderUid, bool isAdmin,
            string childTypeId, string requestedParentName, string? expectedParentId, out FactionRecord? parent)
        {
            parent = null;
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var found = FindFoundingParent(requestedParentName);
            if (found == null || (expectedParentId != null && found.Id != expectedParentId))
                return FactionOperationResult.Error("The requested parent is missing or changed. Retry founding.");
            if (found.RemovalPending || found.MembershipRecovery != null)
                return FactionOperationResult.Error("The parent is pending removal or recovery.");
            var definitions = types.GetTypes();
            if (!definitions.TryGetValue(childTypeId, out var child) || !child.Enabled
                || !definitions.TryGetValue(found.TypeId, out var parentType) || !parentType.Enabled
                || !FactionHierarchyRules.CanParent(definitions, childTypeId, found.TypeId))
                return FactionOperationResult.Error($"Type '{childTypeId}' cannot be founded beneath '{found.Name}'. Check AllowedParentTypeIds and enabled types.");
            if (!isAdmin && founderUid != found.LeaderUid
                && !found.ChildFoundingApprovals.Any(a => a.RankGrantSignature == RankGrantSignature(found) && a.Permits(founderUid, childTypeId,
                    found.LeaderUid, DateTimeOffset.UtcNow.ToUnixTimeSeconds())))
                return FactionOperationResult.Error($"Approval from the leader of '{found.Name}' or an administrator is required. They can use /faction approvechild [player] {childTypeId} {FactionCommandArguments.Quote(found.Name)}.");
            parent = found.Copy();
            return FactionOperationResult.Success("Parent admission authorized.");
        }

        public FactionOperationResult ApproveChildFounding(IPlayer actor, string playerName,
            string childTypeId, string parentName, bool revoke = false)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var parent = FindFoundingParent(parentName);
            if (parent == null) return FactionOperationResult.Error("No such parent faction.");
            if (actor.PlayerUID != parent.LeaderUid && !actor.HasPrivilege(Privilege.controlserver))
                return FactionOperationResult.Error("Only the parent leader or a server administrator can manage this approval.");
            if (parent.RemovalPending || parent.MembershipRecovery != null)
                return FactionOperationResult.Error("The parent is pending removal or recovery.");
            var target = api.PlayerData.GetPlayerDataByLastKnownName(playerName.Trim());
            if (target == null) return FactionOperationResult.Error("That player is not known to this server.");
            var definitions = types.GetTypes();
            if (!revoke && (!definitions.TryGetValue(childTypeId, out var child) || !child.Enabled
                || !definitions[parent.TypeId].Enabled
                || !FactionHierarchyRules.CanParent(definitions, childTypeId, parent.TypeId)))
                return FactionOperationResult.Error("These enabled faction types do not permit this parent relationship.");
            var candidate = factionData.Copy();
            var changed = candidate.Factions.Find(f => f.Id == parent.Id)!;
            int removed = changed.ChildFoundingApprovals.RemoveAll(a =>
                a.FounderUid == target.PlayerUID && a.ChildTypeId == childTypeId);
            if (revoke && removed == 0) return FactionOperationResult.Error("No matching approval exists.");
            if (!revoke)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                changed.ChildFoundingApprovals.RemoveAll(a => a.ExpiresAtUnixSeconds <= now);
                changed.ChildFoundingApprovals.Add(new ChildFoundingApproval
                {
                    FounderUid = target.PlayerUID, ChildTypeId = childTypeId,
                    RankGrantSignature = RankGrantSignature(parent),
                    ApprovedByUid = actor.PlayerUID, ParentLeaderUid = parent.LeaderUid,
                    ExpiresAtUnixSeconds = now + definitions[parent.TypeId].ChildFoundingApprovalLifetimeMinutes * 60L
                });
            }
            var saved = SaveAndActivate(candidate);
            if (!saved.Succeeded) return saved;
            return FactionOperationResult.Success(revoke ? "Child founding approval revoked." :
                $"Approved one '{childTypeId}' founding by '{target.LastKnownPlayername}' beneath '{parent.Name}', including direct rank '{ChildLeaderMinimum(parent).Name}' [{parent.ChildLeaderMinimumRankId}] if needed. Approval expires in {definitions[parent.TypeId].ChildFoundingApprovalLifetimeMinutes} minutes. The founder must run /faction createchild {childTypeId} [child name] {FactionCommandArguments.Quote(parent.Name)}.");
        }

        private static void ValidateChildFoundingApprovals(FactionRecord faction)
        {
            if (faction.ChildFoundingApprovals == null)
                throw new InvalidOperationException("ChildFoundingApprovals cannot be null.");
            var unique = new HashSet<(string, string)>();
            foreach (var approval in faction.ChildFoundingApprovals)
                if (approval == null || string.IsNullOrWhiteSpace(approval.FounderUid)
                    || string.IsNullOrWhiteSpace(approval.ChildTypeId) || string.IsNullOrWhiteSpace(approval.ApprovedByUid)
                    || string.IsNullOrWhiteSpace(approval.ParentLeaderUid) || approval.ExpiresAtUnixSeconds <= 0
                    || !unique.Add((approval.FounderUid, approval.ChildTypeId)))
                    throw new InvalidOperationException("Invalid or duplicate child founding approval.");
        }
    }
}

