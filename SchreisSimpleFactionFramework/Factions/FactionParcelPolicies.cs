using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class FactionService
{
    // Internal read-only view: hot access checks must not deep-copy every faction's policy catalogue.
    internal FactionRecord? ParcelOwnerRecord(string? id)
    {
        if (!IsLoaded) throw new InvalidOperationException("Faction data unavailable.");
        return factionData.Factions.FirstOrDefault(f => f.Id == id);
    }
    private FactionWorldData? parcelRelationshipSource;
    private ParcelRelationshipContext? parcelRelationshipContext;
    internal ParcelRelationshipContext ParcelRelationships()
    {
        if (!IsLoaded) throw new InvalidOperationException("Faction data unavailable.");
        if (!ReferenceEquals(parcelRelationshipSource, factionData))
        {
            parcelRelationshipContext = new(factionData.Factions, factionData.Diplomacy);
            parcelRelationshipSource = factionData;
        }
        return parcelRelationshipContext!;
    }
    internal string ParcelPlayerUid(string reference)
    {
        var player = api.PlayerData.GetPlayerDataByUid(reference) ?? api.PlayerData.GetPlayerDataByLastKnownName(reference);
        return player?.PlayerUID ?? throw new InvalidOperationException("Unknown player name or UID. The player must have joined this server before.");
    }
    public FactionOperationResult ConfigureParcelPolicy(Caller caller, string reference, string[] p)
    {
        try
        {
            if (!IsLoaded) throw new InvalidOperationException("Faction data unavailable.");
            var faction = GetFactions().FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Unknown faction name or ID.");
            bool supreme = caller.HasPrivilege(Privilege.controlserver) || caller.Player?.PlayerUID == faction.LeaderUid;
            bool read = p.Length > 0 && p[0] is "list" or "info";
            if (!supreme && (!read || caller.Player == null || !FactionRanks.Full(faction, caller.Player.PlayerUID)))
                throw new InvalidOperationException("Only the faction Leader or a server administrator may configure parcel policies. Full direct members may inspect them.");
            string defaultLabel = faction.DefaultParcelPolicyId == null ? "owner only"
                : FindParcelPolicy(faction, faction.DefaultParcelPolicyId).Name + " (ID=" + faction.DefaultParcelPolicyId + ")";
            if (p.Length == 1 && p[0] == "list") return FactionOperationResult.Success($"Parcel policies of '{faction.Name}'; default: {defaultLabel}\n"
                + string.Join("\n", faction.ParcelPolicies.Select(policy => $"{policy.Name} (ID={policy.Id}) | Rules: {policy.Rules.Count}")));
            if (p.Length == 2 && p[0] == "info")
            {
                var policy = FindParcelPolicy(faction, p[1]);
                return FactionOperationResult.Success($"{policy.Name} (ID={policy.Id}) | Default: {faction.DefaultParcelPolicyId == policy.Id}\n" + ParcelPolicies.Describe(policy.Rules, api));
            }
            if (!supreme || FactionAuthorization.Unavailable(faction)) throw new InvalidOperationException("Faction configuration is unavailable during removal or recovery.");
            var candidate = factionData.Copy(); var changed = candidate.Factions.Single(f => f.Id == faction.Id);
            switch (p.Length > 0 ? p[0] : "")
            {
                case "create" when p.Length == 2:
                    changed.ParcelPolicies.Add(new() { Name = ParcelWorldData.ValidateName(p[1]) }); break;
                case "default" when p.Length == 2:
                    changed.DefaultParcelPolicyId = p[1] == "none" ? null : FindParcelPolicy(changed, p[1]).Id; break;
                case "delete" when p.Length == 2:
                    changed.ParcelPolicies.Remove(FindParcelPolicy(changed, p[1])); break;
                case "rename" when p.Length == 3:
                    FindParcelPolicy(changed, p[1]).Name = ParcelWorldData.ValidateName(p[2]); break;
                case "set" when p.Length is 6 or 7:
                    var policy = FindParcelPolicy(changed, p[1]); var rule = ParcelPolicies.ParseRule(changed, p.Skip(2).ToArray(), ParcelPlayerUid);
                    policy.Rules.RemoveAll(r => r.Id == rule.Id); policy.Rules.Add(rule); break;
                case "remove" when p.Length == 3:
                    if (FindParcelPolicy(changed, p[1]).Rules.RemoveAll(r => r.Id == p[2]) == 0) throw new InvalidOperationException("Unknown rule tag."); break;
                default: throw new InvalidOperationException("Use /faction parcelpolicy <faction> list; create/info/delete/default <policy> (default none clears it); rename <policy> <name>; set <policy> <ruleTag> exactrank|minrank|ancestor|descendant|association|diplomacy|player <selector> <scope> [management]; remove <policy> <ruleTag>.");
            }
            ParcelPolicies.ValidateFaction(changed);
            var result = SaveAndActivate(candidate);
            return result.Succeeded ? FactionOperationResult.Success("Parcel policy configuration saved. Existing parcels keep their copied rules until explicitly reapplied or refreshed.") : result;
        }
        catch (Exception ex) { return FactionOperationResult.Error("Parcel policy unchanged: " + ex.Message); }
    }
    public static FactionParcelPolicy FindParcelPolicy(FactionRecord faction, string reference) => faction.ParcelPolicies.FirstOrDefault(p => p.Id == reference)
        ?? faction.ParcelPolicies.FirstOrDefault(p => p.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException("Unknown parcel policy name or ID.");
}
