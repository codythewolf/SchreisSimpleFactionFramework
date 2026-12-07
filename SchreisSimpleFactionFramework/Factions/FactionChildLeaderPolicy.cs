using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        internal static FactionRank ChildLeaderMinimum(FactionRecord parent)
        {
            var rank = parent.RankData?.Ranks.SingleOrDefault(r => r.Id == parent.ChildLeaderMinimumRankId);
            if (rank == null || rank.Kind is FactionRankKind.Initiate or FactionRankKind.Leader)
                throw new InvalidOperationException($"'{parent.Name}' needs a child-leader minimum of Member, a custom rank, or Officer.");
            return rank;
        }

        internal static bool MeetsChildLeaderMinimum(FactionRecord parent, string uid) =>
            parent.MemberUids.Contains(uid) && FactionRanks.Rank(parent, uid).Precedence >= ChildLeaderMinimum(parent).Precedence;

        // Consent is bound to the exact office and its permissions, not just its precedence.
        private static string RankGrantSignature(FactionRecord parent) => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(ChildLeaderMinimum(parent)))));

        private static void GrantChildLeaderStanding(FactionRecord parent, string uid, bool compulsoryMutiny = false)
        {
            if (MeetsChildLeaderMinimum(parent, uid)) return;
            if (Unavailable(parent)) throw new InvalidOperationException("Resolve parent removal or recovery before granting child-leader standing.");
            if (!parent.MemberUids.Contains(uid))
            {
                if (!compulsoryMutiny) FactionAdmissions.RequireAllowed(parent, uid);
                parent.MemberUids.Add(uid);
                parent.MemberSinceUnixSeconds[uid] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
            parent.RankData!.MemberRankIds[uid] = ChildLeaderMinimum(parent).Id;
            parent.Invitations.RemoveAll(i => i.TargetPlayerUid == uid);
        }

        private static void ValidateChildLeaderPolicies(FactionWorldData data)
        {
            foreach (var parent in data.Factions)
            {
                ChildLeaderMinimum(parent);
                foreach (var child in data.Factions.Where(f => f.ParentResidenceId == parent.Id))
                    if (!MeetsChildLeaderMinimum(parent, child.LeaderUid))
                        throw new InvalidOperationException($"Leader of '{child.Name}' must hold a direct rank of at least '{ChildLeaderMinimum(parent).Name}' in '{parent.Name}'. Transfer leadership or resolve the relationship first.");
            }
        }

        private static bool LeadsDirectChild(FactionWorldData data, string parentId, string uid) =>
            data.Factions.Any(f => f.ParentResidenceId == parentId && f.LeaderUid == uid);

        internal bool MustRetainParentMembership(string parentId, string uid) => LeadsDirectChild(factionData, parentId, uid);

        private static bool ValidChildLeaderApproval(FactionRecord child, FactionRecord parent)
        {
            var approval = child.ChildLeaderApproval;
            var nomination = child.LeadershipNomination;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return approval != null && nomination != null && nomination.LeaderUid == child.LeaderUid
                && nomination.ExpiresAtUnixSeconds > now && approval.NominationId == nomination.Id
                && approval.ParentId == parent.Id && approval.ParentLeaderUid == parent.LeaderUid
                && approval.RankGrantSignature == RankGrantSignature(parent) && approval.ExpiresAtUnixSeconds > now;
        }

        private static void PruneChildLeaderConsent(FactionWorldData data, System.Func<FactionRecord, bool>? canChange = null)
        {
            foreach (var parent in data.Factions.Where(f => canChange?.Invoke(f) ?? true))
            {
                string signature = RankGrantSignature(parent);
                parent.ChildFoundingApprovals.RemoveAll(a => a.RankGrantSignature != signature || a.ParentLeaderUid != parent.LeaderUid);
            }
            foreach (var child in data.Factions.Where(f => canChange?.Invoke(f) ?? true))
            {
                if (child.ParentAdmissionApproval is { } admission)
                {
                    var destination = data.Factions.SingleOrDefault(f => f.Id == admission.ParentId);
                    if (destination == null || admission.RankGrantSignature != RankGrantSignature(destination)) child.ParentAdmissionApproval = null;
                }
                if (child.ChildLeaderApproval != null)
                {
                    var parent = data.Factions.SingleOrDefault(f => f.Id == child.ParentResidenceId);
                    if (parent == null || !ValidChildLeaderApproval(child, parent)) child.ChildLeaderApproval = null;
                }
            }
        }

        internal FactionOperationResult ChildLeaderPolicy(IPlayer actor, string name, string[] parts)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var parent = FindFoundingParent(name);
            if (parent == null || !CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), parent))
                return FactionOperationResult.Error("Only the parent Leader or a server administrator may configure child-leader policy.");
            if (Unavailable(parent)) return FactionOperationResult.Error("Resolve parent removal or recovery first.");
            if (parts.Length == 0)
                return FactionOperationResult.Success($"Child leaders in '{parent.Name}' require direct rank '{ChildLeaderMinimum(parent).Name}' [{parent.ChildLeaderMinimumRankId}]. Only direct children are affected.\n"
                    + "Use /faction childleader \"faction\" preview \"rank\"; then confirm the displayed command.");
            parts[0] = parts[0].ToLowerInvariant();
            if (parts.Length is < 2 or > 3 || (parts[0] != "preview" && parts[0] != "set")
                || (parts[0] == "set" && parts.Length != 3) || (parts[0] == "preview" && parts.Length != 2))
                return FactionOperationResult.Error("Use childleader \"faction\" preview \"rank\"; or childleader \"faction\" set \"rank\" quoteCodeOrToken.");
            var rank = FactionRanks.Resolve(parent, parts[1]);
            if (rank == null) return FactionOperationResult.Error("Unknown minimum rank name or ID.");
            var candidate = factionData.Copy();
            var changed = candidate.Factions.Single(f => f.Id == parent.Id);
            changed.ChildLeaderMinimumRankId = rank.Id;
            string[] affected;
            try
            {
                ChildLeaderMinimum(changed);
                var leaders = candidate.Factions.Where(f => f.ParentResidenceId == parent.Id).Select(f => f.LeaderUid).Distinct().ToList();
                affected = leaders.Where(uid => !MeetsChildLeaderMinimum(changed, uid)).ToArray();
                foreach (string uid in affected) GrantChildLeaderStanding(changed, uid);
                PruneChildLeaderConsent(candidate);
                ValidateFactionData(candidate);
            }
            catch (InvalidOperationException ex) { return FactionOperationResult.Error("Policy unchanged: " + ex.Message); }
            string token = PolicyPreviewToken("minimum|" + parent.Id + "|" + rank.Id);
            if (parts[0] == "preview")
            {
                string command = $"/faction childleader {FactionCommandArguments.Quote(parent.Name)} set ";
                return FactionOperationResult.Success($"Minimum: '{rank.Name}' [{rank.Id}]. Exact-rank grants: "
                    + (affected.Length == 0 ? "none" : string.Join(", ", affected.Select(uid => InspectionPlayerName(uid)
                        + " (from " + (parent.MemberUids.Contains(uid) ? FactionRanks.Rank(parent, uid).Name : "no direct membership") + ")")))
                    + ". Granted permissions: " + (rank.Permissions.Count == 0 ? "none" : string.Join(", ", rank.Permissions))
                    + ". Equal or higher ranks are retained. Previous grants are retained when lowering the minimum."
                    + PolicyConfirmation(actor.PlayerUID, "minimum", command, FactionCommandArguments.Quote(rank.Name),
                        $"{rank.Id} {token}", token));
            }
            if (!MatchesPolicyConfirmation(actor.PlayerUID, "minimum", token, parts[2])) return FactionOperationResult.Error("Policy preview is stale or missing. Preview again.");
            var saved = SaveAndActivate(candidate);
            if (!saved.Succeeded) return saved;
            policyConfirmationCodes.Remove((actor.PlayerUID, "minimum"));
            return WithSynchronization("Child-leader minimum and reviewed rank grants saved.");
        }

        private sealed record PolicyConfirmationCode(string State, string Id);
        private readonly Dictionary<(string Actor, string Operation), PolicyConfirmationCode> policyConfirmationCodes = new();

        private string PolicyConfirmation(string actor, string operation, string command, string names, string full, string state)
        {
            string id = PreviewConfirmation.NewToken();
            policyConfirmationCodes[(actor, operation)] = new(state, id);
            return $"\nConfirm this preview: {command}{names} {PreviewConfirmation.Code(id)}\nFull-token confirmation:\n{command}{full}";
        }

        private bool MatchesPolicyConfirmation(string actor, string operation, string state, string supplied)
            => supplied.Equals(state, StringComparison.OrdinalIgnoreCase)
                || policyConfirmationCodes.TryGetValue((actor, operation), out var quote) && quote.State == state && PreviewConfirmation.MatchesCode(quote.Id, supplied);

        private string PolicyPreviewToken(string operation) => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(factionData) + "|" + operation))).Substring(0, 16);

        internal FactionOperationResult ApproveChildLeader(IPlayer actor, string childName, bool revoke)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var child = FindFoundingParent(childName);
            var parent = factionData.Factions.SingleOrDefault(f => f.Id == child?.ParentResidenceId);
            if (child == null || parent == null) return FactionOperationResult.Error("Choose an attached direct child.");
            if (!CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), parent))
                return FactionOperationResult.Error("Only the parent Leader or an administrator may approve the successor's parent rank.");
            if (Unavailable(child) || Unavailable(parent)) return FactionOperationResult.Error("Resolve removal or recovery first.");
            var nomination = child.LeadershipNomination;
            if (!revoke && (nomination == null || nomination.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                return FactionOperationResult.Error("The child must nominate its successor first.");
            var candidate = factionData.Copy();
            var changed = candidate.Factions.Single(f => f.Id == child.Id);
            changed.ChildLeaderApproval = revoke ? null : new ChildLeaderApproval
            {
                ApprovedByUid = actor.PlayerUID,
                ParentId = parent.Id, ParentLeaderUid = parent.LeaderUid, NominationId = nomination!.Id,
                RankGrantSignature = RankGrantSignature(parent), ExpiresAtUnixSeconds = nomination.ExpiresAtUnixSeconds
            };
            var saved = SaveAndActivate(candidate);
            return !saved.Succeeded ? saved : FactionOperationResult.Success(revoke ? "Successor parent-rank approval withdrawn."
                : $"Approved '{InspectionPlayerName(nomination!.NomineeUid)}' for direct parent rank '{ChildLeaderMinimum(parent).Name}' [{parent.ChildLeaderMinimumRankId}] on accepting leadership of '{child.Name}'. An existing equal or higher rank will be retained.");
        }

        private string DescribeChildLeaderFloor(FactionRecord parent, string uid)
        {
            var children = factionData.Factions.Where(f => f.ParentResidenceId == parent.Id && f.LeaderUid == uid).Select(f => f.Name).ToList();
            return "Child-leader rank floor: " + (children.Count == 0 ? "none." : $"{ChildLeaderMinimum(parent).Name} [{parent.ChildLeaderMinimumRankId}], for leading " + string.Join(", ", children) + ".");
        }
    }
}
