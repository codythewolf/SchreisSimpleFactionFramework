using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        private const string SeparationSettingsFile = ConfigurationDefaults.Separation;
        private FactionSeparationSettings separationSettings = new();
        private sealed record SeparationPreview(string Token, string State, long Expires, string Actor);
        private readonly PreviewStore<SeparationPreview> separationPreviews = new(q => DateTimeOffset.FromUnixTimeSeconds(q.Expires), q => q.Token, q => q.Actor);

        private void LoadSeparationSettings()
        {
            var loaded = ConfigurationInitialization.Read<FactionSeparationSettings>(api, SeparationSettingsFile, allowInitialize: true);
            loaded.Validate();
            separationSettings = loaded;
            separationPreviews.Clear();
        }

        private static IEnumerable<FactionRecord> AncestorChain(FactionWorldData data, FactionRecord child)
        {
            var seen = new HashSet<string> { child.Id };
            while (child.ParentResidenceId != null)
            {
                child = data.Factions.Single(f => f.Id == child.ParentResidenceId);
                if (!seen.Add(child.Id)) throw new InvalidOperationException("Hierarchy cycle.");
                yield return child;
            }
        }

        private static List<FactionRecord> ActiveTagSources(FactionWorldData data, FactionRecord faction, long now) =>
            new[] { faction }.Concat(AncestorChain(data, faction))
                .Where(f => f.TraitorTag?.IsActive(now) == true).ToList();

        internal string DescribeSeparation(FactionRecord faction)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var sources = ActiveTagSources(factionData, faction, now);
            string tags = sources.Count == 0 ? "None" : string.Join("; ", sources.Select(f =>
                $"{(f.Id == faction.Id ? "Originating" : "Inherited from " + f.Name)}; betrayed {f.TraitorTag!.BetrayedFactionId}; expires {DateTimeOffset.FromUnixTimeSeconds(f.TraitorTag.ExpiresAtUnixSeconds):u}"));
            return "Traitor status: " + tags + ".\nFriendly separation approval: "
                + (ValidSeparationApproval(factionData, faction, now) ? "Approved" : "None or expired") + ".";
        }

        private static bool ValidSeparationApproval(FactionWorldData data, FactionRecord child, long now) =>
            child.SeparationApproval is { } a && a.ParentId == child.ParentResidenceId
            && a.ChildLeaderUid == child.LeaderUid && a.ExpiresAtUnixSeconds > now
            && data.Factions.Any(p => p.Id == a.ParentId && p.LeaderUid == a.ParentLeaderUid);

        private static void PruneSeparationApprovals(FactionWorldData data, System.Func<FactionRecord, bool>? canChange = null)
        {
            foreach (var child in data.Factions.Where(f => canChange?.Invoke(f) ?? true))
                if (child.SeparationApproval != null && !ValidSeparationApproval(data, child, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                    child.SeparationApproval = null;
        }

        private static void ValidateSeparationState(FactionWorldData data)
        {
            foreach (var f in data.Factions)
            {
                if (f.SeparationApproval is { } a && (a.ParentId != f.ParentResidenceId
                    || a.ChildLeaderUid != f.LeaderUid || string.IsNullOrWhiteSpace(a.ApprovedByUid)
                    || a.ExpiresAtUnixSeconds <= 0
                    || !data.Factions.Any(p => p.Id == a.ParentId && p.LeaderUid == a.ParentLeaderUid)))
                    throw new InvalidOperationException("Invalid separation approval.");
                if (f.TraitorTag is { } tag && (!Guid.TryParse(tag.BetrayedFactionId, out var id) || id == Guid.Empty
                    || tag.AppliedAtUnixSeconds <= 0 || tag.ExpiresAtUnixSeconds <= tag.AppliedAtUnixSeconds
                    || tag.ExpiresAtUnixSeconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()))
                    throw new InvalidOperationException("Invalid originating traitor tag.");
            }
        }

        internal FactionOperationResult ApproveSeparation(IPlayer actor, string name, bool revoke)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var child = FindFoundingParent(name);
            var parent = factionData.Factions.SingleOrDefault(f => f.Id == child?.ParentResidenceId);
            if (child == null || parent == null) return FactionOperationResult.Error("Choose an attached child faction.");
            if (!CanLead(actor.PlayerUID, actor.HasPrivilege(Privilege.controlserver), parent))
                return FactionOperationResult.Error("Only the immediate parent Leader or a server administrator may approve separation.");
            if (Unavailable(child) || Unavailable(parent)) return FactionOperationResult.Error("Resolve removal or recovery first.");
            var candidate = factionData.Copy();
            candidate.Factions.Single(f => f.Id == child.Id).SeparationApproval = revoke ? null : new()
            {
                ParentId = parent.Id, ParentLeaderUid = parent.LeaderUid, ChildLeaderUid = child.LeaderUid,
                ApprovedByUid = actor.PlayerUID,
                ExpiresAtUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    + types.GetTypes()[parent.TypeId].ParentAdmissionApprovalLifetimeMinutes * 60L
            };
            var saved = SaveAndActivate(candidate);
            return saved.Succeeded ? FactionOperationResult.Success(revoke ? "Separation approval withdrawn." :
                "Friendly separation approved. The child Leader may preview /faction separate " + FactionCommandArguments.Quote(child.Name) + ". Membership conflicts must be resolved first.") : saved;
        }

        private static void RemoveSeparationMember(FactionRecord faction, string uid)
        {
            if (faction.LeaderUid == uid) throw new InvalidOperationException("Resolve ownership before removing a Leader.");
            faction.MemberUids.Remove(uid);
            faction.MemberSinceUnixSeconds.Remove(uid);
            faction.RankData!.MemberRankIds.Remove(uid);
            faction.Invitations.RemoveAll(i => i.TargetPlayerUid == uid);
            if (faction.LeadershipNomination?.NomineeUid == uid) faction.LeadershipNomination = null;
        }

        internal FactionOperationResult SeparateFaction(IPlayer actor, string name, bool unilateral, string? token, bool leaveParents = false)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var child = FindFoundingParent(name);
            if (child == null) return FactionOperationResult.Error("No such child faction.");
            bool admin = actor.HasPrivilege(Privilege.controlserver);
            if (!CanLead(actor.PlayerUID, admin, child)) return FactionOperationResult.Error("Only the child leader or an administrator may separate this faction.");
            if (unilateral && actor.PlayerUID != child.LeaderUid)
                return FactionOperationResult.Error("The separating Leader must personally accept secession and any Mutiny transfers.");
            if (leaveParents && (unilateral || actor.PlayerUID != child.LeaderUid))
                return FactionOperationResult.Error("Only the child Leader may explicitly relinquish their ancestor memberships during friendly separation.");
            if (child.ParentResidenceId == null) return FactionOperationResult.Error("This faction is already independent.");
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var parent = factionData.Factions.Single(f => f.Id == child.ParentResidenceId);
            if (!unilateral && !ValidSeparationApproval(factionData, child, now))
                return FactionOperationResult.Error("Friendly separation requires current immediate-parent approval. Use /faction approveseparation "
                    + FactionCommandArguments.Quote(child.Name) + ". Use /faction secede to leave unilaterally.");
            var ancestors = AncestorChain(factionData, child).Select(f => f.Id).ToHashSet();
            var branch = factionData.Factions.Where(f => f.Id == child.Id || AncestorChain(factionData, f).Any(a => a.Id == child.Id))
                .Select(f => f.Id).ToHashSet();
            if (factionData.Factions.Any(f => (branch.Contains(f.Id) || ancestors.Contains(f.Id)) && Unavailable(f)))
                return FactionOperationResult.Error("Resolve removal, membership recovery, or native ownership recovery in the affected hierarchy first.");
            if (unilateral && factionData.Factions.Any(f => ancestors.Contains(f.Id) && f.LeaderUid == child.LeaderUid))
                return FactionOperationResult.Error("Secession rejected: the separating Leader also owns a former ancestor. Resolve ownership and use friendly separation.");
            var candidate = factionData.Copy();
            var compelledAdmissions = new HashSet<string>(StringComparer.Ordinal);
            var departing = candidate.Factions.Single(f => f.Id == child.Id);
            departing.ParentResidenceId = null;
            departing.SeparationApproval = null;
            var notes = new List<string> { $"'{child.Name}' will leave '{parent.Name}' ({(unilateral ? "unilateral secession" : "friendly separation")})." };
            try
            {
                if (unilateral)
                {
                    var ancestorOwners = candidate.Factions.Where(f => ancestors.Contains(f.Id)).Select(f => f.LeaderUid).ToHashSet();
                    foreach (var f in candidate.Factions.Where(f => branch.Contains(f.Id) && f.Id != child.Id && ancestorOwners.Contains(f.LeaderUid)))
                    {
                        string former = f.LeaderUid;
                        f.LeaderUid = child.LeaderUid;
                        if (!f.MemberUids.Contains(child.LeaderUid))
                        {
                            RecordMutinyAdmission(f, child.LeaderUid, child.Id, now, notes, compelledAdmissions);
                            f.MemberUids.Add(child.LeaderUid);
                            f.MemberSinceUnixSeconds[child.LeaderUid] = now;
                        }
                        f.RankData!.MemberRankIds[child.LeaderUid] = FactionRanks.Required(f, FactionRankKind.Leader).Id;
                        RemoveSeparationMember(f, former);
                        f.LeadershipNomination = null;
                        f.ChildLeaderApproval = null;
                        f.Invitations.Clear();
                        f.ChildFoundingApprovals.Clear();
                        if (f.NativeGroupId is int group) f.OwnershipTransition = new() { GroupId = group, FromUid = former, ToUid = child.LeaderUid };
                        InvalidateParentApprovals(candidate, f.Id, true);
                        InvalidateAffiliationApprovals(candidate, f.Id);
                        notes.Add($"Mutiny: '{f.Name}' transfers from {InspectionPlayerName(former)} to {InspectionPlayerName(child.LeaderUid)}; former owner removed entirely.");
                    }
                    // Structural transfers grant the immediate parent's exact configured office if needed.
                    foreach (var f in candidate.Factions.Where(f => branch.Contains(f.Id) && f.ParentResidenceId != null))
                    {
                        var immediate = candidate.Factions.Single(p => p.Id == f.ParentResidenceId);
                        if (!MeetsChildLeaderMinimum(immediate, f.LeaderUid))
                        {
                            notes.Add($"Child-leader grant: {InspectionPlayerName(f.LeaderUid)} receives '{ChildLeaderMinimum(immediate).Name}' in '{immediate.Name}' (permissions: {string.Join(", ", ChildLeaderMinimum(immediate).Permissions)}).");
                            if (!immediate.MemberUids.Contains(f.LeaderUid)) RecordMutinyAdmission(immediate, f.LeaderUid, child.Id, now, notes, compelledAdmissions);
                            GrantChildLeaderStanding(immediate, f.LeaderUid, compulsoryMutiny: true);
                        }
                    }
                    var departingOwners = candidate.Factions.Where(f => branch.Contains(f.Id)).Select(f => f.LeaderUid).ToHashSet();
                    var conflicts = new FactionMembershipModel(candidate.Factions, types.GetTypes()).ResidentialConflicts();
                    foreach (var conflict in conflicts)
                    {
                        var first = candidate.Factions.Single(f => f.Id == conflict.FirstFactionId);
                        var second = candidate.Factions.Single(f => f.Id == conflict.SecondFactionId);
                        if (branch.Contains(first.Id) == branch.Contains(second.Id))
                            throw new InvalidOperationException("Mutiny would create incompatible sibling memberships. Resolve the affected ownerships before secession.");
                        bool keepBranch = departingOwners.Contains(conflict.PlayerUid);
                        var remove = branch.Contains(first.Id) == keepBranch ? second : first;
                        if (!remove.MemberUids.Contains(conflict.PlayerUid)) continue;
                        RemoveSeparationMember(remove, conflict.PlayerUid);
                        notes.Add($"Remove {InspectionPlayerName(conflict.PlayerUid)} from '{remove.Name}'; {(keepBranch ? "departing ownership" : "ancestor membership")} takes precedence.");
                    }
                    bool taggedParent = ActiveTagSources(factionData, parent, now).Count != 0;
                    if (separationSettings.HostilityOnSecession && !taggedParent)
                    {
                        string formerRoot = FactionDiplomacyData.Root(candidate.Factions, parent.Id);
                        candidate.Diplomacy.Set(departing.Id, formerRoot, DiplomaticStatus.Hostile, now, "Automatic unilateral secession hostility.");
                        notes.Add("Automatic hostility with the former governing hierarchy: " + candidate.Factions.Single(f => f.Id == formerRoot).Name + ".");
                    }
                    else if (separationSettings.HostilityOnSecession && taggedParent)
                        notes.Add("Leaving a tagged parent: exempt from automatic secession hostility.");
                    if (separationSettings.ApplyTraitorTags && !taggedParent)
                    {
                        // Preserve the existing originating penalty and its original expiry.
                        long expiry = now + separationSettings.TraitorDurationHours * 3600L;
                        if (departing.TraitorTag?.ExpiresAtUnixSeconds > now)
                            notes.Add("Existing originating traitor tag retained with its original expiry.");
                        else
                        {
                            departing.TraitorTag = new() { BetrayedFactionId = parent.Id, AppliedAtUnixSeconds = now, ExpiresAtUnixSeconds = expiry };
                            notes.Add($"Originating traitor tag: {separationSettings.TraitorDurationHours} hours; admission restriction: {separationSettings.BlockTaggedAdmission}.");
                        }
                    }
                    else notes.Add(taggedParent ? "Leaving a tagged parent: no new traitor tag. Any own originating tag remains." : "Traitor tags are disabled: no new tag.");
                }
                else
                {
                    if (leaveParents)
                    {
                        var conflicts = new FactionMembershipModel(candidate.Factions, types.GetTypes()).ResidentialConflicts();
                        foreach (var ancestor in candidate.Factions.Where(f => ancestors.Contains(f.Id) && f.MemberUids.Contains(child.LeaderUid)))
                            if (conflicts.Any(c => c.PlayerUid == child.LeaderUid && (c.FirstFactionId == ancestor.Id || c.SecondFactionId == ancestor.Id)))
                            {
                                RemoveSeparationMember(ancestor, child.LeaderUid);
                                notes.Add($"Explicitly remove {InspectionPlayerName(child.LeaderUid)} from '{ancestor.Name}'.");
                            }
                    }
                    notes.Add("Friendly separation: no Mutiny or new traitor tag. Other members' conflicts must already be resolved.");
                }
                InvalidateParentApprovals(candidate, child.Id, false);
                PruneSeparationApprovals(candidate);
                NormalizeRankMemberships(candidate);
                new FactionMembershipModel(candidate.Factions, types.GetTypes()).Validate();
                ValidateFactionData(candidate, previewTerritorialChange: true);
            }
            catch (Exception ex)
            {
                return FactionOperationResult.Error("Separation unchanged. Resolve direct memberships first or ownership conflicts: " + ex.Message
                    + (!unilateral && !leaveParents ? " To explicitly relinquish only your own conflicting ancestor memberships, preview /faction separate "
                        + FactionCommandArguments.Quote(child.Name) + " leaveparents after parent approval." : ""));
            }

            string key = actor.PlayerUID + ":" + child.Id + ":" + unilateral + ":" + leaveParents;
            string state = PolicyPreviewToken("separation:" + JsonSerializer.Serialize(separationSettings)
                + ":" + string.Join(",", ActiveTagSources(factionData, child, now).Select(f => f.Id)));
            separationPreviews.Prune(DateTimeOffset.FromUnixTimeSeconds(now));
            if (token == null)
            {
                if (separationPreviews.Count >= 256) separationPreviews.Clear();
                string previewToken = PreviewConfirmation.NewToken();
                separationPreviews[key] = new(previewToken, state, now + 300, actor.PlayerUID);
                string command = "/faction " + (unilateral ? "secede " : "separate ") + FactionCommandArguments.Quote(child.Name)
                    + (leaveParents ? " leaveparents " : " ");
                return FactionOperationResult.Success(string.Join("\n", notes) + PreviewConfirmation.Prompt(command, previewToken, lifetime: "five minutes"));
            }
            if (!separationPreviews.TryMatchShort(key, token, actor.PlayerUID, DateTimeOffset.FromUnixTimeSeconds(now), out var preview) || preview.State != state)
                return FactionOperationResult.Error("Separation preview is stale, expired, or missing. Preview again.");
            var saved = SaveAndActivate(candidate, mutinyAdmissions: compelledAdmissions);
            if (!saved.Succeeded) return saved;
            separationPreviews.Remove(key);
            return WithSynchronization("Separation saved. " + string.Join("\n", notes));
        }

        internal FactionOperationResult ManageTraitor(IPlayer actor, string name, bool clear)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            if (!actor.HasPrivilege(Privilege.controlserver)) return FactionOperationResult.Error("Only a server administrator may inspect or clear originating tags.");
            var faction = FindFoundingParent(name);
            if (faction == null) return FactionOperationResult.Error("No such faction.");
            if (!clear) return FactionOperationResult.Success(DescribeSeparation(faction)
                + "\nStored originating tag (including expired history): " + JsonSerializer.Serialize(faction.TraitorTag));
            if (faction.TraitorTag == null) return FactionOperationResult.Error("No originating tag exists here. Clear the originating faction to remove inherited effects.");
            var candidate = factionData.Copy();
            candidate.Factions.Single(f => f.Id == faction.Id).TraitorTag = null;
            var saved = SaveAndActivate(candidate);
            return saved.Succeeded ? FactionOperationResult.Success("Originating tag cleared; all inherited effects from it ended.") : saved;
        }

        internal FactionOperationResult ConfigureSeparation(IPlayer actor, string[] options)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            if (!actor.HasPrivilege(Privilege.controlserver)) return FactionOperationResult.Error("Only a server administrator may configure secession penalties.");
            if (options.Length == 0) return FactionOperationResult.Success(JsonSerializer.Serialize(separationSettings)
                + "\nUse /faction secessionpolicy enabled duration-hours block-admission [secession-hostility] [hosting-hostility]; or /faction secessionpolicy reload.");
            var previous = separationSettings;
            try
            {
                if (options.Length == 1 && options[0].Equals("reload", StringComparison.OrdinalIgnoreCase)) LoadSeparationSettings();
                else
                {
                    if (options.Length is < 3 or > 5 || !bool.TryParse(options[0], out bool enabled)
                        || !int.TryParse(options[1], out int hours) || !bool.TryParse(options[2], out bool block))
                        return FactionOperationResult.Error("Use /faction secessionpolicy true|false duration-hours true|false [secession-hostility] [hosting-hostility].");
                    bool secession = previous.HostilityOnSecession, hosting = previous.HostilityForHostingTraitors;
                    if (options.Length >= 4 && !bool.TryParse(options[3], out secession) || options.Length == 5 && !bool.TryParse(options[4], out hosting))
                        return FactionOperationResult.Error("Hostility options must be true or false.");
                    var next = new FactionSeparationSettings { ApplyTraitorTags = enabled, TraitorDurationHours = hours, BlockTaggedAdmission = block,
                        HostilityOnSecession = secession, HostilityForHostingTraitors = hosting };
                    next.Validate();
                    ConfigurationInitialization.Store(api, next, SeparationSettingsFile);
                    separationSettings = next;
                    separationPreviews.Clear();
                }
            }
            catch (Exception ex) { return FactionOperationResult.Error("Policy unchanged: " + ex.Message); }
            WriteSeparationPolicyAudit(previous, separationSettings);
            return FactionOperationResult.Success("Global secession policy saved. Existing tag expiry times are retained; effect switches apply immediately.");
        }
    }
}
