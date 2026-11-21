using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class ParcelService
{
    private FactionRecord OwningFaction(ParcelRecord parcel) => (parcel.OwnerKind == "faction" ? factions?.ParcelOwnerRecord(parcel.OwnerId) : null)
        ?? throw new InvalidOperationException("This operation requires a faction-owned parcel and available faction data.");
    private static bool SameAccess(Dictionary<string, ParcelInteractionScope> a, Dictionary<string, ParcelInteractionScope> b)
        => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var scope) && scope == p.Value);
    private FactionRecord? InteractionFaction(ParcelRecord parcel) => parcel.OwnerKind == "faction" ? OwningFaction(parcel) : null;
    private IEnumerable<string> InteractionCandidates(ParcelRecord parcel, FactionRecord? faction)
    {
        var factionMembers = faction == null ? Enumerable.Empty<string>() : factions!.ParcelRelationships().Candidates(faction, parcel.PrivilegeRules);
        return factionMembers.Concat(parcel.PrivilegeRules.Where(r => r.Condition == ParcelRuleCondition.Player).Select(r => r.PlayerUid!))
            .Concat(parcel.NativeOwnerAccessUid == null ? Array.Empty<string>() : new[] { parcel.NativeOwnerAccessUid }).Distinct(StringComparer.Ordinal);
    }
    private ParcelInteractionScope CurrentInteraction(ParcelRecord parcel, string uid)
    {
        if (ResolveOwnerAccess(parcel.OwnerKind, parcel.OwnerId) == uid) return ParcelInteractionScope.Build;
        var faction = InteractionFaction(parcel);
        return ParcelPolicies.Interaction(parcel.PrivilegeRules, faction, uid, faction == null ? null : factions!.ParcelRelationships());
    }
    private Dictionary<string, ParcelInteractionScope> ResolveInteractionAccess(ParcelRecord parcel)
    {
        var result = new Dictionary<string, ParcelInteractionScope>();
        if (parcel.OwnerKind == "unowned") return result;
        var faction = InteractionFaction(parcel); ParcelPolicies.ValidateRules(parcel.PrivilegeRules, faction);
        var context = faction == null ? null : factions!.ParcelRelationships();
        foreach (string uid in InteractionCandidates(parcel, faction).Where(uid => uid != parcel.NativeOwnerAccessUid))
        {
            var scope = ParcelPolicies.Interaction(parcel.PrivilegeRules, faction, uid, context);
            if (scope != ParcelInteractionScope.None) result.Add(uid, scope);
        }
        return result;
    }
    private string ReferencedPlayer(string reference)
    {
        var player = api.PlayerData.GetPlayerDataByUid(reference) ?? api.PlayerData.GetPlayerDataByLastKnownName(reference);
        return player?.PlayerUID ?? throw new InvalidOperationException("Unknown player name or UID. The player must have joined this server before.");
    }
    private string ExplainInteraction(ParcelRecord parcel, FactionRecord? faction, string uid)
    {
        if (ResolveOwnerAccess(parcel.OwnerKind, parcel.OwnerId) == uid) return "ownership";
        var context = faction == null ? null : factions!.ParcelRelationships();
        var matches = parcel.PrivilegeRules.Where(r => r.Interaction.HasValue && ParcelPolicies.Matches(r, faction, uid, context)).ToList();
        if (matches.Count == 0) return "no matching rule";
        int priority = matches.Min(r => ParcelPolicies.Priority(r.Condition));
        return string.Join("; ", matches.Where(r => ParcelPolicies.Priority(r.Condition) == priority).Select(r =>
        {
            string source = faction == null || ParcelPolicies.IsRank(r.Condition) || r.Condition == ParcelRuleCondition.Player ? "" : context!.Explain(faction, uid, r.Condition);
            return r.Id + " [" + ParcelPolicies.Selector(r) + "]" + (source.Length == 0 ? "" : " via " + source);
        }));
    }
    public FactionOperationResult CheckFactionChanges(FactionWorldData candidate)
    {
        try
        {
            if (!IsLoaded)
            {
                bool removesRank = factions!.GetFactions().Any(old => candidate.Factions.Any(next => next.Id == old.Id
                    && old.RankData!.Ranks.Any(r => !next.RankData!.Ranks.Any(n => n.Id == r.Id))));
                if (removesRank) throw new InvalidOperationException("Parcel register unavailable; cannot validate applied rank references.");
                return FactionOperationResult.Success("No rank removals.");
            }
            foreach (var parcel in data.Parcels.Where(p => p.OwnerKind == "faction"))
            {
                var owner = candidate.Factions.SingleOrDefault(f => f.Id == parcel.OwnerId)
                    ?? throw new InvalidOperationException("Transfer faction-owned parcels before dissolution.");
                ParcelPolicies.ValidateRules(parcel.PrivilegeRules, owner);
            }
            return FactionOperationResult.Success("Parcel rank references valid.");
        }
        catch (Exception ex) { return FactionOperationResult.Error(ex.Message); }
    }
    public FactionParcelPolicy? DefaultPolicy(string kind, string? id)
    {
        if (kind != "faction") return null;
        var faction = OwningFaction(new() { OwnerKind = kind, OwnerId = id });
        return faction.DefaultParcelPolicyId == null ? null : FactionService.FindParcelPolicy(faction, faction.DefaultParcelPolicyId).Copy();
    }
    public string DefaultPolicyFingerprint(string kind, string? id) => JsonSerializer.Serialize(DefaultPolicy(kind, id));
    private bool Supreme(Caller caller, ParcelRecord parcel) => caller.HasPrivilege(Privilege.controlserver)
        || (caller.Player != null && caller.Player.PlayerUID == ResolveOwnerAccess(parcel.OwnerKind, parcel.OwnerId));
    private void RequireManagement(Caller caller, ParcelRecord parcel, ParcelManagementPermission permission)
    {
        if (parcel.OwnerKind == "faction") FactionAuthorization.RequireAvailable(OwningFaction(parcel));
        if (Supreme(caller, parcel)) return;
        if (caller.Player == null || parcel.OwnerKind != "faction"
            || !ParcelPolicies.Manages(parcel.PrivilegeRules, OwningFaction(parcel), caller.Player.PlayerUID, permission))
            throw new InvalidOperationException("Parcel ownership or an explicit direct-member management permission is required: " + permission);
    }
    private FactionOperationResult SavePolicyEdit(ParcelRecord previous, ParcelRecord next, ParcelWorldData candidate, Caller caller, string action)
    {
        next.NativeInteractionAccess = ResolveInteractionAccess(next);
        Validate(candidate); CommitProjection(previous, next, candidate);
        api.Logger.Notification($"[FactionFramework] Parcel {action}: parcel={next.Id}; actor={caller.Player?.PlayerUID ?? "server"}; game day={api.World.Calendar.TotalDays}.");
        return FactionOperationResult.Success($"Parcel '{next.Name}' {action}. Rules and native effective access saved.");
    }
    public FactionOperationResult ParcelPolicyCommand(Caller caller, string reference, string[] p)
    {
        try
        {
            var previous = Find(caller, reference); var faction = InteractionFaction(previous);
            if (p.Length == 1 && p[0] == "info")
            {
                string last = previous.LastAppliedPolicyId == null ? "none" : (faction?.ParcelPolicies.FirstOrDefault(policy => policy.Id == previous.LastAppliedPolicyId)?.Name ?? "deleted policy") + " (ID=" + previous.LastAppliedPolicyId + ")";
                var members = InteractionCandidates(previous, faction).Select(uid => $"{api.PlayerData.GetPlayerDataByUid(uid)?.LastKnownPlayername ?? uid} (UID={uid})"
                    + (faction != null && faction.MemberUids.Contains(uid) ? " | Direct rank: " + FactionRanks.Rank(faction, uid).Name : "")
                    + $" | Interaction: {CurrentInteraction(previous, uid)} | Source: {ExplainInteraction(previous, faction, uid)} | Management: "
                    + (uid == ResolveOwnerAccess(previous.OwnerKind, previous.OwnerId) ? "owner authority" : faction == null ? "none"
                        : string.Join(",", Enum.GetValues<ParcelManagementPermission>().Where(permission => ParcelPolicies.Manages(previous.PrivilegeRules, faction, uid, permission)))));
                return FactionOperationResult.Success($"Parcel '{previous.Name}' | Last applied policy: {last}\nNative protection: {ProtectionStatus(previous.Id)}\n"
                    + (faction == null ? "Faction conditions: inactive (no faction owner).\n" : "") + "Configured rules:\n"
                    + ParcelPolicies.Describe(previous.PrivilegeRules) + "\nResolved players (current rules):\n" + string.Join("\n", members));
            }
            if (faction == null) throw new InvalidOperationException("Template application requires a faction-owned parcel. Use /parcel rules for personal access rules.");
            RequireManagement(caller, previous, ParcelManagementPermission.ApplyPolicy); RequireEditable(previous.Id);
            FactionParcelPolicy? policy = p.Length == 2 && p[0] == "apply" ? FactionService.FindParcelPolicy(faction, p[1])
                : p.Length == 1 && p[0] == "refresh" && previous.LastAppliedPolicyId != null ? FactionService.FindParcelPolicy(faction, previous.LastAppliedPolicyId)
                : p.Length == 1 && p[0] == "clear" ? null
                : throw new InvalidOperationException("Use /parcel policy <parcel> info; apply <policy>; refresh; or clear. A deleted policy cannot be refreshed; copied rules remain valid.");
            var candidate = Copy(data); var next = candidate.Parcels.Single(parcel => parcel.Id == previous.Id);
            next.PrivilegeRules = policy?.Rules.Select(r => r.Copy()).ToList() ?? new(); next.LastAppliedPolicyId = policy?.Id;
            return SavePolicyEdit(previous, next, candidate, caller, policy == null ? "policy cleared (owner only)" : "policy applied: " + policy.Name);
        }
        catch (Exception ex) { return MutationFailure("Parcel policy unchanged", ex); }
    }
    public FactionOperationResult ParcelRulesCommand(Caller caller, string reference, string[] p)
    {
        try
        {
            var previous = Find(caller, reference); var faction = InteractionFaction(previous);
            if (p.Length == 1 && p[0] == "list") return FactionOperationResult.Success(ParcelPolicies.Describe(previous.PrivilegeRules));
            if (previous.OwnerKind == "unowned") throw new InvalidOperationException("Assign ownership before configuring parcel access rules.");
            RequireManagement(caller, previous, ParcelManagementPermission.EditInteraction); RequireEditable(previous.Id);
            var candidate = Copy(data); var next = candidate.Parcels.Single(parcel => parcel.Id == previous.Id);
            if (p.Length is 5 or 6 && p[0] == "set")
            {
                var rule = ParcelPolicies.ParseRule(faction, p.Skip(1).ToArray(), ReferencedPlayer);
                var old = next.PrivilegeRules.FirstOrDefault(r => r.Id == rule.Id);
                if (!Supreme(caller, previous))
                {
                    if (rule.Management.Count > 0) throw new InvalidOperationException("Only ownership authority can grant parcel management permissions.");
                    if (old?.Management.Count > 0 && (rule.Condition != old.Condition || rule.ExactPrecedence != old.ExactPrecedence
                        || rule.MinimumPrecedence != old.MinimumPrecedence || rule.RankIds.Count != old.RankIds.Count || rule.RankIds.Any(id => !old.RankIds.Contains(id))))
                        throw new InvalidOperationException("Only ownership authority can change who receives an existing management grant.");
                    rule.Management = old?.Management.ToList() ?? new();
                }
                next.PrivilegeRules.RemoveAll(r => r.Id == rule.Id); next.PrivilegeRules.Add(rule);
            }
            else if (p.Length == 2 && p[0] == "remove")
            {
                var old = next.PrivilegeRules.SingleOrDefault(r => r.Id == p[1]) ?? throw new InvalidOperationException("Unknown rule tag.");
                if (old.Management.Count > 0 && !Supreme(caller, previous)) throw new InvalidOperationException("Only ownership authority can remove management rules.");
                next.PrivilegeRules.Remove(old);
            }
            else throw new InvalidOperationException("Use /parcel rules <parcel> list; set <ruleTag> exactrank|minrank|ancestor|descendant|association|diplomacy|player <selector> <scope> [management]; remove <ruleTag>.");
            return SavePolicyEdit(previous, next, candidate, caller, "rules edited");
        }
        catch (Exception ex) { return MutationFailure("Parcel rules unchanged", ex); }
    }
    public FactionOperationResult RenameParcel(Caller caller, string reference, string name)
    {
        try
        {
            var previous = Find(caller, reference); RequireManagement(caller, previous, ParcelManagementPermission.RenameParcel); RequireEditable(previous.Id);
            var candidate = Copy(data); var next = candidate.Parcels.Single(p => p.Id == previous.Id);
            next.Name = ParcelWorldData.ValidateName(name);
            return SavePolicyEdit(previous, next, candidate, caller, "renamed");
        }
        catch (Exception ex) { return MutationFailure("Parcel rename rejected", ex); }
    }
}
