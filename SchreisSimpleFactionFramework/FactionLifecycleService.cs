using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        private static bool CanLead(string uid, bool admin, FactionRecord faction) => admin || uid == faction.LeaderUid;
        private static bool Unavailable(FactionRecord faction) => faction.RemovalPending || faction.MembershipRecovery != null;

        private static void InvalidateParentApprovals(FactionWorldData candidate, string changedId, bool leaderChanged)
        {
            foreach (var f in candidate.Factions)
                if (f.Id == changedId || (leaderChanged && f.ParentAdmissionApproval?.ParentId == changedId))
                    f.ParentAdmissionApproval = null;
        }

        // UID-based service entry points also allow deterministic tests without a connected player.
        internal FactionOperationResult ChangeParent(string uid, bool admin, string childName, string? parentName)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            if (parentName == null) return FactionOperationResult.Error("Use /faction separate for approved friendly separation, or /faction secede for unilateral separation. Both require preview confirmation.");
            var child = FindFoundingParent(childName);
            if (child == null) return FactionOperationResult.Error("No such child faction.");
            if (!CanLead(uid, admin, child)) return FactionOperationResult.Error("Only the child leader or an administrator may change its parent.");
            if (separationSettings.BlockTaggedAdmission && ActiveTagSources(factionData, child, DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Count != 0)
                return FactionOperationResult.Error("An active originating or inherited traitor tag prevents joining another parent. Separate first to remove inheritance; originating tags must expire or be cleared.");
            if (Unavailable(child)) return FactionOperationResult.Error("The child is pending removal or recovery.");
            if (!types.TryGetType(child.TypeId, out var childType) || childType.Category != FactionCategory.Residence)
                return FactionOperationResult.Error("Only residences participate in parent relationships.");
            FactionRecord? parent = null;
            if (parentName != null)
            {
                parent = FindFoundingParent(parentName);
                if (parent == null || parent.Id == child.Id) return FactionOperationResult.Error("Choose an existing, different parent faction.");
                if (child.ParentResidenceId != null && child.ParentResidenceId != parent.Id)
                    return FactionOperationResult.Error("Separate from the current parent first using /faction separate or /faction secede, then request admission to a new parent.");
                if (Unavailable(parent)) return FactionOperationResult.Error("The destination parent is pending removal or recovery.");
                if (!childType.Enabled || !types.TryGetType(parent.TypeId, out var parentType) || !parentType.Enabled
                    || !FactionHierarchyRules.CanParent(types.GetTypes(), child.TypeId, parent.TypeId))
                    return FactionOperationResult.Error("These enabled faction types do not permit this relationship.");
                var approval = child.ParentAdmissionApproval;
                if (!admin && uid != parent.LeaderUid && (approval == null
                    || approval.ParentId != parent.Id || approval.ChildLeaderUid != child.LeaderUid
                    || approval.ParentLeaderUid != parent.LeaderUid || approval.OriginalParentId != child.ParentResidenceId
                    || approval.RankGrantSignature != RankGrantSignature(parent)
                    || approval.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                    return FactionOperationResult.Error($"Destination approval is required. Its leader may use /faction approveparent {FactionCommandArguments.Quote(child.Name)} {FactionCommandArguments.Quote(parent.Name)}.");
            }
            if (child.ParentResidenceId == parent?.Id)
                return FactionOperationResult.Error(parent == null ? "This faction is already independent." : "This faction already has that parent.");
            var candidate = factionData.Copy();
            candidate.Factions.Single(f => f.Id == child.Id).ParentResidenceId = parent?.Id;
            // Validate the entire resulting graph, including every player's descendant sources.
            var model = new FactionMembershipModel(candidate.Factions, types.GetTypes());
            try
            {
                if (parent != null)
                    GrantChildLeaderStanding(candidate.Factions.Single(f => f.Id == parent.Id), child.LeaderUid);
                var conflicts = model.ResidentialConflicts();
                if (conflicts.Count != 0)
                {
                    string details = string.Join(" ", conflicts.Select(c =>
                        $"{api.PlayerData.GetPlayerDataByUid(c.PlayerUid)?.LastKnownPlayername ?? c.PlayerUid}: '{c.FirstFactionName}' conflicts with '{c.SecondFactionName}'"));
                    return FactionOperationResult.Error("Relationship unchanged. Resolve direct memberships first: " + details, conflicts);
                }
                model.Validate();
                ValidateChildLeaderPolicies(candidate);
            }
            catch (Exception ex) { return FactionOperationResult.Error("Relationship unchanged: " + ex.Message); }
            InvalidateParentApprovals(candidate, child.Id, false);
            var saved = SaveAndActivate(candidate);
            if (!saved.Succeeded) return saved;
            return WithSynchronization($"'{child.Name}' now belongs beneath '{parent!.Name}'.");
        }

        internal FactionOperationResult ApproveParent(string uid, bool admin, string childName, string parentName, bool revoke)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var child = FindFoundingParent(childName);
            var parent = FindFoundingParent(parentName);
            if (child == null || parent == null || child.Id == parent.Id) return FactionOperationResult.Error("Choose existing, different child and parent factions.");
            if (!CanLead(uid, admin, parent)) return FactionOperationResult.Error("Only the destination leader or an administrator may manage admission approval.");
            if (Unavailable(child) || Unavailable(parent)) return FactionOperationResult.Error("A faction is pending removal or recovery.");
            if (!revoke && (!types.TryGetType(child.TypeId, out var childType) || !childType.Enabled
                || !types.TryGetType(parent.TypeId, out var parentType) || !parentType.Enabled
                || !FactionHierarchyRules.CanParent(types.GetTypes(), child.TypeId, parent.TypeId)))
                return FactionOperationResult.Error("These enabled faction types do not permit this relationship.");
            if (revoke && child.ParentAdmissionApproval?.ParentId != parent.Id)
                return FactionOperationResult.Error("No matching admission approval exists.");
            var candidate = factionData.Copy();
            candidate.Factions.Single(f => f.Id == child.Id).ParentAdmissionApproval = revoke ? null : new ParentAdmissionApproval
            {
                ParentId = parent.Id, ChildLeaderUid = child.LeaderUid, ParentLeaderUid = parent.LeaderUid,
                RankGrantSignature = RankGrantSignature(parent),
                ApprovedByUid = uid, OriginalParentId = child.ParentResidenceId,
                ExpiresAtUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    + types.GetTypes()[parent.TypeId].ParentAdmissionApprovalLifetimeMinutes * 60L
            };
            var saved = SaveAndActivate(candidate);
            return !saved.Succeeded ? saved : FactionOperationResult.Success(revoke ? "Parent admission approval withdrawn." :
                $"Admission of '{child.Name}' to '{parent.Name}' approved, including direct rank '{ChildLeaderMinimum(parent).Name}' [{parent.ChildLeaderMinimumRankId}] if needed. The child leader can run /faction parent {FactionCommandArguments.Quote(child.Name)} {FactionCommandArguments.Quote(parent.Name)}.");
        }

        internal FactionOperationResult NominateLeader(string uid, bool admin, string factionName, string nomineeUid, bool leave = false)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var target = FindFoundingParent(factionName);
            if (target == null || !CanLead(uid, admin, target)) return FactionOperationResult.Error("Only the faction leader or an administrator may nominate a leader.");
            if (leave && uid != target.LeaderUid) return FactionOperationResult.Error("Only the current Leader may explicitly choose to leave on transfer.");
            if (Unavailable(target) || target.OwnershipTransition != null) return FactionOperationResult.Error("Resolve removal or native ownership recovery first.");
            if (nomineeUid == target.LeaderUid || !target.MemberUids.Contains(nomineeUid))
                return FactionOperationResult.Error("Nominate a different existing direct member.");
            var candidate = factionData.Copy();
            candidate.Factions.Single(f => f.Id == target.Id).LeadershipNomination = new LeadershipNomination
            {
                FormerLeaderLeaves = leave,
                NomineeUid = nomineeUid, LeaderUid = target.LeaderUid,
                ExpiresAtUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    + types.GetTypes()[target.TypeId].LeadershipNominationLifetimeMinutes * 60L
            };
            var saved = SaveAndActivate(candidate);
            return !saved.Succeeded ? saved : FactionOperationResult.Success(
                $"Leadership nomination saved for '{target.Name}'. " + (leave ? "You explicitly leave this faction on transfer, along with conflicting non-owned ancestor memberships where no remaining child leadership requires them. " : "")
                + $"The nominee must run /faction acceptleader {FactionCommandArguments.Quote(target.Name)} before it expires.");
        }

        internal FactionOperationResult CancelNomination(string uid, bool admin, string name)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var target = FindFoundingParent(name);
            if (target?.LeadershipNomination == null) return FactionOperationResult.Error("No pending nomination exists.");
            if (!CanLead(uid, admin, target) && uid != target.LeadershipNomination.NomineeUid)
                return FactionOperationResult.Error("Only the leader, nominee, or an administrator may cancel this nomination.");
            var candidate = factionData.Copy();
            candidate.Factions.Single(f => f.Id == target.Id).LeadershipNomination = null;
            var saved = SaveAndActivate(candidate);
            return !saved.Succeeded ? saved : FactionOperationResult.Success("Leadership nomination withdrawn.");
        }

        internal FactionOperationResult TransferLeadership(string uid, bool admin, string name, string? forcedNomineeUid = null)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var target = FindFoundingParent(name);
            if (target == null) return FactionOperationResult.Error("No such faction.");
            if (Unavailable(target) || target.OwnershipTransition != null) return FactionOperationResult.Error("Resolve removal or native ownership recovery first.");
            string newLeader;
            if (forcedNomineeUid != null)
            {
                if (!admin) return FactionOperationResult.Error("Only a server administrator may bypass recipient acceptance.");
                newLeader = forcedNomineeUid;
            }
            else
            {
                var nomination = target.LeadershipNomination;
                if (nomination == null || nomination.NomineeUid != uid || nomination.LeaderUid != target.LeaderUid
                    || nomination.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                    return FactionOperationResult.Error("No valid leadership nomination for you exists.");
                newLeader = uid;
            }
            if (newLeader == target.LeaderUid || !target.MemberUids.Contains(newLeader))
                return FactionOperationResult.Error("The new leader must be a different existing direct member.");
            bool formerLeaves = forcedNomineeUid == null && target.LeadershipNomination?.FormerLeaderLeaves == true;
            var candidate = factionData.Copy();
            var changed = candidate.Factions.Single(f => f.Id == target.Id);
            if (target.ParentResidenceId != null)
            {
                var parent = candidate.Factions.Single(f => f.Id == target.ParentResidenceId);
                if (!MeetsChildLeaderMinimum(parent, newLeader))
                {
                    if (!admin && !ValidChildLeaderApproval(target, parent))
                        return FactionOperationResult.Error($"Parent approval is required for the successor's direct rank '{ChildLeaderMinimum(parent).Name}'. Its Leader may use /faction approvechildleader {FactionCommandArguments.Quote(target.Name)}.");
                    try
                    {
                        GrantChildLeaderStanding(parent, newLeader);
                        new FactionMembershipModel(candidate.Factions, types.GetTypes()).Validate();
                    }
                    catch (InvalidOperationException ex) { return FactionOperationResult.Error("Leadership unchanged: " + ex.Message); }
                }
            }
            changed.RankData!.MemberRankIds[target.LeaderUid] = FactionRanks.Required(changed, FactionRankKind.Officer).Id;
            changed.RankData.MemberRankIds[newLeader] = FactionRanks.Required(changed, FactionRankKind.Leader).Id;
            changed.LeaderUid = newLeader;
            if (formerLeaves)
            {
                RemoveSeparationMember(changed, target.LeaderUid);
                // Remove only ancestor memberships which become incompatible after this explicit departure.
                var conflicts = new FactionMembershipModel(candidate.Factions, types.GetTypes()).ResidentialConflicts();
                foreach (var ancestor in AncestorChain(candidate, changed))
                    if (ancestor.MemberUids.Contains(target.LeaderUid)
                        && conflicts.Any(c => c.PlayerUid == target.LeaderUid && (c.FirstFactionId == ancestor.Id || c.SecondFactionId == ancestor.Id))
                        && ancestor.LeaderUid != target.LeaderUid && !LeadsDirectChild(candidate, ancestor.Id, target.LeaderUid))
                        RemoveSeparationMember(ancestor, target.LeaderUid);
            }
            changed.LeadershipNomination = null;
            changed.ChildFoundingApprovals.Clear();
            changed.Invitations.Clear(); // Invitations issued by the former leader are no longer valid.
            if (changed.NativeGroupId.HasValue)
                changed.OwnershipTransition = new NativeOwnershipTransition
                { GroupId = changed.NativeGroupId.Value, FromUid = target.LeaderUid, ToUid = newLeader };
            InvalidateParentApprovals(candidate, target.Id, true);
            InvalidateAffiliationApprovals(candidate, target.Id);
            try
            {
                NormalizeRankMemberships(candidate);
                ValidateFactionData(candidate);
            }
            catch (Exception ex) { return FactionOperationResult.Error("Leadership unchanged. Resolve resulting membership or ownership conflicts first: " + ex.Message); }
            var saved = SaveAndActivate(candidate);
            return !saved.Succeeded ? saved : WithSynchronization(
                $"Leadership of '{target.Name}' transferred. " + (formerLeaves ? "The former leader explicitly departed." : "The former leader remains a direct member."));
        }

        internal FactionOperationResult CompleteOwnershipTransition(string factionId, NativeOwnershipTransition expected)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var candidate = factionData.Copy();
            var target = candidate.Factions.SingleOrDefault(f => f.Id == factionId);
            var current = target?.OwnershipTransition;
            if (target == null || current == null || current.GroupId != expected.GroupId
                || current.FromUid != expected.FromUid || current.ToUid != expected.ToUid)
                return FactionOperationResult.Error("Ownership recovery state changed; retry synchronization.");
            target.OwnershipTransition = null;
            return SaveAndActivate(candidate);
        }

        private static void ValidateLifecycleState(FactionWorldData data)
        {
            foreach (var f in data.Factions)
            {
                if (f.OwnershipTransition != null && (!f.OwnershipTransition.Matches(f) || Unavailable(f)))
                    throw new InvalidOperationException("Invalid native ownership transition.");
                if (f.LeadershipNomination is { } n && (string.IsNullOrWhiteSpace(n.NomineeUid)
                    || string.IsNullOrWhiteSpace(n.Id) || n.LeaderUid != f.LeaderUid || n.ExpiresAtUnixSeconds <= 0))
                    throw new InvalidOperationException("Invalid leadership nomination.");
                if (f.ChildLeaderApproval is { } successor)
                {
                    var parent = data.Factions.SingleOrDefault(p => p.Id == f.ParentResidenceId);
                    if (parent == null || parent.Id != successor.ParentId || parent.LeaderUid != successor.ParentLeaderUid
                        || string.IsNullOrWhiteSpace(successor.ApprovedByUid) || successor.ExpiresAtUnixSeconds <= 0
                        || successor.NominationId != f.LeadershipNomination?.Id
                        || successor.RankGrantSignature != RankGrantSignature(parent))
                        throw new InvalidOperationException("Invalid child-leader parent-rank approval.");
                }
                if (f.ParentAdmissionApproval is { } a && (string.IsNullOrWhiteSpace(a.ApprovedByUid)
                    || a.ExpiresAtUnixSeconds <= 0 || a.ChildLeaderUid != f.LeaderUid
                    || a.OriginalParentId != f.ParentResidenceId
                    || !data.Factions.Any(p => p.Id == a.ParentId && p.Id != f.Id && p.LeaderUid == a.ParentLeaderUid)))
                    throw new InvalidOperationException("Invalid parent admission approval.");
            }
        }
    }
}
