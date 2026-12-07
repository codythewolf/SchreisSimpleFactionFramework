using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class FactionService
{
    private const long DiplomaticProposalLifetime = 7 * 24 * 3600;
    private static string ProposalAlias(string id) => RecordAlias.Format(RecordAlias.DiplomaticProposal, id);

    private static DiplomaticProposal ResolveProposal(FactionWorldData world, string reference, long now)
    {
        var diplomacy = world.Diplomacy;
        // Retired proposals participate in alias resolution so an old command cannot select a later proposal.
        string id = RecordAlias.Resolve(RecordAlias.DiplomaticProposal, reference, diplomacy.Proposals.Select(p => p.Id));
        return diplomacy.Proposals.SingleOrDefault(p => p.Id == id && diplomacy.Current(p, world.Factions, now))
            ?? throw new InvalidOperationException("No current proposal with that ID or alias.");
    }
    private static FactionRecord AdmissionTarget(FactionWorldData data, string reference)
        => data.Factions.FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Unknown faction name or ID.");
    internal DiplomaticStatus DiplomacyBetween(string a, string b)
    {
        if (!IsLoaded) throw new InvalidOperationException("Faction data is unavailable.");
        return factionData.Diplomacy.Between(factionData.Factions, a, b);
    }
    internal FactionRecord DiplomaticRoot(string id)
    {
        if (!IsLoaded) throw new InvalidOperationException("Faction data is unavailable.");
        return factionData.Factions.Single(f => f.Id == FactionDiplomacyData.Root(factionData.Factions, id)).Copy();
    }
    private static void RequireDiplomaticAuthority(Caller caller, FactionRecord faction, bool changing = true)
    {
        if (changing) FactionAuthorization.RequireAvailable(faction);
        if (faction.ParentResidenceId != null) throw new InvalidOperationException("Address the topmost independent faction explicitly; descendants inherit its diplomacy.");
        if (!FactionAuthorization.CanLead(faction, caller.Player?.PlayerUID ?? "", caller.HasPrivilege(Privilege.controlserver)))
            throw new InvalidOperationException("Only the independent faction's Leader or a server administrator may change diplomacy.");
    }

    public FactionOperationResult DiplomacyCommand(Caller caller, string reference, string[] args)
    {
        try
        {
            if (!IsLoaded) throw new InvalidOperationException("Faction data is unavailable.");
            var candidate = factionData.Copy(); var data = candidate.Diplomacy;
            var faction = AdmissionTarget(candidate, reference);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (args.Length == 0 || args[0] == "info")
            {
                if (args.Length > 2) throw new InvalidOperationException("Use info [otherFaction].");
                string root = FactionDiplomacyData.Root(candidate.Factions, faction.Id);
                string Label(string id) => candidate.Factions.Single(f => f.Id == id).Name;
                string header = $"Diplomacy: {faction.Name} | Governing faction: {Label(root)}";
                if (args.Length == 2)
                {
                    var other = AdmissionTarget(candidate, args[1]); string otherRoot = FactionDiplomacyData.Root(candidate.Factions, other.Id);
                    return FactionOperationResult.Success(header + $"\n{other.Name} (governed by {Label(otherRoot)}): "
                        + (root == otherRoot ? "Same hierarchy; diplomacy does not apply." : data.BetweenRoots(root, otherRoot).ToString()));
                }
                return FactionOperationResult.Success(header + "\n" + string.Join("\n", data.Relationships.Where(r => r.EndedUtc == null && (r.FirstId == root || r.SecondId == root))
                    .OrderBy(r => Label(r.FirstId == root ? r.SecondId : r.FirstId), StringComparer.OrdinalIgnoreCase)
                    .Select(r => $"{Label(r.FirstId == root ? r.SecondId : r.FirstId)}: {r.Status} (ID={r.Id})")) + "\nAll other independent factions: Neutral.");
            }
            RequireDiplomaticAuthority(caller, faction, changing: !(args.Length == 1 && args[0] == "proposals"));
            if (args.Length == 1 && args[0] == "proposals")
            {
                PruneDiplomacy(candidate, now);
                return FactionOperationResult.Success("Current diplomatic proposals:\n" + string.Join("\n", data.Proposals.Where(p => data.Current(p, candidate.Factions, now) && (p.FromId == faction.Id || p.ToId == faction.Id))
                    .Select(p => $"{p.Id}: {(p.Requested == DiplomaticStatus.Allied ? "Alliance" : "Peace")} | {AdmissionTarget(candidate, p.FromId).Name} -> {AdmissionTarget(candidate, p.ToId).Name} | Expires UTC: {DateTimeOffset.FromUnixTimeSeconds(p.ExpiresUtc):u} | Alias: {ProposalAlias(p.Id)}"))
                    + "\nCurrent hosting approvals:\n" + string.Join("\n", data.HostingApprovals.Where(a => a.State == "pending" && a.RootId == faction.Id)
                        .Select(a => $"{RecordAlias.Format(RecordAlias.HostingApproval, a.Id)} (ID={a.Id}): {AdmissionTarget(candidate, a.ChildId).Name} -> {AdmissionTarget(candidate, a.ParentId).Name} | Expires UTC: {DateTimeOffset.FromUnixTimeSeconds(a.ExpiresUtc):u}")));
            }
            PruneDiplomacy(candidate, now);
            string message;
            if (args.Length == 2 && args[0] is "withdraw" or "reject")
            {
                var p = ResolveProposal(candidate, args[1], now);
                if ((args[0] == "withdraw" ? p.FromId : p.ToId) != faction.Id) throw new InvalidOperationException("This faction cannot perform that action on this proposal.");
                p.State = args[0] == "withdraw" ? "withdrawn" : "rejected"; p.Reason = "Explicit " + p.State;
                message = "Proposal " + p.State + ".";
            }
            else if (args.Length == 3 && args[0] is "alliance" or "peace" && args[1] == "accept")
            {
                var requested = args[0] == "alliance" ? DiplomaticStatus.Allied : DiplomaticStatus.Neutral;
                var p = ResolveProposal(candidate, args[2], now);
                if (p.Requested != requested) throw new InvalidOperationException("No current matching proposal with that ID or alias.");
                if (p.ToId != faction.Id) throw new InvalidOperationException("Only the addressed recipient may accept this proposal.");
                FactionAuthorization.RequireAvailable(AdmissionTarget(candidate, p.FromId));
                p.State = "accepted"; p.Reason = "Mutual acceptance.";
                data.Set(p.FromId, p.ToId, requested, now, args[0] + " proposal accepted: " + p.Id);
                message = args[0] == "alliance" ? "Alliance established throughout both hierarchies." : "Peace accepted; both hierarchies are now neutral.";
            }
            else if (args.Length == 3 && args[0] == "hosting" && args[1] == "revoke")
            {
                var approvals = data.HostingApprovals.Where(a => a.RootId == faction.Id).ToArray();
                string id = RecordAlias.Resolve(RecordAlias.HostingApproval, args[2], approvals.Select(a => a.Id));
                var approval = approvals.SingleOrDefault(a => a.Id == id && a.State == "pending" && a.ExpiresUtc > now)
                    ?? throw new InvalidOperationException("No pending hosting approval with that ID.");
                approval.State = "revoked"; message = "Hosting approval revoked.";
            }
            else if (args.Length == 4 && args[0] == "hosting" && args[1] == "approve")
            {
                var child = AdmissionTarget(candidate, args[2]); var parent = AdmissionTarget(candidate, args[3]);
                if (!separationSettings.HostilityForHostingTraitors) throw new InvalidOperationException("Automatic hostility for hosting traitors is disabled.");
                if (child.ParentResidenceId != null || child.Id == faction.Id || FactionDiplomacyData.Root(candidate.Factions, parent.Id) != faction.Id)
                    throw new InvalidOperationException("Choose an independent joining faction and a destination parent in this hierarchy.");
                if (!types.TryGetType(child.TypeId, out var childType) || !childType.Enabled || !types.TryGetType(parent.TypeId, out var parentType) || !parentType.Enabled
                    || !FactionHierarchyRules.CanParent(types.GetTypes(), child.TypeId, parent.TypeId))
                    throw new InvalidOperationException("These enabled faction types do not permit this admission.");
                FactionAuthorization.RequireAvailable(child); FactionAuthorization.RequireAvailable(parent);
                if (separationSettings.BlockTaggedAdmission && ActiveTagSources(candidate, child, now).Count != 0)
                    throw new InvalidOperationException("Tagged admission is blocked by global policy; diplomatic approval cannot bypass it.");
                var enemies = HostingEnemies(candidate, child.Id, faction.Id, now);
                if (enemies.Count == 0) throw new InvalidOperationException("This admission would create no new hosting hostility; no additional approval is needed.");
                foreach (var a in data.HostingApprovals.Where(a => a.ChildId == child.Id && a.State == "pending")) a.State = "revoked";
                var approval = new DiplomaticHostingApproval { RootId = faction.Id, RootLeader = faction.LeaderUid, ChildId = child.Id, ChildLeader = child.LeaderUid,
                    ParentId = parent.Id, ParentLeader = parent.LeaderUid, Basis = HostingBasis(candidate, child.Id, parent.Id, now), CreatedUtc = now, ExpiresUtc = checked(now + DiplomaticProposalLifetime) };
                data.HostingApprovals.Add(approval);
                message = $"Hosting approval recorded (ID={approval.Id}); alias {RecordAlias.Format(RecordAlias.HostingApproval, approval.Id)}; expires UTC {DateTimeOffset.FromUnixTimeSeconds(approval.ExpiresUtc):u}. Admission will establish hostility with: "
                    + string.Join(", ", enemies.Select(id => AdmissionTarget(candidate, id).Name)) + ". Existing alliances with them will end. Ordinary admission approval and restrictions still apply.";
            }
            else
            {
                bool hostility = args.Length == 2 && args[0] == "hostility";
                bool end = args.Length == 3 && args[0] == "alliance" && args[1] == "end";
                bool propose = args.Length == 3 && args[0] is "alliance" or "peace" && args[1] == "propose";
                if (!hostility && !end && !propose) throw new InvalidOperationException("Use info [otherFaction]; proposals; alliance propose/end <faction>; hostility <faction>; peace propose <faction>; alliance/peace accept <proposalIdOrAlias>; withdraw/reject <proposalIdOrAlias>; hosting approve <joiningFaction> <parentFaction>; hosting revoke <approvalAliasOrId>.");
                var other = AdmissionTarget(candidate, args[^1]); FactionAuthorization.RequireAvailable(other);
                if (other.ParentResidenceId != null) throw new InvalidOperationException("Address the other hierarchy's topmost faction explicitly.");
                if (other.Id == faction.Id) throw new InvalidOperationException("Diplomacy cannot be declared within the same hierarchy.");
                var current = data.BetweenRoots(faction.Id, other.Id);
                if (hostility)
                {
                    if (current == DiplomaticStatus.Hostile) throw new InvalidOperationException("These factions are already hostile.");
                    data.Set(faction.Id, other.Id, DiplomaticStatus.Hostile, now, "Explicit hostility declaration.");
                    message = "Hostility established throughout both hierarchies; any alliance between them has ended.";
                }
                else if (end)
                {
                    if (current != DiplomaticStatus.Allied) throw new InvalidOperationException("There is no active alliance to end.");
                    data.Set(faction.Id, other.Id, DiplomaticStatus.Neutral, now, "Unilateral alliance withdrawal.");
                    message = "Alliance ended throughout both hierarchies.";
                }
                else
                {
                    var requested = args[0] == "alliance" ? DiplomaticStatus.Allied : DiplomaticStatus.Neutral;
                    if (current != FactionDiplomacyData.ProposalBase(requested))
                        throw new InvalidOperationException(requested == DiplomaticStatus.Allied ? "An alliance requires neutrality; agree peace first if hostile." : "Peace proposals require active hostility.");
                    if (data.Proposals.Any(p => data.Current(p, candidate.Factions, now) && (p.FromId == faction.Id && p.ToId == other.Id || p.FromId == other.Id && p.ToId == faction.Id)))
                        throw new InvalidOperationException("A current proposal already exists for this pair; accept, reject or withdraw it first.");
                    var proposal = new DiplomaticProposal { FromId = faction.Id, ToId = other.Id, FromLeader = faction.LeaderUid, ToLeader = other.LeaderUid,
                        Requested = requested, CreatedUtc = now, ExpiresUtc = checked(now + DiplomaticProposalLifetime) };
                    data.Proposals.Add(proposal);
                    message = $"{args[0]} proposal created (ID={proposal.Id}) | Alias: {ProposalAlias(proposal.Id)} | Expires UTC {DateTimeOffset.FromUnixTimeSeconds(proposal.ExpiresUtc):u}. The recipient must accept before diplomacy changes.";
                }
            }
            PruneDiplomacy(candidate, now);
            var saved = SaveAndActivate(candidate);
            return saved.Succeeded ? FactionOperationResult.Success(message) : saved;
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error("Diplomacy unchanged: " + ex.Message); }
    }

    private List<string> HostingEnemies(FactionWorldData data, string childId, string rootId, long now)
        => data.Factions.Where(f => FactionDiplomacyData.Root(data.Factions, f.Id) == childId && f.TraitorTag?.IsActive(now) == true)
            .Select(f => data.Factions.Any(b => b.Id == f.TraitorTag!.BetrayedFactionId) ? FactionDiplomacyData.Root(data.Factions, f.TraitorTag!.BetrayedFactionId) : null)
            .Where(id => id != null && id != rootId && data.Diplomacy.BetweenRoots(rootId, id) != DiplomaticStatus.Hostile)
            .Select(id => id!).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();

    private string HostingBasis(FactionWorldData data, string childId, string parentId, long now)
    {
        string root = FactionDiplomacyData.Root(data.Factions, parentId);
        var enemies = HostingEnemies(data, childId, root, now);
        return JsonSerializer.Serialize(new { childId, parentId,
            Tags = data.Factions.Where(f => FactionDiplomacyData.Root(data.Factions, f.Id) == childId && f.TraitorTag?.IsActive(now) == true)
                .OrderBy(f => f.Id, StringComparer.Ordinal).Select(f => new { f.Id, f.TraitorTag }),
            Enemies = enemies,
            Relationships = data.Diplomacy.Relationships.Where(r => r.EndedUtc == null && (r.FirstId == root && enemies.Contains(r.SecondId) || r.SecondId == root && enemies.Contains(r.FirstId)))
                .OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => new { r.Id, r.Status }) });
    }

    private void PruneDiplomacy(FactionWorldData data, long now)
    {
        data.Diplomacy.Prune(data.Factions, now);
        foreach (var a in data.Diplomacy.HostingApprovals.Where(a => a.State == "pending"))
            if (!separationSettings.HostilityForHostingTraitors || a.Basis != HostingBasis(data, a.ChildId, a.ParentId, now)) a.State = "cancelled";
    }

    private void PrepareDiplomaticChanges(FactionWorldData candidate)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var data = candidate.Diplomacy;
        // Evaluate approvals against the old independent child, before its parent link changes.
        foreach (var old in factionData.Factions.Where(f => f.ParentResidenceId == null))
        {
            var joined = candidate.Factions.SingleOrDefault(f => f.Id == old.Id);
            if (joined?.ParentResidenceId == null) continue;
            if (separationSettings.BlockTaggedAdmission && ActiveTagSources(factionData, old, now).Count != 0)
                throw new InvalidOperationException("An active traitor tag blocks this admission; diplomatic consent cannot bypass the global restriction.");
            string rootId = FactionDiplomacyData.Root(candidate.Factions, joined.Id);
            var staging = candidate.Copy(); staging.Factions.Single(f => f.Id == joined.Id).ParentResidenceId = null;
            var enemies = separationSettings.HostilityForHostingTraitors ? HostingEnemies(staging, joined.Id, rootId, now) : new List<string>();
            if (enemies.Count > 0)
            {
                string basis = HostingBasis(staging, joined.Id, joined.ParentResidenceId, now);
                var root = candidate.Factions.Single(f => f.Id == rootId); var parent = candidate.Factions.Single(f => f.Id == joined.ParentResidenceId);
                var approval = data.HostingApprovals.FirstOrDefault(a => a.State == "pending" && a.ExpiresUtc > now && a.RootId == rootId && a.RootLeader == root.LeaderUid
                    && a.ChildId == joined.Id && a.ChildLeader == joined.LeaderUid && a.ParentId == parent.Id && a.ParentLeader == parent.LeaderUid && a.Basis == basis);
                if (approval == null) throw new InvalidOperationException($"Top-level hosting approval is required: /faction diplomacy {FactionCommandArguments.Quote(root.Name)} hosting approve {FactionCommandArguments.Quote(joined.Name)} {FactionCommandArguments.Quote(parent.Name)}.");
                FactionAuthorization.RequireAvailable(root);
                foreach (string enemy in enemies)
                {
                    FactionAuthorization.RequireAvailable(candidate.Factions.Single(f => f.Id == enemy));
                    data.Set(rootId, enemy, DiplomaticStatus.Hostile, now, "Approved admission of a traitor-tagged faction: " + joined.Id);
                }
                approval.State = "consumed";
            }
            foreach (var relation in data.Relationships.Where(r => r.EndedUtc == null && (r.FirstId == old.Id || r.SecondId == old.Id)).ToList())
            {
                string other = relation.FirstId == old.Id ? relation.SecondId : relation.FirstId;
                string otherRoot = FactionDiplomacyData.Root(candidate.Factions, other);
                if (relation.Status == DiplomaticStatus.Hostile && (rootId == otherRoot || data.BetweenRoots(rootId, otherRoot) != DiplomaticStatus.Hostile))
                    throw new InvalidOperationException("Agree mutual peace before joining: existing hostility would end against " + candidate.Factions.Single(f => f.Id == other).Name + ".");
                relation.EndedUtc = now; relation.EndReason = "Independent diplomacy ended on joining a hierarchy; governing diplomacy applies.";
            }
        }
        foreach (var r in data.Relationships.Where(r => r.EndedUtc == null && (!candidate.Factions.Any(f => f.Id == r.FirstId) || !candidate.Factions.Any(f => f.Id == r.SecondId))))
        { r.EndedUtc = now; r.EndReason = "Faction dissolved."; }
        PruneDiplomacy(candidate, now);
    }
}
