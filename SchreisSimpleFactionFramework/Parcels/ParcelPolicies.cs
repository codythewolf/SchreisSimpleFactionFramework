using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public enum ParcelInteractionScope { None = 0, Traverse = 1, Use = 2, Build = 3 }
// Persisted values: append new conditions without renumbering existing ones.
public enum ParcelRuleCondition { ExactRank = 0, MinimumRank = 1, DirectAncestor = 2, DirectDescendant = 3,
    IndirectAncestor = 4, IndirectDescendant = 5, Association = 6, Player = 7, Ally = 8, Enemy = 9 }
public enum ParcelManagementPermission { ApplyPolicy = 0, EditInteraction = 1, RenameParcel = 2, ExpandParcel = 3, ReleaseLand = 4, ReleaseParcel = 5, SubdivideParcel = 6, AssembleParcel = 7, IssueDocuments = 8, ChooseAuthority = 9, ManageParcelMarkers = 10 }

public sealed class ParcelPrivilegeRule
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public ParcelRuleCondition Condition { get; set; }
    public List<string> RankIds { get; set; } = new();
    public int? ExactPrecedence { get; set; }
    public int? MinimumPrecedence { get; set; }
    public string? PlayerUid { get; set; }
    public ParcelInteractionScope? Interaction { get; set; }
    public List<ParcelManagementPermission> Management { get; set; } = new();
    public ParcelPrivilegeRule Copy() => JsonSerializer.Deserialize<ParcelPrivilegeRule>(JsonSerializer.Serialize(this))!;
}
public sealed class FactionParcelPolicy
{
    [JsonRequired] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public List<ParcelPrivilegeRule> Rules { get; set; } = new();
    public FactionParcelPolicy Copy() => new() { Id = Id, Name = Name, Rules = Rules.Select(r => r.Copy()).ToList() };
}
public static class ParcelPolicies
{
    public static void ValidateRules(IReadOnlyList<ParcelPrivilegeRule> rules, FactionRecord? faction = null)
    {
        if (rules == null || rules.Count > 128) throw new InvalidOperationException("A policy supports at most 128 rules.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rules)
        {
            if (r == null || !Regex.IsMatch(r.Id, @"\A[a-z][a-z0-9_-]{0,63}\z") || !ids.Add(r.Id)
                || !Enum.IsDefined(r.Condition) || r.RankIds == null || r.Management == null
                || (r.Interaction.HasValue && !Enum.IsDefined(r.Interaction.Value))
                || r.Management.Any(p => !Enum.IsDefined(p)) || r.Management.Distinct().Count() != r.Management.Count
                || r.RankIds.Any(id => id == null || !Regex.IsMatch(id, @"\A[a-z][a-z0-9_-]{0,63}\z")) || r.RankIds.Distinct().Count() != r.RankIds.Count
                || (r.Interaction == null && r.Management.Count == 0))
                throw new InvalidOperationException("Invalid or duplicate parcel rule, scope or management permission.");
            bool validSelector = r.Condition switch
            {
                ParcelRuleCondition.ExactRank => r.MinimumPrecedence == null && (r.RankIds.Count > 0 || r.ExactPrecedence != null) && r.PlayerUid == null,
                ParcelRuleCondition.MinimumRank => r.MinimumPrecedence != null && r.RankIds.Count == 0 && r.ExactPrecedence == null && r.PlayerUid == null,
                ParcelRuleCondition.Player => !string.IsNullOrWhiteSpace(r.PlayerUid) && !r.PlayerUid.Any(char.IsControl)
                    && r.RankIds.Count == 0 && r.ExactPrecedence == null && r.MinimumPrecedence == null,
                _ => r.PlayerUid == null && r.RankIds.Count == 0 && r.ExactPrecedence == null && r.MinimumPrecedence == null
            };
            if (!validSelector || (r.Management.Count > 0 && !IsRank(r.Condition)))
                throw new InvalidOperationException("Invalid rule selector. Management grants require exactrank or minrank; relationship/player rules grant interaction only.");
            if (faction != null && r.RankIds.Any(id => !faction.RankData!.Ranks.Any(rank => rank.Id == id)))
                throw new InvalidOperationException("Parcel rules reference a missing rank. Remove or update those rules before deleting that rank.");
        }
    }
    public static void ValidateFaction(FactionRecord faction)
    {
        if (faction.ParcelPolicies == null || faction.ParcelPolicies.Count > 64) throw new InvalidOperationException("A faction supports at most 64 parcel policies.");
        var ids = new HashSet<string>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var policy in faction.ParcelPolicies)
        {
            if (policy == null || !Guid.TryParseExact(policy.Id, "N", out _) || !ids.Add(policy.Id)
                || policy.Name == null || ParcelWorldData.ValidateName(policy.Name) != policy.Name || !names.Add(policy.Name))
                throw new InvalidOperationException("Invalid or duplicate parcel policy ID/name.");
            ValidateRules(policy.Rules, faction);
        }
        if (faction.DefaultParcelPolicyId != null && !ids.Contains(faction.DefaultParcelPolicyId))
            throw new InvalidOperationException("The default parcel policy must exist. Clear or replace the default before deleting it.");
    }
    public static bool IsRank(ParcelRuleCondition condition) => condition is ParcelRuleCondition.ExactRank or ParcelRuleCondition.MinimumRank;
    private static bool RankMatches(ParcelPrivilegeRule rule, FactionRank rank) => rule.Condition switch
    {
        ParcelRuleCondition.ExactRank => rule.RankIds.Contains(rank.Id) || rule.ExactPrecedence == rank.Precedence,
        ParcelRuleCondition.MinimumRank => rank.Precedence >= rule.MinimumPrecedence,
        _ => false
    };
    public static int Priority(ParcelRuleCondition condition) => condition switch
    {
        ParcelRuleCondition.ExactRank => 0, ParcelRuleCondition.MinimumRank => 1,
        ParcelRuleCondition.DirectAncestor or ParcelRuleCondition.DirectDescendant => 2,
        ParcelRuleCondition.IndirectAncestor or ParcelRuleCondition.IndirectDescendant => 3,
        ParcelRuleCondition.Association => 4, ParcelRuleCondition.Player => 6,
        ParcelRuleCondition.Ally or ParcelRuleCondition.Enemy => 5,
        _ => throw new InvalidOperationException("Unknown parcel condition.")
    };
    public static bool Matches(ParcelPrivilegeRule rule, FactionRecord? faction, string uid, ParcelRelationshipContext? context = null)
    {
        if (rule.Condition == ParcelRuleCondition.Player) return rule.PlayerUid == uid;
        if (faction == null) return false; // Faction conditions remain dormant on personal parcels.
        if (IsRank(rule.Condition)) return faction.MemberUids.Contains(uid) && RankMatches(rule, FactionRanks.Rank(faction, uid));
        return context?.Matches(faction, uid, rule.Condition) == true;
    }
    public static ParcelInteractionScope Interaction(IEnumerable<ParcelPrivilegeRule> rules, FactionRecord? faction, string uid, ParcelRelationshipContext? context = null)
    {
        if (faction != null && uid == faction.LeaderUid) return ParcelInteractionScope.Build;
        var matches = rules.Where(r => r.Interaction.HasValue && Matches(r, faction, uid, context)).ToList();
        if (matches.Count == 0) return ParcelInteractionScope.None;
        int priority = matches.Min(r => Priority(r.Condition));
        return matches.Where(r => Priority(r.Condition) == priority).Min(r => r.Interaction!.Value);
    }
    public static bool Manages(IEnumerable<ParcelPrivilegeRule> rules, FactionRecord faction, string uid, ParcelManagementPermission permission)
        => uid == faction.LeaderUid || (FactionRanks.Full(faction, uid) && rules.Any(r => IsRank(r.Condition) && RankMatches(r, FactionRanks.Rank(faction, uid)) && r.Management.Contains(permission)));
    public static EnumBlockAccessFlags Flags(ParcelInteractionScope scope) => scope switch
    {
        ParcelInteractionScope.Build => EnumBlockAccessFlags.BuildOrBreak | EnumBlockAccessFlags.Use | EnumBlockAccessFlags.Traverse,
        ParcelInteractionScope.Use => EnumBlockAccessFlags.Use | EnumBlockAccessFlags.Traverse,
        ParcelInteractionScope.Traverse => EnumBlockAccessFlags.Traverse,
        _ => EnumBlockAccessFlags.None
    };
    public static string Selector(ParcelPrivilegeRule rule) => Selector(rule, null);

    internal static string Selector(ParcelPrivilegeRule rule, ICoreServerAPI? api) => rule.Condition switch
    {
        ParcelRuleCondition.ExactRank => "exactrank " + string.Join(",", rule.RankIds.Concat(rule.ExactPrecedence.HasValue ? new[] { "allranks=" + rule.ExactPrecedence } : Array.Empty<string>())),
        ParcelRuleCondition.MinimumRank => "minrank " + rule.MinimumPrecedence,
        ParcelRuleCondition.DirectAncestor => "ancestor direct", ParcelRuleCondition.IndirectAncestor => "ancestor indirect",
        ParcelRuleCondition.DirectDescendant => "descendant direct", ParcelRuleCondition.IndirectDescendant => "descendant indirect",
        ParcelRuleCondition.Association => "association affiliated",
        ParcelRuleCondition.Player => "player " + (api == null ? rule.PlayerUid : PlayerDisplayName.Resolve(api, rule.PlayerUid)),
        ParcelRuleCondition.Ally => "diplomacy ally", ParcelRuleCondition.Enemy => "diplomacy enemy",
        _ => "unknown"
    };
    public static string Describe(IEnumerable<ParcelPrivilegeRule> rules) => Describe(rules, null);

    internal static string Describe(IEnumerable<ParcelPrivilegeRule> rules, ICoreServerAPI? api)
        => !rules.Any() ? "No privilege rules configured." : string.Join("\n", rules.Select(r =>
            $"{r.Id}: {Selector(r, api)} | Interaction: {r.Interaction?.ToString() ?? "unset"} | Management: {(r.Management.Count == 0 ? "none" : string.Join(",", r.Management))}"));
    public static ParcelPrivilegeRule ParseRule(FactionRecord? faction, string[] p, System.Func<string, string>? resolvePlayer = null)
    {
        if (p.Length is < 4 or > 5) throw new InvalidOperationException("Use set <ruleTag> exactrank|minrank|ancestor|descendant|association|diplomacy|player <selector> <none|traverse|use|build|unset> [management].");
        var rule = new ParcelPrivilegeRule { Id = p[0] };
        if (p[1] == "exactrank")
        {
            rule.Condition = ParcelRuleCondition.ExactRank;
            foreach (string token in p[2].Split(','))
                if (token.StartsWith("allranks=", StringComparison.Ordinal) && int.TryParse(token.Substring(9), out int precedence))
                {
                    if (rule.ExactPrecedence != null) throw new InvalidOperationException("Use only one allranks=precedence selector per rule.");
                    rule.ExactPrecedence = precedence;
                }
                else if (faction != null) rule.RankIds.Add(FactionRanks.Resolve(faction, token)?.Id ?? throw new InvalidOperationException("Unknown exact rank: " + token));
                else if (Regex.IsMatch(token, @"\A[a-z][a-z0-9_-]{0,63}\z")) rule.RankIds.Add(token);
                else throw new InvalidOperationException("Use stable rank IDs for dormant faction rules on personal parcels.");
        }
        else if (p[1] == "minrank" && int.TryParse(p[2], out int min)) { rule.Condition = ParcelRuleCondition.MinimumRank; rule.MinimumPrecedence = min; }
        else if (p[1] == "ancestor" && p[2] is "direct" or "indirect")
            rule.Condition = p[2] == "direct" ? ParcelRuleCondition.DirectAncestor : ParcelRuleCondition.IndirectAncestor;
        else if (p[1] == "descendant" && p[2] is "direct" or "indirect")
            rule.Condition = p[2] == "direct" ? ParcelRuleCondition.DirectDescendant : ParcelRuleCondition.IndirectDescendant;
        else if (p[1] == "association" && p[2] == "affiliated") rule.Condition = ParcelRuleCondition.Association;
        else if (p[1] == "diplomacy" && p[2] is "ally" or "enemy") rule.Condition = p[2] == "ally" ? ParcelRuleCondition.Ally : ParcelRuleCondition.Enemy;
        else if (p[1] == "player")
        {
            rule.Condition = ParcelRuleCondition.Player;
            rule.PlayerUid = resolvePlayer?.Invoke(p[2]) ?? throw new InvalidOperationException("Player lookup unavailable.");
        }
        else throw new InvalidOperationException("Use exactrank <ranks>, minrank <number>, ancestor/descendant direct|indirect, association affiliated, diplomacy ally|enemy, or player <nameOrUid>.");
        if (p[3] != "unset") rule.Interaction = Enum.TryParse<ParcelInteractionScope>(p[3], true, out var scope) && Enum.IsDefined(scope)
            ? scope : throw new InvalidOperationException("Unknown interaction scope.");
        if (p.Length == 5 && p[4] != "none")
            foreach (var token in p[4].Split(',')) rule.Management.Add(Enum.TryParse<ParcelManagementPermission>(token, true, out var permission) && Enum.IsDefined(permission)
                ? permission : throw new InvalidOperationException("Management permissions: " + string.Join(", ", Enum.GetNames<ParcelManagementPermission>()) + "."));
        ValidateRules(new[] { rule }, faction); return rule;
    }
}
