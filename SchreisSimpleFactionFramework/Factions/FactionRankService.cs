using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        private bool IsServerAdmin(string uid)
        {
            var online = api.Server.Players.FirstOrDefault(p => p.PlayerUID == uid);
            if (online != null) return online.HasPrivilege(Privilege.controlserver);
            var data = api.PlayerData.GetPlayerDataByUid(uid);
            return data != null && !data.DeniedPrivileges.Contains(Privilege.controlserver)
                && (data.PermaPrivileges.Contains(Privilege.controlserver)
                    || api.Permissions.GetRole(data.RoleCode)?.Privileges.Contains(Privilege.controlserver) == true);
        }
        internal bool InvitationAuthority(FactionRecord faction, string uid) => FactionAuthorization.Has(faction, uid, IsServerAdmin(uid), FactionPermission.Invite);

        internal FactionOperationResult SelectPermissionFaction(IPlayer actor, string? name,
            FactionPermission permission, out FactionRecord? faction)
        {
            faction = null;
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var matches = GetFactions().Where(f => FactionAuthorization.Has(f, actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), permission));
            if (!string.IsNullOrWhiteSpace(name)) matches = matches.Where(f => f.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            var list = matches.ToList();
            if (list.Count != 1) return FactionOperationResult.Error(list.Count == 0
                ? "No qualifying direct membership or permission for that faction."
                : "Specify a faction name: " + string.Join(", ", list.Select(f => f.Name)));
            faction = list[0];
            return FactionOperationResult.Success("Faction selected.");
        }

        private static void AssignEntryRank(FactionWorldData data, FactionRecord target, string uid)
        {
            var entry = target.RankData!.Ranks.Single(r => r.Id == target.RankData.EntryRankId);
            // Check actual descendant sources before adding the new direct rank.
            bool recognized = HasFullDescendant(data, target.Id, uid);
            target.RankData.MemberRankIds[uid] = recognized && entry.Kind == FactionRankKind.Initiate
                ? FactionRanks.Required(target, FactionRankKind.Member).Id : entry.Id;
            target.MemberSinceUnixSeconds[uid] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        private static bool HasFullDescendant(FactionWorldData data, string ancestorId, string uid)
        {
            var records = data.Factions.ToDictionary(f => f.Id);
            foreach (var source in data.Factions.Where(f => f.Id != ancestorId && FactionRanks.Full(f, uid)))
            {
                var seen = new HashSet<string>();
                string? parent = source.ParentResidenceId;
                while (parent != null && seen.Add(parent) && records.TryGetValue(parent, out var next))
                {
                    if (parent == ancestorId) return true;
                    parent = next.ParentResidenceId;
                }
            }
            return false;
        }

        private void NormalizeRankMemberships(FactionWorldData data, string? recoveryFactionId = null)
        {
            // Unrelated writes must not clean up or promote members in a locked record.
            var frozen = factionData.Factions.Where(f => f.Id != recoveryFactionId && Unavailable(f)).Select(f => f.Id).ToHashSet();
            bool CanNormalize(FactionRecord faction) => !frozen.Contains(faction.Id);
            PruneSeparationApprovals(data, CanNormalize);
            PruneChildLeaderConsent(data, CanNormalize);
            foreach (var faction in data.Factions.Where(CanNormalize))
            {
                if (faction.RankData == null) throw new InvalidOperationException("Rank data is missing.");
                foreach (string uid in faction.RankData.MemberRankIds.Keys.Where(uid => !faction.MemberUids.Contains(uid)).ToList())
                    faction.RankData.MemberRankIds.Remove(uid);
                foreach (string uid in faction.MemberSinceUnixSeconds.Keys.Where(uid => !faction.MemberUids.Contains(uid)).ToList())
                    faction.MemberSinceUnixSeconds.Remove(uid);
            }
            foreach (var faction in data.Factions.Where(CanNormalize))
            {
                foreach (string uid in faction.MemberUids)
                    if (FactionRanks.Rank(faction, uid).Kind == FactionRankKind.Initiate && HasFullDescendant(data, faction.Id, uid))
                        faction.RankData!.MemberRankIds[uid] = FactionRanks.Required(faction, FactionRankKind.Member).Id;
                // Revoked invitation authority cannot survive as outstanding consent.
                faction.Invitations.RemoveAll(i => !InvitationAuthority(faction, i.InviterPlayerUid));
            }
        }

        internal FactionOperationResult ConfigureRanks(IPlayer actor, string factionName, string[] parts)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var target = FindFoundingParent(factionName);
            if (target == null || !CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), target))
                return FactionOperationResult.Error("Only the faction Leader or a server administrator may configure ranks.");
            if (Unavailable(target)) return FactionOperationResult.Error("Resolve faction removal or recovery first.");
            var candidate = factionData.Copy();
            var changed = candidate.Factions.Single(f => f.Id == target.Id);
            var data = changed.RankData!;
            string action = parts[0].ToLowerInvariant();
            try
            {
                if (action == "create" && parts.Length == 3)
                {
                    if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int precedence))
                        return FactionOperationResult.Error("Precedence must be an integer.");
                    data.Ranks.Add(new() { Id = "r-" + Guid.NewGuid().ToString("N"), Name = parts[1].Trim(),
                        Kind = FactionRankKind.Custom, Precedence = precedence });
                }
                else
                {
                    if (parts.Length < 2) return RankSyntax();
                    var rank = FactionRanks.Resolve(changed, parts[1]);
                    if (rank == null) return FactionOperationResult.Error("Unknown rank name or ID.");
                    switch (action)
                    {
                        case "rename" when parts.Length == 3: rank.Name = parts[2].Trim(); break;
                        case "precedence" when parts.Length == 3:
                            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int order)) return RankSyntax();
                            rank.Precedence = order; break;
                        case "permission" when parts.Length == 4:
                            if (!bool.TryParse(parts[3], out bool enabled)) return RankSyntax();
                            foreach (var permission in FactionPermissionAliases.Resolve(parts[2]))
                            {
                                if (enabled && !rank.Permissions.Contains(permission)) rank.Permissions.Add(permission);
                                if (!enabled) rank.Permissions.Remove(permission);
                            }
                            break;
                        case "assignable" when parts.Length == 3:
                            data.Ranks.Single(r => r.Id == rank.Id).AssignableRankIds = parts[2].Equals("none", StringComparison.OrdinalIgnoreCase)
                                ? new() : parts[2].Split(',').Select(name => FactionRanks.Resolve(changed, name.Trim())?.Id
                                    ?? throw new InvalidOperationException("Unknown assignable rank.")).ToList();
                            break;
                        case "entry" when parts.Length == 2: data.EntryRankId = rank.Id; break;
                        case "previewdelete" when parts.Length == 3:
                        case "delete" when parts.Length == 4:
                            if (rank.Kind != FactionRankKind.Custom) return FactionOperationResult.Error("Mandatory rank types cannot be deleted.");
                            var replacement = FactionRanks.Resolve(changed, parts[2]);
                            if (replacement == null || replacement.Id == rank.Id || replacement.Kind == FactionRankKind.Leader)
                                return FactionOperationResult.Error("Choose a different replacement rank other than Leader.");
                            foreach (string uid in data.MemberRankIds.Keys.ToList())
                                if (data.MemberRankIds[uid] == rank.Id) data.MemberRankIds[uid] = replacement.Id;
                            if (data.EntryRankId == rank.Id) data.EntryRankId = replacement.Id;
                            if (changed.ChildLeaderMinimumRankId == rank.Id) changed.ChildLeaderMinimumRankId = replacement.Id;
                            foreach (var other in data.Ranks)
                                other.AssignableRankIds = other.AssignableRankIds.Select(id => id == rank.Id ? replacement.Id : id).Distinct().ToList();
                            data.Ranks.Remove(rank);
                            if (replacement.Kind == FactionRankKind.Initiate && target.RankData!.MemberRankIds
                                .Any(m => m.Value == rank.Id && HasFullDescendant(candidate, target.Id, m.Key)))
                                return FactionOperationResult.Error("Replacement would violate recognized full membership through descendants.");
                            FactionRanks.Validate(changed);
                            ValidateChildLeaderPolicies(candidate);
                            var parcelReferences = CheckExternalChanges?.Invoke(candidate);
                            if (parcelReferences != null && !parcelReferences.Succeeded) return parcelReferences;
                            string token = PolicyPreviewToken("delete|" + target.Id + "|" + rank.Id + "|" + replacement.Id);
                            if (action == "previewdelete")
                            {
                                var members = target.RankData!.MemberRankIds.Where(m => m.Value == rank.Id).Select(m => InspectionPlayerName(m.Key));
                                return FactionOperationResult.Success($"Delete '{rank.Name}', replace with '{replacement.Name}'. Affected members: "
                                    + (members.Any() ? string.Join(", ", members) : "none")
                                    + DescribeRemovedTaxOverride(target.Id, rank.Id)
                                    + ". Entry policy, child-leader minimum and assignment lists will be redirected and validated."
                                    + PolicyConfirmation(actor.PlayerUID, "delete", $"/faction rank {FactionCommandArguments.Quote(target.Name)} delete ",
                                        $"{FactionCommandArguments.Quote(rank.Name)} {FactionCommandArguments.Quote(replacement.Name)}",
                                        $"{rank.Id} {replacement.Id} {token}", token));
                            }
                            if (!MatchesPolicyConfirmation(actor.PlayerUID, "delete", token, parts[3]))
                                return FactionOperationResult.Error("Deletion preview is stale or missing. Run previewdelete again.");
                            break;
                        default: return RankSyntax();
                    }
                }
                FactionRanks.Validate(changed);
                ValidateChildLeaderPolicies(candidate);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return FactionOperationResult.Error("Rank configuration unchanged: " + ex.Message); }
            var saved = SaveAndActivate(candidate);
            if (!saved.Succeeded) return saved;
            if (action == "delete") policyConfirmationCodes.Remove((actor.PlayerUID, "delete"));
            return WithSynchronization("Rank configuration saved.");
        }

        private static FactionOperationResult RankSyntax() => FactionOperationResult.Error(
            "Use /faction rank \"faction\" create \"name\" precedence; rename/precedence \"rank\" \"value\"; "
            + "permission rank permission true/false; assignable rank rank1,rank2 or none; entry rank; "
            + "previewdelete \"rank\" \"replacement\"; delete rank replacement quoteCodeOrToken. Quote every value containing spaces. Permission aliases: " + string.Join(", ", FactionPermissionAliases.Names) + ".");

        internal FactionOperationResult AssignRank(IPlayer actor, string factionName, string playerName, string rankName)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var target = FindFoundingParent(factionName);
            if (target == null || Unavailable(target)) return FactionOperationResult.Error("Faction is unavailable.");
            var player = api.PlayerData.GetPlayerDataByLastKnownName(playerName);
            if (player == null || !target.MemberUids.Contains(player.PlayerUID)) return FactionOperationResult.Error("Choose an existing direct member.");
            string uid = player.PlayerUID;
            var destination = FactionRanks.Resolve(target, rankName);
            if (destination == null) return FactionOperationResult.Error("Unknown destination rank.");
            var current = FactionRanks.Rank(target, uid);
            if (uid == target.LeaderUid || destination.Kind == FactionRankKind.Leader)
                return FactionOperationResult.Error("Use the leadership nomination and acceptance commands to change Leader.");
            if (current.Id == destination.Id) return FactionOperationResult.Error("That member already has this rank.");
            bool supreme = CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), target);
            if (!supreme)
            {
                if (!target.MemberUids.Contains(actor.PlayerUID)) return FactionOperationResult.Error("No direct rank-assignment authority.");
                var acting = FactionRanks.Rank(target, actor.PlayerUID);
                bool allowed = destination.Precedence > current.Precedence ? acting.Permissions.Contains(FactionPermission.Promote)
                    : destination.Precedence < current.Precedence ? acting.Permissions.Contains(FactionPermission.Demote)
                    : acting.Permissions.Contains(FactionPermission.Promote) && acting.Permissions.Contains(FactionPermission.Demote);
                if (uid == actor.PlayerUID || !allowed || current.Precedence >= acting.Precedence || destination.Precedence >= acting.Precedence
                    || !acting.AssignableRankIds.Contains(destination.Id))
                    return FactionOperationResult.Error("Delegated assignment requires permitted promotion/demotion, an allowed destination, and both ranks strictly below your own.");
            }
            if (destination.Kind == FactionRankKind.Initiate && HasFullDescendant(factionData, target.Id, uid))
                return FactionOperationResult.Error("Full descendant membership establishes at least Member standing here.");
            if (LeadsDirectChild(factionData, target.Id, uid) && destination.Precedence < ChildLeaderMinimum(target).Precedence)
                return FactionOperationResult.Error("A direct child leader cannot be demoted below the configured parent minimum. Transfer leadership or resolve the relationship first.");
            var candidate = factionData.Copy();
            candidate.Factions.Single(f => f.Id == target.Id).RankData!.MemberRankIds[uid] = destination.Id;
            var saved = SaveAndActivate(candidate);
            return !saved.Succeeded ? saved : WithSynchronization($"'{player.LastKnownPlayername}' is now '{destination.Name}' in '{target.Name}'.");
        }

        internal FactionOperationResult ConfigureFaction(IPlayer actor, string name, string setting, string value)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var target = FindFoundingParent(name);
            if (target == null || Unavailable(target)) return FactionOperationResult.Error("Faction is unavailable.");
            FactionPermission permission;
            switch (setting.ToLowerInvariant())
            {
                case "name": permission = FactionPermission.RenameFaction; break;
                case "description": permission = FactionPermission.EditDescription; break;
                case "chartertitle": case "chartertext": permission = FactionPermission.EditCharter; break;
                case "invitationlifetimeminutes": permission = FactionPermission.ConfigureInvitationLifetime; break;
                default: return FactionOperationResult.Error("Settings: Name, Description, CharterTitle, CharterText, InvitationLifetimeMinutes.");
            }
            if (!FactionAuthorization.Has(target, actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), permission))
                return FactionOperationResult.Error("Your direct rank does not permit this configuration change.");
            // User-facing text is plain text, never client markup.
            if (value.Length > 2000 || value.IndexOfAny(new[] { '<', '>', '\r', '\n' }) >= 0)
                return FactionOperationResult.Error("Use at most 2000 characters of plain text without markup or line breaks.");
            var candidate = factionData.Copy();
            var changed = candidate.Factions.Single(f => f.Id == target.Id);
            switch (setting.ToLowerInvariant())
            {
                case "name":
                    value = Regex.Replace(value.Trim(), @" +", " ");
                    if (!Regex.IsMatch(value, @"\A[\p{L}\p{N}][\p{L}\p{N} '\-]{2,47}\z")
                        || candidate.Factions.Any(f => f.Id != target.Id && (f.Name.Equals(value, StringComparison.OrdinalIgnoreCase)
                            || f.Id.Equals(value, StringComparison.OrdinalIgnoreCase))))
                        return FactionOperationResult.Error("Choose a unique faction name, 3–48 letters/numbers, spaces, apostrophes or hyphens; it cannot match another faction's stable ID.");
                    changed.Name = value; break;
                case "description": changed.Description = value.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : value; break;
                case "chartertitle": changed.CharterTitle = value.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : value; break;
                case "chartertext": changed.CharterText = value.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : value; break;
                case "invitationlifetimeminutes":
                    if (value.Equals("default", StringComparison.OrdinalIgnoreCase)) changed.InvitationLifetimeMinutes = null;
                    else if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) && minutes >= 1 && minutes <= 10080)
                        changed.InvitationLifetimeMinutes = minutes;
                    else return FactionOperationResult.Error("Use 1–10080 minutes, or default to inherit the faction-type setting.");
                    break;
            }
            var saved = SaveAndActivate(candidate);
            return !saved.Succeeded ? saved : WithSynchronization("Faction configuration saved.");
        }

        internal FactionOperationResult DescribeRanks(IPlayer actor, string name)
        {
            var selected = SelectInspectionFaction(actor, name, out var faction);
            if (!selected.Succeeded) return selected;
            var data = faction!.RankData!;
            return FactionOperationResult.Success($"Ranks of '{faction.Name}'; entry: {data.Ranks.Single(r => r.Id == data.EntryRankId).Name}\n"
                + string.Join("\n", data.Ranks.OrderByDescending(r => r.Precedence).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Id)
                    .Select(r => $"{r.Name} [{r.Id}] — {r.Kind}; precedence {r.Precedence}; permissions: "
                        + (r.Kind == FactionRankKind.Leader ? "all faction authority" : r.Permissions.Count == 0 ? "none" : string.Join(", ", r.Permissions))
                        + "; assignable: " + (r.AssignableRankIds.Count == 0 ? "none" : string.Join(", ", r.AssignableRankIds)))));
        }

        internal FactionOperationResult DescribeAccess(IPlayer actor, string name, string? playerName = null)
        {
            var selected = SelectInspectionFaction(actor, name, out var faction);
            if (!selected.Succeeded) return selected;
            string uid = actor.PlayerUID;
            if (!string.IsNullOrWhiteSpace(playerName))
            {
                if (!CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), faction!))
                    return FactionOperationResult.Error("Only the Leader or a server administrator may inspect another player's detailed access.");
                var player = api.PlayerData.GetPlayerDataByLastKnownName(playerName);
                if (player == null) return FactionOperationResult.Error("Unknown player.");
                uid = player.PlayerUID;
            }
            var rank = faction!.MemberUids.Contains(uid) ? FactionRanks.Rank(faction, uid) : null;
            var model = MembershipModel();
            var sources = model.Beneficiaries(faction.Id).GetValueOrDefault(uid)?.SourceFactionIds ?? new HashSet<string>();
            return FactionOperationResult.Success($"Access for {InspectionPlayerName(uid)} in '{faction.Name}'\n"
                + $"Direct rank: {(rank == null ? "None" : rank.Name + " [" + rank.Id + "]")}\n"
                + $"Faction chat: {(sources.Count == 0 ? "No" : "Yes")}\n"
                + "Qualifying membership sources: " + (sources.Count == 0 ? "none" : string.Join(", ", factionData.Factions.Where(f => sources.Contains(f.Id)).Select(f => f.Name))) + "\n"
                + "Direct administrative permissions: " + (rank == null ? "none" : rank.Kind == FactionRankKind.Leader ? "all faction authority" : rank.Permissions.Count == 0 ? "none" : string.Join(", ", rank.Permissions)) + "\n"
                + DescribePromotionProgress(faction, uid) + "\n"
                + DescribeChildLeaderFloor(faction, uid) + "\nClaims: rank-based claim enforcement is not implemented.");
        }
    }
}
